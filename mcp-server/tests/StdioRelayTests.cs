using System.IO.Pipelines;
using System.Net;
using AmongLLM.Server.Mcp;
using AmongLLM.Server.Transport;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace AmongLLM.Server.Tests;

public sealed class StdioRelayTests
{
    [Fact]
    public async Task LegacyAndCurrentSessionsShareHttpServerAndCloseIndependently()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var canceled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var cancellationProbe = McpServerTool.Create(async (CancellationToken token) =>
        {
            started.TrySetResult();
            try { await Task.Delay(Timeout.InfiniteTimeSpan, token); }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                canceled.TrySetResult();
                throw;
            }
        }, new() { Name = "wait_for_cancellation" });
        var builder = WebApplication.CreateBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(options => options.Listen(IPAddress.Loopback, 0));
        builder.Services.AddSingleton<GameInstanceRegistry>();
        builder.Services.AddMcpServer().WithHttpTransport().WithTools<GameTools>()
            .WithTools([cancellationProbe]).WithEmptyResourceDiscovery();
        await using var app = builder.Build();
        app.MapMcp("/mcp");
        await app.StartAsync(timeout.Token);
        var addresses = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!;
        var endpoint = new Uri(new Uri(addresses.Addresses.Single()), "/mcp");
        using var http = new HttpClient(new SocketsHttpHandler { UseProxy = false });

        await Task.WhenAll(
            CheckSessionAsync(endpoint, http, "2025-11-25", timeout.Token),
            CheckSessionAsync(endpoint, http, "2026-07-28", timeout.Token),
            CheckActiveShutdownAsync(endpoint, http, started.Task, canceled.Task, timeout.Token));
        await app.StopAsync(timeout.Token);
    }

    private static async Task CheckSessionAsync(Uri endpoint, HttpClient http, string version, CancellationToken cancellationToken)
    {
        var requests = new Pipe();
        var responses = new Pipe();
        await using var stdio = new StreamServerTransport(requests.Reader.AsStream(), responses.Writer.AsStream());
        var relay = StdioRelay.RunSessionAsync(endpoint, http, stdio);
        var transport = new StreamClientTransport(requests.Writer.AsStream(), responses.Reader.AsStream());
        await using (var client = await McpClient.CreateAsync(transport, new McpClientOptions { ProtocolVersion = version },
            cancellationToken: cancellationToken))
        {
            Assert.Equal(version, client.NegotiatedProtocolVersion);
            Assert.Contains(await client.ListToolsAsync(cancellationToken: cancellationToken), tool => tool.Name == "list_instances");
            Assert.Empty(await client.ListResourcesAsync(cancellationToken: cancellationToken));
            Assert.Empty(await client.ListResourceTemplatesAsync(cancellationToken: cancellationToken));
            var result = await client.CallToolAsync("list_instances", cancellationToken: cancellationToken);
            Assert.NotEqual(true, result.IsError);
            Assert.Equal("[]", Assert.IsType<TextContentBlock>(Assert.Single(result.Content)).Text);
        }

        await requests.Writer.CompleteAsync();
        await relay.WaitAsync(cancellationToken);
    }

    private static async Task CheckActiveShutdownAsync(Uri endpoint, HttpClient http, Task started, Task canceled,
        CancellationToken cancellationToken)
    {
        var requests = new Pipe();
        var responses = new Pipe();
        await using var stdio = new StreamServerTransport(requests.Reader.AsStream(), responses.Writer.AsStream());
        var relay = StdioRelay.RunSessionAsync(endpoint, http, stdio);
        var transport = new StreamClientTransport(requests.Writer.AsStream(), responses.Reader.AsStream());
        Task<CallToolResult> call;
        await using (var client = await McpClient.CreateAsync(transport, cancellationToken: cancellationToken))
        {
            call = client.CallToolAsync("wait_for_cancellation", cancellationToken: cancellationToken).AsTask();
            await started.WaitAsync(cancellationToken);
            await requests.Writer.CompleteAsync();
            await canceled.WaitAsync(cancellationToken);
            await relay.WaitAsync(cancellationToken);
        }

        var error = await Record.ExceptionAsync(() => call);
        Assert.True(error is OperationCanceledException or ClientTransportClosedException, error?.Message);
    }
}
