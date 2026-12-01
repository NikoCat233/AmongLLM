using HarmonyLib;
using UnityEngine;

namespace AmongLLM.GamePlugin;

[HarmonyPatch(typeof(PlayerParticles._CoWaitForDateConfirmation_d__14),
    nameof(PlayerParticles._CoWaitForDateConfirmation_d__14.MoveNext))]
internal static class PlayerParticlesLocalTime
{
    [HarmonyPrefix]
    private static void UseLocalClock(out (EOSManager? Manager, Il2CppSystem.DateTime Timestamp) __state)
    {
        __state = default;
        if (!DestroyableSingleton<EOSManager>.InstanceExists) return;

        var eos = DestroyableSingleton<EOSManager>.Instance;
        __state = (eos, eos.serverTimeOnLaunch);
        // The native iterator evaluates the event schedule in UTC and adds Unity uptime to this field.
        eos.serverTimeOnLaunch = Il2CppSystem.DateTime.UtcNow.AddSeconds(-Time.realtimeSinceStartup);
    }

    [HarmonyFinalizer]
    private static void RestoreServerTimestamp((EOSManager? Manager, Il2CppSystem.DateTime Timestamp) __state)
    {
        if (__state.Manager is { } eos) eos.serverTimeOnLaunch = __state.Timestamp;
    }
}
