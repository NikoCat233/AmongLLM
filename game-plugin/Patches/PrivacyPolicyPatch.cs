using AmongUs.Data;
using HarmonyLib;

namespace AmongLLM.GamePlugin;

[HarmonyPatch(typeof(PrivacyPolicyScreen._Show_d__12), nameof(PrivacyPolicyScreen._Show_d__12.MoveNext))]
internal static class PrivacyPolicyPatch
{
    [HarmonyPrefix]
    private static void AcceptPrivacyPolicyBeforeShowing(PrivacyPolicyScreen._Show_d__12 __instance)
    {
        if (__instance.__1__state != 0 || !__instance.__4__this ||
            !DestroyableSingleton<ReferenceDataManager>.InstanceExists)
            return;

        var version = DestroyableSingleton<ReferenceDataManager>.Instance.Refdata.privacyPolicyVersion;
        if (DataManager.Player.Onboarding.LastAcceptedPrivacyPolicyVersion == version)
            return;

        // Close saves the accepted version. Its transition is a no-op before activation.
        __instance.__4__this.Close();
        Plugin.Logger.LogInfo("Accepted the game's privacy policy before opening its window.");
    }
}
