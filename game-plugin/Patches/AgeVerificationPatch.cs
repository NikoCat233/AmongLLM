using System.Globalization;
using HarmonyLib;

namespace AmongLLM.GamePlugin;

[HarmonyPatch(typeof(AgeGateScreen._Show_d__22), nameof(AgeGateScreen._Show_d__22.MoveNext))]
internal static class AgeVerificationPatch
{
    [HarmonyPrefix]
    private static bool SubmitAgeBeforeShowing(AgeGateScreen._Show_d__22 __instance, ref bool __result)
    {
        var screen = __instance.__4__this;
        if (__instance.__1__state != 0 || !screen)
            return true;

        screen.Year = 2000;
        screen.Month = 1;
        screen.Day = 1;
        screen.yearText.text = screen.Year.ToString(CultureInfo.InvariantCulture);
        screen.monthText.text = DestroyableSingleton<TranslationController>.Instance.GetMonthStringViaNumber(screen.Month);
        screen.dayText.text = screen.Day.ToString(CultureInfo.InvariantCulture);
        if (screen.ShakeIfInvalid())
            return true;

        screen.Close();
        Plugin.Logger.LogInfo("Submitted age verification before opening its window.");
        __instance.__1__state = -1;
        __result = false;
        return false;
    }
}
