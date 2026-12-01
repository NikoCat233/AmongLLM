using BepInEx.Unity.IL2CPP;
using Il2CppInterop.Runtime.Attributes;

namespace AmongLLM.GamePlugin;

public sealed partial class BridgeBehaviour
{
    [HideFromIl2Cpp]
    private object ListLoadedMods()
    {
        var plugins = IL2CPPChainloader.Instance.Plugins.Values.Select(info => new
        {
            guid = info.Metadata.GUID,
            name = info.Metadata.Name,
            version = info.Metadata.Version.ToString(),
            location = Path.GetFileName(info.Location)
        }).OrderBy(info => info.guid, StringComparer.OrdinalIgnoreCase).ToArray();
        return new { count = plugins.Length, plugins };
    }
}
