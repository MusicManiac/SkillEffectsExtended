using SPTarkov.Server.Core.Models.Enums;

namespace SkillEffectsExtended.Server;

/// <summary>
/// Calculates claim duration extensions for quest reward and insurance return mail.
/// </summary>
public static class MailClaimPolicy
{
    /// <summary>
    /// Extends only supported timed reward mail using the recipient's completed Charisma levels.
    /// </summary>
    public static long? ExtendDuration(MessageType? type, long? seconds, double charismaProgress,
        MailClaimSettings settings)
    {
        double percentPerLevel = type switch
        {
            MessageType.QuestStart or MessageType.QuestSuccess or MessageType.QuestFail =>
                settings.QuestRewardClaimTimePercentPerLevel,
            MessageType.InsuranceReturn => settings.InsuranceClaimTimePercentPerLevel,
            _ => 0
        };
        if (percentPerLevel <= 0 || !double.IsFinite(charismaProgress))
        {
            return seconds;
        }

        int level = (int)Math.Clamp(Math.Floor(charismaProgress / 100d), 0, 51);
        if (level == 0)
        {
            return seconds;
        }

        // MailSendService.AddRewardItemsToMessage uses 48 hours when the duration is omitted.
        long original = seconds ?? 172800;
        if (original <= 0)
        {
            return seconds;
        }

        double extended = Math.Ceiling(original * (1d + level * percentPerLevel / 100d));
        return extended >= long.MaxValue ? long.MaxValue : (long)extended;
    }
}
