using AmongUs.GameOptions;
using Il2CppInterop.Runtime;
using Il2CppInterop.Runtime.Attributes;
using Il2CppInterop.Runtime.InteropTypes;
using InnerNet;

namespace AmongLLM.GamePlugin;

public sealed partial class BridgeBehaviour
{
    [HideFromIl2Cpp]
    private object GetRoomStatus()
    {
        var client = AmongUsClient.Instance;
        if (!client || !client.AmConnected)
            throw new InvalidOperationException("A connected room is required.");
        var gameData = GameData.Instance;
        var players = new List<object>();
        if (gameData)
        {
            var roleWhenAliveField = IL2CPP.GetIl2CppField(
                Il2CppClassPointerStore<NetworkedPlayerInfo>.NativeClassPtr,
                nameof(NetworkedPlayerInfo.RoleWhenAlive));
            if (roleWhenAliveField == IntPtr.Zero)
                throw new InvalidOperationException("RoleWhenAlive field was not found.");
            var allPlayers = gameData.AllPlayers;
            var infos = new List<NetworkedPlayerInfo>();
            for (int i = 0; i < allPlayers.Count; i++)
                if (allPlayers[i]) infos.Add(allPlayers[i]);
            foreach (var info in infos.OrderBy(info => info.ClientId).ThenBy(info => info.PlayerId))
            {
                var control = info.Object;
                var clientData = client.GetClient(info.ClientId);
                var boxedRoleWhenAlive = IL2CPP.il2cpp_field_get_value_object(roleWhenAliveField, info.Pointer);
                string? roleWhenAlive = boxedRoleWhenAlive == IntPtr.Zero ? null
                    : new Il2CppObjectBase(boxedRoleWhenAlive).Unbox<RoleTypes>().ToString();
                var outfits = new List<object>();
                string? defaultName = null;
                foreach (PlayerOutfitType outfitType in Enum.GetValues<PlayerOutfitType>())
                {
                    if (!info.Outfits.TryGetValue(outfitType, out var outfit) || outfit == null) continue;
                    if (outfitType == PlayerOutfitType.Default) defaultName = outfit.PlayerName;
                    outfits.Add(new { type = outfitType.ToString(), playerName = outfit.PlayerName,
                        colorId = outfit.ColorId, hatId = outfit.HatId, petId = outfit.PetId,
                        skinId = outfit.SkinId, visorId = outfit.VisorId, namePlateId = outfit.NamePlateId,
                        hatSequenceId = outfit.HatSequenceId, petSequenceId = outfit.PetSequenceId,
                        skinSequenceId = outfit.SkinSequenceId, visorSequenceId = outfit.VisorSequenceId,
                        namePlateSequenceId = outfit.NamePlateSequenceId });
                }
                var tasks = new List<object>();
                if (info.Tasks != null)
                    for (int i = 0; i < info.Tasks.Count; i++)
                    {
                        var task = info.Tasks[i];
                        if (task != null) tasks.Add(new { id = task.Id, typeId = task.TypeId, complete = task.Complete });
                    }
                players.Add(new
                {
                    clientId = info.ClientId,
                    isHost = info.ClientId == client.HostId,
                    isLocal = info.ClientId == client.ClientId,
                    puid = string.IsNullOrEmpty(info.Puid) ? clientData?.ProductUserId : info.Puid,
                    friendCode = string.IsNullOrEmpty(info.FriendCode) ? clientData?.FriendCode : info.FriendCode,
                    playerId = info.PlayerId,
                    level = info.PlayerLevel == uint.MaxValue ? clientData?.PlayerLevel : info.PlayerLevel,
                    outfits,
                    position = control ? new { x = control.transform.position.x, y = control.transform.position.y,
                        z = control.transform.position.z } : null,
                    roleType = info.RoleType.ToString(),
                    isDead = info.IsDead,
                    playerInfo = new { playerName = defaultName ?? clientData?.PlayerName, netId = info.NetId, disconnected = info.Disconnected,
                        wasEjected = info.WasEjected, isIncomplete = info.IsIncomplete,
                        roleWhenAlive,
                        tasks,
                        currentOutfitType = control ? control.CurrentOutfitType.ToString() : null,
                        clientReady = clientData?.IsReady, inScene = clientData?.InScene,
                        platform = clientData?.PlatformData?.Platform.ToString() }
                });
            }
        }
        return new { gameId = client.GameId, gameCode = GameCode.IntToGameName(client.GameId),
            gameState = client.GameState.ToString(), server = DestroyableSingleton<ServerManager>.InstanceExists
                ? DestroyableSingleton<ServerManager>.Instance.CurrentRegion?.Name : null,
            hostClientId = client.HostId, localClientId = client.ClientId, playerInfoReady = (bool)gameData,
            playerCount = players.Count, players };
    }
}
