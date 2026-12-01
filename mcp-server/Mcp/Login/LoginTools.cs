using System.ComponentModel;
using System.Text.Json;
using AmongLLM.Login;
using AmongLLM.Server.Transport;
using ModelContextProtocol;
using ModelContextProtocol.Server;

namespace AmongLLM.Server.Mcp;

public sealed partial class GameTools
{
    [McpServerTool(Name = "get_account_info", ReadOnly = true)]
    [Description("Return EOS login status, PUID, friend code, platform type, and optionally the sensitive EOS user ID token.")]
    public static async Task<string> GetAccountInfo(
        [Description("Registered game instance GUID.")] string instanceId,
        [Description("Set true only when the caller needs the bearer token. The token is never logged by this server.")] bool includeUserIdToken,
        GameInstanceRegistry registry,
        CancellationToken cancellationToken) =>
        JsonSerializer.Serialize(await Dispatch(registry, instanceId, "get_account_info", new { includeUserIdToken }, DefaultTimeout, null, cancellationToken), Json);

    [McpServerTool(Name = "force_logout", Destructive = true)]
    [Description("End an unfinished login and close its overlay only when testing a single client or multiple clients in LocalGame.")]
    public static async Task<string> ForceLogout(
        [Description("Registered game instance GUID.")] string instanceId,
        GameInstanceRegistry registry,
        CancellationToken cancellationToken) =>
        JsonSerializer.Serialize(await Dispatch(registry, instanceId, "force_logout", new { }, DefaultTimeout, null, cancellationToken), Json);

    [McpServerTool(Name = "set_itch_token", Destructive = true)]
    [Description("Set the itch API key for this client session.")]
    public static async Task<string> SetItchToken(
        [Description("Registered game instance GUID.")] string instanceId,
        [Description("Itch API key supplied by the user. Keep this value out of logs and replies.")] string platformAuthToken,
        GameInstanceRegistry registry,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(platformAuthToken) || platformAuthToken.Length > 8192)
            throw new McpException("platformAuthToken must contain 1 to 8192 characters.");

        return JsonSerializer.Serialize(await Dispatch(registry, instanceId, "set_itch_token",
            new { platformAuthToken }, DefaultTimeout, null, cancellationToken), Json);
    }

    [McpServerTool(Name = "login_with_itch_token", Destructive = true)]
    [Description("Sign in with the itch key from set_itch_token.")]
    public static async Task<string> LoginWithItchToken(
        [Description("Registered game instance GUID.")] string instanceId,
        GameInstanceRegistry registry,
        CancellationToken cancellationToken) =>
        await DispatchLogin(registry, instanceId, "login_with_itch_token", null, cancellationToken);

    [McpServerTool(Name = "set_login_type", Destructive = true)]
    [Description("Select the default login type for this itch client.")]
    public static async Task<string> SetLoginType(
        [Description("Registered game instance GUID.")] string instanceId,
        GameInstanceRegistry registry,
        CancellationToken cancellationToken,
        [Description("Login type: " + LoginTypeNames.Options + ".")] string loginType = LoginTypeNames.Default,
        [Description("Interrupt an unfinished login and transition offline immediately. Restart an interrupted client before online login.")] bool force = false)
    {
        ParseLoginType(loginType);
        return JsonSerializer.Serialize(await Dispatch(registry, instanceId, "set_login_type",
            new { loginType, force }, DefaultTimeout, null, cancellationToken), Json);
    }

    [McpServerTool(Name = "set_epic_token", Destructive = true)]
    [Description("Set the Epic Games Account token for this itch client.")]
    public static async Task<string> SetEpicToken(
        [Description("Registered game instance GUID.")] string instanceId,
        [Description("Epic Games Account access, ID, or refresh token. Keep this credential out of logs and replies.")] string epicToken,
        GameInstanceRegistry registry,
        CancellationToken cancellationToken,
        [Description("One of access_token, id_token, or refresh_token.")] string tokenType = "access_token")
    {
        if (string.IsNullOrWhiteSpace(epicToken) || epicToken.Length > 8192)
            throw new McpException("epicToken must contain 1 to 8192 characters.");
        if (tokenType is not ("access_token" or "id_token" or "refresh_token"))
            throw new McpException("tokenType must be access_token, id_token, or refresh_token.");

        return JsonSerializer.Serialize(await Dispatch(registry, instanceId, "set_epic_token",
            new { epicToken, tokenType }, DefaultTimeout, null, cancellationToken), Json);
    }

    [McpServerTool(Name = "login_with_epic_token", Destructive = true)]
    [Description("Sign in with the Epic token from set_epic_token.")]
    public static async Task<string> LoginWithEpicToken(
        [Description("Registered game instance GUID.")] string instanceId,
        GameInstanceRegistry registry,
        CancellationToken cancellationToken) =>
        await DispatchLogin(registry, instanceId, "login_with_epic_token", null, cancellationToken);

    [McpServerTool(Name = "run_login_flow", Destructive = true)]
    [Description("Run the selected login flow on an itch client. Omit loginType to use the configured default (initially itch).")]
    public static async Task<string> RunLoginFlow(
        [Description("Registered game instance GUID.")] string instanceId,
        GameInstanceRegistry registry,
        CancellationToken cancellationToken,
        [Description("Optional override for this call: " + LoginTypeNames.Options + ".")] string? loginType = null)
    {
        return await DispatchLogin(registry, instanceId, "run_login_flow", loginType, cancellationToken);
    }

    private static async Task<string> DispatchLogin(GameInstanceRegistry registry, string instanceId, string operation,
        string? loginType, CancellationToken cancellationToken)
    {
        if (loginType != null)
            ParseLoginType(loginType);
        object payload = loginType == null ? new { } : new { loginType };
        var result = await Dispatch(registry, instanceId, operation, payload, TimeSpan.FromSeconds(16), null, cancellationToken);
        return JsonSerializer.Serialize(result, Json);
    }

    private static LoginType ParseLoginType(string loginType) =>
        LoginTypeNames.TryParse(loginType, out var type) ? type : throw new McpException(LoginTypeNames.InvalidTypeMessage);
}
