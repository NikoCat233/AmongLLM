using System.Collections;
using AmongLLM.Login;
using AmongUs.Data;
using Il2CppInterop.Runtime.Attributes;
using UnityEngine;

namespace AmongLLM.GamePlugin;

public sealed partial class BridgeBehaviour
{
    private LoginType loginType = LoginType.Itch;
    private LoginAutomation? loginAutomation;

    [HideFromIl2Cpp]
    private bool? IsLoginOverlayOpen()
    {
        if (!DestroyableSingleton<AccountManager>.InstanceExists) return null;
        var account = DestroyableSingleton<AccountManager>.Instance;
        if (!account.waitingText && !account.postLoadWaiting && !account.signInScreen && !account.PrivacyPolicy) return null;
        return (account.waitingText && account.waitingText.activeInHierarchy)
            || (account.postLoadWaiting && account.postLoadWaiting.activeInHierarchy)
            || (account.signInScreen && account.signInScreen.gameObject.activeInHierarchy)
            || (account.PrivacyPolicy && account.PrivacyPolicy.gameObject.activeInHierarchy);
    }

    [HideFromIl2Cpp]
    private bool IsLoginReady() => DestroyableSingleton<EOSManager>.InstanceExists
        && DestroyableSingleton<EOSManager>.Instance.HasFinishedLoginFlow()
        && IsLoginOverlayOpen() != true && loginAutomation == null;

    [HideFromIl2Cpp]
    private object SetLoginType(LoginType type, bool force)
    {
        EnsureItchClient();
        bool interrupted = false;
        if (force && !localGameOnly &&
            DestroyableSingleton<EOSManager>.InstanceExists && DestroyableSingleton<AccountManager>.InstanceExists)
        {
            var eos = DestroyableSingleton<EOSManager>.Instance;
            interrupted = !IsLoginReady() || eos.tryingToLogin;
            if (interrupted)
            {
                EnsureNotInRoom();
                EnterOfflineMode(interruptedLogin: true);
            }
        }
        loginType = type;
        return new { success = true, loginType = loginType.ToWireName(), interrupted, localGameOnly, offlineRequiresRestart };
    }

    [HideFromIl2Cpp]
    private IEnumerator RunLoginFlow(LoginType type, string? birthDate, bool requireCredential, Action<object?> setResult)
    {
        DateTime? dateOfBirth = type == LoginType.Offline ? null : LoginUiFlow.ParseBirthDate(birthDate);
        LoginOnboarding.PendingBirthDate = dateOfBirth;
        var flow = RunLoginFlowCore(type, dateOfBirth, requireCredential, setResult);
        try
        {
            while (flow.MoveNext())
                yield return flow.Current;
        }
        finally
        {
            LoginOnboarding.PendingBirthDate = null;
            (flow as IDisposable)?.Dispose();
        }
    }

