using Il2CppInterop.Runtime.Attributes;

namespace AmongLLM.GamePlugin;

public sealed partial class BridgeBehaviour
{
    [HideFromIl2Cpp]
    private object SendChatMessage(string text)
    {
        if (string.IsNullOrWhiteSpace(text) || text.Length > MaxStringLength) throw new InvalidOperationException("text must contain 1 to 8192 characters.");
        PlayerControl local = PlayerControl.LocalPlayer;
        if (!local) throw new InvalidOperationException("There is no local player to send chat.");
        return new { accepted = local.RpcSendChat(text) };
    }
}
