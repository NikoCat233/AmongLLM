using System.Collections;
using System.Collections.Concurrent;
using System.Globalization;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using AmongLLM.Login;
using AmongUs.Data;
using AmongUs.GameOptions;
using BepInEx;
using BepInEx.Bootstrap;
using BepInEx.Unity.IL2CPP;
using BepInEx.Unity.IL2CPP.Utils.Collections;
using HarmonyLib;
using Hazel;
using Il2CppInterop.Runtime;
using Il2CppInterop.Runtime.Attributes;
using Il2CppInterop.Runtime.InteropTypes;
using InnerNet;
using TMPro;
using UnityEngine;
using UnityEngine.SceneManagement;
using UObject = UnityEngine.Object;

namespace AmongLLM.GamePlugin;

[BepInPlugin(PluginGuid, "AmongLLM", PluginVersion)]
[BepInProcess("Among Us.exe")]
public sealed class Plugin : BasePlugin
{
    public const string PluginGuid = "dev.codex.amongllm";
    public const string PluginVersion = "0.1.0";

    public override void Load()
    {
        RuntimeLogs.Install();
        RuntimeInfo.PlatformType = Constants.GetPlatformType().ToString();
        RuntimeInfo.GameVersion = Application.version;
        new Harmony(PluginGuid + ".menu").CreateClassProcessor(typeof(PlayerParticlesLocalTime)).Patch();
        if (RuntimeInfo.PlatformType == nameof(Platforms.StandaloneItch))
        {
            var harmony = new Harmony(PluginGuid + ".login");
            harmony.CreateClassProcessor(typeof(ItchStartupLogin)).Patch();
            harmony.CreateClassProcessor(typeof(LoginOnboarding)).Patch();
            harmony.CreateClassProcessor(typeof(LoginPlatformData)).Patch();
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

public sealed partial class BridgeBehaviour : MonoBehaviour
{
    private const int MaxSequenceDurationMs = 180_000;
    private const int MaxQueuedCommands = 128;
    private const int MaxFieldCount = 128;
    private const int MaxStringLength = 8192;
    private static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };
    private readonly ConcurrentQueue<CommandWork> commands = new();
    private readonly ConcurrentQueue<CommandWork> loginInterrupts = new();
    private readonly ConcurrentQueue<string> logMessages = new();
    private readonly ConcurrentDictionary<string, CommandWork> pending = new();
    private UnityThreadContext? scriptContext;
    private bool commandRunning;
    private int queuedCommands;
    private SocketClient? socketClient;
    private bool originalRunInBackground;
    private float nextHeartbeat;
    private long heartbeatSequence;
    private string? lastScreenId;

    public BridgeBehaviour(IntPtr pointer) : base(pointer) { }

    public void Awake()
    {
        Screen.fullScreenMode = FullScreenMode.Windowed;
        QualitySettings.vSyncCount = 0;
        DataManager.Settings.Video.VSync = false;
        DataManager.Settings.Gameplay.ScreenShake = false;
        originalRunInBackground = Application.runInBackground;
        Application.runInBackground = true;
        socketClient = new SocketClient(EnqueueCommand, message => logMessages.Enqueue(message));
        socketClient.Start();
    }

    public void OnDestroy()
    {
        foreach (var work in pending.Values) work.Cancelled = true;
        Application.runInBackground = originalRunInBackground;
        socketClient?.Stop();
        socketClient = null;
        customWindowTitle = null;
        UpdateWindowTitle(null);
        RuntimeLogs.Shutdown();
    }

    public void Update()
    {
        for (int i = 0; i < 16 && logMessages.TryDequeue(out var message); i++) Debug.Log($"[AmongLLM] {message}");
        scriptContext?.Drain();
        if (Time.realtimeSinceStartup >= nextHeartbeat)
        {
            nextHeartbeat = Time.realtimeSinceStartup + 2f;
            SocketSession? session = socketClient?.CurrentSession;
            UpdateWindowTitle(session);
            object status;
            try { status = GetGameStatus(includeAccountToken: false); }
            catch (Exception error) { status = new { scene = SceneManager.GetActiveScene().name, frame = Time.frameCount, statusError = error.GetType().Name }; }
            session?.TrySend(new
            {
                type = "heartbeat",
                instanceId = SocketClient.InstanceId,
                seq = Interlocked.Increment(ref heartbeatSequence),
                state = status
            });
        }

        if (loginInterrupts.TryDequeue(out CommandWork? interrupt))
        {
            Interlocked.Decrement(ref queuedCommands);
            StartCoroutine(ExecuteWork(interrupt, interruptsLogin: true).WrapToIl2Cpp());
        }
        else if (!commandRunning && commands.TryDequeue(out CommandWork? work))
        {
            Interlocked.Decrement(ref queuedCommands);
            commandRunning = true;
            StartCoroutine(ExecuteWork(work).WrapToIl2Cpp());
        }
    }

    // Only Unity lifecycle callbacks need to be exposed to IL2CPP; bridge operations stay managed.
    [HideFromIl2Cpp]
    private void EnqueueCommand(JsonElement message, SocketSession session)
    {
        if (!message.TryGetProperty("type", out JsonElement type)) return;
        if (type.GetString() == "cancel")
        {
            if (message.TryGetProperty("id", out var cancelId) && pending.TryGetValue(cancelId.GetString() ?? "", out var cancelled) && ReferenceEquals(cancelled.Session, session)) cancelled.Cancelled = true;
            return;
        }
        if (type.GetString() != "command") return;
        if (!message.TryGetProperty("id", out JsonElement idValue) || string.IsNullOrWhiteSpace(idValue.GetString())) return;
        string id = idValue.GetString()!;
        string operation = message.TryGetProperty("operation", out JsonElement operationValue) ? operationValue.GetString() ?? "" : "";
        JsonElement payload = message.TryGetProperty("payload", out JsonElement payloadValue) ? payloadValue.Clone() : JsonSerializer.SerializeToElement(new { });
        DateTimeOffset? deadline = null;
        if (message.TryGetProperty("deadlineUtc", out JsonElement deadlineValue) &&
            DateTimeOffset.TryParse(deadlineValue.GetString(), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out DateTimeOffset parsed))
            deadline = parsed;
        if (Interlocked.Increment(ref queuedCommands) > MaxQueuedCommands)
        {
            Interlocked.Decrement(ref queuedCommands);
            session.TrySend(new { type = "response", id, ok = false, error = new { code = "busy", message = "The game command queue is full." } });
            return;
        }
        var work = new CommandWork(id, operation, payload, deadline, session);
        if (!pending.TryAdd(id, work)) { Interlocked.Decrement(ref queuedCommands); return; }
        if (operation == "set_login_type" && GetProperty(payload, "force") is { ValueKind: JsonValueKind.True })
            loginInterrupts.Enqueue(work);
        else
            commands.Enqueue(work);
    }

    [HideFromIl2Cpp]
    private IEnumerator ExecuteWork(CommandWork work, bool interruptsLogin = false)
    {
        object? result = null;
        string? errorCode = null;
        string? errorMessage = null;
        IEnumerator? operation = null;
        try
        {
        try
        {
            ValidateWork(work);
            operation = BuildOperation(work, value => result = value);
        }
        catch (Exception error)
        {
            errorCode = error.GetType().Name;
            errorMessage = work.Operation == "execute_csharp" ? error.ToString() : error.Message;
        }

        if (operation != null && errorCode == null)
        {
            while (true)
            {
                bool hasNext;
                object? current = null;
                try
                {
                    ValidateWork(work);
                    hasNext = operation.MoveNext();
                    if (hasNext) current = operation.Current;
                }
                catch (Exception error)
                {
                    errorCode = error.GetType().Name;
                    errorMessage = work.Operation == "execute_csharp" ? error.ToString() : error.Message;
                    break;
                }
                if (!hasNext) break;
                yield return current;
            }
        }

        if (errorCode == null)
            work.Session.TrySend(new { type = "response", id = work.Id, ok = true, result });
        else
            work.Session.TrySend(new { type = "response", id = work.Id, ok = false, error = new { code = errorCode, message = errorMessage } });
        }
        finally
        {
            try { (operation as IDisposable)?.Dispose(); }
            finally
            {
                pending.TryRemove(work.Id, out _);
                if (!interruptsLogin) commandRunning = false;
            }
        }
    }

    [HideFromIl2Cpp]
    private IEnumerator? BuildOperation(CommandWork work, Action<object?> setResult)
    {
        JsonElement p = work.Payload;
        if (!IsLoginReady() && work.Operation is not ("get_game_status" or "read_game_logs" or "force_logout" or "set_window_state" or
            "set_itch_token" or "set_epic_token" or "set_login_type" or "run_login_flow" or "login_with_itch_token" or "login_with_epic_token"))
            throw new InvalidOperationException("The login flow is not complete or its overlay is still open. Wait for login, read logs, or use the login tools.");
        if (localGameOnly && work.Operation is "host_online_game" or "join_online_game")
            throw new InvalidOperationException("This client was forced offline for LocalGame testing. Restart it and complete a normal login before using online rooms.");
        switch (work.Operation)
        {
            case "set_window_state":
                return ApplyWindowSettings(
                    GetProperty(p, "width") is { ValueKind: JsonValueKind.Number } width ? width.GetInt32() : null,
                    GetProperty(p, "height") is { ValueKind: JsonValueKind.Number } height ? height.GetInt32() : null,
                    GetProperty(p, "fpsLimit") is { ValueKind: JsonValueKind.Number } fpsLimit ? fpsLimit.GetInt32() : null,
                    GetStringOrNull(p, "title"), setResult);
            case "capture_screenshot":
                return CaptureScreenshot(setResult);
            case "get_game_status":
                setResult(GetGameStatus(includeAccountToken: false));
                return null;
            case "list_game_servers":
                setResult(ListGameServers());
                return null;
            case "set_game_server":
                setResult(SetGameServer(GetInt(p, "serverIndex")));
                return null;
            case "host_online_game":
            case "join_online_game":
                return RunOnlineRoomAction(work,
                    work.Operation == "host_online_game" ? null : GetString(p, "gameCode"),
                    work.Operation == "host_online_game" ? GetString(p, "gameMode") : null,
                    GetProperty(p, "serverIndex") is { ValueKind: JsonValueKind.Number } serverIndex ? serverIndex.GetInt32() : null,
                    GetStringOrNull(p, "serverUrl"), setResult);
            case "host_local_game":
                return LocalGame(work, null, GetProperty(p, "port")?.GetInt32() ?? 22023, setResult);
            case "join_local_game":
                return LocalGame(work, GetString(p, "ip"), GetProperty(p, "port")?.GetInt32() ?? 22023, setResult);
            case "get_room_status":
                setResult(GetRoomStatus());
                return null;
            case "get_screen":
                setResult(GetScreen(GetStringOrNull(p, "filter")));
                return null;
            case "click_button":
                setResult(ClickButton(p));
                return null;
            case "click_sequence":
                return RunClickSequence(work, setResult);
            case "set_text":
                setResult(SetText(p));
                return null;
            case "read_game_logs":
                setResult(RuntimeLogs.Read(p));
                return null;
            case "get_account_info":
                setResult(GetAccountInfo(GetBool(p, "includeUserIdToken")));
                return null;
            case "force_logout":
                setResult(ForceLogout());
                return null;
            case "set_itch_token":
                setResult(SetItchToken(GetString(p, "platformAuthToken")));
                return null;
            case "set_login_type":
                setResult(SetLoginType(ParseLoginType(GetStringOrNull(p, "loginType") ?? LoginTypeNames.Default), GetBool(p, "force")));
                return null;
            case "set_epic_token":
                setResult(SetEpicToken(GetString(p, "epicToken"), GetStringOrNull(p, "tokenType") ?? "access_token"));
                return null;
            case "login_with_itch_token":
            case "login_with_epic_token":
            case "run_login_flow":
                return RunLoginFlow(work.Operation switch
                    {
                        "login_with_itch_token" => LoginType.Itch,
                        "login_with_epic_token" => LoginType.Epic,
                        _ => GetStringOrNull(p, "loginType") is { } requestedType ? ParseLoginType(requestedType) : loginType
                    },
                    p.TryGetProperty("dateOfBirth", out var birthDate) ? birthDate.GetString() : LoginUiFlow.DefaultDateOfBirth,
                    requireCredential: work.Operation == "login_with_itch_token", setResult);
            case "send_chat_message":
                setResult(SendChatMessage(GetString(p, "message")));
                return null;
            case "send_hazel_message":
                setResult(SendHazelMessage(p));
                return null;
            case "send_rpc":
                setResult(SendRpc(p));
                return null;
            case "snap_to":
                setResult(SnapTo(p));
                return null;
            case "list_net_objects":
                setResult(ListNetObjects());
                return null;
            case "read_net_object_properties":
                setResult(ReadNetObjectProperties(p));
                return null;
            case "write_net_object_property":
                setResult(WriteNetObjectProperty(p));
                return null;
            case "execute_csharp":
                return ExecuteCSharp(work, setResult);
            case "list_loaded_mods":
                setResult(ListLoadedMods());
                return null;
            default:
                throw new InvalidOperationException($"Unknown operation '{work.Operation}'.");
        }
    }

    [HideFromIl2Cpp]
    private IEnumerator CaptureScreenshot(Action<object?> setResult)
    {
        yield return new WaitForEndOfFrame();
        Texture2D? texture = null;
        try
        {
            texture = ScreenCapture.CaptureScreenshotAsTexture();
            if (!texture) throw new InvalidOperationException("Unity did not return a screenshot texture.");
            byte[] png = ImageConversion.EncodeToPNG(texture).ToArray();
            setResult(new { mimeType = "image/png", pngBase64 = Convert.ToBase64String(png), width = texture.width, height = texture.height });
        }
        finally
        {
            if (texture) UObject.Destroy(texture);
        }
    }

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

    private static List<IRegionInfo> GetIndexedRegions()
    {
        if (!DestroyableSingleton<ServerManager>.InstanceExists)
            throw new InvalidOperationException("ServerManager is not ready.");
        var available = DestroyableSingleton<ServerManager>.Instance.AvailableRegions;
        var regions = new List<IRegionInfo>();
        for (int i = 0; i < available.Length; i++)
            if (available[i] is { } region) regions.Add(region);
        var defaults = ServerManager.DefaultRegions;
        int DefaultIndex(IRegionInfo region)
        {
            for (int i = 0; i < defaults.Length; i++)
                if (string.Equals(defaults[i].Name, region.Name, StringComparison.OrdinalIgnoreCase)) return i;
            return defaults.Length;
        }
        return regions.OrderBy(DefaultIndex).ThenBy(region => region.Name, StringComparer.OrdinalIgnoreCase).ToList();
    }

    private static object DescribeRegion(IRegionInfo region, int serverIndex, bool selected)
    {
        var servers = region.Servers;
        var endpoints = new List<object>();
        for (int i = 0; i < servers.Length; i++)
        {
            var server = servers[i];
            if (server != null)
                endpoints.Add(new { name = server.Name, address = server.Ip, port = server.Port, useDtls = server.UseDtls });
        }
        return new { serverIndex, name = region.Name, targetServer = region.TargetServer,
            selected, servers = endpoints };
    }

    [HideFromIl2Cpp]
    private object ListGameServers()
    {
        var manager = DestroyableSingleton<ServerManager>.Instance;
        var regions = GetIndexedRegions();
        return new
        {
            selectedServerIndex = regions.FindIndex(region => string.Equals(region.Name, manager.CurrentRegion?.Name, StringComparison.OrdinalIgnoreCase)),
            servers = regions.Select((region, index) => DescribeRegion(region, index,
                string.Equals(region.Name, manager.CurrentRegion?.Name, StringComparison.OrdinalIgnoreCase))).ToArray()
        };
    }

    [HideFromIl2Cpp]
    private object SetGameServer(int serverIndex)
    {
        var regions = GetIndexedRegions();
        if (serverIndex < 0 || serverIndex >= regions.Count)
            throw new InvalidOperationException("serverIndex is not in the current server list; call list_game_servers again.");
        var manager = DestroyableSingleton<ServerManager>.Instance;
        manager.SetRegion(regions[serverIndex]);
        return DescribeRegion(manager.CurrentRegion, serverIndex, selected: true);
    }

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

    [HideFromIl2Cpp]
    private object GetRoomStatus()
    {
        var client = AmongUsClient.Instance;
        if (!client || !client.AmConnected)
            throw new InvalidOperationException("A connected room is required.");
        var gameData = GameData.Instance;
        var players = new List<object>();
        if (gameData)
        {
            var roleWhenAliveField = IL2CPP.GetIl2CppField(
                Il2CppClassPointerStore<NetworkedPlayerInfo>.NativeClassPtr,
                nameof(NetworkedPlayerInfo.RoleWhenAlive));
            if (roleWhenAliveField == IntPtr.Zero)
                throw new InvalidOperationException("RoleWhenAlive field was not found.");
            var allPlayers = gameData.AllPlayers;
            var infos = new List<NetworkedPlayerInfo>();
            for (int i = 0; i < allPlayers.Count; i++)
                if (allPlayers[i]) infos.Add(allPlayers[i]);
            foreach (var info in infos.OrderBy(info => info.ClientId).ThenBy(info => info.PlayerId))
            {
                var control = info.Object;
                var clientData = client.GetClient(info.ClientId);
                var boxedRoleWhenAlive = IL2CPP.il2cpp_field_get_value_object(roleWhenAliveField, info.Pointer);
                string? roleWhenAlive = boxedRoleWhenAlive == IntPtr.Zero ? null
                    : new Il2CppObjectBase(boxedRoleWhenAlive).Unbox<RoleTypes>().ToString();
                var outfits = new List<object>();
                string? defaultName = null;
                foreach (PlayerOutfitType outfitType in Enum.GetValues<PlayerOutfitType>())
                {
                    if (!info.Outfits.TryGetValue(outfitType, out var outfit) || outfit == null) continue;
                    if (outfitType == PlayerOutfitType.Default) defaultName = outfit.PlayerName;
                    outfits.Add(new { type = outfitType.ToString(), playerName = outfit.PlayerName,
                        colorId = outfit.ColorId, hatId = outfit.HatId, petId = outfit.PetId,
                        skinId = outfit.SkinId, visorId = outfit.VisorId, namePlateId = outfit.NamePlateId,
                        hatSequenceId = outfit.HatSequenceId, petSequenceId = outfit.PetSequenceId,
                        skinSequenceId = outfit.SkinSequenceId, visorSequenceId = outfit.VisorSequenceId,
                        namePlateSequenceId = outfit.NamePlateSequenceId });
                }
                var tasks = new List<object>();
                if (info.Tasks != null)
                    for (int i = 0; i < info.Tasks.Count; i++)
                    {
                        var task = info.Tasks[i];
                        if (task != null) tasks.Add(new { id = task.Id, typeId = task.TypeId, complete = task.Complete });
                    }
                players.Add(new
                {
                    clientId = info.ClientId,
                    isHost = info.ClientId == client.HostId,
                    isLocal = info.ClientId == client.ClientId,
                    puid = string.IsNullOrEmpty(info.Puid) ? clientData?.ProductUserId : info.Puid,
                    friendCode = string.IsNullOrEmpty(info.FriendCode) ? clientData?.FriendCode : info.FriendCode,
                    playerId = info.PlayerId,
                    level = info.PlayerLevel == uint.MaxValue ? clientData?.PlayerLevel : info.PlayerLevel,
                    outfits,
                    position = control ? new { x = control.transform.position.x, y = control.transform.position.y,
                        z = control.transform.position.z } : null,
                    roleType = info.RoleType.ToString(),
                    isDead = info.IsDead,
                    playerInfo = new { playerName = defaultName ?? clientData?.PlayerName, netId = info.NetId, disconnected = info.Disconnected,
                        wasEjected = info.WasEjected, isIncomplete = info.IsIncomplete,
                        roleWhenAlive,
                        tasks,
                        currentOutfitType = control ? control.CurrentOutfitType.ToString() : null,
                        clientReady = clientData?.IsReady, inScene = clientData?.InScene,
                        platform = clientData?.PlatformData?.Platform.ToString() }
                });
            }
        }
        return new { gameId = client.GameId, gameCode = GameCode.IntToGameName(client.GameId),
            gameState = client.GameState.ToString(), server = DestroyableSingleton<ServerManager>.InstanceExists
                ? DestroyableSingleton<ServerManager>.Instance.CurrentRegion?.Name : null,
            hostClientId = client.HostId, localClientId = client.ClientId, playerInfoReady = (bool)gameData,
            playerCount = players.Count, players };
    }

    [HideFromIl2Cpp]
    private object GetAccountInfo(bool includeToken)
    {
        bool exists = DestroyableSingleton<EOSManager>.InstanceExists;
        EOSManager? eos = exists ? DestroyableSingleton<EOSManager>.Instance : null;
        string status = DataManager.Player?.Account?.LoginStatus.ToString() ?? "Unavailable";
        bool finished = exists && eos!.HasFinishedLoginFlow();
        bool loggedIn = status == EOSManager.AccountLoginStatus.LoggedIn.ToString();
        var data = new Dictionary<string, object?>
        {
            ["exists"] = exists,
            ["flowFinished"] = finished,
            ["loginStatus"] = status,
            ["loggedIn"] = loggedIn,
            ["ready"] = finished && loggedIn,
            ["platformType"] = Constants.GetPlatformType().ToString(),
            ["puid"] = exists && IsLoginReady() ? ReadAccountField(() => eos!.ProductUserId) : null,
            ["friendCode"] = exists && IsLoginReady() ? ReadAccountField(() => eos!.FriendCode) : null,
            ["tryingToLogin"] = exists && eos!.tryingToLogin
        };
        if (includeToken) data["userIdToken"] = exists ? ReadAccountField(() => eos!.UserIDToken) : null;
        return data;
    }

    private static string? ReadAccountField(Func<string?> read)
    {
        try { return read(); }
        catch { return null; } // Native identity fields may be absent while login initializes.
    }

    [HideFromIl2Cpp]
    private object GetScreen(string? filter = null)
    {
        filter = string.IsNullOrWhiteSpace(filter) ? null : filter.Trim();
        string scene = SceneManager.GetActiveScene().name;
        Camera? camera = Camera.main;
        var buttons = GetActiveButtons().Select(button =>
        {
            Vector3 pixel = camera ? camera!.WorldToScreenPoint(button.transform.position) : Vector3.zero;
            return new
            {
                instanceId = button.GetInstanceID(),
                buttonId = button.GetInstanceID().ToString(CultureInfo.InvariantCulture),
                name = button.name,
                path = GetHierarchy(button.transform),
                labels = button.GetComponentsInChildren<TMP_Text>().Select(text => text.text).Where(text => !string.IsNullOrWhiteSpace(text)).ToArray(),
                x = pixel.x,
                y = Screen.height - pixel.y,
                onUp = button.OnUp,
                onDown = button.OnDown,
                hold = button.HoldToUse,
                repeat = button.OnRepeat,
                clickable = !button.HoldToUse && !button.OnRepeat && (button.OnUp || button.OnDown)
            };
        }).ToArray();
        var textNodes = UObject.FindObjectsOfType<TMP_Text>()
            .Where(text => text && text.gameObject.activeInHierarchy && !text.GetComponentInParent<TMP_InputField>())
            .Select(text => new { name = text.name, path = GetHierarchy(text.transform), text = text.text })
            .Where(item => !string.IsNullOrWhiteSpace(item.text) &&
                (filter is null || ContainsScreenFilter(item.name, filter) || ContainsScreenFilter(item.path, filter) ||
                 ContainsScreenFilter(item.text, filter))).Take(300).ToArray();
        var inputs = UObject.FindObjectsOfType<TextBoxTMP>().Where(input => input && input.enabled && input.gameObject.activeInHierarchy)
            .Select(input => new { instanceId = input.GetInstanceID(), name = input.name, path = GetHierarchy(input.transform), kind = "TextBoxTMP", sensitive = input.Hidden, text = input.Hidden ? null : input.text })
            .Concat(UObject.FindObjectsOfType<TMP_InputField>().Where(input => input && input.enabled && input.gameObject.activeInHierarchy)
                .Select(input => new { instanceId = input.GetInstanceID(), name = input.name, path = GetHierarchy(input.transform), kind = "TMP_InputField", sensitive = input.inputType == TMP_InputField.InputType.Password, text = input.inputType == TMP_InputField.InputType.Password ? null : input.text })).ToArray();

        var filteredButtons = filter is null ? buttons : buttons.Where(button =>
            ContainsScreenFilter(button.name, filter) || ContainsScreenFilter(button.path, filter) ||
            button.labels.Any(label => ContainsScreenFilter(label, filter))).ToArray();
        var filteredInputs = filter is null ? inputs : inputs.Where(input =>
            ContainsScreenFilter(input.name, filter) || ContainsScreenFilter(input.path, filter) ||
            ContainsScreenFilter(input.kind, filter) || ContainsScreenFilter(input.text, filter)).ToArray();
        string signature = scene + "|" + string.Join("|", buttons.Select(button => button.instanceId.ToString(CultureInfo.InvariantCulture) + ":" + button.clickable + ":" + string.Join("/", button.labels))) + "|" + string.Join(",", inputs.Select(input => input.instanceId));
        lastScreenId = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(signature)))[..16];
        return new { screenId = lastScreenId, scene, frame = Time.frameCount, width = Screen.width, height = Screen.height, buttons = filteredButtons, inputs = filteredInputs, text = textNodes };
    }

