using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;

namespace AmongLLM.Server.Hosting;

internal static class LocalHttpService
{
    public static readonly int[] Ports = [26767, 26768];
    private static readonly TimeSpan StartupTimeout = TimeSpan.FromSeconds(10);

    public static async Task<Uri> FindOrStartAsync(HttpClient http)
    {
        if (await FindAsync(http) is { } endpoint)
            return endpoint;

        // A named mutex coordinates cold starts from independent stdio processes.
        // Wait and release on the same thread, including across async health probes.
        return await Task.Run(() =>
        {
            using var mutex = new Mutex(false, "AmongLLM.HttpStartup");
            try
            {
                if (!mutex.WaitOne(StartupTimeout))
                    throw new TimeoutException("Timed out waiting for another AmongLLM HTTP startup.");
            }
            catch (AbandonedMutexException)
            {
                // The abandoned mutex is now owned by this thread.
            }

            try { return StartIfNeededAsync(http).GetAwaiter().GetResult(); }
            finally { mutex.ReleaseMutex(); }
        });
    }

    private static async Task<Uri> StartIfNeededAsync(HttpClient http)
    {
        if (await FindAsync(http) is { } existing)
            return existing;

        using var server = StartServer();
        var elapsed = Stopwatch.StartNew();
        while (elapsed.Elapsed < StartupTimeout)
        {
            if (await FindAsync(http) is { } endpoint)
                return endpoint;
            if (server.HasExited)
                throw new InvalidOperationException($"HTTP server exited with code {server.ExitCode}. Check ports {string.Join(", ", Ports)}.");
            await Task.Delay(100);
        }

        throw new TimeoutException($"HTTP server did not become ready on ports {string.Join(", ", Ports)}.");
    }

    private static async Task<Uri?> FindAsync(HttpClient http)
    {
        foreach (int port in Ports)
        {
            var address = new Uri($"http://127.0.0.1:{port}");
            using var timeout = new CancellationTokenSource(TimeSpan.FromMilliseconds(500));
            try
            {
                var health = await http.GetFromJsonAsync<Health>(new Uri(address, "/healthz"), timeout.Token);
                if (health is { Service: ServiceIdentity.Name, ProtocolVersion: ServiceIdentity.ProtocolVersion } &&
                    health.Port == port && Guid.TryParse(health.ServerId, out _))
                    return new Uri(address, "/mcp");
            }
            catch (Exception error) when (error is HttpRequestException or JsonException or OperationCanceledException)
            {
                // The port is unavailable or belongs to another local service.
            }
        }

        return null;
    }

    private static Process StartServer()
    {
        string executable = Environment.ProcessPath ?? throw new InvalidOperationException("Cannot find the current server executable.");
        var start = new ProcessStartInfo(executable)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            WorkingDirectory = AppContext.BaseDirectory,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        if (string.Equals(Path.GetFileNameWithoutExtension(executable), "dotnet", StringComparison.OrdinalIgnoreCase))
            start.ArgumentList.Add(Path.Combine(AppContext.BaseDirectory, "mcp-server.dll"));

        if (OperatingSystem.IsWindows())
        {
            // Process.Start can inherit other handles in addition to the daemon's redirected pipes.
            // Keep the MCP client's pipes private so they reach EOF when this relay exits.
            const int standardInput = -10;
            const int standardOutput = -11;
            const int standardError = -12;
            const uint inheritHandle = 1;
            foreach (int stream in new[] { standardInput, standardOutput, standardError })
            {
                nint handle = GetStdHandle(stream);
                if (handle != 0 && handle != -1 && !SetHandleInformation(handle, inheritHandle, 0))
                    throw new Win32Exception(Marshal.GetLastPInvokeError());
            }
        }

        var server = Process.Start(start) ?? throw new InvalidOperationException("Cannot start the AmongLLM HTTP server.");
        server.StandardInput.Close();
        server.StandardOutput.Close();
        server.StandardError.Close();
        return server;
    }

    [DllImport("kernel32.dll")]
    private static extern nint GetStdHandle(int standardHandle);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetHandleInformation(nint handle, uint mask, uint flags);

    private sealed record Health(string? Service, string? ServerId, int ProtocolVersion, int Port);
}
