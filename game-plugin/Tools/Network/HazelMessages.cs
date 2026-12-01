using System.Text.Json;
using Hazel;
using Il2CppInterop.Runtime.Attributes;
using InnerNet;
using UnityEngine;

namespace AmongLLM.GamePlugin;

public sealed partial class BridgeBehaviour
{
    private const int MaxFieldCount = 128;

    [HideFromIl2Cpp]
    private object SendHazelMessage(JsonElement payload)
    {
        string mode = GetStringOr(payload, "mode", "raw");
        if (mode == "rpc") return SendRpc(payload);
        if (mode != "raw") throw new InvalidOperationException("mode must be raw or rpc.");
        AmongUsClient client = AmongUsClient.Instance;
        if (!client || !client.AmConnected) throw new InvalidOperationException("A connected game client is required.");
        JsonElement fields = GetProperty(payload, "fields") ?? throw new InvalidOperationException("fields is required.");
        MessageWriter writer = MessageWriter.Get(ParseSendOption(payload));
        try
        {
            WriteHazelFields(writer, fields);
            if (writer.Length > 60_000) throw new InvalidOperationException("Hazel message exceeds 60000 bytes.");
            if (client.connection == null) throw new InvalidOperationException("The game client has no transport connection.");
            SendErrors error = client.connection.Send(writer);
            if (error != SendErrors.None) throw new IOException($"Hazel transport rejected the message: {error}.");
            return new { submitted = true, mode, bytes = writer.Length, sendError = error.ToString() };
        }
        finally { writer.Recycle(); }
    }

    private static SendOption ParseSendOption(JsonElement payload) => GetStringOr(payload, "sendOption", "Reliable") switch
    {
        "Reliable" => SendOption.Reliable,
        "Unreliable" => SendOption.None,
        _ => throw new InvalidOperationException("sendOption must be Reliable or Unreliable.")
    };

    [HideFromIl2Cpp]
    private object SendRpc(JsonElement payload)
    {
        AmongUsClient client = AmongUsClient.Instance;
        if (!client || !client.AmConnected) throw new InvalidOperationException("A connected game client is required.");
        uint netId = GetUInt(payload, "targetNetId");
        byte callId = checked((byte)GetInt(payload, "callId"));
        int targetClientId = GetIntOr(payload, "targetClientId", -1);
        SendOption option = ParseSendOption(payload);
        InnerNetObject? target = client.FindObjectByNetId<InnerNetObject>(netId);
        if (!target) throw new InvalidOperationException($"No room net object exists with netId {netId}.");
        if (!client.AmHost && !target!.AmOwner) throw new InvalidOperationException("Non-host clients can send RPCs only for objects they own.");
        JsonElement fields = GetProperty(payload, "fields") ?? throw new InvalidOperationException("fields is required.");
        if (fields.ValueKind != JsonValueKind.Array || fields.GetArrayLength() > MaxFieldCount) throw new InvalidOperationException("fields must be an array with at most 128 entries.");

        MessageWriter writer = client.StartRpcImmediately(netId, callId, option, targetClientId);
        bool sent = false;
        try
        {
            WriteHazelFields(writer, fields);
            if (writer.Length > 60_000) throw new InvalidOperationException("Hazel message exceeds 60000 bytes.");
            client.FinishRpcImmediately(writer);
            sent = true;
        }
        finally
        {
            if (!sent) writer.Recycle();
        }
        return new { submitted = true, netId, callId, targetClientId, fieldCount = fields.GetArrayLength(), transportAcknowledgement = false };
    }

    private static void WriteHazelFields(MessageWriter writer, JsonElement fields)
    {
        if (fields.ValueKind != JsonValueKind.Array || fields.GetArrayLength() > MaxFieldCount) throw new InvalidOperationException("fields must contain at most 128 entries.");
        int depth = 0;
        foreach (JsonElement field in fields.EnumerateArray())
        {
            string type = GetString(field, "type");
            if (type == "start")
            {
                if (++depth > 16) throw new InvalidOperationException("Hazel nesting exceeds 16 tags.");
                writer.StartMessage(checked((byte)GetInt(field, "tag")));
            }
            else if (type == "end")
            {
                if (--depth < 0) throw new InvalidOperationException("Hazel end tag has no matching start.");
                writer.EndMessage();
            }
            else WriteHazelField(writer, field);
            if (writer.Length > 60_000) throw new InvalidOperationException("Hazel message exceeds 60000 bytes.");
        }
        if (depth != 0) throw new InvalidOperationException("Hazel message contains unclosed tags.");
    }

    private static void WriteHazelField(MessageWriter writer, JsonElement field)
    {
        string type = GetString(field, "type");
        JsonElement value = GetProperty(field, "value") ?? throw new InvalidOperationException("Each Hazel field requires a value.");
        switch (type)
        {
            case "bool": writer.Write(value.GetBoolean()); break;
            case "byte": writer.Write(checked((byte)value.GetInt32())); break;
            case "sbyte": writer.Write(checked((sbyte)value.GetInt32())); break;
            case "int16": writer.Write(unchecked((ushort)checked((short)value.GetInt32()))); break;
            case "uint16": writer.Write(checked((ushort)value.GetInt32())); break;
            case "int32": writer.Write(value.GetInt32()); break;
            case "uint32": writer.Write(value.GetUInt32()); break;
            case "int64": writer.Write(unchecked((ulong)value.GetInt64())); break;
            case "uint64": writer.Write(value.GetUInt64()); break;
            case "packedInt32": writer.WritePacked(value.GetInt32()); break;
            case "packedUInt32": writer.WritePacked(value.GetUInt32()); break;
            case "float":
                float number = value.GetSingle();
                if (!float.IsFinite(number)) throw new InvalidOperationException("Hazel float values must be finite.");
                writer.Write(number);
                break;
            case "string":
                string text = value.GetString() ?? "";
                if (text.Length > MaxStringLength) throw new InvalidOperationException("Hazel string exceeds the configured limit.");
                writer.Write(text);
                break;
            case "vector2":
                float x = GetSingle(value, "x");
                float y = GetSingle(value, "y");
                if (!float.IsFinite(x) || !float.IsFinite(y)) throw new InvalidOperationException("Vector2 values must be finite.");
                NetHelpers.WriteVector2(new Vector2(x, y), writer);
                break;
            case "bytes":
                byte[] bytes = Convert.FromBase64String(value.GetString() ?? "");
                if (bytes.Length > 65536) throw new InvalidOperationException("Hazel byte field exceeds 65536 bytes.");
                foreach (byte b in bytes) writer.Write(b);
                break;
            default: throw new InvalidOperationException($"Unsupported Hazel field type '{type}'.");
        }
    }
}
