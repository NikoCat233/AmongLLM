using System.Text.Json;
using Il2CppInterop.Runtime.Attributes;
using UnityEngine;
using UObject = UnityEngine.Object;

namespace AmongLLM.GamePlugin;

public sealed partial class BridgeBehaviour
{
    [HideFromIl2Cpp]
    private object SnapTo(JsonElement payload)
    {
        AmongUsClient client = AmongUsClient.Instance;
        if (!client || !client.AmConnected) throw new InvalidOperationException("A connected game client is required.");
        PlayerControl[] players = UObject.FindObjectsOfType<PlayerControl>().Where(player => player).ToArray();
        PlayerControl? target = null;
        if (payload.TryGetProperty("netObjectId", out JsonElement objectId))
            target = players.FirstOrDefault(player => player.NetId == objectId.GetUInt32());
        else if (payload.TryGetProperty("playerId", out JsonElement playerId))
            target = players.FirstOrDefault(player => player.PlayerId == playerId.GetByte());
        else if (payload.TryGetProperty("netId", out JsonElement netId))
            target = players.FirstOrDefault(player => player.NetId == netId.GetUInt32());
        else
            throw new InvalidOperationException("Specify playerId or netId.");
        if (!target) throw new InvalidOperationException("The requested player is not present in the current room.");
        if (!client.AmHost && target != PlayerControl.LocalPlayer) throw new InvalidOperationException("Only the room host may snap another player's transform.");
        JsonElement position = GetProperty(payload, "position") ?? payload;
        float x = GetSingle(position, "x");
        float y = GetSingle(position, "y");
        if (!float.IsFinite(x) || !float.IsFinite(y) || Math.Abs(x) > 1000 || Math.Abs(y) > 1000)
            throw new InvalidOperationException("Position must be finite and within +/-1000 game units.");
        if (!target!.NetTransform) throw new InvalidOperationException("The requested player has no network transform.");
        target.NetTransform.RpcSnapTo(new Vector2(x, y));
        return new { accepted = true, playerId = target.PlayerId, netId = target.NetId, x, y, host = client.AmHost };
    }
}
