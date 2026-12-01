using System.Collections;
using System.Text;
using System.Text.Json;
using AmongUs.Data;
using AmongUs.GameOptions;
using Il2CppInterop.Runtime.Attributes;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using Il2CppInterop.Runtime.InteropTypes;
using InnerNet;
using UnityEngine.Networking;

namespace AmongLLM.GamePlugin;

public sealed partial class BridgeBehaviour
{
    [HideFromIl2Cpp]
    private IEnumerator RunOnlineRoomAction(CommandWork work, string? gameCode, string? modeName,
        int? serverIndex, string? serverUrl, Action<object?> setResult)
    {
        if (serverIndex.HasValue && !string.IsNullOrWhiteSpace(serverUrl))
            throw new InvalidOperationException("Specify either serverIndex or serverUrl, not both.");

        IRegionInfo? targetRegion = null;
        ServerInfo? targetServer = null;
        Uri? targetUrl = null;
        if (!string.IsNullOrWhiteSpace(serverUrl))
        {
            if (!Uri.TryCreate(serverUrl, UriKind.Absolute, out targetUrl) ||
                (targetUrl.Scheme != Uri.UriSchemeHttp && targetUrl.Scheme != Uri.UriSchemeHttps) ||
                !string.IsNullOrEmpty(targetUrl.UserInfo) || !string.IsNullOrEmpty(targetUrl.Query) || !string.IsNullOrEmpty(targetUrl.Fragment))
                throw new InvalidOperationException("serverUrl must be an HTTP or HTTPS base URL without credentials, query, or fragment.");

            var serverAddress = new UriBuilder(targetUrl.Scheme, targetUrl.Host).Uri.GetLeftPart(UriPartial.Authority);
            targetServer = new ServerInfo("Direct server", serverAddress, checked((ushort)targetUrl.Port), false);
            var servers = new Il2CppReferenceArray<ServerInfo>(1);
            servers[0] = targetServer;
            targetRegion = new StaticHttpRegionInfo("Direct server", StringNames.NoTranslation, targetUrl.Host, servers).Cast<IRegionInfo>();
        }
        else if (serverIndex.HasValue)
        {
            var regions = GetIndexedRegions();
            if (serverIndex.Value >= 0 && serverIndex.Value < regions.Count)
            {
                targetRegion = regions[serverIndex.Value];
                if (targetRegion.TryCast<StaticHttpRegionInfo>() == null)
                    throw new InvalidOperationException("The specified server does not support HTTP matchmaking.");
                if (targetRegion.Servers.Length == 0)
                    throw new InvalidOperationException("The specified server has no endpoint.");
                targetServer = targetRegion.Servers[0];
                if (!Uri.TryCreate(targetServer.HttpUrl, UriKind.Absolute, out targetUrl) ||
                    (targetUrl.Scheme != Uri.UriSchemeHttp && targetUrl.Scheme != Uri.UriSchemeHttps) ||
                    !string.IsNullOrEmpty(targetUrl.UserInfo) || !string.IsNullOrEmpty(targetUrl.Query) || !string.IsNullOrEmpty(targetUrl.Fragment))
                    throw new InvalidOperationException("The specified server has an invalid HTTP URL.");
            }
        }

        if (targetUrl != null)
            return RunOnlineRoomActionOnServer(work, gameCode, modeName, targetRegion!, targetServer!, targetUrl, setResult);
        if (gameCode != null)
            return JoinGame(work, gameCode, setResult);
        if (serverIndex.HasValue)
            throw new InvalidOperationException("serverIndex is not in the current server list; call list_game_servers again.");
        return HostGame(work, modeName!, setResult);
    }

