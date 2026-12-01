using System.Collections;
using BepInEx.Unity.IL2CPP.Utils.Collections;
using Epic.OnlineServices;
using Epic.OnlineServices.Connect;
using HarmonyLib;
using Il2CppInterop.Runtime;
using UnityEngine;

namespace AmongLLM.GamePlugin;

internal sealed class EpicConnectLogin : OnlineLoginSession
{
    private static bool installed;

    private readonly EOSManager eos;
    private readonly string token;
    private readonly string tokenType;
    private readonly OnLoginCallback silentCallback;
    private readonly EpicRefreshAuth? refreshAuth;
    private string? failure;
    private string? stage;
    public override Platforms Platform => Platforms.StandaloneEpicPC;
    public override string? Failure => failure;
    public override string? Stage => stage;

    public EpicConnectLogin(EOSManager eos, string token, string tokenType)
    {
        if (!installed)
        {
            new Harmony(Plugin.PluginGuid + ".epic-login").CreateClassProcessor(typeof(Patches)).Patch();
            installed = true;
        }
        this.eos = eos;
        this.token = token;
        this.tokenType = tokenType;
        if (tokenType == "refresh_token") refreshAuth = new EpicRefreshAuth(eos.PlatformInterface.GetAuthInterface());
        silentCallback = Il2CppSystem.Delegate.CreateDelegate(Il2CppType.Of<OnLoginCallback>(), eos,
            nameof(EOSManager.EOSConnectPlatformSilentLoginCallback)).Cast<OnLoginCallback>();
    }

    public bool Matches(EOSManager current, string credential, string type) =>
        UsesManager(current) && tokenType == type && token == credential;

    public override bool UsesManager(EOSManager current) => eos.Pointer == current.Pointer;

    private void Login(OnLoginCallback callback, bool silent = false)
    {
        eos.stopTimeOutCheck = true;
        if (refreshAuth == null)
        {
            Connect(callback, token, tokenType == "id_token" ? ExternalCredentialType.EpicIdToken : ExternalCredentialType.Epic, silent);
            return;
        }
        if (refreshAuth.Status == LoginStatus.LoggedIn)
        {
            eos.StartCoroutine(FinishEpicAuth(callback, silent).WrapToIl2Cpp());
            return;
        }

        if (!silent) stage = "Epic Auth refresh-token login";
        refreshAuth.SignIn(token, result =>
        {
            if (Active != this || !eos) return;
            if (result == Result.Success)
                eos.StartCoroutine(FinishEpicAuth(callback, silent).WrapToIl2Cpp());
            else
                FailAuth($"EOS Auth rejected the Epic refresh token ({result}).", silent);
        });
    }

    private IEnumerator FinishEpicAuth(OnLoginCallback callback, bool silent)
    {
        // Let the native login callback and its current SDK tick return before reading the Auth session.
        yield return null;
        float deadline = Time.realtimeSinceStartup + 10f;
        var auth = refreshAuth!;
        var delay = new WaitForSecondsRealtime(0.2f);
        var status = LoginStatus.NotLoggedIn;
        Result? copyResult = null;
        Result? accessResult = null;
        bool reportedAuthLogin = silent;
        while (Active == this && eos)
        {
            status = auth.Status;
            if (status == LoginStatus.LoggedIn)
            {
                if (!reportedAuthLogin)
                {
                    Plugin.Logger.LogInfo("Epic Auth is LoggedIn. Requesting the Connect credential.");
                    reportedAuthLogin = true;
                }
                if (!silent) stage = "copying Epic Account ID token";
                var type = ExternalCredentialType.EpicIdToken;
                string? credential = auth.CopyIdToken(out var result);
                copyResult = result;
                if (string.IsNullOrEmpty(credential))
                {
                    type = ExternalCredentialType.Epic;
                    credential = auth.CopyAccessToken(out var access);
                    accessResult = access;
                }
                if (!string.IsNullOrEmpty(credential))
                {
                    if (!silent) stage = "EOS Connect login";
                    if (!silent && type == ExternalCredentialType.Epic)
                        Plugin.Logger.LogInfo($"Epic Auth is LoggedIn. CopyIdToken returned {result}; using the Epic access token for EOS Connect.");
                    Connect(callback, credential, type, silent);
                    yield break;
                }
            }
            if (Time.realtimeSinceStartup >= deadline)
            {
                FailAuth($"EOS Auth did not provide a Connect credential (login status: {status}, CopyIdToken: {copyResult?.ToString() ?? "not called"}, CopyUserAuthToken: {accessResult?.ToString() ?? "not called"}).", silent);
                yield break;
            }
            yield return delay;
        }
    }

    private void Connect(OnLoginCallback callback, string credential, ExternalCredentialType credentialType, bool silent)
    {
        EpicConnectSdk.Login(eos.PlatformInterface.GetConnectInterface(), credential, credentialType, response =>
        {
            if (Active != this || !eos) return;
            var result = response.m_ResultCode;
            if (!silent && result != Result.Success &&
                (result != Result.InvalidUser || response.m_ContinuanceToken == IntPtr.Zero))
            {
                Fail($"EOS Connect rejected the Epic login ({result}).");
                return;
            }

            stage = null;
            EpicConnectSdk.InvokeGameCallback(callback, response);
        });
    }

    private void Fail(string reason)
    {
        failure = reason;
        Active = null;
        eos.ContinueInOfflineMode();
    }

    private void FailAuth(string reason, bool silent)
    {
        if (!silent)
        {
            Fail(reason);
            return;
        }
        eos.silentLoginFailed = true;
        eos.authExpiredCallbackTriggered = false;
    }

    [HarmonyPatch(typeof(EOSManager))]
    private static class Patches
    {
        [HarmonyPrefix]
        [HarmonyPatch(nameof(EOSManager.LoginWithCorrectPlatformImpl))]
        private static bool LoginWithEpic(EOSManager __instance, OnLoginCallback __0)
        {
            if (Active is not EpicConnectLogin active || !active.UsesManager(__instance)) return true;
            active.failure = null;
            active.Login(__0);
            return false;
        }

        [HarmonyPrefix]
        [HarmonyPatch(nameof(EOSManager.LoginSilentlyImpl))]
        private static bool RenewEpicLogin(EOSManager __instance)
        {
            if (Active is not EpicConnectLogin active || !active.UsesManager(__instance)) return true;
            active.Login(active.silentCallback, silent: true);
            return false;
        }

    }
}
