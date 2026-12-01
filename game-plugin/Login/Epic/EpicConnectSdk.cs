using System.Runtime.InteropServices;
using Epic.OnlineServices;
using Epic.OnlineServices.Connect;
using Il2CppInterop.Common;
using Il2CppInterop.Runtime;

namespace AmongLLM.GamePlugin;

internal static class EpicConnectSdk
{
    private static readonly LoginCallback OnLogin = CompleteLogin;
    private static readonly System.Reflection.FieldInfo InvokeMethod =
        Il2CppInteropUtils.GetIl2CppMethodInfoPointerFieldForGeneratedMethod(
            typeof(OnLoginCallback).GetMethod(nameof(OnLoginCallback.Invoke))!);

    public static unsafe void Login(ConnectInterface connect, string token, ExternalCredentialType type,
        Action<LoginCallbackInfoInternal> complete)
    {
        var state = GCHandle.Alloc(complete);
        IntPtr nativeToken = IntPtr.Zero;
        try
        {
            nativeToken = Marshal.StringToCoTaskMemUTF8(token);
            var credentials = new CredentialsInternal
            {
                m_ApiVersion = ConnectInterface.CredentialsApiLatest,
                m_Token = nativeToken,
                m_Type = type
            };
            var options = new LoginOptionsInternal
            {
                m_ApiVersion = ConnectInterface.LoginApiLatest,
                m_Credentials = (IntPtr)(&credentials)
            };
            ConnectLogin(connect.InnerHandle, ref options, GCHandle.ToIntPtr(state), OnLogin);
        }
        catch
        {
            state.Free();
            throw;
        }
        finally
        {
            if (nativeToken != IntPtr.Zero) Marshal.ZeroFreeCoTaskMemUTF8(nativeToken);
        }
    }

    public static unsafe void InvokeGameCallback(OnLoginCallback callback, LoginCallbackInfoInternal response)
    {
        var data = new LoginCallbackInfo { ResultCode = response.m_ResultCode };
        if (response.m_LocalUserId != IntPtr.Zero)
            data.LocalUserId = new ProductUserId { InnerHandle = response.m_LocalUserId };
        if (response.m_ContinuanceToken != IntPtr.Zero)
            data.ContinuanceToken = new ContinuanceToken { InnerHandle = response.m_ContinuanceToken };

        // The generated wrapper passes the box header for this ref value type.
        // Invoke the original game delegate with the unboxed LoginCallbackInfo address.
        var method = (IntPtr)InvokeMethod.GetValue(null)!;
        var args = stackalloc void*[1];
        args[0] = (void*)IL2CPP.il2cpp_object_unbox(data.Pointer);
        IntPtr exception = IntPtr.Zero;
        IL2CPP.il2cpp_runtime_invoke(method, callback.Pointer, args, ref exception);
        Il2CppException.RaiseExceptionIfNecessary(exception);
    }

    private static unsafe void CompleteLogin(IntPtr callbackInfo)
    {
        var response = *(LoginCallbackInfoInternal*)callbackInfo;
        if (!Common.IsOperationComplete(response.m_ResultCode)) return;
        var handle = GCHandle.FromIntPtr(response.m_ClientData);
        var complete = (Action<LoginCallbackInfoInternal>)handle.Target!;
        handle.Free();
        try { complete(response); }
        catch (Exception error) { UnityEngine.Debug.LogError($"[AmongLLM] Epic Connect callback failed ({error.GetType().Name})."); }
    }

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate void LoginCallback(IntPtr callbackInfo);

    [DllImport("EOSSDK-Win32-Shipping.dll", EntryPoint = "_EOS_Connect_Login@16", ExactSpelling = true, CallingConvention = CallingConvention.StdCall)]
    private static extern void ConnectLogin(IntPtr handle, ref LoginOptionsInternal options, IntPtr clientData, LoginCallback callback);
}
