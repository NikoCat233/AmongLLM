using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using AmongLLM.Server.Hosting;
using AmongLLM.Server.Mcp;
using AmongLLM.Server.Transport;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace AmongLLM.GamePlugin.Tests;

public sealed class BridgeIntegrationTests
{
    [Fact]
    public async Task RealPluginTransportRegistersWithHttpMcpAndExecutesRpcTool()
    {
        var builder = WebApplication.CreateBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(options => options.Listen(IPAddress.Loopback, 0));
        builder.Services.AddSingleton<GameInstanceRegistry>();
        builder.Services.AddMcpServer().WithHttpTransport().WithTools<GameTools>()
            .WithEmptyResourceDiscovery();
        await using var app = builder.Build();
        app.UseWebSockets();
        app.MapGet("/healthz", (HttpContext ctx) => Results.Json(new { service = "AmongLLM", protocolVersion = 1, serverId = ServiceIdentity.Id, port = ctx.Connection.LocalPort }));
        app.Map("/game/ws", (HttpContext ctx, GameInstanceRegistry registry) => registry.HandleSocketAsync(ctx));
        app.MapMcp("/mcp");
        await app.StartAsync();
        int port = new Uri(app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single()).Port;
        var observedCommand = new TaskCompletionSource<JsonElement>(TaskCreationOptions.RunContinuationsAsynchronously);
        var observedCommands = new ConcurrentQueue<JsonElement>();
        const string scriptError = "System.InvalidOperationException: outer\n ---> System.ArgumentException: inner\n   at Script.Run()";
        var plugin = new SocketClient((command, session) =>
        {
            if (command.GetProperty("type").GetString() != "command") return;
            observedCommands.Enqueue(command.Clone());
            observedCommand.TrySetResult(command.Clone());
            string? id = command.GetProperty("id").GetString();
            if (command.GetProperty("operation").GetString() == "execute_csharp")
                session.TrySend(new { type = "response", id, ok = false, error = new { code = "InvalidOperationException", message = scriptError } });
            else
                session.TrySend(new { type = "response", id, ok = true, result = new { submitted = true } });
        }, _ => { }, new SocketClientOptions { Ports = new[] { port } });
        plugin.Start();
        try
        {
            var waitUntil = DateTime.UtcNow.AddSeconds(5);
            while (!plugin.IsActive && DateTime.UtcNow < waitUntil) await Task.Delay(10);
            Assert.True(plugin.IsActive);
            Assert.Equal(port, plugin.CurrentSession!.ServerPort);
            var instance = app.Services.GetRequiredService<GameInstanceRegistry>().GetInstance(SocketClient.InstanceId);
            Assert.Equal(Environment.ProcessId, instance.ProcessId);
            Assert.Equal(Environment.CurrentDirectory, instance.WorkingDirectory);
            plugin.CurrentSession!.TrySend(new { type = "heartbeat", instanceId = SocketClient.InstanceId, seq = 1, state = new { scene = "TestScene" } });
            using var http = new HttpClient { BaseAddress = new Uri($"http://127.0.0.1:{port}") };
            http.DefaultRequestHeaders.Accept.ParseAdd("application/json, text/event-stream");
            using var initResponse = await http.PostAsJsonAsync("/mcp", new { jsonrpc = "2.0", id = 1, method = "initialize", @params = new { protocolVersion = "2025-11-25", capabilities = new { }, clientInfo = new { name = "AmongLLM integration tests", version = "1" } } });
            initResponse.EnsureSuccessStatusCode();
            if (initResponse.Headers.TryGetValues("Mcp-Session-Id", out var sessions)) http.DefaultRequestHeaders.Add("Mcp-Session-Id", sessions.Single());
            using var init = ReadRpc(await initResponse.Content.ReadAsStringAsync());
            var capabilities = init.RootElement.GetProperty("result").GetProperty("capabilities");
            Assert.True(capabilities.TryGetProperty("tools", out _));
            var resourcesCapability = capabilities.GetProperty("resources");
            Assert.False(resourcesCapability.TryGetProperty("subscribe", out var subscribe) && subscribe.GetBoolean());
            Assert.False(resourcesCapability.TryGetProperty("listChanged", out var listChanged) && listChanged.GetBoolean());
            http.DefaultRequestHeaders.Add("MCP-Protocol-Version", init.RootElement.GetProperty("result").GetProperty("protocolVersion").GetString());
            using var ready = await http.PostAsJsonAsync("/mcp", new { jsonrpc = "2.0", method = "notifications/initialized" });
            ready.EnsureSuccessStatusCode();
            // Repeat discovery in the same session, as Codex does when refreshing an MCP connection.
            for (var discovery = 0; discovery < 2; discovery++)
            {
                foreach (var (method, property) in new[]
                {
                    ("resources/list", "resources"),
                    ("resources/templates/list", "resourceTemplates")
                })
                {
                    var requestId = $"{method}-{discovery}";
                    using var response = await http.PostAsJsonAsync("/mcp", new { jsonrpc = "2.0", id = requestId, method });
                    response.EnsureSuccessStatusCode();
                    using var rpc = ReadRpc(await response.Content.ReadAsStringAsync());
                    Assert.Equal(requestId, rpc.RootElement.GetProperty("id").GetString());
                    Assert.False(rpc.RootElement.TryGetProperty("error", out _));
                    var page = rpc.RootElement.GetProperty("result");
                    Assert.Empty(page.GetProperty(property).EnumerateArray());
                    Assert.False(page.TryGetProperty("nextCursor", out _));
                }
            }
            using var toolsResponse = await http.PostAsJsonAsync("/mcp", new { jsonrpc = "2.0", id = 2, method = "tools/list" });
            toolsResponse.EnsureSuccessStatusCode();
            using var tools = ReadRpc(await toolsResponse.Content.ReadAsStringAsync());
            var discoveredTools = tools.RootElement.GetProperty("result").GetProperty("tools").EnumerateArray().ToArray();
            string[] names = discoveredTools.Select(tool => tool.GetProperty("name").GetString()!).ToArray();
            Assert.Contains("send_rpc", names);
            Assert.Contains("send_hazel_message", names);
            Assert.Contains("read_game_logs", names);
            Assert.Contains("close_game", names);
            foreach (var name in new[] { "list_game_servers", "set_game_server", "host_online_game", "join_online_game",
                "host_local_game", "join_local_game", "get_room_status", "force_logout", "set_itch_token", "login_with_itch_token" })
                Assert.Contains(name, names);
            foreach (var name in new[] { "login_with_itch_token", "login_with_epic_token", "run_login_flow" })
            {
                var tool = Assert.Single(discoveredTools, tool => tool.GetProperty("name").GetString() == name);
                Assert.False(tool.GetProperty("inputSchema").GetProperty("properties").TryGetProperty("dateOfBirth", out _));
            }
            using var callResponse = await http.PostAsJsonAsync("/mcp", new { jsonrpc = "2.0", id = 3, method = "tools/call", @params = new { name = "send_rpc", arguments = new { instanceId = SocketClient.InstanceId, targetNetId = 1, callId = 2, sendOption = "Reliable", targetClientId = -1, fields = Array.Empty<object>() } } });
            callResponse.EnsureSuccessStatusCode();
            using var result = ReadRpc(await callResponse.Content.ReadAsStringAsync());
            Assert.False(result.RootElement.GetProperty("result").TryGetProperty("isError", out var isError) && isError.GetBoolean());
            var observed = await observedCommand.Task.WaitAsync(TimeSpan.FromSeconds(3));
            Assert.Equal("send_rpc", observed.GetProperty("operation").GetString());
            Assert.Equal(1u, observed.GetProperty("payload").GetProperty("targetNetId").GetUInt32());
            var roomTools = new (string Name, object Arguments)[]
            {
                ("list_game_servers", new { instanceId = SocketClient.InstanceId }),
                ("set_game_server", new { instanceId = SocketClient.InstanceId, serverIndex = 2 }),
                ("host_online_game", new { instanceId = SocketClient.InstanceId, serverIndex = 2 }),
                ("join_online_game", new { instanceId = SocketClient.InstanceId, gameCode = "ABCDEF", serverIndex = 2 }),
                ("host_local_game", new { instanceId = SocketClient.InstanceId }),
                ("join_local_game", new { instanceId = SocketClient.InstanceId, ip = "127.0.0.1", port = 25123 }),
                ("get_room_status", new { instanceId = SocketClient.InstanceId }),
                ("host_online_game", new { instanceId = SocketClient.InstanceId, serverUrl = "http://localhost:8000/matchmaking" }),
                ("join_online_game", new { instanceId = SocketClient.InstanceId, gameCode = "ABCDEF", serverUrl = "http://localhost:8000/matchmaking" })
            };
            foreach (var (name, arguments) in roomTools)
            {
                using var response = await http.PostAsJsonAsync("/mcp", new { jsonrpc = "2.0", id = name, method = "tools/call", @params = new { name, arguments } });
                response.EnsureSuccessStatusCode();
                using var rpc = ReadRpc(await response.Content.ReadAsStringAsync());
                Assert.False(rpc.RootElement.GetProperty("result").TryGetProperty("isError", out var roomError) && roomError.GetBoolean());
            }
            var dispatched = observedCommands.ToArray();
            Assert.Equal(roomTools.Select(tool => tool.Name), dispatched.Skip(1).Select(command => command.GetProperty("operation").GetString()));
            Assert.Equal("Normal", dispatched[3].GetProperty("payload").GetProperty("gameMode").GetString());
            Assert.Equal(2, dispatched[4].GetProperty("payload").GetProperty("serverIndex").GetInt32());
            Assert.Equal(22023, dispatched[5].GetProperty("payload").GetProperty("port").GetInt32());
            Assert.Equal("127.0.0.1", dispatched[6].GetProperty("payload").GetProperty("ip").GetString());
            Assert.Equal(25123, dispatched[6].GetProperty("payload").GetProperty("port").GetInt32());
            Assert.Equal(2, dispatched[3].GetProperty("payload").GetProperty("serverIndex").GetInt32());
            foreach (var command in dispatched.Skip(8))
                Assert.Equal("http://localhost:8000/matchmaking", command.GetProperty("payload").GetProperty("serverUrl").GetString());

            using var scriptResponse = await http.PostAsJsonAsync("/mcp", new { jsonrpc = "2.0", id = "script-error", method = "tools/call",
                @params = new { name = "execute_csharp", arguments = new { instanceId = SocketClient.InstanceId, code = "throw new Exception();" } } });
            scriptResponse.EnsureSuccessStatusCode();
            using var scriptRpc = ReadRpc(await scriptResponse.Content.ReadAsStringAsync());
            var scriptResult = scriptRpc.RootElement.GetProperty("result");
            Assert.True(scriptResult.GetProperty("isError").GetBoolean());
            Assert.Contains(scriptError, scriptResult.GetProperty("content")[0].GetProperty("text").GetString(), StringComparison.Ordinal);
        }
        finally
        {
            plugin.Stop();
            await plugin.Completion.WaitAsync(TimeSpan.FromSeconds(3));
            await app.StopAsync();
        }
    }

    private static JsonDocument ReadRpc(string text)
    {
        if (text.TrimStart().StartsWith('{')) return JsonDocument.Parse(text);
        string data = text.Split('\n').First(line => line.StartsWith("data:", StringComparison.Ordinal))[5..].Trim();
        return JsonDocument.Parse(data);
    }
}
