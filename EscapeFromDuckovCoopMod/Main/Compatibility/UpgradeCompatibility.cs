using System.Reflection;
using Duckov.PerkTrees;

namespace EscapeFromDuckovCoopMod;

[HarmonyPatch]
internal static class UpgradeCompatibility
{
    // Mono can inline the vanilla getter when our Perk patches are installed
    // before InstantBuildingUpgrade. An open delegate keeps the getter call
    // indirect so later Harmony patches also affect the host's time checks.
    private static readonly MethodInfo Getter =
        AccessTools.PropertyGetter(typeof(PerkRequirement), nameof(PerkRequirement.RequireTime));
    private static readonly Func<PerkRequirement, TimeSpan> Read =
        (Func<PerkRequirement, TimeSpan>)Getter.CreateDelegate(typeof(Func<PerkRequirement, TimeSpan>));

    internal static TimeSpan RequiredTime(PerkRequirement requirement) => Read(requirement);

    private static IEnumerable<MethodBase> TargetMethods()
    {
        yield return AccessTools.Method(typeof(Perk), nameof(Perk.GetRemainingTime));
        yield return AccessTools.Method(typeof(Perk), nameof(Perk.GetProgress01));
        yield return AccessTools.Method(typeof(Perk), nameof(Perk.ConfirmUnlock));
    }

    private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions) =>
        instructions.MethodReplacer(Getter, AccessTools.Method(typeof(UpgradeCompatibility), nameof(RequiredTime)));
}
