using System;
using System.Security.Cryptography;
using System.Text;
using STS2Mobile.Platform;

namespace STS2Mobile.FullGame;

/// <summary>AES-GCM sealing of the Steam secrets under keys kept in the app's Keychain.</summary>
internal static class SteamKeychain
{
    public const int KeySize = 32;
    // A stored value is the format version, the nonce and the tag, followed by the ciphertext.
    private const byte FormatVersion = 1;
    private const int NonceSize = 12;
    private const int TagSize = 16;
    private const int NonceOffset = 1;
    private const int TagOffset = NonceOffset + NonceSize;
    private const int HeaderSize = TagOffset + TagSize;

    public static AppleKeychain Open() => new(AppleKeychain.ApplicationIdentifier() + ".steam");

    public static string Seal(byte[] key, string plaintext)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(plaintext);
        try
        {
            var result = new byte[HeaderSize + bytes.Length];
            result[0] = FormatVersion;
            RandomNumberGenerator.Fill(result.AsSpan(NonceOffset, NonceSize));
            using var aes = new AesGcm(key, TagSize);
            aes.Encrypt(result.AsSpan(NonceOffset, NonceSize), bytes, result.AsSpan(HeaderSize), result.AsSpan(TagOffset, TagSize));
            return Convert.ToBase64String(result);
        }
        finally { CryptographicOperations.ZeroMemory(bytes); }
    }

    public static string? Open(AppleKeychain keychain, string keyAccount, string ciphertext)
    {
        byte[]? key = null, plaintext = null;
        try
        {
            byte[] data = Convert.FromBase64String(ciphertext);
            if (data.Length < HeaderSize || data[0] != FormatVersion) return null;
            key = keychain.Read(keyAccount);
            if (key == null) return null;
            plaintext = new byte[data.Length - HeaderSize];
            using var aes = new AesGcm(key, TagSize);
            aes.Decrypt(data.AsSpan(NonceOffset, NonceSize), data.AsSpan(HeaderSize), data.AsSpan(TagOffset, TagSize), plaintext);
            return Encoding.UTF8.GetString(plaintext);
        }
        catch (FormatException) { return null; }
        catch (CryptographicException) { return null; }
        finally
        {
            if (key != null) CryptographicOperations.ZeroMemory(key);
            if (plaintext != null) CryptographicOperations.ZeroMemory(plaintext);
        }
    }
}