    private static bool ContainsScreenFilter(string? value, string filter) =>
        value?.Contains(filter, StringComparison.OrdinalIgnoreCase) == true;

    [HideFromIl2Cpp]
    private object SetText(JsonElement payload)
    {
        var screen = JsonSerializer.SerializeToElement(GetScreen());
        if (GetString(payload, "screenId") != screen.GetProperty("screenId").GetString()) throw new InvalidOperationException("The screen changed; refresh it before setting text.");
        int id = GetInt(payload, "instanceId");
        string text = GetString(payload, "text");
        if (text.Length > MaxStringLength) throw new InvalidOperationException("Text input exceeds 8192 characters.");
        var box = UObject.FindObjectsOfType<TextBoxTMP>().FirstOrDefault(input => input && input.enabled && input.gameObject.activeInHierarchy && input.GetInstanceID() == id);
        if (box)
        {
            box!.SetText(text);
            return new { instanceId = id, length = box.text.Length, sensitive = box.Hidden };
        }
        var tmp = UObject.FindObjectsOfType<TMP_InputField>().FirstOrDefault(input => input && input.enabled && input.gameObject.activeInHierarchy && input.GetInstanceID() == id);
        if (!tmp) throw new InvalidOperationException("The active input control no longer exists.");
        tmp!.text = text;
        return new { instanceId = id, length = tmp.text.Length, sensitive = tmp.inputType == TMP_InputField.InputType.Password };
    }

