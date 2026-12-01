using HarmonyLib;
using UnityEngine;

namespace AmongLLM.GamePlugin;

[HarmonyPatch(typeof(EOSManager), nameof(EOSManager.LoginWithCorrectPlatformImpl))]
internal static class ItchStartupLogin
{
    private static IntPtr checkedManager;
    public static string? ConfiguredToken { get; set; }
    public static bool HasCheckedToken(EOSManager eos) => checkedManager == eos.Pointer;

    public static string? FindToken(EOSManager eos)
    {
        if (!string.IsNullOrWhiteSpace(ConfiguredToken)) return ConfiguredToken;
        return eos.GetPlatformAuthToken();
    }

    [HarmonyPrefix]
    private static bool BeforeItchPlatformLogin(EOSManager __instance)
    {
        if (OnlineLoginSession.Active?.UsesManager(__instance) == true) return true;
        checkedManager = __instance.Pointer;

        if (!string.IsNullOrWhiteSpace(ConfiguredToken))
        {
            __instance.platformAuthToken = ConfiguredToken;
            return true;
        }

        if (!string.IsNullOrWhiteSpace(__instance.GetPlatformAuthToken())) return true;

        Debug.Log("[AmongLLM] Skipping itch login because no saved token is available.");
        __instance.ContinueInOfflineMode();
        return false;
    }
}
