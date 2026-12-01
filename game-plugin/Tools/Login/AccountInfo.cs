using AmongUs.Data;
using Il2CppInterop.Runtime.Attributes;

namespace AmongLLM.GamePlugin;

public sealed partial class BridgeBehaviour
{
    [HideFromIl2Cpp]
    private object GetAccountInfo(bool includeToken)
    {
        bool exists = DestroyableSingleton<EOSManager>.InstanceExists;
        EOSManager? eos = exists ? DestroyableSingleton<EOSManager>.Instance : null;
        string status = DataManager.Player?.Account?.LoginStatus.ToString() ?? "Unavailable";
        bool finished = exists && eos!.HasFinishedLoginFlow();
        bool loggedIn = status == EOSManager.AccountLoginStatus.LoggedIn.ToString();
        var data = new Dictionary<string, object?>
        {
            ["exists"] = exists,
            ["flowFinished"] = finished,
            ["loginStatus"] = status,
            ["loggedIn"] = loggedIn,
            ["ready"] = finished && loggedIn,
            ["platformType"] = Constants.GetPlatformType().ToString(),
            ["puid"] = exists && IsLoginReady() ? ReadAccountField(() => eos!.ProductUserId) : null,
            ["friendCode"] = exists && IsLoginReady() ? ReadAccountField(() => eos!.FriendCode) : null,
            ["tryingToLogin"] = exists && eos!.tryingToLogin
        };
        if (includeToken) data["userIdToken"] = exists ? ReadAccountField(() => eos!.UserIDToken) : null;
        return data;
    }

    private static string? ReadAccountField(Func<string?> read)
    {
        try { return read(); }
        catch { return null; } // Native identity fields may be absent while login initializes.
    }
}
