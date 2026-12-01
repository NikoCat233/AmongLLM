namespace AmongLLM.GamePlugin;

internal readonly record struct LoginCredential(string? Token, string? Kind = null);

internal abstract class OnlineLoginSession
{
    public static OnlineLoginSession? Active { get; set; }

    public abstract Platforms Platform { get; }
    public abstract string? Failure { get; }
    public abstract string? Stage { get; }
    public abstract bool UsesManager(EOSManager eos);
}
