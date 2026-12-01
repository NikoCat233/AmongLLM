using System.Net;
using AmongLLM.Server.Hosting;
using AmongLLM.Server.Mcp;
using AmongLLM.Server.Transport;

Console.OutputEncoding = new System.Text.UTF8Encoding(encoderShouldEmitUTF8Identifier: false);

const int primaryPort = 26767;
const int fallbackPort = 26768;

var bound = await PortBinding.StartFirstAvailableAsync(port => BuildApp(args, port), primaryPort, fallbackPort);

bound.App.Logger.LogInformation(ServerLogEvents.ServerStarted,
    "AmongLLM MCP server started; serverId={ServerId}; port={Port}; protocolVersion={ProtocolVersion}; mcpEndpoint={McpEndpoint}; gameWebSocketEndpoint={GameWebSocketEndpoint}.",
    ServiceIdentity.Id,
    bound.Port,
    1,
    $"http://127.0.0.1:{bound.Port}/mcp",
    $"ws://127.0.0.1:{bound.Port}/game/ws");
await bound.App.WaitForShutdownAsync();

static WebApplication BuildApp(string[] args, int port)
{
    var builder = WebApplication.CreateBuilder(new WebApplicationOptions
    {
        Args = args,
        ContentRootPath = AppContext.BaseDirectory
    });
    builder.Logging.ClearProviders();
    builder.Logging.AddConsole(options => options.FormatterName = ServerConsoleFormatter.FormatterName)
        .AddConsoleFormatter<ServerConsoleFormatter, ServerConsoleFormatterOptions>();
    builder.Logging.Services.Configure<ServerConsoleFormatterOptions>(
        builder.Configuration.GetSection("Logging:Console:FormatterOptions"));
    builder.WebHost.ConfigureKestrel(options => options.Listen(IPAddress.Loopback, port));
    builder.Services.AddSingleton<GameInstanceRegistry>();
    builder.Services.AddMcpServer(options => options.ServerInstructions = """
        Keep the game window in the foreground by default. Use set_window_state only when the user requests a change.
        Use list_instances and get_game_status to identify instances and check loginReady and loginOverlayOpen.
        While login is pending, use instance discovery, status, read_game_logs, and the Itch token tools.
        Wait up to 15 seconds for login. Use set_itch_token followed by login_with_itch_token for an Itch API key supplied by the user.
        When testing one or more clients exclusively in LocalGame, force_logout can end an unfinished login. Restart a forced-offline client before online use. Confirm loginOverlayOpen is false before entering a room.
        Use host_local_game and join_local_game to enter LocalGame directly by UDP port and host IPv4 address.
        After host_game, wait a few seconds before join_game. The server needs time to synchronize the new room and may return GameNotFound if queried too early.
        """)
        .WithHttpTransport()
        .WithTools<GameTools>()
        .WithEmptyResourceDiscovery();

    var app = builder.Build();
    app.UseWebSockets();
    app.Use(async (context, next) =>
    {
        if (!IsLoopbackHost(context.Request.Host.Host) || !IsAllowedOrigin(context.Request.Headers.Origin.FirstOrDefault()))
        {
            context.Response.StatusCode = StatusCodes.Status403Forbidden;
            return;
        }

        await next();
    });
    app.MapGet("/healthz", () => Results.Json(new
    {
        service = ServiceIdentity.Name,
        serverId = ServiceIdentity.Id,
        protocolVersion = 1,
        processId = Environment.ProcessId,
        startedAtUtc = ServiceIdentity.StartedAtUtc,
        port
    }));
    app.Map("/game/ws", (HttpContext context, GameInstanceRegistry registry) => registry.HandleSocketAsync(context));
    app.MapMcp("/mcp");
    return app;
}

static bool IsLoopbackHost(string host) =>
    string.Equals(host, "localhost", StringComparison.OrdinalIgnoreCase) ||
    IPAddress.TryParse(host, out var address) && IPAddress.IsLoopback(address);

static bool IsAllowedOrigin(string? origin)
{
    if (string.IsNullOrWhiteSpace(origin))
        return true;
    if (!Uri.TryCreate(origin, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https"))
        return false;
    return IsLoopbackHost(uri.Host);
}