    [HideFromIl2Cpp]
    private object ClickButton(JsonElement payload)
    {
        JsonElement selector = GetProperty(payload, "selector") ?? payload;
        var suppliedScreen = GetStringOrNull(selector, "screenId") ?? GetStringOrNull(payload, "screenId");
        if (!string.IsNullOrWhiteSpace(suppliedScreen))
        {
            JsonElement snapshot = JsonSerializer.SerializeToElement(GetScreen());
            string actual = snapshot.GetProperty("screenId").GetString()!;
            if (!string.Equals(suppliedScreen, actual, StringComparison.Ordinal)) throw new InvalidOperationException("The screen changed; request a fresh button inventory.");
        }
        PassiveButton target = ResolveButton(selector);
        InvokeButton(target);
        return new { clicked = target.GetInstanceID(), name = target.name, frame = Time.frameCount, screenId = lastScreenId };
    }

    [HideFromIl2Cpp]
    private IEnumerator RunClickSequence(CommandWork work, Action<object?> setResult)
    {
        JsonElement steps = GetProperty(work.Payload, "steps") ?? throw new InvalidOperationException("steps is required.");
        if (steps.ValueKind != JsonValueKind.Array || steps.GetArrayLength() == 0 || steps.GetArrayLength() > 64)
            throw new InvalidOperationException("steps must contain 1 to 64 actions.");
        int maxDurationMs = GetIntOr(work.Payload, "timeoutMs", MaxSequenceDurationMs);
        if (maxDurationMs is < 1 or > MaxSequenceDurationMs) throw new InvalidOperationException("timeoutMs must be between 1 and 180000.");
        float deadline = Time.realtimeSinceStartup + maxDurationMs / 1000f;
        int completed = 0;
        foreach (JsonElement step in steps.EnumerateArray())
        {
            if (Time.realtimeSinceStartup >= deadline) throw new TimeoutException("Click sequence exceeded its overall timeout.");
            string kind = GetStringOr(step, "kind", GetStringOr(step, "type", ""));
            if (kind == "wait")
            {
                int milliseconds = GetInt(step, "milliseconds");
                if (milliseconds < 0 || milliseconds > 60_000) throw new InvalidOperationException("wait milliseconds must be between 0 and 60000.");
                float waitUntil = Math.Min(deadline, Time.realtimeSinceStartup + milliseconds / 1000f);
                while (Time.realtimeSinceStartup < waitUntil) yield return null;
                if (Time.realtimeSinceStartup >= deadline) throw new TimeoutException("Click sequence exceeded its overall timeout.");
            }
            else if (kind is "waitForButton" or "click")
            {
                JsonElement selector = GetProperty(step, "selector") ?? throw new InvalidOperationException("Button selector is required.");
                int timeoutMs = GetIntOr(step, "timeoutMs", ButtonWait.DefaultTimeoutMs);
                foreach (var wait in ButtonWait.UntilAvailable(() => TryResolveButton(selector, out _), () => Time.realtimeSinceStartup, deadline, timeoutMs)) yield return wait;
                if (kind == "click") ClickButton(step);
            }
            else
            {
                throw new InvalidOperationException($"Unsupported click_sequence step '{kind}'.");
            }
            completed++;
            work.Session.TrySend(new { type = "progress", id = work.Id, progress = completed, total = steps.GetArrayLength(), message = $"Completed step {completed}." });
            yield return null;
        }
        setResult(new { completedSteps = completed, totalSteps = steps.GetArrayLength(), frame = Time.frameCount });
    }

