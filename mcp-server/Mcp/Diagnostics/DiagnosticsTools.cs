using System.ComponentModel;
using System.Text.Json;
using AmongLLM.Server.Transport;
using ModelContextProtocol;
using ModelContextProtocol.Server;

namespace AmongLLM.Server.Mcp;

public sealed partial class GameTools
{
    [McpServerTool(Name = "list_loaded_mods", ReadOnly = true)]
    [Description("List mods loaded by BepInEx, including plugin ID, display name, version, and assembly path when available.")]
    public static async Task<string> ListLoadedMods(
        [Description("Registered game instance GUID.")] string instanceId,
        GameInstanceRegistry registry,
        CancellationToken cancellationToken) =>
        JsonSerializer.Serialize(await Dispatch(registry, instanceId, "list_loaded_mods", new { }, LongTimeout, null, cancellationToken), Json);

    [McpServerTool(Name = "read_game_logs", ReadOnly = true)]
    [Description("Read Unity and BepInEx logs. Use afterSequence for incremental reads.")]
    public static async Task<string> ReadGameLogs(
        [Description("Registered game instance GUID.")] string instanceId,
        GameInstanceRegistry registry,
        CancellationToken cancellationToken,
        [Description("Return entries after this sequence number; defaults to 0.")] long afterSequence = 0,
        [Description("Maximum entries to return, from 1 to 1000; defaults to 200.")] int limit = 200,
        [Description("Optional source filters, such as Unity or a BepInEx plugin source.")] string[]? sources = null,
        [Description("Optional log-level filters.")] string[]? levels = null,
        [Description("Case-insensitive substring matched against source, level, message, or stack trace before applying limit.")] string? filter = null)
    {
        if (afterSequence < 0 || afterSequence == long.MaxValue)
            throw new McpException("afterSequence must be between 0 and 9223372036854775806.");
        if (limit is < 1 or > 1000)
            throw new McpException("limit must be between 1 and 1000.");

        var payload = new Dictionary<string, object?>
        {
            ["afterSequence"] = afterSequence,
            ["limit"] = limit
        };
        if (sources is not null)
            payload["sources"] = sources;
        if (levels is not null)
            payload["levels"] = levels;
        if (filter is not null)
            payload["filter"] = filter;
        return JsonSerializer.Serialize(await Dispatch(registry, instanceId, "read_game_logs", payload, DefaultTimeout, null, cancellationToken), Json);
    }
}
