using AmongUs.Data;
using HarmonyLib;

namespace AmongLLM.GamePlugin;

[HarmonyPatch(typeof(Constants), nameof(Constants.GetPlatformData))]
internal static class LoginPlatformPatch
{
    [HarmonyPostfix]
    private static void ApplyLoginPlatform(PlatformSpecificData __result)
    {
        var session = OnlineLoginSession.Active;
        if (session == null || !DestroyableSingleton<EOSManager>.InstanceExists ||
            DataManager.Player?.Account?.LoginStatus != EOSManager.AccountLoginStatus.LoggedIn)
            return;

        var eos = DestroyableSingleton<EOSManager>.Instance;
        if (session.UsesManager(eos) && eos.HasFinishedLoginFlow())
            __result.Platform = session.Platform;
    }
}
