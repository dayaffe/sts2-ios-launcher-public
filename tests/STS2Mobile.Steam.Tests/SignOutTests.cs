using System.Text;
using STS2Mobile.Launcher;
using STS2Mobile.Steam.Abstractions;
using STS2Mobile.Steam.Auth;

namespace STS2Mobile.Steam.Tests;

// The stored sign-in: what the file keeps, playing with it and no connection once Steam has confirmed ownership, and signing out, which
// asks Steam to end the sign-in and forgets it here whatever Steam says.
public sealed class SignOutTests : IDisposable
{
    private const ulong Player = 76561198000000001;
    private readonly string _root = Directory.CreateTempSubdirectory("sign-out-").FullName;
    private readonly FakeKeychain _keychain = new();
    private readonly FakeVault _vault = new();
    private string ProfileFile => Path.Combine(_root, "steam_profile.enc");
    private string TokenFile => Path.Combine(_root, "steam_refresh.enc");
    private string LegacyFile => Path.Combine(_root, "steam_credentials.enc");

    public void Dispose() => Directory.Delete(_root, true);

    private SteamCredentialStore Store()
    {
        var store = new SteamCredentialStore(_root, _keychain, _vault, new QuietLogger());
        store.Load();
        return store;
    }

    [Fact]
    public void TheProfileHoldsNoTokenAndTheTokenIsSealedApartLockedByDefault()
    {
        Assert.True(Store().Save("player_one", "refresh-token"));
        string profile = _keychain.Decrypt(File.ReadAllText(ProfileFile))!;
        Assert.DoesNotContain("refresh-token", profile);
        Assert.DoesNotContain("Guard", profile);
        Assert.True(_vault.Locked);
        Assert.Equal("refresh-token", _vault.Open(File.ReadAllText(TokenFile)));
        var reread = Store();
        Assert.Equal("player_one", reread.AccountName);
        Assert.True(reread.TokenLocked);
    }

    [Fact]
    public void LoadingAndPlayingOfflineNeverReadTheToken()
    {
        var stored = Store();
        stored.Save("player_one", "refresh-token");
        stored.RecordOwnership(Player, "Player One");
        _vault.Opened = 0;
        using var session = new SteamLoginSession(_root, _keychain, _vault, new QuietLogger(), (_, _, _) => Task.CompletedTask);
        Assert.True(session.PrepareToPlayAsync(CancellationToken.None).IsCompletedSuccessfully);
        Assert.Equal(Player, session.SteamId);
        Assert.False(session.Connection.IsConnected);
        Assert.Equal(0, _vault.Opened);
    }

    [Fact]
    public void TheTokenIsReadOnceWhenNeededAndAgainAfterItIsDropped()
    {
        Store().Save("player_one", "refresh-token");
        var store = Store();
        Assert.Equal("refresh-token", store.ReadRefreshToken());
        Assert.Equal("refresh-token", store.ReadRefreshToken());
        Assert.Equal(1, _vault.Opened);
        store.DropRefreshToken();
        Assert.Equal("refresh-token", store.ReadRefreshToken());
        Assert.Equal(2, _vault.Opened);
    }

    [Fact]
    public void ReleasingTheTokenBeforeTheGameMakesTheNextConnectionReadItAgain()
    {
        var stored = Store();
        stored.Save("player_one", "refresh-token");
        stored.RecordOwnership(Player, "Player One");
        using var session = new SteamLoginSession(_root, _keychain, _vault, new QuietLogger(), (_, _, _) => Task.CompletedTask);
        var launcherConnection = session.Connection;
        session.ReleaseRefreshToken();
        Assert.NotSame(launcherConnection, session.Connection);
        Assert.Equal(0, _vault.Opened);
    }

    [Fact]
    public void TheGamesConnectionReadsTheTokenWithoutTheStoreKeepingACopy()
    {
        var stored = Store();
        stored.Save("player_one", "refresh-token");
        stored.RecordOwnership(Player, "Player One");
        var store = Store();
        Assert.Equal("refresh-token", store.OpenRefreshToken());
        Assert.Equal("refresh-token", store.OpenRefreshToken());
        Assert.Equal(2, _vault.Opened);
        using var session = new SteamLoginSession(_root, _keychain, _vault, new QuietLogger(), (_, _, _) => Task.CompletedTask);
        var game = session.ConnectionForGame(signInOnce: true);
        Assert.Same(game, session.Connection);
        Assert.False(game.IsConnected);
        Assert.Equal(2, _vault.Opened);
    }

