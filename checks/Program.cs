using System.Collections.Concurrent;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.Loader;
using HarmonyLib;
using SkillEffectsExtended.Server;
using SPTarkov.Server.Core.Helpers.Profile;
using SPTarkov.Server.Core.Helpers.Server;
using SPTarkov.Server.Core.Models.Common;
using SPTarkov.Server.Core.Models.Eft.Common;
using SPTarkov.Server.Core.Models.Eft.Common.Tables;
using SPTarkov.Server.Core.Models.Eft.Profile;
using SPTarkov.Server.Core.Models.Enums;
using SPTarkov.Server.Core.Models.Spt.Dialog;
using SPTarkov.Server.Core.Servers;
using SPTarkov.Server.Core.Services.Commerce;
using SPTarkov.Server.Core.Utils;
using SPTarkov.Server.Core.Utils.Json;
using Path = System.IO.Path;

AssemblyLoadContext.Default.Resolving += (_, name) =>
{
    string path = Path.Combine(args[0], name.Name + ".dll");
    return File.Exists(path) ? AssemblyLoadContext.Default.LoadFromAssemblyPath(path) : null;
};
Checks.Run();

/// <summary>
/// Exercises extraction chances, claim settings, and Harmony mail arguments without live profiles.
/// </summary>
static class Checks
{
    private static int _checks;
    private static long? _deliveredDuration;
    private static bool _throwDuringDelivery;
    private static readonly MethodInfo AddRewardItems = AccessTools.Method(typeof(MailSendService), "AddRewardItemsToMessage");

