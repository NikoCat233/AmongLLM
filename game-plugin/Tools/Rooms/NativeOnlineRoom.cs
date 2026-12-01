using System.Collections;
using AmongUs.Data;
using AmongUs.GameOptions;
using Il2CppInterop.Runtime.Attributes;
using InnerNet;

namespace AmongLLM.GamePlugin;

public sealed partial class BridgeBehaviour
{
    private static void EnsureRoomActionReady()
    {
        if (!DestroyableSingleton<PSManager>.InstanceExists)
            throw new InvalidOperationException("PSManager is not ready.");
        if (!DestroyableSingleton<ServerManager>.InstanceExists || DestroyableSingleton<ServerManager>.Instance.CurrentRegion == null)
            throw new InvalidOperationException("Select a game server before creating or joining a room.");
        if (!DestroyableSingleton<EOSManager>.InstanceExists || !DestroyableSingleton<EOSManager>.Instance.HasFinishedLoginFlow() ||
            DataManager.Player?.Account?.LoginStatus != EOSManager.AccountLoginStatus.LoggedIn)
            throw new InvalidOperationException("EOS login must finish before creating or joining an online room.");
        if (!AmongUsClient.Instance)
            throw new InvalidOperationException("AmongUsClient is not ready.");
    }

    [HideFromIl2Cpp]
    private IEnumerator HostGame(CommandWork work, string modeName, Action<object?> setResult)
    {
        EnsureRoomActionReady();
        if (!Enum.TryParse<GameModes>(modeName, ignoreCase: false, out var gameMode) ||
            gameMode is not (GameModes.Normal or GameModes.HideNSeek))
            throw new InvalidOperationException("gameMode must be Normal or HideNSeek.");
        var client = AmongUsClient.Instance;
        int oldGameId = client.AmConnected ? client.GameId : -1;
        DestroyableSingleton<PSManager>.Instance.CreateGame(gameMode);
        while (true)
        {
            ValidateWork(work);
            client = AmongUsClient.Instance;
            if (client && client.AmConnected && client.AmHost && client.ClientId >= 0 &&
                client.GameState is InnerNetClient.GameStates.Joined or InnerNetClient.GameStates.Started && client.GameId != oldGameId)
            {
                setResult(new { created = true, gameCode = GameCode.IntToGameName(client.GameId), gameId = client.GameId,
                    clientId = client.ClientId, server = DestroyableSingleton<ServerManager>.Instance.CurrentRegion.Name,
                    gameMode = gameMode.ToString() });
                yield break;
            }
            yield return null;
        }
    }

    [HideFromIl2Cpp]
    private IEnumerator JoinGame(CommandWork work, string gameCode, Action<object?> setResult)
    {
        EnsureRoomActionReady();
        if (gameCode.Length is not (4 or 6) || gameCode.Any(c => c is < 'A' or > 'Z'))
            throw new InvalidOperationException("gameCode must contain four or six ASCII letters.");
        int targetGameId = GameCode.GameNameToInt(gameCode);
        if (targetGameId is 0 or -1 || !string.Equals(GameCode.IntToGameName(targetGameId), gameCode, StringComparison.Ordinal))
            throw new InvalidOperationException("gameCode is not a valid Among Us room code.");
        var client = AmongUsClient.Instance;
        if (client.AmConnected && client.GameId == targetGameId && client.ClientId >= 0)
        {
            setResult(new { joined = true, alreadyJoined = true, gameCode, gameId = targetGameId, clientId = client.ClientId,
                isHost = client.AmHost });
            yield break;
        }
        client.LastDisconnectReason = DisconnectReasons.Unknown;
        DestroyableSingleton<PSManager>.Instance.JoinGameFromCode(gameCode);
        while (true)
        {
            ValidateWork(work);
            client = AmongUsClient.Instance;
            if (client && client.AmConnected && client.GameId == targetGameId && client.ClientId >= 0 &&
                client.GameState is InnerNetClient.GameStates.Joined or InnerNetClient.GameStates.Started)
            {
                setResult(new { joined = true, alreadyJoined = false, gameCode, gameId = targetGameId,
                    clientId = client.ClientId, isHost = client.AmHost });
                yield break;
            }
            if (client && client.LastDisconnectReason == DisconnectReasons.GameNotFound)
                throw new InvalidOperationException("GameNotFound in the game's server search.");
            yield return null;
        }
    }
}