    [HideFromIl2Cpp]
    private IEnumerator RunLoginFlowCore(LoginType type, DateTime? dateOfBirth, bool requireCredential, Action<object?> setResult)
    {
        EnsureItchClient();
        EnsureNotInRoom();
        if (!DestroyableSingleton<EOSManager>.InstanceExists || !DestroyableSingleton<AccountManager>.InstanceExists)
            throw new InvalidOperationException("The login managers are not ready yet.");
        var eos = DestroyableSingleton<EOSManager>.Instance;
        float deadline = Time.realtimeSinceStartup + 15f;
        var policy = DestroyableSingleton<AccountManager>.Instance.PrivacyPolicy;
        bool acceptedPrivacyPolicy = policy && policy.gameObject.activeInHierarchy;
        if (acceptedPrivacyPolicy)
        {
            policy.Close();
            Debug.Log("[AmongLLM] Accepted the game's privacy policy during MCP login.");
            while (policy && policy.gameObject.activeInHierarchy)
            {
                if (offlineRequiresRestart) throw new InvalidOperationException("Login was interrupted. The client is offline.");
                if (Time.realtimeSinceStartup >= deadline) throw new TimeoutException("The privacy policy overlay did not close.");
                yield return null;
            }
        }
        if (type == LoginType.Offline)
        {
            if (!localGameOnly) EnterOfflineMode(interruptedLogin: !IsLoginReady() || eos.tryingToLogin);
            setResult(new { success = true, loginType = type.ToWireName(), localGameOnly, offlineRequiresRestart });
            yield break;
        }
        if (offlineRequiresRestart)
            throw new InvalidOperationException("This client interrupted an unfinished native login. Restart it before logging in online.");
        if (type == LoginType.Epic && epicCredential.Token == null)
            throw new InvalidOperationException("Call set_epic_token before starting an Epic login.");
        if (!eos.platformInitialized) throw new InvalidOperationException("The EOS platform is not initialized.");

        bool observeNativeItch = type == LoginType.Itch && ItchStartupLogin.ConfiguredToken == null &&
            !localGameOnly && OnlineLoginSession.Active == null;
        while (acceptedPrivacyPolicy && observeNativeItch && !ItchStartupLogin.HasCheckedToken(eos))
        {
            if (localGameOnly) throw new InvalidOperationException("Login was interrupted. The client is offline.");
            if (Time.realtimeSinceStartup >= deadline)
                throw new TimeoutException("The game's itch login did not finish checking its saved token within 15 seconds.");
            yield return null;
        }

        var credential = GetOnlineLoginCredential(eos, type);
        if (requireCredential && string.IsNullOrWhiteSpace(credential.Token))
            throw new InvalidOperationException("Call set_itch_token before starting an Itch login.");
        [HideFromIl2Cpp]
        bool ObserveNativeItch() => observeNativeItch &&
            (eos.tryingToLogin || !eos.HasFinishedLoginFlow() || DataManager.Player.Account.LoginStatus == EOSManager.AccountLoginStatus.LoggedIn);
        [HideFromIl2Cpp]
        bool CanResume() => loginAutomation?.CanResume(eos, type, credential) == true;
        while (eos.tryingToLogin && !CanResume() && !ObserveNativeItch())
        {
            if (localGameOnly) throw new InvalidOperationException("Login was interrupted. The client is offline.");
            if (Time.realtimeSinceStartup >= deadline)
                throw new TimeoutException("The existing EOS login did not finish within 15 seconds. Retry after it finishes.");
            yield return null;
        }
        if (offlineRequiresRestart) throw new InvalidOperationException("Login was interrupted. The client is offline.");

        if (CanResume())
        {
            // Preserve submission flags when resuming this bridge's login.
            loginAutomation!.SetBirthDate(dateOfBirth);
        }
        else if (ObserveNativeItch())
        {
            loginAutomation = new LoginAutomation(eos, dateOfBirth, type, credential);
        }
        else
        {
            if (type == LoginType.Itch && string.IsNullOrEmpty(credential.Token))
            {
                if (observeNativeItch && ItchStartupLogin.HasCheckedToken(eos) &&
                    DataManager.Player.Account.LoginStatus == EOSManager.AccountLoginStatus.Offline)
                {
                    setResult(new { success = true, loginType = LoginType.Offline.ToWireName(), loginSkipped = "missing_itch_token",
                        account = GetAccountInfo(includeToken: false), loginOverlayOpen = IsLoginOverlayOpen() });
                    yield break;
                }
                throw new InvalidOperationException("Call set_itch_token before starting an Itch login.");
            }
            var session = PrepareOnlineLogin(eos, type, credential);
            loginAutomation = new LoginAutomation(eos, dateOfBirth, type, credential, session);
            loginAutomation.PrepareNewLogin();
            // Do not use a previous account's friend code or continuance token.
            eos.FriendCode = null;
            eos.continuanceToken = null;
            ClearMatchmakerToken();
            OnlineLoginSession.Active = session;
            if (localGameOnly)
            {
                eos.enabled = true;
                localGameOnly = false;
            }
            eos.LoginWithCorrectPlatform();
        }

        var automation = loginAutomation!;
        while (Time.realtimeSinceStartup < deadline)
        {
            if (localGameOnly) throw new InvalidOperationException("Login was interrupted. The client is offline.");
            if (automation.Failure is { } failure)
            {
                loginAutomation = null;
                throw new InvalidOperationException(failure);
            }
            if (automation.Advance())
            {
                loginAutomation = null;
                setResult(new { success = true, loginType = type.ToWireName(), account = GetAccountInfo(includeToken: false), loginOverlayOpen = IsLoginOverlayOpen() });
                yield break;
            }
            yield return null;
        }
        throw new TimeoutException($"Login did not complete within 15 seconds (stage: {automation.Stage}). Retry with the same login type and credential to resume.");
    }

    [HideFromIl2Cpp]
    private LoginCredential GetOnlineLoginCredential(EOSManager eos, LoginType type) => type switch
    {
        LoginType.Itch => new LoginCredential(ItchStartupLogin.FindToken(eos)),
        LoginType.Epic => epicCredential,
        _ => throw new InvalidOperationException("An online login type is required.")
    };

    private static OnlineLoginSession? PrepareOnlineLogin(EOSManager eos, LoginType type, LoginCredential credential)
    {
        switch (type)
        {
            case LoginType.Itch:
                SetPlatformAuthToken(eos, credential.Token!);
                return null;
            case LoginType.Epic:
                if (OnlineLoginSession.Active is EpicConnectLogin active && active.Matches(eos, credential.Token!, credential.Kind!))
                    return active;
                return new EpicConnectLogin(eos, credential.Token!, credential.Kind!);
            default:
                throw new InvalidOperationException("An online login type is required.");
        }
    }

    private static void EnsureItchClient()
    {
        if (Constants.GetPlatformType() != Platforms.StandaloneItch)
            throw new InvalidOperationException("These login controls require the Itch game client.");
    }

    private static void EnsureNotInRoom()
    {
        if (AmongUsClient.Instance && AmongUsClient.Instance.AmConnected)
            throw new InvalidOperationException("Leave the current room before changing the login session.");
    }

    private static LoginType ParseLoginType(string name) =>
        LoginTypeNames.TryParse(name, out var type) ? type : throw new InvalidOperationException(LoginTypeNames.InvalidTypeMessage);

    private static void ClearMatchmakerToken()
    {
        if (!DestroyableSingleton<HttpMatchmakerManager>.InstanceExists) return;
        var matchmaker = DestroyableSingleton<HttpMatchmakerManager>.Instance;
        matchmaker.token = null;
        matchmaker.base64Token = null;
    }
}
