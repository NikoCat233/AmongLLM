using System.Collections;
using Il2CppInterop.Runtime.Attributes;
using UnityEngine;

namespace AmongLLM.GamePlugin;

public sealed partial class BridgeBehaviour
{
    private string? itchToken;
    private bool localGameOnly;

    [HideFromIl2Cpp]
    private bool? IsLoginOverlayOpen()
    {
        if (!DestroyableSingleton<AccountManager>.InstanceExists) return null;
        var account = DestroyableSingleton<AccountManager>.Instance;
        if (!account.waitingText && !account.postLoadWaiting && !account.signInScreen) return null;
        return (account.waitingText && account.waitingText.activeInHierarchy)
            || (account.postLoadWaiting && account.postLoadWaiting.activeInHierarchy)
            || (account.signInScreen && account.signInScreen.gameObject.activeInHierarchy);
    }

    [HideFromIl2Cpp]
    private bool IsLoginReady() => DestroyableSingleton<EOSManager>.InstanceExists
        && DestroyableSingleton<EOSManager>.Instance.HasFinishedLoginFlow()
        && IsLoginOverlayOpen() != true && itchLogin == null;

    [HideFromIl2Cpp]
    private object ForceLogout()
    {
        if (!DestroyableSingleton<EOSManager>.InstanceExists || !DestroyableSingleton<AccountManager>.InstanceExists)
            throw new InvalidOperationException("The login managers are not ready yet.");
        AmongUsClient? client = AmongUsClient.Instance;
        if (client && client.AmConnected) throw new InvalidOperationException("Leave the current room before forcing logout.");
        if (IsLoginReady()) throw new InvalidOperationException("The login flow has already completed.");

        localGameOnly = true;
        itchLogin = null;
        var eos = DestroyableSingleton<EOSManager>.Instance;
        // EOS callbacks can otherwise restart login after the offline transition.
        // This process remains dedicated to LocalGame testing after force_logout.
        eos.StopAllCoroutines();
        eos.enabled = false;
        var account = DestroyableSingleton<AccountManager>.Instance;
        eos.ContinueInOfflineMode();
        if (account.signInScreen && account.signInScreen.gameObject.activeInHierarchy) account.signInScreen.OnClose();
        if (account.enterDateOfBirthScreen && account.enterDateOfBirthScreen.gameObject.activeInHierarchy)
            account.enterDateOfBirthScreen.gameObject.SetActive(false);
        if (account.genericInfoDisplayBox && account.genericInfoDisplayBox.gameObject.activeInHierarchy)
            account.genericInfoDisplayBox.gameObject.SetActive(false);
        return new { success = true, localGameOnly, loginReady = IsLoginReady(), loginOverlayOpen = IsLoginOverlayOpen() };
    }

    [HideFromIl2Cpp]
    private object SetItchToken(string token)
    {
        if (string.IsNullOrWhiteSpace(token) || token.Length > 8192)
            throw new InvalidOperationException("platformAuthToken is required and must be at most 8192 characters.");
        if (Constants.GetPlatformType() != Platforms.StandaloneItch)
            throw new InvalidOperationException("Itch tokens are available only when the runtime platform is Itch.");
        AmongUsClient? client = AmongUsClient.Instance;
        if (client && client.AmConnected) throw new InvalidOperationException("Leave the current room before switching the EOS platform account.");
        if (DestroyableSingleton<EOSManager>.InstanceExists)
        {
            var eos = DestroyableSingleton<EOSManager>.Instance;
            if (itchLogin != null && eos.tryingToLogin && !itchLogin.CanResume(eos, token))
                throw new InvalidOperationException("A bridge-started login is still in progress with another token.");
            SetPlatformAuthToken(eos, token);
        }
        itchToken = token;
        return new { success = true };
    }

    [HideFromIl2Cpp]
    private IEnumerator LoginWithItchToken(string? birthDate, Action<object?> setResult)
    {
        DateTime? dateOfBirth = ItchLoginFlow.ParseBirthDate(birthDate);
        if (localGameOnly)
            throw new InvalidOperationException("This client was forced offline for LocalGame testing. Restart it before logging in online.");
        if (Constants.GetPlatformType() != Platforms.StandaloneItch)
            throw new InvalidOperationException("Itch login is available only when the runtime platform is Itch.");
        if (string.IsNullOrEmpty(itchToken)) throw new InvalidOperationException("Call set_itch_token before starting an Itch login.");
        AmongUsClient? client = AmongUsClient.Instance;
        if (client && client.AmConnected) throw new InvalidOperationException("Leave the current room before switching the EOS platform account.");
        if (!DestroyableSingleton<EOSManager>.InstanceExists) throw new InvalidOperationException("The EOS manager is not ready yet.");
        EOSManager eos = DestroyableSingleton<EOSManager>.Instance;
        float deadline = Time.realtimeSinceStartup + 15f;
        while (eos.tryingToLogin && (itchLogin == null || !itchLogin.CanResume(eos, itchToken)))
        {
            if (Time.realtimeSinceStartup >= deadline)
                throw new TimeoutException("The existing EOS login did not finish within 15 seconds. Retry login_with_itch_token after it finishes.");
            yield return null;
        }
        if (itchLogin != null && itchLogin.CanResume(eos, itchToken))
        {
            // Preserve submission flags when resuming this bridge's login.
            itchLogin.SetBirthDate(dateOfBirth);
        }
        else
        {
            SetPlatformAuthToken(eos, itchToken);
            itchLogin = new ItchLoginAutomation(eos, dateOfBirth);
            itchLogin.PrepareNewLogin();
            // Do not use a previous account's friend code or continuance token.
            eos.FriendCode = null;
            eos.continuanceToken = null;
            eos.LoginWithCorrectPlatform();
        }

        ItchLoginAutomation automation = itchLogin;
        while (Time.realtimeSinceStartup < deadline)
        {
            if (automation.Advance())
            {
                itchLogin = null;
                setResult(new { success = true, account = GetAccountInfo(includeToken: false), loginOverlayOpen = IsLoginOverlayOpen() });
                yield break;
            }
            yield return null;
        }
        throw new TimeoutException($"Login did not complete within 15 seconds (stage: {automation.Stage}). Retry login_with_itch_token to resume this bridge's pending login.");
    }

    [HideFromIl2Cpp]
    private static void SetPlatformAuthToken(EOSManager eos, string token)
    {
        if (eos.Pointer == IntPtr.Zero) throw new InvalidOperationException("EOSManager native instance pointer is null.");
        // The installed interop setter uses the native field offset and write barrier.
        eos.platformAuthToken = token;
        if (!string.Equals(eos.platformAuthToken, token, StringComparison.Ordinal))
            throw new InvalidOperationException("The Itch platformAuthToken field did not match after native write.");
    }
}