    [HideFromIl2Cpp]
    private object SendChatMessage(string text)
    {
        if (string.IsNullOrWhiteSpace(text) || text.Length > MaxStringLength) throw new InvalidOperationException("text must contain 1 to 8192 characters.");
        PlayerControl local = PlayerControl.LocalPlayer;
        if (!local) throw new InvalidOperationException("There is no local player to send chat.");
        return new { accepted = local.RpcSendChat(text) };
    }

    [HideFromIl2Cpp]
    private object SendHazelMessage(JsonElement payload)
    {
        string mode = GetStringOr(payload, "mode", "raw");
        if (mode == "rpc") return SendRpc(payload);
        if (mode != "raw") throw new InvalidOperationException("mode must be raw or rpc.");
        AmongUsClient client = AmongUsClient.Instance;
        if (!client || !client.AmConnected) throw new InvalidOperationException("A connected game client is required.");
        JsonElement fields = GetProperty(payload, "fields") ?? throw new InvalidOperationException("fields is required.");
        MessageWriter writer = MessageWriter.Get(ParseSendOption(payload));
        try
        {
            WriteHazelFields(writer, fields);
            if (writer.Length > 60_000) throw new InvalidOperationException("Hazel message exceeds 60000 bytes.");
            if (client.connection == null) throw new InvalidOperationException("The game client has no transport connection.");
            SendErrors error = client.connection.Send(writer);
            if (error != SendErrors.None) throw new IOException($"Hazel transport rejected the message: {error}.");
            return new { submitted = true, mode, bytes = writer.Length, sendError = error.ToString() };
        }
        finally { writer.Recycle(); }
    }

