using System.Security.Cryptography;
using STS2Mobile.Platform;
using STS2Mobile.Steam.Abstractions;

namespace STS2Mobile.FullGame;

/// <summary>The Steam refresh token's storage: a new Keychain key for each token, locked to the device owner when the player wants that.</summary>
public sealed class KeychainTokenVault : ITokenVault
{
    private const string KeyAccount = "steam-token-key-v1";
    private readonly AppleKeychain _keychain = SteamKeychain.Open();
    private readonly object _gate = new();

    public string Seal(string plaintext, bool lockToOwner, out bool locked)
    {
        lock (_gate)
        {
            byte[] key = RandomNumberGenerator.GetBytes(SteamKeychain.KeySize);
            try
            {
                locked = _keychain.Replace(KeyAccount, key, lockToOwner);
                return SteamKeychain.Seal(key, plaintext);
            }
            finally { CryptographicOperations.ZeroMemory(key); }
        }
    }

    // A locked key shows the system's Face ID or passcode prompt here and blocks until the player answers, so callers stay off the UI thread.
    public string? Open(string ciphertext)
    {
        lock (_gate) return SteamKeychain.Open(_keychain, KeyAccount, ciphertext);
    }

    public void DeleteKey()
    {
        lock (_gate) _keychain.Delete(KeyAccount);
    }
}
