using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization;
using SPTarkov.DI.Annotations;
using SPTarkov.Server.Core.Helpers.Server;
using SPTarkov.Server.Core.Models.Common;
using SPTarkov.Server.Core.Models.Utils;

namespace SkillEffectsExtended.Server;

/// <summary>
/// Defines the percentage of the original claim duration added per Charisma level.
/// </summary>
public record MailClaimSettings
{
    [JsonPropertyName("questRewardClaimTimePercentPerLevel")]
    public double QuestRewardClaimTimePercentPerLevel { get; init; } = 1;

    [JsonPropertyName("insuranceClaimTimePercentPerLevel")]
    public double InsuranceClaimTimePercentPerLevel { get; init; } = 1;

    /// <summary>
    /// Rejects non-finite or out-of-range values before saving or applying settings.
    /// </summary>
    public void Validate()
    {
        if (!double.IsFinite(QuestRewardClaimTimePercentPerLevel) ||
            QuestRewardClaimTimePercentPerLevel is < 0 or > 100 ||
            !double.IsFinite(InsuranceClaimTimePercentPerLevel) ||
            InsuranceClaimTimePercentPerLevel is < 0 or > 100)
        {
            throw new ArgumentOutOfRangeException(nameof(MailClaimSettings),
                "Claim time bonuses must be between 0 and 100 percent per level.");
        }
    }
}

/// <summary>
/// Carries F12 settings in an authenticated SPT request for the current profile.
/// </summary>
public sealed record MailClaimSettingsRequest : MailClaimSettings, IRequestData;

/// <summary>
/// Persists profile settings so offline insurance processing uses the last synchronized bonuses.
/// </summary>
[Injectable(InjectionType.Singleton)]
public sealed class MailClaimSettingsStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        WriteIndented = true
    };

    private readonly object _gate = new();
    private readonly string _profileSettingsPath;
    private readonly MailClaimSettings _defaults;
    private Dictionary<string, MailClaimSettings> _profiles;

    /// <summary>
    /// Loads default settings and previously synchronized profile overrides from the mod folder.
    /// </summary>
    public MailClaimSettingsStore(ModHelper modHelper)
    {
        string folder = modHelper.GetAbsolutePathToModFolder(Assembly.GetExecutingAssembly());
        string defaultsPath = Path.Combine(folder, "config.jsonc");
        _defaults = JsonSerializer.Deserialize<MailClaimSettings>(File.ReadAllText(defaultsPath), JsonOptions)
            ?? throw new InvalidDataException("Skill Effects Extended config.jsonc is empty.");
        _defaults.Validate();
        _profileSettingsPath = Path.Combine(folder, "profile-settings.json");
        _profiles = File.Exists(_profileSettingsPath)
            ? JsonSerializer.Deserialize<Dictionary<string, MailClaimSettings>>(
                File.ReadAllText(_profileSettingsPath), JsonOptions)
                ?? throw new InvalidDataException("Skill Effects Extended profile-settings.json is empty.")
            : new();
        foreach (MailClaimSettings settings in _profiles.Values)
        {
            settings.Validate();
        }
    }

    /// <summary>
    /// Returns an immutable settings snapshot for the recipient, falling back to server defaults.
    /// </summary>
    public MailClaimSettings Get(MongoId profileId)
    {
        lock (_gate)
        {
            return _profiles.GetValueOrDefault(profileId.ToString(), _defaults);
        }
    }

    /// <summary>
    /// Atomically saves a profile override before publishing it to the mail handler.
    /// </summary>
    public void Save(MongoId profileId, MailClaimSettings settings)
    {
        settings.Validate();
        // Store the settings model rather than its request subtype.
        var snapshot = new MailClaimSettings
        {
            QuestRewardClaimTimePercentPerLevel = settings.QuestRewardClaimTimePercentPerLevel,
            InsuranceClaimTimePercentPerLevel = settings.InsuranceClaimTimePercentPerLevel
        };
        lock (_gate)
        {
            var updated = new Dictionary<string, MailClaimSettings>(_profiles)
            {
                [profileId.ToString()] = snapshot
            };
            string temporaryPath = _profileSettingsPath + ".tmp";
            File.WriteAllText(temporaryPath, JsonSerializer.Serialize(updated, JsonOptions));
            File.Move(temporaryPath, _profileSettingsPath, overwrite: true);
            _profiles = updated;
        }
    }
}
