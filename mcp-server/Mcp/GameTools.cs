using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using AmongLLM.Login;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using AmongLLM.Server.Transport;

namespace AmongLLM.Server.Mcp;

[McpServerToolType]
public sealed class GameTools
{
    private static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(15);
    private static readonly TimeSpan LongTimeout = TimeSpan.FromSeconds(60);
    private const int DefaultLocalPort = 22023;
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    [McpServerTool(Name = "list_instances", ReadOnly = true)]
    [Description("List connected and recently disconnected Among Us game instances registered with this local server.")]
    public static string ListInstances(GameInstanceRegistry registry) =>
        JsonSerializer.Serialize(registry.ListInstances(), Json);

    [McpServerTool(Name = "get_game_status", ReadOnly = true)]
    [Description("Return the latest structured status reported by a selected game instance.")]
    public static string GetGameStatus(
        [Description("Registered game instance GUID.")] string instanceId,
        GameInstanceRegistry registry) =>
        JsonSerializer.Serialize(registry.GetInstance(instanceId), Json);

    [McpServerTool(Name = "list_game_servers", ReadOnly = true)]
    [Description("List available regions and their server indexes.")]
    public static async Task<string> ListGameServers(
        [Description("Registered game instance GUID.")] string instanceId,
        GameInstanceRegistry registry,
        CancellationToken cancellationToken) =>
        JsonSerializer.Serialize(await Dispatch(registry, instanceId, "list_game_servers", new { }, DefaultTimeout, null, cancellationToken), Json);

    [McpServerTool(Name = "set_game_server", Destructive = true)]
    [Description("Select and persist a game region by the server index returned by the current list_game_servers result.")]
    public static async Task<string> SetGameServer(
        [Description("Registered game instance GUID.")] string instanceId,
        [Description("Server index returned by list_game_servers for this game instance.")] int serverIndex,
        GameInstanceRegistry registry,
        CancellationToken cancellationToken)
    {
        if (serverIndex < 0)
            throw new McpException("serverIndex must be a nonnegative index returned by list_game_servers.");
        return JsonSerializer.Serialize(await Dispatch(registry, instanceId, "set_game_server", new { serverIndex }, DefaultTimeout, null, cancellationToken), Json);
    }

    [McpServerTool(Name = "host_online_game", Destructive = true)]
    [Description("Create an online room and return its code. Omit the server to use the selected region.")]
    public static async Task<string> HostOnlineGame(
        [Description("Registered game instance GUID.")] string instanceId,
        GameInstanceRegistry registry,
        CancellationToken cancellationToken,
        [Description("Game mode: Normal or HideNSeek. Defaults to Normal.")] string gameMode = "Normal",
        [Description("Optional server index returned by list_game_servers.")] int? serverIndex = null,
        [Description("Optional trusted matchmaking base URL, including scheme and port if required.")] string? serverUrl = null)
    {
        if (gameMode is not ("Normal" or "HideNSeek"))
            throw new McpException("gameMode must be Normal or HideNSeek.");
        ValidateOnlineServerTarget(serverIndex, serverUrl);
        return JsonSerializer.Serialize(await Dispatch(registry, instanceId, "host_online_game", new { gameMode, serverIndex, serverUrl }, LongTimeout, null, cancellationToken), Json);
    }

    [McpServerTool(Name = "join_online_game", Destructive = true)]
    [Description("Join by room code. Omit the server to search automatically. Wait a few seconds after hosting a new room.")]
    public static async Task<string> JoinOnlineGame(
        [Description("Registered game instance GUID.")] string instanceId,
        [Description("Human-readable Among Us room code.")] string gameCode,
        GameInstanceRegistry registry,
        CancellationToken cancellationToken,
        [Description("Optional server index returned by list_game_servers.")] int? serverIndex = null,
        [Description("Optional trusted matchmaking base URL, including scheme and port if required.")] string? serverUrl = null)
    {
        var normalizedCode = gameCode?.Trim().ToUpperInvariant();
        if (normalizedCode is null || normalizedCode.Length is not (4 or 6) || normalizedCode.Any(c => c is < 'A' or > 'Z'))
            throw new McpException("gameCode must contain four or six ASCII letters.");
        ValidateOnlineServerTarget(serverIndex, serverUrl);
        return JsonSerializer.Serialize(await Dispatch(registry, instanceId, "join_online_game",
            new { gameCode = normalizedCode, serverIndex, serverUrl }, LongTimeout, null, cancellationToken), Json);
    }

