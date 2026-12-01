using System.Net;
using AmongLLM.Server.Mcp;
using Xunit;

namespace AmongLLM.Server.Tests;

public sealed class ItchOwnershipToolsTests
{
    [Theory]
    [InlineData(HttpStatusCode.OK, """{"owned_keys":[{"game_id":2522722},{"game_id":257677}]}""", true)]
    [InlineData(HttpStatusCode.OK, """{"owned_keys":[{"game_id":2522722}]}""", false)]
    [InlineData(HttpStatusCode.Forbidden, """{"errors":["insufficient scope"]}""", false)]
    public async Task ChecksOnlyTheDefaultOwnedKeysPage(HttpStatusCode status, string body, bool expected)
    {
        using var handler = new OwnedKeysHandler(status, body);
        using var client = new HttpClient(handler);

        Assert.Equal(expected, await ItchOwnershipTools.CheckItchOwnership("test-api-key", client, CancellationToken.None));
        Assert.Equal(1, handler.Requests);
    }

    private sealed class OwnedKeysHandler(HttpStatusCode status, string body) : HttpMessageHandler
    {
        public int Requests { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests++;
            Assert.Equal(HttpMethod.Get, request.Method);
            Assert.Equal("https://api.itch.io/profile/owned-keys", request.RequestUri!.AbsoluteUri);
            Assert.Equal("Bearer test-api-key", request.Headers.Authorization?.ToString());
            return Task.FromResult(new HttpResponseMessage(status) { Content = new StringContent(body) });
        }
    }
}
