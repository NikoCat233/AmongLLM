using Il2CppInterop.Runtime.Attributes;
using System.Collections;
using AmongUs.Data;
using UnityEngine;
using System.Text;

namespace AmongLLM.GamePlugin;

public sealed partial class BridgeBehaviour
{
    private IntPtr titleWindow;
    private string? originalWindowTitle;
    private string? customWindowTitle;
    private string? appliedWindowTitle;

    [HideFromIl2Cpp]
    private bool UpdateWindowTitle(SocketSession? session)
    {
        int? port = session is { IsActive: true } ? session.ServerPort : null;
        if (port == null && customWindowTitle == null && titleWindow == IntPtr.Zero)
            return true;
        if (!OperatingSystem.IsWindows())
            return false;

        if (titleWindow == IntPtr.Zero)
        {
            titleWindow = UnityWindow.FindUnityWindow(Environment.ProcessId);
            if (titleWindow == IntPtr.Zero)
                return false;
            var title = new StringBuilder(UnityWindow.GetWindowTextLength(titleWindow) + 1);
            UnityWindow.GetWindowText(titleWindow, title, title.Capacity);
            originalWindowTitle = title.ToString();
        }

        string nextTitle = customWindowTitle is { } titleText
            ? $"AmongLLM | {titleText}"
            : port.HasValue ? "AmongLLM" : originalWindowTitle ?? "";
        if (port is int serverPort)
        {
            string platform = "offline";
            string? identity = null;
            if (DestroyableSingleton<EOSManager>.InstanceExists && DataManager.IsPlayerLoaded &&
                DataManager.Player.Account.LoginStatus == EOSManager.AccountLoginStatus.LoggedIn)
            {
                var eos = DestroyableSingleton<EOSManager>.Instance;
                if (eos.HasFinishedLoginFlow())
                {
                    platform = Constants.GetPlatformData().Platform.ToString();
                    var friendCode = ReadAccountField(() => eos.FriendCode);
                    if (!string.IsNullOrWhiteSpace(friendCode))
                        identity = $"Friend Code {friendCode}";
                    else
                    {
                        var puid = ReadAccountField(() => eos.ProductUserId);
                        if (!string.IsNullOrWhiteSpace(puid))
                            identity = $"PUID {puid}";
                    }
                }
            }

            nextTitle += $" | MCP registered :{serverPort} | PID {Environment.ProcessId} | Instance {SocketClient.InstanceId} | Platform {platform}";
            if (identity != null)
                nextTitle += $" | {identity}";
        }
        if (nextTitle == appliedWindowTitle)
            return true;
        if (!UnityWindow.SetWindowText(titleWindow, nextTitle))
            return false;
        appliedWindowTitle = nextTitle;
        return true;
    }

    [HideFromIl2Cpp]
    private IEnumerator ApplyWindowSettings(int? width, int? height, int? fpsLimit, string? title, Action<object?> setResult)
    {
        if (fpsLimit is int fps)
        {
            DataManager.Settings.Video.VSync = false;
            QualitySettings.vSyncCount = 0;
            Application.targetFrameRate = fps;
        }
        if (width is int w && height is int h)
        {
            ResolutionManager.SetResolution(w, h, Screen.fullScreen);
            yield return null;
        }
        if (title != null)
        {
            customWindowTitle = title.Length == 0 ? null : title;
            if (!UpdateWindowTitle(socketClient?.CurrentSession))
                throw new InvalidOperationException("Could not set the game window title.");
        }
        setResult(new { width = Screen.width, height = Screen.height, fpsLimit = Application.targetFrameRate, title = appliedWindowTitle });
    }
}
