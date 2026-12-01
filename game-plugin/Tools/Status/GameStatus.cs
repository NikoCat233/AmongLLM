using AmongLLM.Login;
using Il2CppInterop.Runtime.Attributes;
using InnerNet;
using UnityEngine;
using UnityEngine.SceneManagement;
using UObject = UnityEngine.Object;

namespace AmongLLM.GamePlugin;

public sealed partial class BridgeBehaviour
{
    [HideFromIl2Cpp]
    private object GetGameStatus(bool includeAccountToken)
    {
        AmongUsClient? client = AmongUsClient.Instance;
        EOSManager? eos = DestroyableSingleton<EOSManager>.InstanceExists ? DestroyableSingleton<EOSManager>.Instance : null;
        var players = UObject.FindObjectsOfType<PlayerControl>()
            .Where(player => player)
            .Select(player => new
            {
                playerId = player.PlayerId,
                netId = player.NetId,
                name = player.Data != null ? player.Data.PlayerName : "",
                isLocal = player == PlayerControl.LocalPlayer,
                dead = player.Data != null && player.Data.IsDead,
                x = player.transform.position.x,
                y = player.transform.position.y
            }).ToArray();
        return new
        {
            gameVersion = RuntimeInfo.GameVersion,
            pluginVersion = Plugin.PluginVersion,
            processId = Environment.ProcessId,
            workingDirectory = Environment.CurrentDirectory,
            platformType = Constants.GetPlatformType().ToString(),
            loginReady = IsLoginReady(),
            loginOverlayOpen = IsLoginOverlayOpen(),
            loginType = loginType.ToWireName(),
            localGameOnly,
            offlineRequiresRestart,
            scene = SceneManager.GetActiveScene().name,
            frame = Time.frameCount,
            isFocused = Application.isFocused,
            isHost = client && client.AmHost,
            connected = client && client.AmConnected,
            gameState = client ? client.GameState.ToString() : "Unavailable",
            gameId = client ? client.GameId : 0,
            eos = GetAccountInfo(includeAccountToken),
            players
        };
    }
}