    [Fact]
    public void ADeclinedUnlockKeepsTheSignIn()
    {
        Store().Save("player_one", "refresh-token");
        var store = Store();
        _vault.Decline = true;
        var error = Assert.Throws<SteamTokenUnavailableException>(() => store.ReadRefreshToken());
        Assert.NotNull(error.InnerException);
        Assert.True(store.HasCredentials);
        Assert.True(File.Exists(TokenFile));
        _vault.Decline = false;
        Assert.Equal("refresh-token", store.ReadRefreshToken());
    }

    [Fact]
    public void ATokenWhoseKeyIsGoneIsRemovedAndTheSignInEnds()
    {
        Store().Save("player_one", "refresh-token");
        _vault.DeleteKey();
        var store = Store();
        Assert.Null(store.ReadRefreshToken());
        Assert.False(store.HasCredentials);
        Assert.False(File.Exists(TokenFile));
    }

    [Fact]
    public void TheLockCanBeTurnedOffAndOnAndTheChoiceOutlivesANewSignIn()
    {
        var store = Store();
        store.Save("player_one", "refresh-token");
        Assert.True(store.SetTokenLock(false));
        Assert.False(_vault.Locked);
        var reread = Store();
        Assert.False(reread.LockToken);
        Assert.False(reread.TokenLocked);
        Assert.Equal("refresh-token", reread.ReadRefreshToken());
        reread.Save("player_two", "other-token");
        Assert.False(_vault.Locked);
        Assert.True(reread.SetTokenLock(true));
        Assert.True(Store().TokenLocked);
    }

    [Fact]
    public void WithoutAPasscodeTheLockIsWantedButNotInUse()
    {
        _vault.NoPasscode = true;
        Store().Save("player_one", "refresh-token");
        var store = Store();
        Assert.True(store.LockToken);
        Assert.False(store.TokenLocked);
    }

    [Fact]
    public async Task TryRelockTokenSealsUnlockedTokenOnceAPasscodeIsAvailable()
    {
        _vault.NoPasscode = true;
        Store().Save("player_one", "refresh-token");
        _vault.Opened = 0;

        // Without a passcode, silent relock stays unlocked and keeps the token readable.
        using (var stillNoPasscode = new SteamLoginSession(_root, _keychain, _vault, new QuietLogger(), (_, _, _) => Task.CompletedTask))
        {
            Assert.True(stillNoPasscode.LockToken);
            Assert.False(stillNoPasscode.TokenLocked);
            Assert.False(await stillNoPasscode.TryRelockTokenAsync(CancellationToken.None));
            Assert.True(stillNoPasscode.LockToken);
            Assert.False(stillNoPasscode.TokenLocked);
        }

        // Once a passcode is set, silent relock locks the vault, persists TokenLocked, and caches no token.
        _vault.NoPasscode = false;
        _vault.Opened = 0;
        var store = Store();
        Assert.True(store.TryRelockToken());
        Assert.True(store.TokenLocked);
        Assert.True(_vault.Locked);
        Assert.Equal(1, _vault.Opened);
        Assert.Equal("refresh-token", store.ReadRefreshToken());
        Assert.Equal(2, _vault.Opened);

        // Already locked: TryRelockToken does not open the vault again.
        var reread = Store();
        Assert.True(reread.TokenLocked);
        Assert.True(reread.TryRelockToken());
        Assert.Equal(2, _vault.Opened);

        // When the player turned the lock off, TryRelockToken leaves it off.
        Assert.True(reread.SetTokenLock(false));
        Assert.False(reread.TryRelockToken());
        Assert.False(reread.LockToken);
        Assert.False(reread.TokenLocked);
    }

