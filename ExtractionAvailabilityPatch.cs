using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using CommonAssets.Scripts.Game;
using EFT;
using EFT.Interactive;
using HarmonyLib;
using SPT.Reflection.Patching;
using SPT.Reflection.Utils;

namespace SkillEffectsExtended;

/// <summary>
/// Adjusts the chance consumed by the game's original availability roll without changing exit settings.
/// </summary>
internal sealed class ExtractionAvailabilityPatch : ModulePatch
{
    /// <summary>
    /// Targets the roll used when normal extracts are initialized for a raid.
    /// </summary>
    protected override MethodBase GetTargetMethod() =>
        AccessTools.Method(typeof(ExfiltrationController), "RollChance", new[] { typeof(ExfiltrationPoint) })
        ?? throw new MissingMethodException("Could not find ExfiltrationController.RollChance(ExfiltrationPoint).");

    /// <summary>
    /// Inserts one adjustment after the chance field is read, retaining the original random roll and comparison.
    /// </summary>
    [PatchTranspiler]
    private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
    {
        List<CodeInstruction> code = instructions.ToList();
        FieldInfo chance = AccessTools.Field(typeof(ExitTriggerSettings), nameof(ExitTriggerSettings.Chance));
        int matches = code.Count(instruction => instruction.LoadsField(chance));
        if (matches != 1)
        {
            throw new InvalidOperationException($"Expected one extract chance read; found {matches}.");
        }

        MethodInfo adjust = AccessTools.Method(typeof(ExtractionAvailabilityPatch), nameof(ApplyCharismaBonus));
        foreach (CodeInstruction instruction in code)
        {
            yield return instruction;
            if (instruction.LoadsField(chance))
            {
                yield return new CodeInstruction(OpCodes.Call, adjust);
            }
        }
    }

    /// <summary>
    /// Reads current profile skills at raid initialization and increases only eligible extract chances.
    /// </summary>
    private static float ApplyCharismaBonus(float originalChance)
    {
        if (originalChance <= 0f || originalChance >= 100f)
        {
            return originalChance;
        }

        SkillManager? skills = ClientAppUtils.GetClientApp()?.Session?.Profile?.Skills;
        return skills is null ? originalChance : ExtractionChancePolicy.Apply(originalChance,
            Plugin.GetExtractionAvailabilityBonusPercent(skills.Charisma.Level));
    }
}