    private static SendOption ParseSendOption(JsonElement payload) => GetStringOr(payload, "sendOption", "Reliable") switch
    {
        "Reliable" => SendOption.Reliable,
        "Unreliable" => SendOption.None,
        _ => throw new InvalidOperationException("sendOption must be Reliable or Unreliable.")
    };

    [HideFromIl2Cpp]
    private object SendRpc(JsonElement payload)
    {
        AmongUsClient client = AmongUsClient.Instance;
        if (!client || !client.AmConnected) throw new InvalidOperationException("A connected game client is required.");
        uint netId = GetUInt(payload, "targetNetId");
        byte callId = checked((byte)GetInt(payload, "callId"));
        int targetClientId = GetIntOr(payload, "targetClientId", -1);
        SendOption option = ParseSendOption(payload);
        InnerNetObject? target = client.FindObjectByNetId<InnerNetObject>(netId);
        if (!target) throw new InvalidOperationException($"No room net object exists with netId {netId}.");
        if (!client.AmHost && !target!.AmOwner) throw new InvalidOperationException("Non-host clients can send RPCs only for objects they own.");
        JsonElement fields = GetProperty(payload, "fields") ?? throw new InvalidOperationException("fields is required.");
        if (fields.ValueKind != JsonValueKind.Array || fields.GetArrayLength() > MaxFieldCount) throw new InvalidOperationException("fields must be an array with at most 128 entries.");