    [Fact]
    public void ASignInFromTheSingleOldFileMovesToTheTwoFiles()
    {
        File.WriteAllText(LegacyFile, _keychain.Encrypt($"{{\"AccountName\":\"player_one\",\"RefreshToken\":\"refresh-token\",\"SteamId\":{Player},\"PersonaName\":\"Player One\"}}"));
        var store = Store();
        Assert.True(store.OwnershipConfirmed);
        Assert.Equal("Player One", store.PersonaName);
        Assert.False(File.Exists(LegacyFile));
        Assert.True(store.TokenLocked);
        Assert.Equal("refresh-token", _vault.Open(File.ReadAllText(TokenFile)));
        var reread = Store();
        Assert.True(reread.OwnershipConfirmed);
        Assert.Equal("refresh-token", reread.ReadRefreshToken());
    }

    [Fact]
    public void AnOldFileThatCannotBeMovedYetStillSignsInAndStays()
    {
        File.WriteAllText(LegacyFile, _keychain.Encrypt("{\"AccountName\":\"player_one\",\"RefreshToken\":\"refresh-token\"}"));
        _vault.FailSeal = true;
        var store = Store();
        Assert.True(store.HasCredentials);
        Assert.Equal("refresh-token", store.ReadRefreshToken());
        Assert.True(File.Exists(LegacyFile));
        _vault.FailSeal = false;
        Assert.True(Store().HasCredentials);
        Assert.False(File.Exists(LegacyFile));
    }

    [Fact]
    public void AnOldFileThatStillHasSteamGuardDataIsRead()
    {
        File.WriteAllText(LegacyFile, _keychain.Encrypt("{\"AccountName\":\"player_one\",\"RefreshToken\":\"refresh-token\",\"GuardData\":\"old\"}"));
        var store = Store();
        Assert.True(store.HasCredentials);
        Assert.Equal("refresh-token", store.ReadRefreshToken());
        // Written before offline play: the sign-in works, and the next Play asks Steam once.
        Assert.False(store.OwnershipConfirmed);
        Assert.Null(store.SteamId);
    }

    [Fact]
    public void ANewSignInIsNotConfirmedUntilSteamHasCheckedIt()
    {
        var store = Store();
        Assert.Throws<InvalidOperationException>(() => store.RecordOwnership(Player, "Name"));
        Assert.True(store.Save("player_one", "refresh-token"));
        Assert.False(store.OwnershipConfirmed);
        Assert.Null(store.SteamId);
        Assert.Throws<ArgumentException>(() => store.RecordOwnership(0, "Name"));
        Assert.False(store.OwnershipConfirmed);
    }

    [Fact]
    public void ConfirmedOwnershipIsKeptEncryptedWithTheSignIn()
    {
        var store = Store();
        store.Save("player_one", "refresh-token");
        Assert.True(store.RecordOwnership(Player, "Player One"));
        Assert.Contains($"\"SteamId\":{Player}", _keychain.Decrypt(File.ReadAllText(ProfileFile))!);

        var reread = Store();
        Assert.True(reread.OwnershipConfirmed);
        Assert.Equal(Player, reread.SteamId);
        Assert.Equal("Player One", reread.PersonaName);
        Assert.Equal("refresh-token", reread.ReadRefreshToken());
    }

    [Fact]
    public void ANameSteamDidNotSendKeepsTheOneStoredForTheSameAccount()
    {
        var store = Store();
        store.Save("player_one", "refresh-token");
        store.RecordOwnership(Player, "Player One");
        store.RecordOwnership(Player, null);
        Assert.Equal("Player One", Store().PersonaName);
        store.RecordOwnership(Player, "Renamed");
        Assert.Equal("Renamed", Store().PersonaName);
        store.RecordOwnership(Player + 1, null);
        Assert.Null(Store().PersonaName);
    }

    [Fact]
    public void SigningInAgainNeedsItsOwnOwnershipCheck()
    {
        var store = Store();
        store.Save("player_one", "refresh-token");
        store.RecordOwnership(Player, "Player One");
        store.Save("player_two", "other-token");
        Assert.False(store.OwnershipConfirmed);
        Assert.False(Store().OwnershipConfirmed);
        Assert.Null(Store().PersonaName);
    }

    [Fact]
    public void ACheckThatFailsLaterKeepsTheSignInButEndsPlayWithoutSteam()
    {
        var store = Store();
        store.Save("player_one", "refresh-token");
        store.RecordOwnership(Player, "Player One");
        Assert.True(store.ForgetOwnership());
        Assert.False(store.OwnershipConfirmed);
        var reread = Store();
        Assert.True(reread.HasCredentials);
        Assert.False(reread.OwnershipConfirmed);
        Assert.Null(reread.PersonaName);
    }

