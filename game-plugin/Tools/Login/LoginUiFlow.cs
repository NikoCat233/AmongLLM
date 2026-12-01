namespace AmongLLM.GamePlugin;

internal enum LoginUiAction { Wait, SignIn, ConfirmSuccess, SaveFriendCode, CloseFriendCode, Complete }

internal sealed record LoginUiState(
    bool AgePrompt = false, bool SignInPrompt = false, bool SuccessPrompt = false,
    bool FriendCodePrompt = false, bool FriendCodeSaved = false,
    bool Finished = false, bool LoggedIn = false, bool HasFriendCode = false,
    bool RequiresFriendCode = false, bool RequiresParent = false, bool Failed = false);

// Decisions are independent of Unity so repeated frames, backend waits and
// prompt ordering can be tested without submitting real account requests.
internal sealed class LoginUiFlow
{
    private bool signInSubmitted;
    private bool successConfirmed;
    private bool friendCodeSubmitted;
    private bool friendCodeClosed;
    public string Stage { get; private set; } = "platform login";

    // Only a definite backend rejection permits resubmission. A timeout with an
    // unknown outcome retains the flag across command retries.
    public void FriendCodeRejected() => friendCodeSubmitted = false;

    public LoginUiAction Advance(LoginUiState state)
    {
        if (state.Failed)
            throw new InvalidOperationException($"The game reported a login error during {Stage}. Inspect the account dialog and game logs.");
        if (state.RequiresParent)
            throw new InvalidOperationException("Login requires guardian verification. Complete the game's guardian flow before retrying; no permissions were overridden.");

        if (state.AgePrompt)
        {
            Stage = "age verification";
            return LoginUiAction.Wait;
        }
        if (state.SignInPrompt && !signInSubmitted)
        {
            Stage = "account creation";
            signInSubmitted = true;
            return LoginUiAction.SignIn;
        }
        if (state.SuccessPrompt)
        {
            Stage = "login success confirmation";
            if (successConfirmed) return LoginUiAction.Wait;
            successConfirmed = true;
            return LoginUiAction.ConfirmSuccess;
        }
        if (state.FriendCodePrompt)
        {
            Stage = "friend code registration";
            if (state.FriendCodeSaved && state.HasFriendCode)
            {
                if (friendCodeClosed) return LoginUiAction.Wait;
                friendCodeClosed = true;
                return LoginUiAction.CloseFriendCode;
            }
            if (friendCodeSubmitted) return LoginUiAction.Wait;
            friendCodeSubmitted = true;
            return LoginUiAction.SaveFriendCode;
        }
        if (state.Finished)
        {
            if (!state.LoggedIn)
                throw new InvalidOperationException("The game finished login without LoggedIn status. Inspect the account dialog and game logs.");
            if (!state.SignInPrompt && (!state.RequiresFriendCode || state.HasFriendCode))
                return LoginUiAction.Complete;
        }
        return LoginUiAction.Wait;
    }
}
