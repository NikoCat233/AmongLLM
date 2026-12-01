using System.ComponentModel;
using System.Text.Json;
using AmongLLM.Server.Transport;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace AmongLLM.Server.Mcp;

public sealed partial class GameTools
{
    [McpServerTool(Name = "execute_csharp", Destructive = true, OpenWorld = true)]
    [Description("Execute a C# fragment inside the selected game process. This is privileged in-process code execution and may read credentials or freeze or crash the game.")]
    public static async Task<CallToolResult> ExecuteCSharp(
        [Description("Registered game instance GUID.")] string instanceId,
        [Description("C# fragment to execute in the game process.")] string code,
        GameInstanceRegistry registry,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(code) || code.Length > 32_000)
            throw new McpException("code must contain 1 to 32000 characters.");
        try
        {
            var result = await Dispatch(registry, instanceId, "execute_csharp", new { code }, LongTimeout, null, cancellationToken);
            return new CallToolResult { Content = [new TextContentBlock { Text = JsonSerializer.Serialize(result, Json) }] };
        }
        catch (McpException error)
        {
            // Let MCP return arbitrary script exceptions without the SDK logging them.
            return new CallToolResult { IsError = true, Content = [new TextContentBlock { Text = error.Message }] };
        }
    }
}
