using System.ComponentModel;
using System.Text.Json;
using AmongLLM.Server.Transport;
using ModelContextProtocol;
using ModelContextProtocol.Server;

namespace AmongLLM.Server.Mcp;

public sealed partial class GameTools
{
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
}