    private static void ValidateOnlineServerTarget(int? serverIndex, string? serverUrl)
    {
        if (serverIndex is not null && serverUrl is not null)
            throw new McpException("Specify either serverIndex or serverUrl.");
        if (serverUrl is not null &&
            (!Uri.TryCreate(serverUrl, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https") ||
             uri.Host.Length == 0 || uri.UserInfo.Length != 0 || uri.Query.Length != 0 || uri.Fragment.Length != 0))
            throw new McpException("serverUrl must be an HTTP or HTTPS matchmaking base URL without credentials, query, or fragment.");
    }

    [McpServerTool(Name = "host_local_game", Destructive = true)]
    [Description("Start a LocalGame lobby directly and return its UDP port. The host instance also joins the lobby.")]
    public static async Task<string> HostLocalGame(
        [Description("Registered game instance GUID.")] string instanceId,
        GameInstanceRegistry registry,
        CancellationToken cancellationToken,
        [Description("UDP port to bind on the host. Defaults to 22023.")] int port = DefaultLocalPort)
    {
        if (port is < 1 or > 65535)
            throw new McpException("port must be between 1 and 65535.");
        return JsonSerializer.Serialize(await Dispatch(registry, instanceId, "host_local_game",
            new { port }, LongTimeout, null, cancellationToken), Json);
    }

    [McpServerTool(Name = "join_local_game", Destructive = true)]
    [Description("Join a LocalGame lobby directly by its host IPv4 address and UDP port.")]
    public static async Task<string> JoinLocalGame(
        [Description("Registered game instance GUID.")] string instanceId,
        [Description("Host IPv4 address, such as 127.0.0.1 for another client on the same computer.")] string ip,
        GameInstanceRegistry registry,
        CancellationToken cancellationToken,
        [Description("Host UDP port. Defaults to 22023.")] int port = DefaultLocalPort)
    {
        if (!IPAddress.TryParse(ip, out var address) || address.AddressFamily != AddressFamily.InterNetwork)
            throw new McpException("ip must be an IPv4 address.");
        if (port is < 1 or > 65535)
            throw new McpException("port must be between 1 and 65535.");
        return JsonSerializer.Serialize(await Dispatch(registry, instanceId, "join_local_game",
            new { ip = address.ToString(), port }, LongTimeout, null, cancellationToken), Json);
    }

    [McpServerTool(Name = "get_room_status", ReadOnly = true)]
    [Description("Get room details and player states, sorted by client ID.")]
    public static async Task<string> GetRoomStatus(
        [Description("Registered game instance GUID.")] string instanceId,
        GameInstanceRegistry registry,
        CancellationToken cancellationToken) =>
        JsonSerializer.Serialize(await Dispatch(registry, instanceId, "get_room_status", new { }, DefaultTimeout, null, cancellationToken), Json);

    [McpServerTool(Name = "capture_game_screenshot", ReadOnly = true)]
    [Description("Capture the selected game's current rendered frame and return it as an MCP image.")]
    public static async Task<CallToolResult> CaptureScreenshot(
        [Description("Registered game instance GUID.")] string instanceId,
        GameInstanceRegistry registry,
        CancellationToken cancellationToken)
    {
        var result = await Dispatch(registry, instanceId, "capture_screenshot", new { }, DefaultTimeout, null, cancellationToken);
        var encoded = ReadString(result, "pngBase64", "imageBase64", "base64", "data");
        if (encoded is null)
            throw new McpException("The game plugin response did not contain a base64 PNG image.");

        byte[] image;
        try
        {
            image = Convert.FromBase64String(encoded);
        }
        catch (FormatException)
        {
            throw new McpException("The game plugin returned invalid base64 image data.");
        }

        return new CallToolResult
        {
            Content =
            [
                ImageContentBlock.FromBytes(image, "image/png"),
                new TextContentBlock { Text = $"Captured {image.Length} bytes from game instance {instanceId}." }
            ]
        };
    }

    [McpServerTool(Name = "close_game", Destructive = true)]
    [Description("Request a normal exit for a selected game instance.")]
    public static string CloseGame(
        [Description("Registered game instance GUID.")] string instanceId,
        GameInstanceRegistry registry)
    {
        var instance = registry.GetInstance(instanceId);
        if (!OperatingSystem.IsWindows())
            throw new McpException("Closing the game is available only on Windows.");
        if (!instance.Online)
            throw new McpException("The selected game instance is offline.");

        var handle = FindRegisteredGameWindow(instance.ProcessId);
        if (!UnityWindow.PostMessage(handle, UnityWindow.WmClose, IntPtr.Zero, IntPtr.Zero))
            throw new McpException("Windows could not send the close request to the game window.");

        return JsonSerializer.Serialize(new { instanceId, processId = instance.ProcessId, closeRequested = true }, Json);
    }

    [McpServerTool(Name = "set_window_state", Destructive = true)]
    [Description("Change the game window state, resolution, FPS limit, or title.")]
    public static async Task<string> SetWindowState(
        [Description("Registered game instance GUID.")] string instanceId,
        GameInstanceRegistry registry,
        CancellationToken cancellationToken,
        [Description("One of foreground, restore, or background. Omit to keep the current window state.")] string? state = null,
        [Description("Resolution width in pixels. Supply height too.")] int? width = null,
        [Description("Resolution height in pixels. Supply width too.")] int? height = null,
        [Description("Positive FPS limit. Setting it disables VSync.")] int? fpsLimit = null,
        [Description("Custom text after the AmongLLM title prefix. Pass an empty string to clear it.")] string? title = null)
    {
        var instance = registry.GetInstance(instanceId);
        if (!OperatingSystem.IsWindows())
            throw new McpException("Window control is available only on Windows.");
        if (!instance.Online)
            throw new McpException("The selected game instance is offline.");
        if (state is not (null or "foreground" or "restore" or "background"))
            throw new McpException("state must be foreground, restore, or background.");
        if (width.HasValue != height.HasValue || width is <= 0 || height is <= 0)
            throw new McpException("Supply positive width and height together.");
        if (fpsLimit is <= 0)
            throw new McpException("fpsLimit must be positive.");
        if (title is { Length: > 200 } || title?.Contains('\0') == true)
            throw new McpException("title must be at most 200 characters and contain no null characters.");
        if (state == null && width == null && fpsLimit == null && title == null)
            throw new McpException("Supply state, a resolution, fpsLimit, or title.");

        IntPtr handle = IntPtr.Zero;
        if (state != null)
        {
            if (instance.State.ValueKind != JsonValueKind.Object || !instance.State.TryGetProperty("loginReady", out var loginReady) ||
                loginReady.ValueKind != JsonValueKind.True)
                throw new McpException("Wait for login to finish before changing the game window state.");
            handle = FindRegisteredGameWindow(instance.ProcessId);
        }

        JsonElement? display = null;
        if (width != null || fpsLimit != null || title != null)
            display = await Dispatch(registry, instanceId, "set_window_state", new { width, height, fpsLimit, title },
                DefaultTimeout, null, cancellationToken);
        if (state == null)
            return JsonSerializer.Serialize(new { instanceId, processId = instance.ProcessId, display }, Json);

        if (state == "background")
        {
            UnityWindow.ShowWindow(handle, UnityWindow.SwMinimize);
        }
        else
        {
            if (UnityWindow.IsIconic(handle) || !UnityWindow.IsWindowVisible(handle))
                UnityWindow.ShowWindow(handle, UnityWindow.SwRestore);
            if (state == "foreground")
                UnityWindow.SetForegroundWindow(handle);
        }

        return JsonSerializer.Serialize(new
        {
            instanceId, state, processId = instance.ProcessId,
            isVisible = UnityWindow.IsWindowVisible(handle),
            isMinimized = UnityWindow.IsIconic(handle),
            isForeground = UnityWindow.GetForegroundWindow() == handle,
            display
        }, Json);
    }

    [McpServerTool(Name = "get_screen", ReadOnly = true)]
    [Description("Return active-screen metadata and button, input, and text objects. An optional filter narrows the object lists while preserving metadata and action IDs.")]
    public static async Task<string> GetScreen(
        [Description("Registered game instance GUID.")] string instanceId,
        GameInstanceRegistry registry,
        CancellationToken cancellationToken,
        [Description("Case-insensitive substring matched against object names, paths, labels, input types, or visible text.")] string? filter = null) =>
        JsonSerializer.Serialize(await Dispatch(registry, instanceId, "get_screen", new { filter }, DefaultTimeout, null, cancellationToken), Json);

    [McpServerTool(Name = "set_text", Destructive = true)]
    [Description("Set text in an active input identified by get_screen.")]
    public static async Task<string> SetText(
        [Description("Registered game instance GUID.")] string instanceId,
        [Description("Screen snapshot ID returned by get_screen.")] string screenId,
        [Description("Unity text control instance ID returned by get_screen.")] int textBoxInstanceId,
        [Description("Text to place in the active TextBoxTMP or TMP_InputField.")] string text,
        GameInstanceRegistry registry,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrEmpty(text) || text.Length > 8192)
            throw new McpException("text must contain 1 to 8192 characters.");
        var payload = new { screenId, instanceId = textBoxInstanceId, text };
        return JsonSerializer.Serialize(await Dispatch(registry, instanceId, "set_text", payload, DefaultTimeout, null, cancellationToken), Json);
    }

