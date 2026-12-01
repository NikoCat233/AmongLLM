using Il2CppInterop.Runtime.Attributes;

namespace AmongLLM.GamePlugin;

public sealed partial class BridgeBehaviour
{
    private LoginCredential epicCredential;

    [HideFromIl2Cpp]
    private object SetEpicToken(string token, string tokenType)
    {
        EnsureItchClient();
        if (string.IsNullOrWhiteSpace(token) || token.Length > MaxStringLength)
            throw new InvalidOperationException("epicToken is required and must be at most 8192 characters.");
        if (tokenType is not ("access_token" or "id_token" or "refresh_token"))
            throw new InvalidOperationException("tokenType must be access_token, id_token, or refresh_token.");
        epicCredential = new LoginCredential(token, tokenType);
        return new { success = true };
    }
}
