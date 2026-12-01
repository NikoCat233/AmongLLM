using BepInEx;
using BepInEx.Logging;
using BepInEx.Unity.IL2CPP;
using HarmonyLib;
using UnityEngine;

namespace AmongLLM.GamePlugin;

[BepInPlugin(PluginGuid, "AmongLLM", PluginVersion)]
[BepInProcess("Among Us.exe")]
public sealed class Plugin : BasePlugin
{
    public const string PluginGuid = "dev.codex.amongllm";
    public const string PluginVersion = "0.1.0";
    internal static ManualLogSource Logger { get; private set; } = null!;

    public override void Load()
    {
        Logger = Log;
        RuntimeLogs.Install();
        RuntimeInfo.PlatformType = Constants.GetPlatformType().ToString();
        RuntimeInfo.GameVersion = Application.version;
        new Harmony(PluginGuid + ".menu").CreateClassProcessor(typeof(PlayerParticlesLocalTime)).Patch();
        if (RuntimeInfo.PlatformType == nameof(Platforms.StandaloneItch))
        {
            var harmony = new Harmony(PluginGuid + ".login");
            harmony.CreateClassProcessor(typeof(ItchStartupLogin)).Patch();
            harmony.CreateClassProcessor(typeof(PrivacyPolicyPatch)).Patch();
            harmony.CreateClassProcessor(typeof(AgeVerificationPatch)).Patch();
            harmony.CreateClassProcessor(typeof(LoginPlatformPatch)).Patch();
        }
        AddComponent<BridgeBehaviour>();
        Log.LogInfo($"AmongLLM loaded for {RuntimeInfo.GameVersion} ({RuntimeInfo.PlatformType}).");
    }
}

internal static class RuntimeInfo
{
    public static string PlatformType = "unknown";
    public static string GameVersion = "unknown";
}
