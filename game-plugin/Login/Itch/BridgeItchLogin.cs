using AmongLLM.Login;
using Il2CppInterop.Runtime.Attributes;

namespace AmongLLM.GamePlugin;

public sealed partial class BridgeBehaviour
{
    [HideFromIl2Cpp]
    private object SetItchToken(string token)
    {
        if (string.IsNullOrWhiteSpace(token) || token.Length > MaxStringLength)
            throw new InvalidOperationException("platformAuthToken is required and must be at most 8192 characters.");
        EnsureItchClient();
        EnsureNotInRoom();
        if (DestroyableSingleton<EOSManager>.InstanceExists)
        {
            var eos = DestroyableSingleton<EOSManager>.Instance;
            if (loginAutomation is { LoginType: LoginType.Itch } && eos.tryingToLogin &&
                !loginAutomation.CanResume(eos, LoginType.Itch, new LoginCredential(token)))
                throw new InvalidOperationException("A bridge-started login is still in progress with another token.");
            SetPlatformAuthToken(eos, token);
        }
        ItchStartupLogin.ConfiguredToken = token;
        return new { success = true };
    }

    private static void SetPlatformAuthToken(EOSManager eos, string token)
    {
        if (eos.Pointer == IntPtr.Zero) throw new InvalidOperationException("EOSManager native instance pointer is null.");
        // The installed interop setter uses the native field offset and write barrier.
        eos.platformAuthToken = token;
        if (!string.Equals(eos.platformAuthToken, token, StringComparison.Ordinal))
            throw new InvalidOperationException("The Itch platformAuthToken field did not match after native write.");
    }
}