    [McpServerTool(Name = "click_button", Destructive = true)]
    [Description("Click a visible button identified by get_screen.")]
    public static async Task<string> ClickButton(
        [Description("Registered game instance GUID.")] string instanceId,
        [Description("Button ID returned by get_screen.")] string buttonId,
        [Description("Screen snapshot ID returned by get_screen.")] string screenId,
        GameInstanceRegistry registry,
        CancellationToken cancellationToken) =>
        JsonSerializer.Serialize(await Dispatch(registry, instanceId, "click_button", new { buttonId, screenId }, DefaultTimeout, null, cancellationToken), Json);

    [McpServerTool(Name = "click_sequence", Destructive = true)]
    [Description("Run UI steps in order. A button timeout stops the sequence.")]
    public static async Task<string> ClickSequence(
        [Description("Registered game instance GUID.")] string instanceId,
        [Description("Ordered steps: {kind:'click',selector:{...},timeoutMs:5000}, {kind:'wait',milliseconds:n}, or {kind:'waitForButton',selector:{...},timeoutMs:5000}. Per-button timeout range: 1..60000 ms; default 5000 ms.")] JsonElement steps,
        [Description("Overall sequence timeout in milliseconds; allowed range is 1000 through 180000.")] int timeoutMs,
        GameInstanceRegistry registry,
        IProgress<ProgressNotificationValue>? progress,
        CancellationToken cancellationToken)
    {
        if (steps.ValueKind != JsonValueKind.Array || steps.GetArrayLength() is < 1 or > 64)
            throw new McpException("steps must be an array containing 1 to 64 steps.");
        if (timeoutMs is < 1000 or > 180000)
            throw new McpException("timeoutMs must be between 1000 and 180000.");
        foreach (var step in steps.EnumerateArray())
        {
            if (step.ValueKind != JsonValueKind.Object || !step.TryGetProperty("kind", out var kind)) throw new McpException("Each step requires kind.");
            if (kind.GetString() == "wait")
            {
                if (!step.TryGetProperty("milliseconds", out var milliseconds) || !milliseconds.TryGetInt32(out var value) || value is < 0 or > 60000) throw new McpException("Fixed waits must specify 0..60000 milliseconds.");
            }
            else if (kind.GetString() is "click" or "waitForButton")
            {
                if (!step.TryGetProperty("selector", out var selector) || selector.ValueKind != JsonValueKind.Object) throw new McpException("Button steps require an object selector.");
                if (step.TryGetProperty("timeoutMs", out var buttonTimeout) && (!buttonTimeout.TryGetInt32(out var value) || value is < 1 or > 60000)) throw new McpException("Per-button timeoutMs must be 1..60000 milliseconds, or omitted for the 5000 ms default.");
            }
            else throw new McpException("Step kind must be click, wait, or waitForButton.");
        }

        var result = await Dispatch(registry, instanceId, "click_sequence", new { steps, timeoutMs },
            TimeSpan.FromMilliseconds(timeoutMs), progress, cancellationToken);
        return JsonSerializer.Serialize(result, Json);
    }

