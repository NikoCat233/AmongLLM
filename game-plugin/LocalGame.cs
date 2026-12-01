using System.Collections;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using AmongUs.GameOptions;
using Il2CppInterop.Runtime.Attributes;
using InnerNet;
using UnityEngine;

namespace AmongLLM.GamePlugin;

public sealed partial class BridgeBehaviour
{
    [HideFromIl2Cpp]
    private IEnumerator LocalGame(CommandWork work, string? ip, int port, Action<object?> setResult)
    {
        if (port is < 1 or > 65535)
            throw new InvalidOperationException("port must be between 1 and 65535.");
        if (ip is not null && (!IPAddress.TryParse(ip, out var address) || address.AddressFamily != AddressFamily.InterNetwork))
            throw new InvalidOperationException("ip must be an IPv4 address.");

        var client = AmongUsClient.Instance;
        if (!client) throw new InvalidOperationException("AmongUsClient is not ready.");
        if (client.AmConnected || client.mode != MatchMakerModes.None)
            throw new InvalidOperationException("Leave the current room or finish connecting before starting a local game.");

        bool hosting = ip is null;
        InnerNetServer? server = null;
        if (hosting)
        {
            server = DestroyableSingleton<InnerNetServer>.Instance;
            if (server.listener != null) server.StopServer();
            if (IPGlobalProperties.GetIPGlobalProperties().GetActiveUdpListeners().Any(endpoint =>
                endpoint.AddressFamily == AddressFamily.InterNetwork && endpoint.Port == port))
                throw new InvalidOperationException($"UDP port {port} is already in use.");

            GameOptionsManager.Instance.SwitchGameMode(GameModes.Normal);
            int previousPort = server.Port;
            server.Port = port;
            try
            {
                server.StartAsServer();
            }
            catch (Exception error)
            {
                server.StopServer();
                if (IPGlobalProperties.GetIPGlobalProperties().GetActiveUdpListeners().Any(endpoint =>
                    endpoint.AddressFamily == AddressFamily.InterNetwork && endpoint.Port == port))
                    throw new InvalidOperationException($"UDP port {port} is already in use.", error);
                throw new InvalidOperationException($"Failed to start the LocalGame server on UDP port {port}: {error.Message}", error);
            }
            finally
            {
                server.Port = previousPort;
            }

            bool delayComplete = false;
            try
            {
                yield return new WaitForSeconds(0.1f);
                delayComplete = true;
            }
            finally
            {
                if (!delayComplete) server.StopServer();
            }
        }

        client.NetworkMode = NetworkModes.LocalGame;
        client.SetEndpoint(ip ?? "127.0.0.1", (ushort)port, false);
        client.MainMenuScene = "MatchMaking";
        client.OnlineScene = "OnlineGame";
        client.GameId = InnerNetServer.LocalGameId;
        client.LastDisconnectReason = DisconnectReasons.Unknown;
        try
        {
            client.Connect(hosting ? MatchMakerModes.HostAndClient : MatchMakerModes.Client, null);
        }
        catch
        {
            if (server != null) server.StopServer();
            throw;
        }

        while (true)
        {
            ValidateWork(work);
            if (client.AmConnected && client.GameId == InnerNetServer.LocalGameId && client.ClientId >= 0 &&
                client.GameState is InnerNetClient.GameStates.Joined or InnerNetClient.GameStates.Started &&
                (!hosting || client.AmHost))
            {
                if (hosting)
                    setResult(new { created = true, gameId = client.GameId, clientId = client.ClientId, port });
                else
                    setResult(new { joined = true, gameId = client.GameId, clientId = client.ClientId, ip, port });
                yield break;
            }
            if (client.mode == MatchMakerModes.None && client.LastDisconnectReason != DisconnectReasons.Unknown)
                throw new InvalidOperationException($"LocalGame connection failed: {client.LastDisconnectReason}.");
            yield return null;
        }
    }
}
