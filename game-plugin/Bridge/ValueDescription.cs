using System.Globalization;
using InnerNet;
using UnityEngine;
using UObject = UnityEngine.Object;

namespace AmongLLM.GamePlugin;

public sealed partial class BridgeBehaviour
{
    private static object? DescribeValue(object? value, int depth)
    {
        if (value == null) return null;
        if (depth > 4) return new { type = value.GetType().FullName, truncated = true };
        if (value is string || value.GetType().IsPrimitive || value is decimal) return value;
        if (value.GetType().IsEnum) return new { type = value.GetType().FullName, name = value.ToString(), value = Convert.ToInt64(value, CultureInfo.InvariantCulture) };
        if (value is Vector2 v2) return new { x = v2.x, y = v2.y };
        if (value is Vector3 v3) return new { x = v3.x, y = v3.y, z = v3.z };
        if (value is Color color) return new { r = color.r, g = color.g, b = color.b, a = color.a };
        if (value is InnerNetObject netObject) return new { type = value.GetType().FullName, netId = netObject.NetId, name = netObject.name };
        if (value is UObject unityObject) return unityObject ? new { type = value.GetType().FullName, name = unityObject.name, instanceId = unityObject.GetInstanceID() } : null;
        if (value is System.Collections.IEnumerable enumerable)
        {
            var items = new List<object?>();
            foreach (object? item in enumerable)
            {
                if (items.Count >= 64) { items.Add(new { truncated = true }); break; }
                items.Add(DescribeValue(item, depth + 1));
            }
            return items;
        }
        return new { type = value.GetType().FullName, value = value.ToString() };
    }
}