    [Fact]
    public void AConfirmedSignInPlaysWithItsStoredIdentityAndNoConnection()
    {
        var stored = Store();
        stored.Save("player_one", "refresh-token");
        stored.RecordOwnership(Player, "Player One");
        using var session = new SteamLoginSession(_root, _keychain, _vault, new QuietLogger(), (_, _, _) => Task.CompletedTask);

        Assert.True(session.OwnershipConfirmed);
        Assert.True(session.PrepareToPlayAsync(CancellationToken.None).IsCompletedSuccessfully);
        Assert.Equal(Player, session.SteamId);
        Assert.Equal("Player One", session.PlayerName);
        // Lobbies get a connection that has not connected; it connects when first used.
        Assert.False(session.Connection.IsConnected);
    }

    [Fact]
    public void WithoutAStoredSteamNameThePlayerIsNotCalledByTheAccountName()
    {
        var stored = Store();
        stored.Save("player_one", "refresh-token");
        stored.RecordOwnership(Player, null);
        using var session = new SteamLoginSession(_root, _keychain, _vault, new QuietLogger(), (_, _, _) => Task.CompletedTask);
        Assert.Equal("Player", session.PlayerName);
    }

    [Fact]
    public async Task SigningOutEndsPlayWithoutSteam()
    {
        var stored = Store();
        stored.Save("player_one", "refresh-token");
        stored.RecordOwnership(Player, "Player One");
        using var session = new SteamLoginSession(_root, _keychain, _vault, new QuietLogger(), (_, _, _) => Task.CompletedTask);
        await session.SignOutAsync(CancellationToken.None);

        Assert.False(session.OwnershipConfirmed);
        Assert.Throws<InvalidOperationException>(() => session.SteamId);
        Assert.Throws<InvalidOperationException>(() => session.Connection);
        // With no sign-in, Play stops before anything goes to Steam.
        await Assert.ThrowsAsync<InvalidOperationException>(() => session.PrepareToPlayAsync(CancellationToken.None));
        Assert.False(Store().OwnershipConfirmed);
    }

    [Fact]
    public void DeleteRemovesTheFilesAndTheKeys()
    {
        var store = Store();
        store.Save("player_one", "refresh-token");
        Assert.True(store.Delete());
        Assert.False(store.HasCredentials);
        Assert.False(File.Exists(ProfileFile));
        Assert.False(File.Exists(TokenFile));
        Assert.False(_keychain.HasKey);
        Assert.False(_vault.HasKey);
        Assert.False(Store().HasCredentials);
    }

    [Fact]
    public void AKeychainFailureStillLeavesNoSignIn()
    {
        var store = Store();
        store.Save("player_one", "refresh-token");
        _keychain.FailDelete = true;
        _vault.FailDelete = true;
        Assert.True(store.Delete());
        Assert.False(File.Exists(ProfileFile));
        Assert.False(Store().HasCredentials);
    }

    [Fact]
    public void AProfileWhoseKeyIsGoneIsRemovedOnLoadWithItsToken()
    {
        Store().Save("player_one", "refresh-token");
        _keychain.DeleteKey();
        Assert.False(Store().HasCredentials);
        Assert.False(File.Exists(ProfileFile));
        Assert.False(File.Exists(TokenFile));
    }

    [Fact]
    public async Task SignOutRevokesTheStoredTokenThenForgetsIt()
    {
        Store().Save("player_one", "refresh-token");
        var revoked = new List<(string, string)>();
        using var session = new SteamLoginSession(_root, _keychain, _vault, new QuietLogger(), (account, token, _) => { revoked.Add((account, token)); return Task.CompletedTask; });
        Assert.True(session.HasStoredCredentials);
        var result = await session.SignOutAsync(CancellationToken.None);
        Assert.Equal(new SignOutResult(Revoked: true, Forgotten: true), result);
        Assert.Equal([("player_one", "refresh-token")], revoked);
        Assert.False(session.HasStoredCredentials);
        Assert.False(File.Exists(ProfileFile));
        Assert.False(File.Exists(TokenFile));
        Assert.False(_keychain.HasKey);
    }

