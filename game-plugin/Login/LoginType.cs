namespace AmongLLM.Login;

internal enum LoginType { Offline, Itch, Epic }

internal static class LoginTypeNames
{
    public const string Default = "itch";
    public const string Options = "offline, itch, or epic";
    public const string InvalidTypeMessage = "loginType must be " + Options + ".";

    public static bool TryParse(string name, out LoginType type) =>
        Enum.TryParse(name, ignoreCase: true, out type) && Enum.IsDefined(typeof(LoginType), type)
        && string.Equals(name, type.ToWireName(), StringComparison.Ordinal);

    public static string ToWireName(this LoginType type) => type.ToString().ToLowerInvariant();
}
