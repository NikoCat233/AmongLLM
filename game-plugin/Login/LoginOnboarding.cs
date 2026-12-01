using System.Globalization;
using AmongUs.Data;
using HarmonyLib;
using UnityEngine;

namespace AmongLLM.GamePlugin;

[HarmonyPatch]
internal static class LoginOnboarding
{
    public static DateTime? PendingBirthDate { get; set; }

    [HarmonyPrefix]
    [HarmonyPatch(typeof(PrivacyPolicyScreen._Show_d__12), nameof(PrivacyPolicyScreen._Show_d__12.MoveNext))]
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
        Debug.Log("[AmongLLM] Accepted the game's privacy policy before opening its window.");
    }

    [HarmonyPrefix]
    [HarmonyPatch(typeof(AgeGateScreen._Show_d__22), nameof(AgeGateScreen._Show_d__22.MoveNext))]
    private static bool SubmitAgeBeforeShowing(AgeGateScreen._Show_d__22 __instance, ref bool __result)
    {
        if (__instance.__1__state != 0 || !__instance.__4__this || PendingBirthDate is not { } date)
            return true;

        SubmitBirthDate(__instance.__4__this, date);
        PendingBirthDate = null;
        Debug.Log("[AmongLLM] Submitted age verification before opening its window.");
        __instance.__1__state = -1;
        __result = false;
        return false;
    }

    public static void SubmitBirthDate(AgeGateScreen screen, DateTime date)
    {
        screen.Year = date.Year;
        screen.Month = date.Month;
        screen.Day = date.Day;
        screen.yearText.text = date.Year.ToString(CultureInfo.InvariantCulture);
        screen.monthText.text = DestroyableSingleton<TranslationController>.Instance.GetMonthStringViaNumber(date.Month);
        screen.dayText.text = date.Day.ToString(CultureInfo.InvariantCulture);
        if (screen.ShakeIfInvalid())
            throw new InvalidOperationException("The game's age screen rejected dateOfBirth.");
        screen.Close();
    }
}
