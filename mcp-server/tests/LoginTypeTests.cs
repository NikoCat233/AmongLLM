using AmongLLM.Login;
using Xunit;

namespace AmongLLM.Server.Tests;

public sealed class LoginTypeTests
{
    [Theory]
    [InlineData("offline")]
    [InlineData(LoginTypeNames.Default)]
    [InlineData("epic")]
    public void PreservesTheWireName(string name)
    {
        Assert.True(LoginTypeNames.TryParse(name, out var type));
        Assert.Equal(name, type.ToWireName());
    }

    [Theory]
    [InlineData("Itch")]
    [InlineData("itch ")]
    [InlineData("3")]
    [InlineData("steam")]
    public void RejectsUnsupportedNames(string name) =>
        Assert.False(LoginTypeNames.TryParse(name, out _));
}
