using System.ComponentModel;
using System.Text.Json;
using System.Text.Json.Nodes;
using AmongLLM.Server.Hosting;
using ModelContextProtocol;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace AmongLLM.Server.Transport;

internal static class StdioRelay
{
    public static async Task<int> RunAsync()
    {
        using var http = new HttpClient(new SocketsHttpHandler { UseProxy = false, AllowAutoRedirect = false });
        try
        {
            var endpoint = await LocalHttpService.FindOrStartAsync(http);
            await using var stdio = new StdioServerTransport(ServiceIdentity.Name);
            await RunSessionAsync(endpoint, http, stdio);
            return 0;
        }
        catch (Exception error) when (error is IOException or HttpRequestException or InvalidOperationException or
            TimeoutException or Win32Exception or McpException)
        {
            await Console.Error.WriteLineAsync($"AmongLLM stdio: {error.Message}");
            return 1;
        }
    }

    internal static async Task RunSessionAsync(Uri endpoint, HttpClient http, ITransport stdio)
    {
        await using var transport = new HttpClientTransport(new HttpClientTransportOptions
        {
            Endpoint = endpoint,
            TransportMode = HttpTransportMode.StreamableHttp
        }, http);
        await using var upstream = await McpClient.CreateAsync(transport, new McpClientOptions
        {
            ProtocolVersion = "2025-11-25"
        });
        await using var server = McpServer.Create(stdio, new McpServerOptions
        {
            ServerInfo = upstream.ServerInfo,
            ServerInstructions = upstream.ServerInstructions,
            Capabilities = upstream.ServerCapabilities,
            Handlers = new McpServerHandlers
            {
                ListToolsHandler = (context, token) => ForwardAsync<ListToolsResult>(upstream, context.JsonRpcRequest, token),
                CallToolHandler = (context, token) => ForwardAsync<CallToolResult>(upstream, context.JsonRpcRequest, token),
                ListResourcesHandler = (context, token) => ForwardAsync<ListResourcesResult>(upstream, context.JsonRpcRequest, token),
                ListResourceTemplatesHandler = (context, token) => ForwardAsync<ListResourceTemplatesResult>(upstream, context.JsonRpcRequest, token)
            }
        });
        await using var progress = upstream.RegisterNotificationHandler(NotificationMethods.ProgressNotification,
            (notification, token) => new ValueTask(server.SendMessageAsync(new JsonRpcNotification
            {
                Method = notification.Method,
                Params = notification.Params
            }, token)));
        // The SDK drains running handlers after stdin closes unless its run token is canceled.
        using var sessionEnded = new CancellationTokenSource();
        var running = server.RunAsync(sessionEnded.Token);
        if (await Task.WhenAny(running, stdio.MessageReader.Completion) != running)
            await sessionEnded.CancelAsync();
        try { await running; }
        catch (OperationCanceledException) when (sessionEnded.IsCancellationRequested) { }
    }

    private static async ValueTask<TResult> ForwardAsync<TResult>(McpClient upstream, JsonRpcRequest downstream, CancellationToken token)
        where TResult : class
    {
        var parameters = downstream.Params?.DeepClone();
        // Protocol identity belongs to each connection. Keep tool metadata such as progressToken.
        if (parameters is JsonObject request && request["_meta"] is JsonObject metadata)
        {
            metadata.Remove(MetaKeys.ProtocolVersion);
            metadata.Remove(MetaKeys.ClientInfo);
            metadata.Remove(MetaKeys.ClientCapabilities);
        }

        var response = await upstream.SendRequestAsync(new JsonRpcRequest
        {
            Method = downstream.Method,
            Params = parameters
        }, token);
        return response.Result.Deserialize<TResult>(McpJsonUtilities.DefaultOptions)
            ?? throw new McpException("The AmongLLM HTTP server returned an empty result.");
    }
}