        MessageWriter writer = client.StartRpcImmediately(netId, callId, option, targetClientId);
        bool sent = false;
        try
        {
            WriteHazelFields(writer, fields);
            if (writer.Length > 60_000) throw new InvalidOperationException("Hazel message exceeds 60000 bytes.");
            client.FinishRpcImmediately(writer);
            sent = true;
        }
        finally
        {
            if (!sent) writer.Recycle();
        }
        return new { submitted = true, netId, callId, targetClientId, fieldCount = fields.GetArrayLength(), transportAcknowledgement = false };
    }

    private static void WriteHazelFields(MessageWriter writer, JsonElement fields)
    {
        if (fields.ValueKind != JsonValueKind.Array || fields.GetArrayLength() > MaxFieldCount) throw new InvalidOperationException("fields must contain at most 128 entries.");
        int depth = 0;
        foreach (JsonElement field in fields.EnumerateArray())
        {
            string type = GetString(field, "type");
            if (type == "start")
            {
                if (++depth > 16) throw new InvalidOperationException("Hazel nesting exceeds 16 tags.");
                writer.StartMessage(checked((byte)GetInt(field, "tag")));
            }
            else if (type == "end")
            {
                if (--depth < 0) throw new InvalidOperationException("Hazel end tag has no matching start.");
                writer.EndMessage();
            }
            else WriteHazelField(writer, field);
            if (writer.Length > 60_000) throw new InvalidOperationException("Hazel message exceeds 60000 bytes.");
        }
        if (depth != 0) throw new InvalidOperationException("Hazel message contains unclosed tags.");
    }

    private static void WriteHazelField(MessageWriter writer, JsonElement field)
    {
        string type = GetString(field, "type");
        JsonElement value = GetProperty(field, "value") ?? throw new InvalidOperationException("Each Hazel field requires a value.");
        switch (type)
        {
            case "bool": writer.Write(value.GetBoolean()); break;
            case "byte": writer.Write(checked((byte)value.GetInt32())); break;
            case "sbyte": writer.Write(checked((sbyte)value.GetInt32())); break;
            case "int16": writer.Write(unchecked((ushort)checked((short)value.GetInt32()))); break;
            case "uint16": writer.Write(checked((ushort)value.GetInt32())); break;
            case "int32": writer.Write(value.GetInt32()); break;
            case "uint32": writer.Write(value.GetUInt32()); break;
            case "int64": writer.Write(unchecked((ulong)value.GetInt64())); break;
            case "uint64": writer.Write(value.GetUInt64()); break;
            case "packedInt32": writer.WritePacked(value.GetInt32()); break;
            case "packedUInt32": writer.WritePacked(value.GetUInt32()); break;
            case "float":
                float number = value.GetSingle();
                if (!float.IsFinite(number)) throw new InvalidOperationException("Hazel float values must be finite.");
                writer.Write(number);
                break;
            case "string":
                string text = value.GetString() ?? "";
                if (text.Length > MaxStringLength) throw new InvalidOperationException("Hazel string exceeds the configured limit.");
                writer.Write(text);
                break;
            case "vector2":
                float x = GetSingle(value, "x");
                float y = GetSingle(value, "y");
                if (!float.IsFinite(x) || !float.IsFinite(y)) throw new InvalidOperationException("Vector2 values must be finite.");
                NetHelpers.WriteVector2(new Vector2(x, y), writer);
                break;
            case "bytes":
                byte[] bytes = Convert.FromBase64String(value.GetString() ?? "");
                if (bytes.Length > 65536) throw new InvalidOperationException("Hazel byte field exceeds 65536 bytes.");
                foreach (byte b in bytes) writer.Write(b);
                break;
            default: throw new InvalidOperationException($"Unsupported Hazel field type '{type}'.");
        }
    }

    [HideFromIl2Cpp]
    private object SnapTo(JsonElement payload)
    {
        AmongUsClient client = AmongUsClient.Instance;
        if (!client || !client.AmConnected) throw new InvalidOperationException("A connected game client is required.");
        PlayerControl[] players = UObject.FindObjectsOfType<PlayerControl>().Where(player => player).ToArray();
        PlayerControl? target = null;
        if (payload.TryGetProperty("netObjectId", out JsonElement objectId))
            target = players.FirstOrDefault(player => player.NetId == objectId.GetUInt32());
        else if (payload.TryGetProperty("playerId", out JsonElement playerId))
            target = players.FirstOrDefault(player => player.PlayerId == playerId.GetByte());
        else if (payload.TryGetProperty("netId", out JsonElement netId))
            target = players.FirstOrDefault(player => player.NetId == netId.GetUInt32());
        else
            throw new InvalidOperationException("Specify playerId or netId.");
        if (!target) throw new InvalidOperationException("The requested player is not present in the current room.");
        if (!client.AmHost && target != PlayerControl.LocalPlayer) throw new InvalidOperationException("Only the room host may snap another player's transform.");
        JsonElement position = GetProperty(payload, "position") ?? payload;
        float x = GetSingle(position, "x");
        float y = GetSingle(position, "y");
        if (!float.IsFinite(x) || !float.IsFinite(y) || Math.Abs(x) > 1000 || Math.Abs(y) > 1000)
            throw new InvalidOperationException("Position must be finite and within +/-1000 game units.");
        if (!target!.NetTransform) throw new InvalidOperationException("The requested player has no network transform.");
        target.NetTransform.RpcSnapTo(new Vector2(x, y));
        return new { accepted = true, playerId = target.PlayerId, netId = target.NetId, x, y, host = client.AmHost };
    }

    [HideFromIl2Cpp]
    private object ListNetObjects()
    {
        AmongUsClient? client = AmongUsClient.Instance;
        bool isHost = client && client.AmHost;
        var items = SnapshotNetObjects()
            .Select(item => new { netId = item.NetId, type = item.GetIl2CppType().FullName, name = item.name, ownerId = item.OwnerId, owned = item.AmOwner, active = item.gameObject.activeInHierarchy, instanceId = item.GetInstanceID() })
            .OrderBy(item => item.netId).ToArray();
        return new { host = isHost, count = items.Length, objects = items };
    }

