using System.ComponentModel;
using System.Text.Json;
using AmongLLM.Server.Transport;
using ModelContextProtocol;
using ModelContextProtocol.Server;

namespace AmongLLM.Server.Mcp;

public sealed partial class GameTools
{
    [McpServerTool(Name = "send_rpc", Destructive = true)]
    [Description("Send a typed RPC through StartRpcImmediately/FinishRpcImmediately. fields is ordered; supported types include bool, byte, sbyte, int16, uint16, int32, uint32, packedInt32, packedUInt32, float, string, vector2, and base64 bytes.")]
    public static async Task<string> SendRpc(
        [Description("Registered game instance GUID.")] string instanceId,
        [Description("Target network object ID.")] uint targetNetId,
        [Description("RPC call ID (0 through 255).")] byte callId,
        [Description("Reliable or Unreliable.")] string sendOption,
        [Description("Ordered list of typed writer fields.")] JsonElement fields,
        GameInstanceRegistry registry,
        CancellationToken cancellationToken,
        [Description("Optional target client ID. Omit or use -1 to broadcast.")] int targetClientId = -1)
    {
        ValidateRpcEnvelope(targetNetId, callId, sendOption, fields);
        var payload = new { targetNetId, callId, sendOption, targetClientId, fields };
        return JsonSerializer.Serialize(await Dispatch(registry, instanceId, "send_rpc", payload, DefaultTimeout, null, cancellationToken), Json);
    }

    [McpServerTool(Name = "send_hazel_message", Destructive = true)]
    [Description("Send a structured Hazel message. message.mode is 'rpc' with targetNetId/callId, or 'raw' with complete writer fields including balanced start/end tags and the gameId int32 field when required by the target protocol. Fields are ordered typed values; bytes use base64.")]
    public static async Task<string> SendHazelMessage(
        [Description("Registered game instance GUID.")] string instanceId,
        [Description("Complete Hazel envelope: {mode:'rpc',targetNetId,callId,sendOption,targetClientId?,fields:[...]} or {mode:'raw',sendOption,fields:[...]}.") ] JsonElement message,
        GameInstanceRegistry registry,
        CancellationToken cancellationToken)
    {
        ValidateHazelEnvelope(message);
        return JsonSerializer.Serialize(await Dispatch(registry, instanceId, "send_hazel_message", message.Clone(), DefaultTimeout, null, cancellationToken), Json);
    }

    private static void ValidateHazelEnvelope(JsonElement message)
    {
        if (message.ValueKind != JsonValueKind.Object)
            throw new McpException("message must be a Hazel envelope object.");
        var mode = ReadString(message, "mode");
        var sendOption = ReadString(message, "sendOption");
        if (mode is not ("rpc" or "raw"))
            throw new McpException("message.mode must be rpc or raw.");
        if (sendOption is not ("Reliable" or "Unreliable"))
            throw new McpException("message.sendOption must be Reliable or Unreliable.");

        if (mode == "rpc")
        {
            if (!message.TryGetProperty("targetNetId", out var netId) || !netId.TryGetUInt32(out _) ||
                !message.TryGetProperty("callId", out var callId) || !callId.TryGetByte(out _))
                throw new McpException("An rpc envelope requires uint targetNetId and byte callId.");
            if (message.TryGetProperty("targetClientId", out var targetClientId) && !targetClientId.TryGetInt32(out _))
                throw new McpException("targetClientId must be an int32.");
        }

        ValidateHazelFields(message, mode);
    }

    private static void ValidateRpcEnvelope(uint targetNetId, byte callId, string sendOption, JsonElement fields)
    {
        if (sendOption is not ("Reliable" or "Unreliable"))
            throw new McpException("sendOption must be Reliable or Unreliable.");
        var envelope = JsonSerializer.SerializeToElement(new { mode = "rpc", targetNetId, callId, sendOption, fields }, Json);
        ValidateHazelFields(envelope, "rpc");
    }

    private static void ValidateHazelFields(JsonElement envelope, string mode)
    {
        if (!envelope.TryGetProperty("fields", out var fields) || fields.ValueKind != JsonValueKind.Array || fields.GetArrayLength() > 128)
            throw new McpException("fields must be an array with no more than 128 entries.");

        var depth = 0;
        foreach (var field in fields.EnumerateArray())
        {
            if (field.ValueKind != JsonValueKind.Object || !field.TryGetProperty("type", out var typeValue) || typeValue.ValueKind != JsonValueKind.String)
                throw new McpException("Each field must be an object with a string type.");
            var type = typeValue.GetString();
            if (type == "start")
            {
                if (mode != "raw" || !field.TryGetProperty("tag", out var tag) || !tag.TryGetByte(out _))
                    throw new McpException("A start field is only valid in raw mode and requires a byte tag.");
                if (++depth > 16)
                    throw new McpException("Raw Hazel start/end nesting cannot exceed 16 levels.");
                continue;
            }
            if (type == "end")
            {
                if (mode != "raw" || --depth < 0)
                    throw new McpException("Raw Hazel end fields must match an earlier start field.");
                continue;
            }

            if (!field.TryGetProperty("value", out var value))
                throw new McpException($"Hazel field '{type}' requires a value.");
            var valid = type switch
            {
                "bool" => value.ValueKind is JsonValueKind.True or JsonValueKind.False,
                "byte" => InRange(value, byte.MinValue, byte.MaxValue),
                "sbyte" => InRange(value, sbyte.MinValue, sbyte.MaxValue),
                "int16" => InRange(value, short.MinValue, short.MaxValue),
                "uint16" => InRange(value, ushort.MinValue, ushort.MaxValue),
                "int32" or "packedInt32" => value.TryGetInt32(out _),
                "uint32" or "packedUInt32" => value.TryGetUInt32(out _),
                "float" => value.TryGetSingle(out var number) && float.IsFinite(number),
                "string" => value.ValueKind == JsonValueKind.String && (value.GetString()?.Length ?? 0) <= 8192,
                "vector2" => IsVector2(value),
                "bytes" => IsByteArray(value),
                _ => false
            };
            if (!valid)
                throw new McpException($"Hazel field '{type}' has an unsupported type or invalid value.");
        }
        if (depth != 0)
            throw new McpException("Raw Hazel start/end fields must be balanced.");
    }

    private static bool InRange(JsonElement value, long minimum, long maximum) =>
        value.TryGetInt64(out var number) && number >= minimum && number <= maximum;

    private static bool IsVector2(JsonElement value) =>
        value.ValueKind == JsonValueKind.Object &&
        value.TryGetProperty("x", out var x) && x.TryGetSingle(out var xValue) && float.IsFinite(xValue) &&
        value.TryGetProperty("y", out var y) && y.TryGetSingle(out var yValue) && float.IsFinite(yValue);

    private static bool IsByteArray(JsonElement value)
    {
        if (value.ValueKind != JsonValueKind.String)
            return false;
        try { return Convert.FromBase64String(value.GetString() ?? "").Length <= 65_536; }
        catch (FormatException) { return false; }
    }
}
