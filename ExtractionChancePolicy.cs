using System;

namespace SkillEffectsExtended;

/// <summary>
/// Applies an additive availability bonus while preserving disabled and guaranteed extracts.
/// </summary>
internal static class ExtractionChancePolicy
{
    /// <summary>
    /// Adds percentage points to a probabilistic extract's opening chance, capped at one hundred.
    /// </summary>
    internal static float Apply(float originalChance, float bonusPercent)
    {
        if (originalChance <= 0f || originalChance >= 100f ||
            float.IsNaN(bonusPercent) || float.IsInfinity(bonusPercent))
        {
            return originalChance;
        }

        return Math.Min(100f, originalChance + Math.Max(0f, bonusPercent));
    }
}
