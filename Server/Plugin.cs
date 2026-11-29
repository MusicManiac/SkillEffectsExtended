using System.Reflection;
using HarmonyLib;
using SPTarkov.Common.Models.Logging;
using SPTarkov.DI.Annotations;
using SPTarkov.Server.Core.DI;
using SPTarkov.Server.Core.Helpers.Profile;
using SPTarkov.Server.Core.Models.Spt.Dialog;
using SPTarkov.Server.Core.Models.Spt.Mod;
using SPTarkov.Server.Core.Models.Enums;
using SPTarkov.Server.Core.Services.Commerce;
using SPTarkov.Server.Core.Utils;

namespace SkillEffectsExtended.Server;

/// <summary>
/// Identifies the companion server component for Skill Effects Extended.
/// </summary>
public sealed record ModMetadata : IModMetadata
{
    public string ModGuid { get; init; } = "com.musicmaniac.skilleffectsextended.server";
    public string Name { get; init; } = "Skill Effects Extended";
    public string Author { get; init; } = "MusicManiac";
    public List<string>? Contributors { get; init; } = ["MusicManiac"];
    public SemanticVersioning.Version Version { get; init; } = new("1.2.0");
    public SemanticVersioning.Range SptVersion { get; init; } = new("~4.1.0");
    public bool HasPrepatcher { get; init; }
    public List<string>? Incompatibilities { get; init; } = [];
    public Dictionary<string, SemanticVersioning.Range>? ModDependencies { get; init; }
    public string? Url { get; init; } = "https://github.com/MusicManiac/SkillEffectsExtended";
    public string License { get; init; } = "MIT";
}

/// <summary>
/// Installs the mail hook before insurance returns or quest rewards can be processed.
/// </summary>
[Injectable(InjectionType.Singleton, OnLoadOrder.Preload)]
public sealed class MailClaimMod(ProfileHelper profiles, MailClaimSettingsStore settings,
    ISptLogger<MailClaimMod> logger) : IOnLoad
{
    /// <summary>
    /// Initializes the patch dependencies and enables the duration adjustment.
    /// </summary>
    public Task OnLoadAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        MailClaimPatch.Profiles = profiles;
        MailClaimPatch.Settings = settings;
        new Harmony("com.musicmaniac.skilleffectsextended.server").PatchAll(typeof(MailClaimMod).Assembly);
        logger.Info("[Skill Effects Extended] Charisma quest reward and insurance claim time bonuses enabled.");
        return Task.CompletedTask;
    }
}

/// <summary>
/// Adjusts the persisted mail lifetime before both storage and client notification use it.
/// </summary>
[HarmonyPatch(typeof(MailSendService), nameof(MailSendService.SendMessageToPlayer))]
internal static class MailClaimPatch
{
    internal static ProfileHelper Profiles = null!;
    internal static MailClaimSettingsStore Settings = null!;

    /// <summary>
    /// Extends new reward-bearing mail using the recipient profile's current Charisma progress.
    /// </summary>
    private static void Prefix(SendMessageDetails messageDetails, out long? __state)
    {
        __state = messageDetails.ItemsMaxStorageLifetimeSeconds;
        if (messageDetails.Items is not { Count: > 0 } ||
            messageDetails.Sender is not (MessageType.QuestStart or MessageType.QuestSuccess or
                MessageType.QuestFail or MessageType.InsuranceReturn))
        {
            return;
        }

        var skills = Profiles.GetPmcProfile(messageDetails.RecipientId)?.Skills?.Common;
        var charisma = skills?.FirstOrDefault(skill => skill.Id == SkillTypes.Charisma);
        if (charisma is null)
        {
            return;
        }

        messageDetails.ItemsMaxStorageLifetimeSeconds = MailClaimPolicy.ExtendDuration(
            messageDetails.Sender, __state, charisma.Progress, Settings.Get(messageDetails.RecipientId));
    }

    /// <summary>
    /// Restores the request even after an exception so reused mail details cannot compound the bonus.
    /// </summary>
    private static void Finalizer(SendMessageDetails messageDetails, long? __state) =>
        messageDetails.ItemsMaxStorageLifetimeSeconds = __state;
}

/// <summary>
/// Receives F12 updates and saves them under the authenticated recipient profile.
/// </summary>
[Injectable]
public sealed class MailClaimSettingsRouter : StaticRouter
{
    /// <summary>
    /// Registers the profile settings route used by the companion client plugin.
    /// </summary>
    public MailClaimSettingsRouter(JsonUtil json, MailClaimSettingsStore settings) : base(json,
    [
        new RouteAction<MailClaimSettingsRequest>("/skill-effects-extended/mail-claim-settings",
            (_, request, sessionId, _, _) =>
            {
                settings.Save(sessionId, request);
                return ValueTask.FromResult("{\"success\":true}");
            })
    ]) { }
}
