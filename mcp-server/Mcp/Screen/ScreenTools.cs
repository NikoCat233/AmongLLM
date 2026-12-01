using System.ComponentModel;
using System.Text.Json;
using AmongLLM.Server.Transport;
using ModelContextProtocol;
using ModelContextProtocol.Server;

namespace AmongLLM.Server.Mcp;

public sealed partial class GameTools
{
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
}
