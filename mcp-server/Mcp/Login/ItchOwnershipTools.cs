using System.ComponentModel;
using System.Net.Http.Headers;
using System.Text.Json;
using ModelContextProtocol.Server;

namespace AmongLLM.Server.Mcp;

[McpServerToolType]
public sealed class ItchOwnershipTools
{
    private const string OwnedKeysEndpoint = "https://api.itch.io/profile/owned-keys";
    private const int AmongUsGameId = 257677;
    private static readonly HttpClient Client = new(new HttpClientHandler { UseProxy = true })
    {
        Timeout = TimeSpan.FromSeconds(15)
    };

    [McpServerTool(Name = "check_itch_ownership", ReadOnly = true)]
    [Description("Check Among Us ownership with an itch.io API key. Requires profile:owned. False also covers an unsuccessful check.")]
    public static Task<bool> CheckItchOwnership(
        [Description("User-supplied itch.io API key. Keep it out of logs and replies.")] string apiKey,
        CancellationToken cancellationToken) =>
        CheckItchOwnership(apiKey, Client, cancellationToken);

    internal static async Task<bool> CheckItchOwnership(string apiKey, HttpClient client, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(apiKey)) return false;

        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, OwnedKeysEndpoint);
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);

            using HttpResponseMessage response = await client.SendAsync(request, cancellationToken);
            if (!response.IsSuccessStatusCode) return false;

            await using Stream stream = await response.Content.ReadAsStreamAsync(cancellationToken);
            using JsonDocument document = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);
            if (document.RootElement.ValueKind != JsonValueKind.Object
                || !document.RootElement.TryGetProperty("owned_keys", out JsonElement keys)
                || keys.ValueKind != JsonValueKind.Array
                || document.RootElement.TryGetProperty("errors", out _))
                return false;

            return keys.EnumerateArray().Any(key => key.ValueKind == JsonValueKind.Object
                && key.TryGetProperty("game_id", out JsonElement gameId)
                && gameId.ValueKind == JsonValueKind.Number
                && gameId.TryGetInt32(out int id)
                && id == AmongUsGameId);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return false;
        }
        catch (HttpRequestException)
        {
            return false;
        }
        catch (JsonException)
        {
            return false;
        }
        catch (IOException)
        {
            return false;
        }
        catch (FormatException)
        {
            return false;
        }
    }
}
