using System.ComponentModel;
using System.Diagnostics;
using System.Text.Json;
using AmongLLM.Server.Transport;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace AmongLLM.Server.Mcp;

public sealed partial class GameTools
{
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
