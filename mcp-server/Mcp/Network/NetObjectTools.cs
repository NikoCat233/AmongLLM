using System.ComponentModel;
using System.Text.Json;
using AmongLLM.Server.Transport;
using ModelContextProtocol;
using ModelContextProtocol.Server;

namespace AmongLLM.Server.Mcp;

public sealed partial class GameTools
{
    [McpServerTool(Name = "snap_to", Destructive = true)]
    [Description("Send a SnapTo operation for a player object. A room host may target any player; non-host behavior is validated by the plugin.")]
    public static async Task<string> SnapTo(
        [Description("Registered game instance GUID.")] string instanceId,
        [Description("Network object ID of the player to move.")] uint netObjectId,
        [Description("X map coordinate.")] float x,
        [Description("Y map coordinate.")] float y,
        GameInstanceRegistry registry,
        CancellationToken cancellationToken)
    {
        if (!float.IsFinite(x) || !float.IsFinite(y) || Math.Abs(x) > 1000 || Math.Abs(y) > 1000)
            throw new McpException("Coordinates must be finite and within the supported range.");
        return JsonSerializer.Serialize(await Dispatch(registry, instanceId, "snap_to", new { netObjectId, x, y }, DefaultTimeout, null, cancellationToken), Json);
    }

    [McpServerTool(Name = "list_net_objects", ReadOnly = true)]
    [Description("Enumerate network objects in the selected room with their network IDs and runtime types.")]
    public static async Task<string> ListNetObjects(
        [Description("Registered game instance GUID.")] string instanceId,
        GameInstanceRegistry registry,
        CancellationToken cancellationToken) =>
        JsonSerializer.Serialize(await Dispatch(registry, instanceId, "list_net_objects", new { }, LongTimeout, null, cancellationToken), Json);

    [McpServerTool(Name = "read_net_object_properties", ReadOnly = true)]
    [Description("Read selected members from one network object by network ID.")]
    public static async Task<string> ReadNetObjectProperties(
        [Description("Registered game instance GUID.")] string instanceId,
        [Description("Network object ID.")] uint netObjectId,
        [Description("Optional member paths to read; omit to return readable members.")] string[]? members,
        GameInstanceRegistry registry,
        CancellationToken cancellationToken) =>
        JsonSerializer.Serialize(await Dispatch(registry, instanceId, "read_net_object_properties", new { netObjectId, members }, LongTimeout, null, cancellationToken), Json);

    [McpServerTool(Name = "write_net_object_property", Destructive = true)]
    [Description("Write a member on a network object. Room-host permission and member/type validation are enforced by the plugin.")]
    public static async Task<string> WriteNetObjectProperty(
        [Description("Registered game instance GUID.")] string instanceId,
        [Description("Network object ID.")] uint netObjectId,
        [Description("Member path to write.")] string member,
        [Description("JSON value to assign.")] JsonElement value,
        GameInstanceRegistry registry,
        CancellationToken cancellationToken) =>
        JsonSerializer.Serialize(await Dispatch(registry, instanceId, "write_net_object_property", new { netObjectId, member, value }, LongTimeout, null, cancellationToken), Json);
}