    [HideFromIl2Cpp]
    private object ReadNetObjectProperties(JsonElement payload)
    {
        InnerNetObject target = FindNetObject(GetUInt(payload, "netObjectId"));
        EnsureObjectAccess(target, write: false);
        JsonElement? memberNames = GetProperty(payload, "members");
        var metadata = target.GetType().GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .Where(property => property.GetIndexParameters().Length == 0)
            .Select(property => new { name = property.Name, type = property.PropertyType.FullName, readable = property.GetMethod?.IsPublic == true, writable = property.SetMethod?.IsPublic == true }).ToArray();
        if (memberNames is null || memberNames.Value.ValueKind == JsonValueKind.Null)
            return new { netId = target.NetId, type = target.GetType().FullName, members = metadata };
        if (memberNames.Value.ValueKind != JsonValueKind.Array || memberNames.Value.GetArrayLength() > 128)
            throw new InvalidOperationException("members must be an array of up to 128 property paths.");
        var values = new Dictionary<string, object?>();
        foreach (JsonElement item in memberNames.Value.EnumerateArray())
        {
            string path = item.GetString() ?? throw new InvalidOperationException("Member paths must be strings.");
            object? value = ResolveMemberValue(target, path);
            values[path] = DescribeValue(value, 0);
        }
        return new { netId = target.NetId, type = target.GetType().FullName, properties = values };
    }

    [HideFromIl2Cpp]
    private object WriteNetObjectProperty(JsonElement payload)
    {
        InnerNetObject target = FindNetObject(GetUInt(payload, "netObjectId"));
        EnsureObjectAccess(target, write: true);
        string path = GetString(payload, "member");
        JsonElement value = GetProperty(payload, "value") ?? throw new InvalidOperationException("value is required.");
        SetMemberValue(target, path, value);
        object? readBack = ResolveMemberValue(target, path);
        return new { netId = target.NetId, type = target.GetType().FullName, memberPath = path, value = DescribeValue(readBack, 0), host = AmongUsClient.Instance.AmHost };
    }

    private static InnerNetObject FindNetObject(uint netId)
    {
        AmongUsClient client = AmongUsClient.Instance;
        InnerNetObject? target = client ? client.FindObjectByNetId<InnerNetObject>(netId) : null;
        if (!target) throw new InvalidOperationException($"No room net object exists with netId {netId}.");
        string nativeName = target!.GetIl2CppType().FullName;
        Type? wrapperType = AppDomain.CurrentDomain.GetAssemblies().Select(assembly => assembly.GetType(nativeName, false)).FirstOrDefault(type => type != null && typeof(InnerNetObject).IsAssignableFrom(type));
        return wrapperType != null ? (InnerNetObject)(Activator.CreateInstance(wrapperType, target.Pointer) ?? target) : target;
    }

    private static void EnsureObjectAccess(InnerNetObject target, bool write)
    {
        AmongUsClient? client = AmongUsClient.Instance;
        if (!client || !client.AmConnected) throw new InvalidOperationException("A connected game client is required.");
        if (!write || client.AmHost || target.AmOwner) return;
        throw new InvalidOperationException("Only the room host may modify objects owned by others.");
    }

    private static InnerNetObject[] SnapshotNetObjects()
    {
        AmongUsClient client = AmongUsClient.Instance;
        if (!client || !client.AmConnected) throw new InvalidOperationException("A connected game client is required.");
        var collection = client.allObjects;
        IL2CPP.il2cpp_monitor_enter(collection.Pointer);
        try
        {
            var items = new List<InnerNetObject>();
            var list = collection.allObjects;
            for (int i = 0; i < list.Count; i++) if (list[i]) items.Add(list[i]);
            return items.ToArray();
        }
        finally { IL2CPP.il2cpp_monitor_exit(collection.Pointer); }
    }

    private static object? ResolveMemberValue(object root, string path) => PropertyPath.Read(root, path);

    private static void SetMemberValue(object root, string path, JsonElement value) => PropertyPath.Write(root, path, type => ConvertJsonValue(value, type));

    private static object? ConvertJsonValue(JsonElement value, Type targetType)
    {
        Type effective = Nullable.GetUnderlyingType(targetType) ?? targetType;
        if (value.ValueKind == JsonValueKind.Null) return null;
        if (effective.IsEnum) return Enum.Parse(effective, value.ValueKind == JsonValueKind.String ? value.GetString()! : value.GetInt32().ToString(CultureInfo.InvariantCulture), ignoreCase: true);
        if (effective == typeof(string)) return value.GetString();
        if (effective == typeof(bool)) return value.GetBoolean();
        if (effective == typeof(byte)) return checked((byte)value.GetInt32());
        if (effective == typeof(sbyte)) return checked((sbyte)value.GetInt32());
        if (effective == typeof(short)) return checked((short)value.GetInt32());
        if (effective == typeof(ushort)) return checked((ushort)value.GetInt32());
        if (effective == typeof(int)) return value.GetInt32();
        if (effective == typeof(uint)) return value.GetUInt32();
        if (effective == typeof(long)) return value.GetInt64();
        if (effective == typeof(ulong)) return value.GetUInt64();
        if (effective == typeof(float)) return value.GetSingle();
        if (effective == typeof(double)) return value.GetDouble();
        if (effective == typeof(Vector2)) return new Vector2(GetSingle(value, "x"), GetSingle(value, "y"));
        if (effective == typeof(Vector3)) return new Vector3(GetSingle(value, "x"), GetSingle(value, "y"), GetSingle(value, "z"));
        if (effective == typeof(Color)) return new Color(GetSingle(value, "r"), GetSingle(value, "g"), GetSingle(value, "b"), GetSingleOr(value, "a", 1f));
        throw new InvalidOperationException($"Writes to {effective.FullName} are not supported by the structured property writer.");
    }

    private static object? DescribeValue(object? value, int depth)
    {
        if (value == null) return null;
        if (depth > 4) return new { type = value.GetType().FullName, truncated = true };
        if (value is string || value.GetType().IsPrimitive || value is decimal) return value;
        if (value.GetType().IsEnum) return new { type = value.GetType().FullName, name = value.ToString(), value = Convert.ToInt64(value, CultureInfo.InvariantCulture) };
        if (value is Vector2 v2) return new { x = v2.x, y = v2.y };
        if (value is Vector3 v3) return new { x = v3.x, y = v3.y, z = v3.z };
        if (value is Color color) return new { r = color.r, g = color.g, b = color.b, a = color.a };
        if (value is InnerNetObject netObject) return new { type = value.GetType().FullName, netId = netObject.NetId, name = netObject.name };
        if (value is UObject unityObject) return unityObject ? new { type = value.GetType().FullName, name = unityObject.name, instanceId = unityObject.GetInstanceID() } : null;
        if (value is System.Collections.IEnumerable enumerable)
        {
            var items = new List<object?>();
            foreach (object? item in enumerable)
            {
                if (items.Count >= 64) { items.Add(new { truncated = true }); break; }
                items.Add(DescribeValue(item, depth + 1));
            }
            return items;
        }
        return new { type = value.GetType().FullName, value = value.ToString() };
    }