    /// <summary>
    /// Runs isolated checks against the installed SPT types and the server mail patch.
    /// </summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    internal static void Run()
    {
        var defaults = new MailClaimSettings();
        Equal(70, (long)SkillEffectsExtended.ExtractionChancePolicy.Apply(50, 20), "additive opening chance");
        Equal(100, (long)SkillEffectsExtended.ExtractionChancePolicy.Apply(80, 51), "opening chance capped at 100");
        Equal(0, (long)SkillEffectsExtended.ExtractionChancePolicy.Apply(0, 51), "disabled extract stays disabled");
        Equal(100, (long)SkillEffectsExtended.ExtractionChancePolicy.Apply(100, 51), "guaranteed extract stays guaranteed");
        Equal(50, (long)SkillEffectsExtended.ExtractionChancePolicy.Apply(50, 0), "zero opening chance bonus");
        Equal(50, (long)SkillEffectsExtended.ExtractionChancePolicy.Apply(50, -1), "negative opening chance bonus ignored");
        if (Math.Abs(SkillEffectsExtended.ExtractionChancePolicy.Apply(50, 0.5f) - 50.5f) > 0.0001f)
            throw new Exception("Fractional opening chance was rounded.");
        _checks++;
        Equal(86400, MailClaimPolicy.ExtendDuration(MessageType.QuestSuccess, 86400, 0, defaults), "level zero");
        Equal(106272, MailClaimPolicy.ExtendDuration(MessageType.QuestSuccess, 86400, 2399, defaults), "completed levels only");
        Equal(130464, MailClaimPolicy.ExtendDuration(MessageType.InsuranceReturn, 86400, 99999, defaults), "elite cap");
        Equal(172800, MailClaimPolicy.ExtendDuration(MessageType.QuestSuccess, null, 0, defaults) ?? 172800, "default lifetime at level zero");
        Equal(207360, MailClaimPolicy.ExtendDuration(MessageType.QuestSuccess, null, 2000, defaults), "omitted lifetime uses SPT default");
        foreach (var type in new[] { MessageType.QuestStart, MessageType.QuestSuccess, MessageType.QuestFail })
            Equal(1200, MailClaimPolicy.ExtendDuration(type, 1000, 2000, defaults), type.ToString());
        foreach (var type in new[] { MessageType.FleamarketMessage, MessageType.MessageWithItems, MessageType.UserMessage, MessageType.BtrItemsDelivery })
            Equal(1000, MailClaimPolicy.ExtendDuration(type, 1000, 2000, defaults), "unrelated " + type);
        foreach (long seconds in new long[] { 0, -1 })
            Equal(seconds, MailClaimPolicy.ExtendDuration(MessageType.InsuranceReturn, seconds, 2000, defaults), "non-positive lifetime");
        foreach (double progress in new[] { -100d, double.NaN, double.PositiveInfinity })
            Equal(1000, MailClaimPolicy.ExtendDuration(MessageType.QuestSuccess, 1000, progress, defaults), "invalid progress");
        Equal(long.MaxValue, MailClaimPolicy.ExtendDuration(MessageType.QuestSuccess, long.MaxValue, 5100, defaults), "overflow saturation");
        Equal(1000, MailClaimPolicy.ExtendDuration(MessageType.QuestSuccess, 1000, 2000,
            defaults with { QuestRewardClaimTimePercentPerLevel = 0 }), "disabled effect");

        var profileId = new MongoId("111111111111111111111111");
        var otherId = new MongoId("222222222222222222222222");
        var helper = Empty<ModHelper>();
        string settingsPath = Path.Combine(Path.GetDirectoryName(typeof(MailClaimMod).Assembly.Location)!, "profile-settings.json");
        // Only the check executable's copied server assembly is used here.
        if (!settingsPath.StartsWith(AppContext.BaseDirectory, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Checks must run from their isolated output directory.");
        if (File.Exists(settingsPath)) File.Delete(settingsPath);
        var settings = new MailClaimSettingsStore(helper);
        var json = new JsonUtil([new SptJsonConverterRegistrator()]);
        var router = new MailClaimSettingsRouter(json, settings);
        object response = router.HandleStaticAsync("/skill-effects-extended/mail-claim-settings",
            "{\"questRewardClaimTimePercentPerLevel\":2,\"insuranceClaimTimePercentPerLevel\":3}",
            profileId, "", CancellationToken.None).AsTask().GetAwaiter().GetResult();
        if (!Equals(response, "{\"success\":true}")) throw new Exception("Settings route did not acknowledge the client request.");
        _checks++;
        try
        {
            settings.Save(profileId, new MailClaimSettings { QuestRewardClaimTimePercentPerLevel = -1 });
            throw new Exception("Invalid settings were accepted.");
        }
        catch (ArgumentOutOfRangeException) { _checks++; }
        var reloaded = new MailClaimSettingsStore(helper);
        Equal(1400, MailClaimPolicy.ExtendDuration(MessageType.QuestSuccess, 1000, 2000, reloaded.Get(profileId)), "quest override survives reload");
        Equal(1600, MailClaimPolicy.ExtendDuration(MessageType.InsuranceReturn, 1000, 2000, reloaded.Get(profileId)), "independent insurance override");
        Equal(1200, MailClaimPolicy.ExtendDuration(MessageType.QuestSuccess, 1000, 2000, reloaded.Get(otherId)), "profile isolation");

        var charisma = new CommonSkill { Id = SkillTypes.Charisma, Progress = 2000 };
        var pmc = new PmcData { Skills = new Skills { Common = [charisma] } };
        var saveServer = Empty<SaveServer>();
        Set(saveServer, "profiles", new ConcurrentDictionary<MongoId, SptProfile>([
            new KeyValuePair<MongoId, SptProfile>(profileId, new SptProfile { CharacterData = new Characters { PmcData = pmc } })]));
        var profiles = Empty<ProfileHelper>();
        Set(profiles, "<saveServer>P", saveServer);
        Type patch = typeof(MailClaimMod).Assembly.GetType("SkillEffectsExtended.Server.MailClaimPatch", true)!;
        patch.GetField("Profiles", BindingFlags.Static | BindingFlags.NonPublic)!.SetValue(null, profiles);
        patch.GetField("Settings", BindingFlags.Static | BindingFlags.NonPublic)!.SetValue(null, reloaded);
        var harmony = new Harmony("com.musicmaniac.skilleffectsextended.checks");
        harmony.Patch(AccessTools.Method(typeof(Checks), nameof(Deliver)),
            prefix: new HarmonyMethod(AccessTools.Method(patch, "Prefix")),
            finalizer: new HarmonyMethod(AccessTools.Method(patch, "Finalizer")));
        var details = new SendMessageDetails
        {
            RecipientId = profileId, Sender = MessageType.QuestSuccess,
            ItemsMaxStorageLifetimeSeconds = 1000, Items = [new Item { Id = new MongoId("333333333333333333333333") }]
        };
        Deliver(details);
        Equal(1400, _deliveredDuration, "real SPT reward message receives adjusted lifetime");
        Equal(1000, details.ItemsMaxStorageLifetimeSeconds, "request restored after send");
        Deliver(details);
        Equal(1400, _deliveredDuration, "reused request does not compound");
        charisma.Progress = 3000;
        Deliver(details);
        Equal(1600, _deliveredDuration, "skill level read on each send");
        _throwDuringDelivery = true;
        try { Deliver(details); throw new Exception("Expected delivery exception."); }
        catch (InvalidOperationException) { _checks++; }
        Equal(1000, details.ItemsMaxStorageLifetimeSeconds, "request restored on exception");
        _throwDuringDelivery = false;
        details.Items = [];
        Deliver(details);
        Equal(null, _deliveredDuration, "empty message has no rewards");
        File.Delete(settingsPath);
        Console.WriteLine($"Passed {_checks} skill effect checks.");
    }

    /// <summary>
    /// Runs the real SPT reward attachment method under the production Harmony prefix and finalizer.
    /// </summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void Deliver(SendMessageDetails messageDetails)
    {
        if (_throwDuringDelivery) throw new InvalidOperationException("Expected delivery failure.");
        var message = new Message();
        AddRewardItems.Invoke(Empty<MailSendService>(),
            [message, new MessageItems { Data = messageDetails.Items }, messageDetails.ItemsMaxStorageLifetimeSeconds]);
        _deliveredDuration = message.MaxStorageTime;
    }

    /// <summary>
    /// Creates an isolated SPT fixture without running service constructors or touching player data.
    /// </summary>
    private static T Empty<T>() => (T)RuntimeHelpers.GetUninitializedObject(typeof(T));

    /// <summary>
    /// Connects the minimum SPT service dependencies needed for the fixture.
    /// </summary>
    private static void Set(object target, string name, object value) =>
        AccessTools.Field(target.GetType(), name).SetValue(target, value);

    /// <summary>
    /// Fails the check when the produced claim duration differs from the expected duration.
    /// </summary>
    private static void Equal(long? expected, long? actual, string name)
    {
        if (expected != actual) throw new Exception($"{name}: expected {expected}, got {actual}.");
        _checks++;
    }
}