    [Fact]
    public async Task ASteamFailureDoesNotKeepTheSignIn()
    {
        Store().Save("player_one", "refresh-token");
        using var session = new SteamLoginSession(_root, _keychain, _vault, new QuietLogger(), (_, _, _) => throw new TimeoutException("Steam connection timed out"));
        var result = await session.SignOutAsync(CancellationToken.None);
        Assert.Equal(new SignOutResult(Revoked: false, Forgotten: true), result);
        Assert.False(session.HasStoredCredentials);
        Assert.False(Store().HasCredentials);
    }

    [Fact]
    public async Task GivingUpOnSteamStillSignsOutHere()
    {
        Store().Save("player_one", "refresh-token");
        using var session = new SteamLoginSession(_root, _keychain, _vault, new QuietLogger(), (_, _, wait) => Task.Delay(Timeout.Infinite, wait));
        using var stop = new CancellationTokenSource(TimeSpan.FromMilliseconds(50));
        var result = await session.SignOutAsync(stop.Token);
        Assert.Equal(new SignOutResult(Revoked: false, Forgotten: true), result);
        Assert.False(session.HasStoredCredentials);
    }

    [Fact]
    public void TheNoticeSaysWhetherSteamWasTold()
    {
        Assert.True(SignOut.Result(new(Revoked: true, Forgotten: true)).Succeeded);
        var local = SignOut.Result(new(Revoked: false, Forgotten: true));
        Assert.False(local.Succeeded);
        Assert.Contains("could not be told", local.Text);
        Assert.Contains("Authorized Devices", local.Text);
        Assert.Contains("may come back", SignOut.Result(new(Revoked: false, Forgotten: false)).Text);
        foreach (bool revoked in new[] { true, false })
            foreach (bool forgotten in new[] { true, false })
                Assert.Contains("saves are still on this iPhone", SignOut.Result(new(revoked, forgotten)).Text);
    }

    /// <summary>Stands in for the Keychain-backed storage: reversible "encryption" that stops working once the key is deleted.</summary>
    private sealed class FakeKeychain : ISecureStorage
    {
        public bool HasKey { get; private set; }
        public bool FailDelete { get; set; }

        public string? Encrypt(string plaintext)
        {
            HasKey = true;
            return Convert.ToBase64String(Encoding.UTF8.GetBytes(plaintext));
        }

        public string? Decrypt(string ciphertext) => HasKey ? Encoding.UTF8.GetString(Convert.FromBase64String(ciphertext)) : null;

        public void DeleteKey()
        {
            if (FailDelete) throw new InvalidOperationException("Keychain delete failed with status -1");
            HasKey = false;
        }
    }

    /// <summary>Stands in for the Keychain token vault: a fresh key per seal, which can be locked, declined or missing.</summary>
    private sealed class FakeVault : ITokenVault
    {
        private int _keys, _key;
        public bool HasKey => _key != 0;
        public bool Locked { get; private set; }
        public bool NoPasscode { get; set; }
        public bool Decline { get; set; }
        public bool FailSeal { get; set; }
        public bool FailDelete { get; set; }
        public int Opened { get; set; }

        public string Seal(string plaintext, bool lockToOwner, out bool locked)
        {
            if (FailSeal) throw new InvalidOperationException("Keychain write failed.");
            _key = ++_keys;
            Locked = locked = lockToOwner && !NoPasscode;
            return _key + ":" + plaintext;
        }

        public string? Open(string ciphertext)
        {
            if (Locked && Decline) throw new InvalidOperationException("Keychain read failed with status -128");
            Opened++;
            string[] parts = ciphertext.Split(':', 2);
            return HasKey && parts[0] == _key.ToString() ? parts[1] : null;
        }

        public void DeleteKey()
        {
            if (FailDelete) throw new InvalidOperationException("Keychain delete failed with status -1");
            _key = 0;
        }
    }

    private sealed class QuietLogger : ILogger
    {
        public void Info(string tag, string message, Exception? exception = null) { }
        public void Warn(string tag, string message, Exception? exception = null) { }
        public void Error(string tag, string message, Exception? exception = null) { }
    }
}