    [HideFromIl2Cpp]
    private IEnumerator ExecuteCSharp(CommandWork work, Action<object?> setResult)
    {
        string code = GetString(work.Payload, "code");
        if (string.IsNullOrWhiteSpace(code) || code.Length > 32000) throw new InvalidOperationException("code must contain 1 to 32000 characters.");
        // Compilation does not access Unity and can run off-thread. Invoke the compiled script on Unity's thread.
        var compilation = Task.Run(() => ScriptCompiler.Compile(code, typeof(ScriptGlobals),
            AppDomain.CurrentDomain.GetAssemblies(), "System", "System.Linq", "System.Threading.Tasks", "UnityEngine", "InnerNet"));
        while (!compilation.IsCompleted) yield return null;
        var runner = compilation.GetAwaiter().GetResult();
        using var context = new UnityThreadContext(() => IsWorkCancelled(work));
        scriptContext = context;
        try
        {
            Task<object?> execution = context.Run(() => runner(new ScriptGlobals(this)));
            while (!execution.IsCompleted) yield return null;
            object? value = execution.GetAwaiter().GetResult();
            setResult(new { result = DescribeValue(value, 0) });
        }
        finally { scriptContext = null; }
    }

    [HideFromIl2Cpp]
    private object ListLoadedMods()
    {
        var plugins = IL2CPPChainloader.Instance.Plugins.Values.Select(info => new
        {
            guid = info.Metadata.GUID,
            name = info.Metadata.Name,
            version = info.Metadata.Version.ToString(),
            location = Path.GetFileName(info.Location)
        }).OrderBy(info => info.guid, StringComparer.OrdinalIgnoreCase).ToArray();
        return new { count = plugins.Length, plugins };
    }

    private static PassiveButton ResolveButton(JsonElement selector)
    {
        if (!TryResolveButton(selector, out PassiveButton? button)) throw new InvalidOperationException("No active button matches the selector.");
        return button!;
    }

    private static bool TryResolveButton(JsonElement selector, out PassiveButton? button)
    {
        if (selector.ValueKind != JsonValueKind.Object) throw new InvalidOperationException("A button selector must be an object.");
        int? instanceId = selector.TryGetProperty("instanceId", out JsonElement id) && id.TryGetInt32(out int parsedId) ? parsedId : null;
        if (selector.TryGetProperty("buttonId", out var buttonId) && int.TryParse(buttonId.ToString(), out var numericId)) instanceId = numericId;
        string? name = GetStringOrNull(selector, "name");
        string? path = GetStringOrNull(selector, "path");
        string? label = GetStringOrNull(selector, "labelContains");
        string? exactLabel = GetStringOrNull(selector, "label");
        string? scene = GetStringOrNull(selector, "scene");
        if (!string.IsNullOrEmpty(scene) && scene != SceneManager.GetActiveScene().name) { button = null; return false; }
        PassiveButton[] matches = GetActiveButtons().Where(candidate => !candidate.HoldToUse && !candidate.OnRepeat && (candidate.OnUp || candidate.OnDown)).Where(candidate =>
        {
            if (instanceId.HasValue && candidate.GetInstanceID() != instanceId.Value) return false;
            if (name != null && !string.Equals(candidate.name, name, StringComparison.Ordinal)) return false;
            if (path != null && !string.Equals(GetHierarchy(candidate.transform), path, StringComparison.Ordinal)) return false;
            if (label != null && !candidate.GetComponentsInChildren<TMP_Text>().Any(text => text.text.Contains(label, StringComparison.OrdinalIgnoreCase))) return false;
            if (exactLabel != null && !candidate.GetComponentsInChildren<TMP_Text>().Any(text => string.Equals(text.text, exactLabel, StringComparison.OrdinalIgnoreCase))) return false;
            return instanceId.HasValue || name != null || path != null || label != null || exactLabel != null;
        }).Take(2).ToArray();
        if (matches.Length != 1) { button = null; return false; }
        button = matches[0];
        return true;
    }

    private static void InvokeButton(PassiveButton button)
    {
        if (!button || !button.enabled || !button.gameObject.activeInHierarchy) throw new InvalidOperationException("Button is no longer active.");
        if (button.HoldToUse || button.OnRepeat) throw new InvalidOperationException("Hold/repeat buttons require timed input and are not supported by click operations.");
        if (button.OnUp) button.ReceiveClickUp();
        else if (button.OnDown) button.ReceiveClickDown();
        else throw new InvalidOperationException("Button does not expose a click-up or click-down event.");
    }

    private static IEnumerable<PassiveButton> GetActiveButtons() => UObject.FindObjectsOfType<PassiveButton>().Where(button => button && button.enabled && button.gameObject.activeInHierarchy);

    private static string GetHierarchy(Transform transform)
    {
        var parts = new List<string>();
        for (Transform? current = transform; current && parts.Count < 30; current = current!.parent) parts.Add(current!.name);
        parts.Reverse();
        return string.Join("/", parts);
    }

    private static JsonElement? GetProperty(JsonElement element, string name) => element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out JsonElement value) ? value : null;
    private static string GetString(JsonElement element, string name) => GetProperty(element, name)?.GetString() ?? throw new InvalidOperationException($"{name} is required.");
    private static string GetStringOr(JsonElement element, string name, string fallback) => GetProperty(element, name)?.GetString() ?? fallback;
    private static string? GetStringOrNull(JsonElement element, string name) => GetProperty(element, name)?.GetString();
    private static bool GetBool(JsonElement element, string name) => GetProperty(element, name)?.GetBoolean() ?? false;
    private static int GetInt(JsonElement element, string name) => GetProperty(element, name)?.GetInt32() ?? throw new InvalidOperationException($"{name} is required.");
    private static int GetIntOr(JsonElement element, string name, int fallback) => GetProperty(element, name)?.GetInt32() ?? fallback;
    private static uint GetUInt(JsonElement element, string name) => GetProperty(element, name)?.GetUInt32() ?? throw new InvalidOperationException($"{name} is required.");
    private static float GetSingle(JsonElement element, string name) => GetProperty(element, name)?.GetSingle() ?? throw new InvalidOperationException($"{name} is required.");
    private static float GetSingleOr(JsonElement element, string name, float fallback) => GetProperty(element, name)?.GetSingle() ?? fallback;

    private static bool IsWorkCancelled(CommandWork work) => work.Cancelled || !work.Session.IsActive || work.DeadlineUtc <= DateTimeOffset.UtcNow;

    private static void ValidateWork(CommandWork work)
    {
        if (IsWorkCancelled(work)) throw new OperationCanceledException("Command was cancelled, disconnected, or its deadline elapsed.");
    }

    private sealed record CommandWork(string Id, string Operation, JsonElement Payload, DateTimeOffset? DeadlineUtc, SocketSession Session)
    {
        public volatile bool Cancelled;
    }
    public sealed class ScriptGlobals
    {
        public BridgeBehaviour Plugin { get; }
        internal ScriptGlobals(BridgeBehaviour plugin) => Plugin = plugin;
    }
}
