using System.Globalization;
using System.Reflection;
using System.Text.Json;
using Il2CppInterop.Runtime;
using Il2CppInterop.Runtime.Attributes;
using Il2CppInterop.Runtime.InteropTypes;
using InnerNet;
using UnityEngine;

namespace AmongLLM.GamePlugin;

public sealed partial class BridgeBehaviour
{
    [HideFromIl2Cpp]
    private object ListNetObjects()
    {
        AmongUsClient? client = AmongUsClient.Instance;
        bool isHost = client && client.AmHost;
        var items = SnapshotNetObjects()
            .Select(item => new { netId = item.NetId, type = item.GetIl2CppType().FullName, name = item.name, ownerId = item.OwnerId, owned = item.AmOwner, active = item.gameObject.activeInHierarchy, instanceId = item.GetInstanceID() })
            .OrderBy(item => item.netId).ToArray();
        return new { host = isHost, count = items.Length, objects = items };
    }

    [HideFromIl2Cpp]
    private object ReadNetObjectProperties(JsonElement payload)
    {
        InnerNetObject target = FindNetObject(GetUInt(payload, "netObjectId"));
        EnsureObjectAccess(target, write: false);
        JsonElement? memberNames = GetProperty(payload, "members");
        var metadata = target.GetType().GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .Where(property => property.GetIndexParameters().Length == 0)
            .Select(property => new { name = property.Name, type = property.PropertyType.FullName, readable = property.GetMethod?.IsPublic == true, writable = property.SetMethod?.IsPublic == true }).ToArray();
        if (memberNames is null || memberNames.Value.ValueKind == JsonValueKind.Null)
            return new { netId = target.NetId, type = target.GetType().FullName, members = metadata };
        if (memberNames.Value.ValueKind != JsonValueKind.Array || memberNames.Value.GetArrayLength() > 128)
            throw new InvalidOperationException("members must be an array of up to 128 property paths.");
        var values = new Dictionary<string, object?>();
        foreach (JsonElement item in memberNames.Value.EnumerateArray())
        {
            string path = item.GetString() ?? throw new InvalidOperationException("Member paths must be strings.");
            object? value = ResolveMemberValue(target, path);
            values[path] = DescribeValue(value, 0);
        }
        return new { netId = target.NetId, type = target.GetType().FullName, properties = values };
    }

    [HideFromIl2Cpp]
    private object WriteNetObjectProperty(JsonElement payload)
    {
        InnerNetObject target = FindNetObject(GetUInt(payload, "netObjectId"));
        EnsureObjectAccess(target, write: true);
        string path = GetString(payload, "member");
        JsonElement value = GetProperty(payload, "value") ?? throw new InvalidOperationException("value is required.");
        SetMemberValue(target, path, value);
        object? readBack = ResolveMemberValue(target, path);
        return new { netId = target.NetId, type = target.GetType().FullName, memberPath = path, value = DescribeValue(readBack, 0), host = AmongUsClient.Instance.AmHost };
    }

    private static InnerNetObject FindNetObject(uint netId)
    {
        AmongUsClient client = AmongUsClient.Instance;
        InnerNetObject? target = client ? client.FindObjectByNetId<InnerNetObject>(netId) : null;
        if (!target) throw new InvalidOperationException($"No room net object exists with netId {netId}.");
        string nativeName = target!.GetIl2CppType().FullName;
        Type? wrapperType = AppDomain.CurrentDomain.GetAssemblies().Select(assembly => assembly.GetType(nativeName, false)).FirstOrDefault(type => type != null && typeof(InnerNetObject).IsAssignableFrom(type));
        return wrapperType != null ? (InnerNetObject)(Activator.CreateInstance(wrapperType, target.Pointer) ?? target) : target;
    }

    private static void EnsureObjectAccess(InnerNetObject target, bool write)
    {
        AmongUsClient? client = AmongUsClient.Instance;
        if (!client || !client.AmConnected) throw new InvalidOperationException("A connected game client is required.");
        if (!write || client.AmHost || target.AmOwner) return;
        throw new InvalidOperationException("Only the room host may modify objects owned by others.");
    }

    private static InnerNetObject[] SnapshotNetObjects()
    {
        AmongUsClient client = AmongUsClient.Instance;
        if (!client || !client.AmConnected) throw new InvalidOperationException("A connected game client is required.");
        var collection = client.allObjects;
        IL2CPP.il2cpp_monitor_enter(collection.Pointer);
        try
        {
            var items = new List<InnerNetObject>();
            var list = collection.allObjects;
            for (int i = 0; i < list.Count; i++) if (list[i]) items.Add(list[i]);
            return items.ToArray();
        }
        finally { IL2CPP.il2cpp_monitor_exit(collection.Pointer); }
    }

    private static object? ResolveMemberValue(object root, string path) => PropertyPath.Read(root, path);

    private static void SetMemberValue(object root, string path, JsonElement value) => PropertyPath.Write(root, path, type => ConvertJsonValue(value, type));

    private static object? ConvertJsonValue(JsonElement value, Type targetType)
    {
        Type effective = Nullable.GetUnderlyingType(targetType) ?? targetType;
        if (value.ValueKind == JsonValueKind.Null) return null;
        if (effective.IsEnum) return Enum.Parse(effective, value.ValueKind == JsonValueKind.String ? value.GetString()! : value.GetInt32().ToString(CultureInfo.InvariantCulture), ignoreCase: true);
        if (effective == typeof(string)) return value.GetString();
        if (effective == typeof(bool)) return value.GetBoolean();
        if (effective == typeof(byte)) return checked((byte)value.GetInt32());
        if (effective == typeof(sbyte)) return checked((sbyte)value.GetInt32());
        if (effective == typeof(short)) return checked((short)value.GetInt32());
        if (effective == typeof(ushort)) return checked((ushort)value.GetInt32());
        if (effective == typeof(int)) return value.GetInt32();
        if (effective == typeof(uint)) return value.GetUInt32();
        if (effective == typeof(long)) return value.GetInt64();
        if (effective == typeof(ulong)) return value.GetUInt64();
        if (effective == typeof(float)) return value.GetSingle();
        if (effective == typeof(double)) return value.GetDouble();
        if (effective == typeof(Vector2)) return new Vector2(GetSingle(value, "x"), GetSingle(value, "y"));
        if (effective == typeof(Vector3)) return new Vector3(GetSingle(value, "x"), GetSingle(value, "y"), GetSingle(value, "z"));
        if (effective == typeof(Color)) return new Color(GetSingle(value, "r"), GetSingle(value, "g"), GetSingle(value, "b"), GetSingleOr(value, "a", 1f));
        throw new InvalidOperationException($"Writes to {effective.FullName} are not supported by the structured property writer.");
    }
}