    [McpServerTool(Name = "get_account_info", ReadOnly = true)]
    [Description("Return EOS login status, PUID, friend code, platform type, and optionally the sensitive EOS user ID token.")]
    public static async Task<string> GetAccountInfo(
        [Description("Registered game instance GUID.")] string instanceId,
        [Description("Set true only when the caller needs the bearer token. The token is never logged by this server.")] bool includeUserIdToken,
        GameInstanceRegistry registry,
        CancellationToken cancellationToken) =>
        JsonSerializer.Serialize(await Dispatch(registry, instanceId, "get_account_info", new { includeUserIdToken }, DefaultTimeout, null, cancellationToken), Json);

    [McpServerTool(Name = "force_logout", Destructive = true)]
    [Description("End an unfinished login and close its overlay only when testing a single client or multiple clients in LocalGame.")]
    public static async Task<string> ForceLogout(
        [Description("Registered game instance GUID.")] string instanceId,
        GameInstanceRegistry registry,
        CancellationToken cancellationToken) =>
        JsonSerializer.Serialize(await Dispatch(registry, instanceId, "force_logout", new { }, DefaultTimeout, null, cancellationToken), Json);

    [McpServerTool(Name = "set_itch_token", Destructive = true)]
    [Description("Set the itch API key for this client session.")]
    public static async Task<string> SetItchToken(
        [Description("Registered game instance GUID.")] string instanceId,
        [Description("Itch API key supplied by the user. Keep this value out of logs and replies.")] string platformAuthToken,
        GameInstanceRegistry registry,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(platformAuthToken) || platformAuthToken.Length > 8192)
            throw new McpException("platformAuthToken must contain 1 to 8192 characters.");

