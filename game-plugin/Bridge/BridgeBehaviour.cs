using System.Collections;
using System.Collections.Concurrent;
using System.Globalization;
using System.Text.Json;
using AmongLLM.Login;
using AmongUs.Data;
using BepInEx.Unity.IL2CPP.Utils.Collections;
using Il2CppInterop.Runtime.Attributes;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace AmongLLM.GamePlugin;

public sealed partial class BridgeBehaviour : MonoBehaviour
{
    private const int MaxQueuedCommands = 128;
    private const int MaxStringLength = 8192;
    private static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };
    private readonly ConcurrentQueue<CommandWork> commands = new();
    private readonly ConcurrentQueue<CommandWork> loginInterrupts = new();
    private readonly ConcurrentDictionary<string, CommandWork> pending = new();
    private bool commandRunning;
    private int queuedCommands;
    private SocketClient? socketClient;
    private bool originalRunInBackground;
    private float nextHeartbeat;
    private long heartbeatSequence;

    public BridgeBehaviour(IntPtr pointer) : base(pointer) { }

    public void Awake()
    {
        Screen.fullScreenMode = FullScreenMode.Windowed;
        QualitySettings.vSyncCount = 0;
        DataManager.Settings.Video.VSync = false;
        DataManager.Settings.Gameplay.ScreenShake = false;
        originalRunInBackground = Application.runInBackground;
        Application.runInBackground = true;
        socketClient = new SocketClient(EnqueueCommand, Plugin.Logger.LogInfo);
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
}
