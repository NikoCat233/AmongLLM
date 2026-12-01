using System.ComponentModel;
using System.Text.Json;
using AmongLLM.Server.Transport;
using ModelContextProtocol.Server;

namespace AmongLLM.Server.Mcp;

public sealed partial class GameTools
{
    [McpServerTool(Name = "list_instances", ReadOnly = true)]
    [Description("List connected and recently disconnected Among Us game instances registered with this local server.")]
    public static string ListInstances(GameInstanceRegistry registry) =>
        JsonSerializer.Serialize(registry.ListInstances(), Json);

    [McpServerTool(Name = "get_game_status", ReadOnly = true)]
    [Description("Return the latest structured status reported by a selected game instance.")]
    public static string GetGameStatus(
        [Description("Registered game instance GUID.")] string instanceId,
        GameInstanceRegistry registry) =>
        JsonSerializer.Serialize(registry.GetInstance(instanceId), Json);
}