    [HideFromIl2Cpp]
    private IEnumerator RunOnlineRoomActionOnServer(CommandWork work, string? gameCode, string? modeName,
        IRegionInfo targetRegion, ServerInfo targetServer, Uri targetUrl, Action<object?> setResult)
    {
        EnsureRoomActionReady();
        bool hosting = gameCode == null;
        int gameId = 0;
        GameModes gameMode = GameModes.Normal;
        if (hosting)
        {
            if (!Enum.TryParse(modeName, ignoreCase: false, out gameMode) ||
                gameMode is not (GameModes.Normal or GameModes.HideNSeek))
                throw new InvalidOperationException("gameMode must be Normal or HideNSeek.");
        }
        else
        {
            if (gameCode!.Length is not (4 or 6) || gameCode.Any(c => c is < 'A' or > 'Z'))
                throw new InvalidOperationException("gameCode must contain four or six ASCII letters.");
            gameId = GameCode.GameNameToInt(gameCode);
            if (gameId is 0 or -1 || !string.Equals(GameCode.IntToGameName(gameId), gameCode, StringComparison.Ordinal))
                throw new InvalidOperationException("gameCode is not a valid Among Us room code.");
        }
        if (!DestroyableSingleton<HttpMatchmakerManager>.InstanceExists)
            throw new InvalidOperationException("HttpMatchmakerManager is not ready.");

        var eos = DestroyableSingleton<EOSManager>.Instance;
        if (string.IsNullOrEmpty(eos.UserIDToken))
            throw new InvalidOperationException("An EOS user ID token is required for online matchmaking.");
        string baseUrl = targetUrl.AbsoluteUri.TrimEnd('/') + "/";
        string requestBody = JsonSerializer.Serialize(new
        {
            Puid = eos.ProductUserId,
            Username = DataManager.Player.Customization.Name,
            ClientVersion = Constants.GetBroadcastVersion(),
            Language = (int)DataManager.Settings.Language.CurrentLanguage
        });

        string matchmakerToken = "";
        string roomResponse = "";
        string roomPath = hosting ? "api/games" : $"api/games/{gameId}";
        if (hosting && !string.IsNullOrWhiteSpace(targetRegion.TargetServer))
            roomPath += $"?targetServer={GameCode.GameNameToInt("QQ" + targetRegion.TargetServer)}";
        for (int stage = 0; stage < 2; stage++)
        {
            string path = stage == 0 ? "api/user" : roomPath;
            string method = stage == 0 ? "POST" : hosting ? "PUT" : "GET";
            var request = new UnityWebRequest(new Uri(new Uri(baseUrl), path).AbsoluteUri, method)
            {
                downloadHandler = new DownloadHandlerBuffer(),
                redirectLimit = 0
            };
            try
            {
                if (stage == 0)
                {
                    request.uploadHandler = new UploadHandlerRaw(Encoding.UTF8.GetBytes(requestBody));
                    request.SetRequestHeader("Content-Type", "application/json");
                }
                else if (hosting)
                    request.uploadHandler = new UploadHandlerRaw(new byte[1]);
                request.SetRequestHeader("Accept", stage == 0 ? "text/plain" : "application/json");
                request.SetRequestHeader("Authorization", "Bearer " + (stage == 0 ? eos.UserIDToken : matchmakerToken));
                request.SendWebRequest();
                while (!request.isDone)
                {
                    ValidateWork(work);
                    yield return null;
                }
                ValidateWork(work);
                if (request.error != null || request.responseCode < 200 || request.responseCode >= 300)
                {
                    if (stage == 1 && !hosting && request.responseCode == 404)
                        throw new InvalidOperationException("GameNotFound on the specified server (HTTP 404).");
                    throw new InvalidOperationException($"The specified server rejected {(stage == 0 ? "authentication" : hosting ? "host server selection" : "game lookup")} (HTTP {request.responseCode}).");
                }
                if (stage == 0)
                {
                    matchmakerToken = request.downloadHandler.text;
                    if (string.IsNullOrWhiteSpace(matchmakerToken))
                        throw new InvalidOperationException("The specified server returned an empty matchmaking token.");
                }
                else roomResponse = request.downloadHandler.text;
            }
            finally
            {
                if (!request.isDone) request.Abort();
                request.Dispose();
            }
        }

        GameListing? listing = null;
        HttpMatchmakerManager.HostServer? hostServer = null;
        var jsonSettings = DestroyableSingleton<HttpMatchmakerManager>.Instance.jsonSettings;
        if (hosting)
        {
            hostServer = Newtonsoft.Json.JsonConvert.DeserializeObject<HttpMatchmakerManager.HostServer>(roomResponse, jsonSettings);
            if (hostServer == null || string.IsNullOrWhiteSpace(hostServer.Ip) || hostServer.Port == 0)
                throw new InvalidOperationException("The specified server returned no usable host endpoint.");
        }
        else
        {
            var response = Newtonsoft.Json.JsonConvert.DeserializeObject<HttpMatchmakerManager.FindGameByCodeResponse>(
                roomResponse, jsonSettings);
            listing = response?.Game;
            if (listing == null || listing.GameId != gameId || listing.Port == 0)
            {
                if (response?.Errors is { Count: > 0 } && response.Errors[0].Reason == DisconnectReasons.GameNotFound)
                    throw new InvalidOperationException("GameNotFound on the specified server.");
                throw new InvalidOperationException("The specified server returned no matching game listing.");
            }

            if (listing.QuickChat == QuickChatModes.FreeChatOrQuickChat)
            {
                if (eos.IsFreechatAllowed()) DataManager.Settings.Multiplayer.ChatMode = QuickChatModes.FreeChatOrQuickChat;
            }
            else DataManager.Settings.Multiplayer.ChatMode = QuickChatModes.QuickChatOnly;
        }

        var client = AmongUsClient.Instance;
        if (client.mode != MatchMakerModes.None) client.ExitGame(DisconnectReasons.ExitGame);
        client.LastDisconnectReason = DisconnectReasons.Unknown;
        var manager = DestroyableSingleton<ServerManager>.Instance;
        var previousRegion = manager.CurrentRegion;
        var previousServer = manager.CurrentUdpServer;
        try
        {
            manager.CurrentRegion = targetRegion;
            manager.CurrentUdpServer = targetServer;
            if (hosting)
            {
                DataManager.Settings.Multiplayer.LastPlayedGameMode = gameMode;
                client.NetworkMode = NetworkModes.OnlineGame;
                StartCoroutine(client.CoConnectToGameServer(MatchMakerModes.HostAndClient, hostServer!.Ip, hostServer.Port, matchmakerToken));
            }
            else
                StartCoroutine(client.CoJoinOnlineGameFromListing(listing!, matchmakerToken));
            while (true)
            {
                ValidateWork(work);
                client = AmongUsClient.Instance;
                if (client && client.AmConnected && (hosting ? client.AmHost : client.GameId == gameId) && client.ClientId >= 0 &&
                    client.GameState is InnerNetClient.GameStates.Joined or InnerNetClient.GameStates.Started)
                {
                    if (hosting)
                        setResult(new { created = true, gameCode = GameCode.IntToGameName(client.GameId), gameId = client.GameId,
                            clientId = client.ClientId, server = targetRegion.Name, gameMode = gameMode.ToString() });
                    else
                        setResult(new { joined = true, alreadyJoined = false, gameCode, gameId,
                            clientId = client.ClientId, isHost = client.AmHost });
                    yield break;
                }
                if (client && client.mode == MatchMakerModes.None && client.LastDisconnectReason != DisconnectReasons.Unknown)
                    throw new InvalidOperationException($"Online game connection failed: {client.LastDisconnectReason}.");
                yield return null;
            }
        }
        finally
        {
            manager.CurrentRegion = previousRegion;
            manager.CurrentUdpServer = previousServer;
        }
    }
}
