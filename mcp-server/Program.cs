using System.Net;
using AmongLLM.Server.Hosting;
using AmongLLM.Server.Mcp;
using AmongLLM.Server.Transport;

Console.OutputEncoding = new System.Text.UTF8Encoding(encoderShouldEmitUTF8Identifier: false);

if (args is ["--stdio"])
    return await StdioRelay.RunAsync();

var bound = await PortBinding.StartFirstAvailableAsync(port => BuildApp(args, port), LocalHttpService.Ports);

bound.App.Logger.LogInformation(ServerLogEvents.ServerStarted,
    "AmongLLM MCP server started; serverId={ServerId}; port={Port}; protocolVersion={ProtocolVersion}; mcpEndpoint={McpEndpoint}; gameWebSocketEndpoint={GameWebSocketEndpoint}.",
    ServiceIdentity.Id,
    bound.Port,
    ServiceIdentity.ProtocolVersion,
    $"http://127.0.0.1:{bound.Port}/mcp",
    $"ws://127.0.0.1:{bound.Port}/game/ws");
await bound.App.WaitForShutdownAsync();
return 0;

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
        Keep the game in the foreground unless the user requests a change.
        Select a client with list_instances. Before joining a room, check loginReady and loginOverlayOpen with get_game_status.
        For LocalGame, an unfinished login can be interrupted to enter offline mode. Restart that client before signing in online.
        Official servers require itch ownership of Among Us. On NotAuthorized, use check_itch_ownership.
        Across the three official regions, each PUID can occupy one room at a time. Private servers allow simultaneous logins.
        """)
        .WithHttpTransport()
        .WithTools<GameTools>()
        .WithTools<ItchOwnershipTools>()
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
        protocolVersion = ServiceIdentity.ProtocolVersion,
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
