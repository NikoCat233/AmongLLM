using Il2CppInterop.Runtime.Attributes;

namespace AmongLLM.GamePlugin;

public sealed partial class BridgeBehaviour
{
    private bool localGameOnly;
    private bool offlineRequiresRestart;

    [HideFromIl2Cpp]
    private object ForceLogout()
    {
        if (!DestroyableSingleton<EOSManager>.InstanceExists || !DestroyableSingleton<AccountManager>.InstanceExists)
            throw new InvalidOperationException("The login managers are not ready yet.");
        AmongUsClient? client = AmongUsClient.Instance;
        if (client && client.AmConnected) throw new InvalidOperationException("Leave the current room before forcing logout.");
        if (IsLoginReady()) throw new InvalidOperationException("The login flow has already completed.");

        EnterOfflineMode(interruptedLogin: true);
        return new { success = true, localGameOnly, loginReady = IsLoginReady(), loginOverlayOpen = IsLoginOverlayOpen() };
    }

    [HideFromIl2Cpp]
    private void EnterOfflineMode(bool interruptedLogin)
    {
        localGameOnly = true;
        offlineRequiresRestart |= interruptedLogin;
        loginAutomation = null;
        OnlineLoginSession.Active = null;
        ClearMatchmakerToken();
        var eos = DestroyableSingleton<EOSManager>.Instance;
        // A forced transition may leave SDK callbacks queued. Never replay them on a later login.
        eos.StopAllCoroutines();
        eos.enabled = false;
        var account = DestroyableSingleton<AccountManager>.Instance;
        eos.ContinueInOfflineMode();
        if (account.signInScreen && account.signInScreen.gameObject.activeInHierarchy) account.signInScreen.OnClose();
        if (account.enterDateOfBirthScreen && account.enterDateOfBirthScreen.gameObject.activeInHierarchy)
            account.enterDateOfBirthScreen.gameObject.SetActive(false);
        if (account.genericInfoDisplayBox && account.genericInfoDisplayBox.gameObject.activeInHierarchy)
            account.genericInfoDisplayBox.gameObject.SetActive(false);
    }
}
