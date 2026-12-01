using Il2CppInterop.Runtime.Attributes;

namespace AmongLLM.GamePlugin;

public sealed partial class BridgeBehaviour
{
    private static List<IRegionInfo> GetIndexedRegions()
    {
        if (!DestroyableSingleton<ServerManager>.InstanceExists)
            throw new InvalidOperationException("ServerManager is not ready.");
        var available = DestroyableSingleton<ServerManager>.Instance.AvailableRegions;
        var regions = new List<IRegionInfo>();
        for (int i = 0; i < available.Length; i++)
            if (available[i] is { } region) regions.Add(region);
        var defaults = ServerManager.DefaultRegions;
        int DefaultIndex(IRegionInfo region)
        {
            for (int i = 0; i < defaults.Length; i++)
                if (string.Equals(defaults[i].Name, region.Name, StringComparison.OrdinalIgnoreCase)) return i;
            return defaults.Length;
        }
        return regions.OrderBy(DefaultIndex).ThenBy(region => region.Name, StringComparer.OrdinalIgnoreCase).ToList();
    }

    private static object DescribeRegion(IRegionInfo region, int serverIndex, bool selected)
    {
        var servers = region.Servers;
        var endpoints = new List<object>();
        for (int i = 0; i < servers.Length; i++)
        {
            var server = servers[i];
            if (server != null)
                endpoints.Add(new { name = server.Name, address = server.Ip, port = server.Port, useDtls = server.UseDtls });
        }
        return new { serverIndex, name = region.Name, targetServer = region.TargetServer,
            selected, servers = endpoints };
    }

    [HideFromIl2Cpp]
    private object ListGameServers()
    {
        var manager = DestroyableSingleton<ServerManager>.Instance;
        var regions = GetIndexedRegions();
        return new
        {
            selectedServerIndex = regions.FindIndex(region => string.Equals(region.Name, manager.CurrentRegion?.Name, StringComparison.OrdinalIgnoreCase)),
            servers = regions.Select((region, index) => DescribeRegion(region, index,
                string.Equals(region.Name, manager.CurrentRegion?.Name, StringComparison.OrdinalIgnoreCase))).ToArray()
        };
    }

    [HideFromIl2Cpp]
    private object SetGameServer(int serverIndex)
    {
        var regions = GetIndexedRegions();
        if (serverIndex < 0 || serverIndex >= regions.Count)
            throw new InvalidOperationException("serverIndex is not in the current server list; call list_game_servers again.");
        var manager = DestroyableSingleton<ServerManager>.Instance;
        manager.SetRegion(regions[serverIndex]);
        return DescribeRegion(manager.CurrentRegion, serverIndex, selected: true);
    }
}
