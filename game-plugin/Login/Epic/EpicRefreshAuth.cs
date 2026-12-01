using System.Runtime.InteropServices;
using Epic.OnlineServices;
using Epic.OnlineServices.Auth;

namespace AmongLLM.GamePlugin;

internal sealed class EpicRefreshAuth(AuthInterface auth)
{
    private const string NativeLibrary = "EOSSDK-Win32-Shipping.dll";
    private IntPtr accountId;
    private bool pending;
    private static readonly LoginCallback OnLogin = CompleteLogin;

    public LoginStatus Status => accountId == IntPtr.Zero ? LoginStatus.NotLoggedIn : AuthGetLoginStatus(auth.InnerHandle, accountId);

    public unsafe string? CopyIdToken(out Result result)
    {
        var options = new CopyIdTokenOptionsInternal
        {
            m_ApiVersion = AuthInterface.CopyidtokenApiLatest,
            m_AccountId = accountId
        };
        result = AuthCopyIdToken(auth.InnerHandle, ref options, out IntPtr token);
        if (token == IntPtr.Zero) return null;
        try
        {
            return result == Result.Success ? Marshal.PtrToStringUTF8(((IdTokenInternal*)token)->m_JsonWebToken) : null;
        }
        finally { AuthIdTokenRelease(token); }
    }

    public unsafe string? CopyAccessToken(out Result result)
    {
        var options = new CopyUserAuthTokenOptionsInternal { m_ApiVersion = AuthInterface.CopyuserauthtokenApiLatest };
        result = AuthCopyUserAuthToken(auth.InnerHandle, ref options, accountId, out IntPtr token);
        if (token == IntPtr.Zero) return null;
        try
        {
            return result == Result.Success ? Marshal.PtrToStringUTF8(((TokenInternal*)token)->m_AccessToken) : null;
        }
        finally { AuthTokenRelease(token); }
    }

    public unsafe void SignIn(string refreshToken, Action<Result> complete)
    {
        if (pending) return;
        // The game's IL2CPP delegate bridge does not support managed by-ref callbacks.
        var callback = GCHandle.Alloc((Action<LoginCallbackInfoInternal>)(data =>
        {
            pending = false;
            if (data.m_ResultCode == Result.Success) accountId = data.m_LocalUserId;
            complete(data.m_ResultCode);
        }));
        IntPtr token = IntPtr.Zero;
        try
        {
            token = Marshal.StringToCoTaskMemUTF8(refreshToken);
            var credentials = new CredentialsInternal
            {
                m_ApiVersion = AuthInterface.CredentialsApiLatest,
                m_Type = LoginCredentialType.RefreshToken,
                m_Token = token
            };
            var options = new LoginOptionsInternal
            {
                m_ApiVersion = AuthInterface.LoginApiLatest,
                m_Credentials = (IntPtr)(&credentials),
                m_ScopeFlags = AuthScopeFlags.BasicProfile,
                m_LoginFlags = LoginFlags.NoUserInterface
            };
            pending = true;
            AuthLogin(auth.InnerHandle, ref options, GCHandle.ToIntPtr(callback), OnLogin);
        }
        catch
        {
            pending = false;
            callback.Free();
            throw;
        }
        finally
        {
            if (token != IntPtr.Zero) Marshal.ZeroFreeCoTaskMemUTF8(token);
        }
    }

    private static unsafe void CompleteLogin(IntPtr callbackInfo)
    {
        var data = *(LoginCallbackInfoInternal*)callbackInfo;
        if (!Common.IsOperationComplete(data.m_ResultCode)) return;
        var handle = GCHandle.FromIntPtr(data.m_ClientData);
        var complete = (Action<LoginCallbackInfoInternal>)handle.Target!;
        handle.Free();
        try { complete(data); }
        catch (Exception error) { UnityEngine.Debug.LogError($"[AmongLLM] Epic Auth callback failed ({error.GetType().Name})."); }
    }

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate void LoginCallback(IntPtr callbackInfo);

    // Keep Auth's callback and token ownership on the native side of the IL2CPP boundary.
    [DllImport(NativeLibrary, EntryPoint = "_EOS_Auth_Login@16", ExactSpelling = true, CallingConvention = CallingConvention.StdCall)]
    private static extern void AuthLogin(IntPtr handle, ref LoginOptionsInternal options, IntPtr clientData, LoginCallback callback);

    [DllImport(NativeLibrary, EntryPoint = "_EOS_Auth_GetLoginStatus@8", ExactSpelling = true, CallingConvention = CallingConvention.StdCall)]
    private static extern LoginStatus AuthGetLoginStatus(IntPtr handle, IntPtr accountId);

    [DllImport(NativeLibrary, EntryPoint = "_EOS_Auth_CopyIdToken@12", ExactSpelling = true, CallingConvention = CallingConvention.StdCall)]
    private static extern Result AuthCopyIdToken(IntPtr handle, ref CopyIdTokenOptionsInternal options, out IntPtr token);

    [DllImport(NativeLibrary, EntryPoint = "_EOS_Auth_CopyUserAuthToken@16", ExactSpelling = true, CallingConvention = CallingConvention.StdCall)]
    private static extern Result AuthCopyUserAuthToken(IntPtr handle, ref CopyUserAuthTokenOptionsInternal options, IntPtr accountId, out IntPtr token);

    [DllImport(NativeLibrary, EntryPoint = "_EOS_Auth_IdToken_Release@4", ExactSpelling = true, CallingConvention = CallingConvention.StdCall)]
    private static extern void AuthIdTokenRelease(IntPtr token);

    [DllImport(NativeLibrary, EntryPoint = "_EOS_Auth_Token_Release@4", ExactSpelling = true, CallingConvention = CallingConvention.StdCall)]
    private static extern void AuthTokenRelease(IntPtr token);
}
