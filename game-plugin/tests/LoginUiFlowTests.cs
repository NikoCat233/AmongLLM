namespace AmongLLM.GamePlugin.Tests;

public sealed class LoginUiFlowTests
{
    [Fact]
    public void FirstAccountRunsAllPromptsAndWaitsForBackendBeforeClosingFriendCode()
    {
        var flow = new LoginUiFlow();
        Assert.Equal(LoginUiAction.Wait, flow.Advance(new()));
        Assert.Equal(LoginUiAction.SignIn, flow.Advance(new(SignInPrompt: true)));
        Assert.Equal(LoginUiAction.Wait, flow.Advance(new(SignInPrompt: true)));
        Assert.Equal(LoginUiAction.ConfirmSuccess, flow.Advance(new(SuccessPrompt: true, LoggedIn: true)));
        Assert.Equal(LoginUiAction.Wait, flow.Advance(new(SuccessPrompt: true, LoggedIn: true)));
        Assert.Equal(LoginUiAction.SaveFriendCode, flow.Advance(new(FriendCodePrompt: true, LoggedIn: true)));
        for (int i = 0; i < 100; i++)
            Assert.Equal(LoginUiAction.Wait, flow.Advance(new(FriendCodePrompt: true, LoggedIn: true)));
        // A nonempty field alone is insufficient: the native save-success UI
        // must confirm that the backend accepted the registration.
        Assert.Equal(LoginUiAction.Wait, flow.Advance(new(FriendCodePrompt: true, LoggedIn: true, HasFriendCode: true)));
        Assert.Equal(LoginUiAction.CloseFriendCode, flow.Advance(new(FriendCodePrompt: true, FriendCodeSaved: true, LoggedIn: true, HasFriendCode: true)));
        Assert.Equal(LoginUiAction.Wait, flow.Advance(new(FriendCodePrompt: true, FriendCodeSaved: true, Finished: true, LoggedIn: true, HasFriendCode: true)));
        Assert.Equal(LoginUiAction.Complete, flow.Advance(new(Finished: true, LoggedIn: true, RequiresFriendCode: true, HasFriendCode: true)));
    }

    [Fact]
    public void NativeFlowFinishAndLoggedInAndFriendCodeMustAllBeReady()
    {
        var flow = new LoginUiFlow();
        Assert.Equal(LoginUiAction.Wait, flow.Advance(new(LoggedIn: true, HasFriendCode: true)));
        Assert.Equal(LoginUiAction.Wait, flow.Advance(new(Finished: true, LoggedIn: true, RequiresFriendCode: true)));
        Assert.Equal(LoginUiAction.Complete, flow.Advance(new(Finished: true, LoggedIn: true, HasFriendCode: true, RequiresFriendCode: true)));
        Assert.Throws<InvalidOperationException>(() => new LoginUiFlow().Advance(new(Finished: true)));
    }

    [Fact]
    public void AccountsWithoutFriendPermissionCanFinishWithoutFriendCode()
    {
        Assert.Equal(LoginUiAction.Complete, new LoginUiFlow().Advance(new(Finished: true, LoggedIn: true)));
    }

    [Fact]
    public void OnlyAnExplicitFriendCodeRejectionAllowsAnotherSubmission()
    {
        var flow = new LoginUiFlow();
        var prompt = new LoginUiState(FriendCodePrompt: true);
        Assert.Equal(LoginUiAction.SaveFriendCode, flow.Advance(prompt));
        Assert.Equal(LoginUiAction.Wait, flow.Advance(prompt));
        flow.FriendCodeRejected();
        Assert.Equal(LoginUiAction.SaveFriendCode, flow.Advance(prompt));
        Assert.Equal(LoginUiAction.Wait, flow.Advance(prompt));
    }

    [Fact]
    public void AVisibleAgeGateWaitsForTheGameToFinishIt()
    {
        var flow = new LoginUiFlow();
        Assert.Equal(LoginUiAction.Wait, flow.Advance(new(AgePrompt: true)));
        Assert.Equal("age verification", flow.Stage);
        Assert.Equal(LoginUiAction.SignIn, flow.Advance(new(SignInPrompt: true)));
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public void GuardianAndGameErrorsNeverProduceSuccessOrMoreSubmissions(bool parent, bool failed)
    {
        var flow = new LoginUiFlow();
        Assert.Throws<InvalidOperationException>(() => flow.Advance(new(
            RequiresParent: parent, Failed: failed, AgePrompt: true, SignInPrompt: true,
            FriendCodePrompt: true, Finished: true, LoggedIn: true, HasFriendCode: true)));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public void ResumingAfterInterruptionDoesNotResubmitNativeWrites(int stage)
    {
        var flow = new LoginUiFlow();
        var state = stage switch
        {
            1 => new LoginUiState(SignInPrompt: true),
            2 => new LoginUiState(SuccessPrompt: true),
            _ => new LoginUiState(FriendCodePrompt: true)
        };
        Assert.NotEqual(LoginUiAction.Wait, flow.Advance(state));
        // Cancellation/disconnect stops advancement in ExecuteWork; a same-token
        // retry reuses this decision state rather than replaying the write.
        Assert.Equal(LoginUiAction.Wait, flow.Advance(state));
    }
}