        return JsonSerializer.Serialize(await Dispatch(registry, instanceId, "set_itch_token",
            new { platformAuthToken }, DefaultTimeout, null, cancellationToken), Json);
    }

    [McpServerTool(Name = "login_with_itch_token", Destructive = true)]
    [Description("Sign in with the itch key from set_itch_token.")]
    public static async Task<string> LoginWithItchToken(
        [Description("Registered game instance GUID.")] string instanceId,
        GameInstanceRegistry registry,
        CancellationToken cancellationToken,
        [Description("Date of birth (yyyy-MM-dd). Pass null to handle age verification manually.")] string? dateOfBirth = "2000-04-04") =>
        await DispatchLogin(registry, instanceId, "login_with_itch_token", dateOfBirth, null, cancellationToken);

    [McpServerTool(Name = "set_login_type", Destructive = true)]
    [Description("Select the default login type for this itch client.")]
    public static async Task<string> SetLoginType(
        [Description("Registered game instance GUID.")] string instanceId,
        GameInstanceRegistry registry,
        CancellationToken cancellationToken,
        [Description("Login type: " + LoginTypeNames.Options + ".")] string loginType = LoginTypeNames.Default,
        [Description("Interrupt an unfinished login and transition offline immediately. Restart an interrupted client before online login.")] bool force = false)
    {
        ParseLoginType(loginType);
        return JsonSerializer.Serialize(await Dispatch(registry, instanceId, "set_login_type",
            new { loginType, force }, DefaultTimeout, null, cancellationToken), Json);
    }

    [McpServerTool(Name = "set_epic_token", Destructive = true)]
    [Description("Set the Epic Games Account token for this itch client.")]
    public static async Task<string> SetEpicToken(
        [Description("Registered game instance GUID.")] string instanceId,
        [Description("Epic Games Account access, ID, or refresh token. Keep this credential out of logs and replies.")] string epicToken,
        GameInstanceRegistry registry,
        CancellationToken cancellationToken,
        [Description("One of access_token, id_token, or refresh_token.")] string tokenType = "access_token")
    {
        if (string.IsNullOrWhiteSpace(epicToken) || epicToken.Length > 8192)
            throw new McpException("epicToken must contain 1 to 8192 characters.");
        if (tokenType is not ("access_token" or "id_token" or "refresh_token"))
            throw new McpException("tokenType must be access_token, id_token, or refresh_token.");

        return JsonSerializer.Serialize(await Dispatch(registry, instanceId, "set_epic_token",
            new { epicToken, tokenType }, DefaultTimeout, null, cancellationToken), Json);
    }

    [McpServerTool(Name = "login_with_epic_token", Destructive = true)]
    [Description("Sign in with the Epic token from set_epic_token.")]
    public static async Task<string> LoginWithEpicToken(
        [Description("Registered game instance GUID.")] string instanceId,
        GameInstanceRegistry registry,
        CancellationToken cancellationToken,
        [Description("Date of birth (yyyy-MM-dd). Pass null to handle age verification manually.")] string? dateOfBirth = "2000-04-04") =>
        await DispatchLogin(registry, instanceId, "login_with_epic_token", dateOfBirth, null, cancellationToken);

    [McpServerTool(Name = "run_login_flow", Destructive = true)]
    [Description("Run the selected login flow on an itch client. Omit loginType to use the configured default (initially itch).")]
    public static async Task<string> RunLoginFlow(
        [Description("Registered game instance GUID.")] string instanceId,
        GameInstanceRegistry registry,
        CancellationToken cancellationToken,
        [Description("Optional override for this call: " + LoginTypeNames.Options + ".")] string? loginType = null,
        [Description("Date of birth (yyyy-MM-dd). Pass null to handle age verification manually.")] string? dateOfBirth = "2000-04-04")
    {
        return await DispatchLogin(registry, instanceId, "run_login_flow", dateOfBirth, loginType, cancellationToken);
    }

    private static async Task<string> DispatchLogin(GameInstanceRegistry registry, string instanceId, string operation,
        string? dateOfBirth, string? loginType, CancellationToken cancellationToken)
    {
        LoginType? type = loginType == null ? null : ParseLoginType(loginType);
        if (type != LoginType.Offline && dateOfBirth is not null && !IsSupportedDateOfBirth(dateOfBirth))
            throw new McpException("dateOfBirth must be a valid real date formatted yyyy-MM-dd, from 1901 through last year in UTC.");

        object payload = loginType == null ? new { dateOfBirth } : new { dateOfBirth, loginType };
        var result = await Dispatch(registry, instanceId, operation, payload, TimeSpan.FromSeconds(16), null, cancellationToken);
        return JsonSerializer.Serialize(result, Json);
    }

    private static LoginType ParseLoginType(string loginType) =>
        LoginTypeNames.TryParse(loginType, out var type) ? type : throw new McpException(LoginTypeNames.InvalidTypeMessage);

    private static bool IsSupportedDateOfBirth(string value) =>
        DateOnly.TryParseExact(value, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date) &&
        date.Year is >= 1901 && date.Year <= DateTime.UtcNow.Year - 1;

    [McpServerTool(Name = "send_chat_message", Destructive = true)]
    [Description("Send chat as the local player.")]
    public static async Task<string> SendChatMessage(
        [Description("Registered game instance GUID.")] string instanceId,
        [Description("Chat text to send.")] string message,
        GameInstanceRegistry registry,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(message) || message.Length > 1000)
            throw new McpException("message must contain 1 to 1000 characters.");
        return JsonSerializer.Serialize(await Dispatch(registry, instanceId, "send_chat_message", new { message }, DefaultTimeout, null, cancellationToken), Json);
    }

    [McpServerTool(Name = "send_rpc", Destructive = true)]
    [Description("Send a typed RPC through StartRpcImmediately/FinishRpcImmediately. fields is ordered; supported types include bool, byte, sbyte, int16, uint16, int32, uint32, packedInt32, packedUInt32, float, string, vector2, and base64 bytes.")]
    public static async Task<string> SendRpc(
        [Description("Registered game instance GUID.")] string instanceId,
        [Description("Target network object ID.")] uint targetNetId,
        [Description("RPC call ID (0 through 255).")] byte callId,
        [Description("Reliable or Unreliable.")] string sendOption,
        [Description("Ordered list of typed writer fields.")] JsonElement fields,
        GameInstanceRegistry registry,
        CancellationToken cancellationToken,
        [Description("Optional target client ID. Omit or use -1 to broadcast.")] int targetClientId = -1)
    {
        ValidateRpcEnvelope(targetNetId, callId, sendOption, fields);
        var payload = new { targetNetId, callId, sendOption, targetClientId, fields };
        return JsonSerializer.Serialize(await Dispatch(registry, instanceId, "send_rpc", payload, DefaultTimeout, null, cancellationToken), Json);
    }

    [McpServerTool(Name = "send_hazel_message", Destructive = true)]
    [Description("Send a structured Hazel message. message.mode is 'rpc' with targetNetId/callId, or 'raw' with complete writer fields including balanced start/end tags and the gameId int32 field when required by the target protocol. Fields are ordered typed values; bytes use base64.")]
    public static async Task<string> SendHazelMessage(
        [Description("Registered game instance GUID.")] string instanceId,
        [Description("Complete Hazel envelope: {mode:'rpc',targetNetId,callId,sendOption,targetClientId?,fields:[...]} or {mode:'raw',sendOption,fields:[...]}.") ] JsonElement message,
        GameInstanceRegistry registry,
        CancellationToken cancellationToken)
    {
        ValidateHazelEnvelope(message);
        return JsonSerializer.Serialize(await Dispatch(registry, instanceId, "send_hazel_message", message.Clone(), DefaultTimeout, null, cancellationToken), Json);
    }

    [McpServerTool(Name = "snap_to", Destructive = true)]
    [Description("Send a SnapTo operation for a player object. A room host may target any player; non-host behavior is validated by the plugin.")]
    public static async Task<string> SnapTo(
        [Description("Registered game instance GUID.")] string instanceId,
        [Description("Network object ID of the player to move.")] uint netObjectId,
        [Description("X map coordinate.")] float x,
        [Description("Y map coordinate.")] float y,
        GameInstanceRegistry registry,
        CancellationToken cancellationToken)
    {
        if (!float.IsFinite(x) || !float.IsFinite(y) || Math.Abs(x) > 1000 || Math.Abs(y) > 1000)
            throw new McpException("Coordinates must be finite and within the supported range.");
        return JsonSerializer.Serialize(await Dispatch(registry, instanceId, "snap_to", new { netObjectId, x, y }, DefaultTimeout, null, cancellationToken), Json);
    }

    [McpServerTool(Name = "list_net_objects", ReadOnly = true)]
    [Description("Enumerate network objects in the selected room with their network IDs and runtime types.")]
    public static async Task<string> ListNetObjects(
        [Description("Registered game instance GUID.")] string instanceId,
        GameInstanceRegistry registry,
        CancellationToken cancellationToken) =>
        JsonSerializer.Serialize(await Dispatch(registry, instanceId, "list_net_objects", new { }, LongTimeout, null, cancellationToken), Json);

    [McpServerTool(Name = "read_net_object_properties", ReadOnly = true)]
    [Description("Read selected members from one network object by network ID.")]
    public static async Task<string> ReadNetObjectProperties(
        [Description("Registered game instance GUID.")] string instanceId,
        [Description("Network object ID.")] uint netObjectId,
        [Description("Optional member paths to read; omit to return readable members.")] string[]? members,
        GameInstanceRegistry registry,
        CancellationToken cancellationToken) =>
        JsonSerializer.Serialize(await Dispatch(registry, instanceId, "read_net_object_properties", new { netObjectId, members }, LongTimeout, null, cancellationToken), Json);

    [McpServerTool(Name = "write_net_object_property", Destructive = true)]
    [Description("Write a member on a network object. Room-host permission and member/type validation are enforced by the plugin.")]
    public static async Task<string> WriteNetObjectProperty(
        [Description("Registered game instance GUID.")] string instanceId,
        [Description("Network object ID.")] uint netObjectId,
        [Description("Member path to write.")] string member,
        [Description("JSON value to assign.")] JsonElement value,
        GameInstanceRegistry registry,
        CancellationToken cancellationToken) =>
        JsonSerializer.Serialize(await Dispatch(registry, instanceId, "write_net_object_property", new { netObjectId, member, value }, LongTimeout, null, cancellationToken), Json);

    [McpServerTool(Name = "execute_csharp", Destructive = true, OpenWorld = true)]
    [Description("Execute a C# fragment inside the selected game process. This is privileged in-process code execution and may read credentials or freeze or crash the game.")]
    public static async Task<CallToolResult> ExecuteCSharp(
        [Description("Registered game instance GUID.")] string instanceId,
        [Description("C# fragment to execute in the game process.")] string code,
        GameInstanceRegistry registry,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(code) || code.Length > 32_000)
            throw new McpException("code must contain 1 to 32000 characters.");
        try
        {
            var result = await Dispatch(registry, instanceId, "execute_csharp", new { code }, LongTimeout, null, cancellationToken);
            return new CallToolResult { Content = [new TextContentBlock { Text = JsonSerializer.Serialize(result, Json) }] };
        }
        catch (McpException error)
        {
            // Let MCP return arbitrary script exceptions without the SDK logging them.
            return new CallToolResult { IsError = true, Content = [new TextContentBlock { Text = error.Message }] };
        }
    }

    [McpServerTool(Name = "list_loaded_mods", ReadOnly = true)]
    [Description("List mods loaded by BepInEx, including plugin ID, display name, version, and assembly path when available.")]
    public static async Task<string> ListLoadedMods(
        [Description("Registered game instance GUID.")] string instanceId,
        GameInstanceRegistry registry,
        CancellationToken cancellationToken) =>
        JsonSerializer.Serialize(await Dispatch(registry, instanceId, "list_loaded_mods", new { }, LongTimeout, null, cancellationToken), Json);

    [McpServerTool(Name = "read_game_logs", ReadOnly = true)]
    [Description("Read Unity and BepInEx logs. Use afterSequence for incremental reads.")]
    public static async Task<string> ReadGameLogs(
        [Description("Registered game instance GUID.")] string instanceId,
        GameInstanceRegistry registry,
        CancellationToken cancellationToken,
        [Description("Return entries after this sequence number; defaults to 0.")] long afterSequence = 0,
        [Description("Maximum entries to return, from 1 to 1000; defaults to 200.")] int limit = 200,
        [Description("Optional source filters, such as Unity or a BepInEx plugin source.")] string[]? sources = null,
        [Description("Optional log-level filters.")] string[]? levels = null,
        [Description("Case-insensitive substring matched against source, level, message, or stack trace before applying limit.")] string? filter = null)
    {
        if (afterSequence < 0 || afterSequence == long.MaxValue)
            throw new McpException("afterSequence must be between 0 and 9223372036854775806.");
        if (limit is < 1 or > 1000)
            throw new McpException("limit must be between 1 and 1000.");

        var payload = new Dictionary<string, object?>
        {
            ["afterSequence"] = afterSequence,
            ["limit"] = limit
        };
        if (sources is not null)
            payload["sources"] = sources;
        if (levels is not null)
            payload["levels"] = levels;
        if (filter is not null)
            payload["filter"] = filter;
        return JsonSerializer.Serialize(await Dispatch(registry, instanceId, "read_game_logs", payload, DefaultTimeout, null, cancellationToken), Json);
    }

    private static Task<JsonElement> Dispatch(
        GameInstanceRegistry registry,
        string instanceId,
        string operation,
        object payload,
        TimeSpan timeout,
        IProgress<ProgressNotificationValue>? progress,
        CancellationToken cancellationToken) =>
        registry.SendCommandAsync(instanceId, operation, payload, timeout, progress, cancellationToken);

    private static string? ReadString(JsonElement element, params string[] names)
    {
        foreach (var name in names)
            if (element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String)
                return value.GetString();
        return null;
    }

    private static void ValidateHazelEnvelope(JsonElement message)
    {
        if (message.ValueKind != JsonValueKind.Object)
            throw new McpException("message must be a Hazel envelope object.");
        var mode = ReadString(message, "mode");
        var sendOption = ReadString(message, "sendOption");
        if (mode is not ("rpc" or "raw"))
            throw new McpException("message.mode must be rpc or raw.");
        if (sendOption is not ("Reliable" or "Unreliable"))
            throw new McpException("message.sendOption must be Reliable or Unreliable.");

        if (mode == "rpc")
        {
            if (!message.TryGetProperty("targetNetId", out var netId) || !netId.TryGetUInt32(out _) ||
                !message.TryGetProperty("callId", out var callId) || !callId.TryGetByte(out _))
                throw new McpException("An rpc envelope requires uint targetNetId and byte callId.");
            if (message.TryGetProperty("targetClientId", out var targetClientId) && !targetClientId.TryGetInt32(out _))
                throw new McpException("targetClientId must be an int32.");
        }

        ValidateHazelFields(message, mode);
    }

    private static void ValidateRpcEnvelope(uint targetNetId, byte callId, string sendOption, JsonElement fields)
    {
        if (sendOption is not ("Reliable" or "Unreliable"))
            throw new McpException("sendOption must be Reliable or Unreliable.");
        var envelope = JsonSerializer.SerializeToElement(new { mode = "rpc", targetNetId, callId, sendOption, fields }, Json);
        ValidateHazelFields(envelope, "rpc");
    }

    private static void ValidateHazelFields(JsonElement envelope, string mode)
    {
        if (!envelope.TryGetProperty("fields", out var fields) || fields.ValueKind != JsonValueKind.Array || fields.GetArrayLength() > 128)
            throw new McpException("fields must be an array with no more than 128 entries.");

        var depth = 0;
        foreach (var field in fields.EnumerateArray())
        {
            if (field.ValueKind != JsonValueKind.Object || !field.TryGetProperty("type", out var typeValue) || typeValue.ValueKind != JsonValueKind.String)
                throw new McpException("Each field must be an object with a string type.");
            var type = typeValue.GetString();
            if (type == "start")
            {
                if (mode != "raw" || !field.TryGetProperty("tag", out var tag) || !tag.TryGetByte(out _))
                    throw new McpException("A start field is only valid in raw mode and requires a byte tag.");
                if (++depth > 16)
                    throw new McpException("Raw Hazel start/end nesting cannot exceed 16 levels.");
                continue;
            }
            if (type == "end")
            {
                if (mode != "raw" || --depth < 0)
                    throw new McpException("Raw Hazel end fields must match an earlier start field.");
                continue;
            }

            if (!field.TryGetProperty("value", out var value))
                throw new McpException($"Hazel field '{type}' requires a value.");
            var valid = type switch
            {
                "bool" => value.ValueKind is JsonValueKind.True or JsonValueKind.False,
                "byte" => InRange(value, byte.MinValue, byte.MaxValue),
                "sbyte" => InRange(value, sbyte.MinValue, sbyte.MaxValue),
                "int16" => InRange(value, short.MinValue, short.MaxValue),
                "uint16" => InRange(value, ushort.MinValue, ushort.MaxValue),
                "int32" or "packedInt32" => value.TryGetInt32(out _),
                "uint32" or "packedUInt32" => value.TryGetUInt32(out _),
                "float" => value.TryGetSingle(out var number) && float.IsFinite(number),
                "string" => value.ValueKind == JsonValueKind.String && (value.GetString()?.Length ?? 0) <= 8192,
                "vector2" => IsVector2(value),
                "bytes" => IsByteArray(value),
                _ => false
            };
            if (!valid)
                throw new McpException($"Hazel field '{type}' has an unsupported type or invalid value.");
        }
        if (depth != 0)
            throw new McpException("Raw Hazel start/end fields must be balanced.");
    }

    private static bool InRange(JsonElement value, long minimum, long maximum) =>
        value.TryGetInt64(out var number) && number >= minimum && number <= maximum;

    private static bool IsVector2(JsonElement value) =>
        value.ValueKind == JsonValueKind.Object &&
        value.TryGetProperty("x", out var x) && x.TryGetSingle(out var xValue) && float.IsFinite(xValue) &&
        value.TryGetProperty("y", out var y) && y.TryGetSingle(out var yValue) && float.IsFinite(yValue);

    private static bool IsByteArray(JsonElement value)
    {
        if (value.ValueKind != JsonValueKind.String)
            return false;
        try { return Convert.FromBase64String(value.GetString() ?? "").Length <= 65_536; }
        catch (FormatException) { return false; }
    }

    private static IntPtr FindRegisteredGameWindow(int processId)
    {
        using var process = Process.GetProcessById(processId);
        if (process.HasExited || !(Path.GetFileName(process.MainModule?.FileName) ?? "").Equals("Among Us.exe", StringComparison.OrdinalIgnoreCase))
            throw new McpException("The registered process is no longer the expected Among Us executable.");

        // A hidden Unity window can leave MainWindowHandle pointing at another window in the same process.
        var handle = UnityWindow.FindUnityWindow(processId);
        if (handle == IntPtr.Zero)
            handle = process.MainWindowHandle;
        if (handle == IntPtr.Zero)
            throw new McpException("The registered game process has no main window handle.");

        return handle;
    }
}
