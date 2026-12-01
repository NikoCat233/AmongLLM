using System.ComponentModel;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using AmongLLM.Server.Transport;
using ModelContextProtocol;
using ModelContextProtocol.Server;

namespace AmongLLM.Server.Mcp;

public sealed partial class GameTools
{
    private const int DefaultLocalPort = 22023;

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
}
