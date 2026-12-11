using SteamKit2.Internal;
using STS2Mobile.Steam.Abstractions;
using STS2Mobile.Steam.Connection;

namespace STS2Mobile.Steam.Tests;

public sealed class SteamConnectionTests
{
    [Fact]
    public async Task DisposedConnectionNeverReadsTheTokenAgain()
    {
        int tokenReads = 0;
        var connection = new SteamConnection("player_one", () => { tokenReads++; return "refresh-token"; }, new QuietLogger());

        connection.Dispose();
        connection.Dispose();

        Assert.Throws<ObjectDisposedException>(connection.SignIn);
        Assert.Throws<ObjectDisposedException>(() => _ = connection.Apps);
        Assert.Throws<ObjectDisposedException>(() => _ = connection.Content);
        Assert.Throws<ObjectDisposedException>(() => _ = connection.Matchmaking);
        Assert.Throws<ObjectDisposedException>(() => _ = connection.SteamId);
        await Assert.ThrowsAsync<ObjectDisposedException>(() => connection.GetPersonaNamesAsync([76561198000000001]));
        await Assert.ThrowsAsync<ObjectDisposedException>(() => connection.SendCloudAsync<CPlayer_GetPlayerLinkDetails_Request, CPlayer_GetPlayerLinkDetails_Response>("Get", new()));
        await Assert.ThrowsAsync<ObjectDisposedException>(() => connection.SendPublishedFileAsync<CPlayer_GetPlayerLinkDetails_Request, CPlayer_GetPlayerLinkDetails_Response>("Get", new()));
        await Assert.ThrowsAsync<ObjectDisposedException>(connection.RevokeRefreshTokenAsync);
        Assert.Equal(0, tokenReads);
    }

    private sealed class QuietLogger : ILogger
    {
        public void Info(string tag, string message, Exception? exception = null) { }
        public void Warn(string tag, string message, Exception? exception = null) { }
        public void Error(string tag, string message, Exception? exception = null) { }
    }
}
