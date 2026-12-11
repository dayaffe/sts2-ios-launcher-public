namespace STS2Mobile.Steam.Abstractions;

/// <summary>
/// Encrypts one secret under a key of its own that is made new on each <see cref="Seal"/>, so storing a secret never has to unlock the
/// last key. A key can be locked to the device owner, so that reading it asks for Face ID, Touch ID or the passcode.
/// </summary>
public interface ITokenVault
{
    /// <summary>
    /// Encrypts <paramref name="plaintext"/>, with the key locked to the device owner when <paramref name="lockToOwner"/> and the device
    /// allows it. <paramref name="locked"/> says whether it was. Throws <see cref="InvalidOperationException"/> when the key store fails.
    /// </summary>
    string Seal(string plaintext, bool lockToOwner, out bool locked);

    /// <summary>
    /// Null when the key is gone or the value is not one it sealed. Throws <see cref="InvalidOperationException"/> when the key store fails,
    /// including when the owner did not unlock it.
    /// </summary>
    string? Open(string ciphertext);

    /// <summary>Deletes the key. Throws <see cref="InvalidOperationException"/> when the key store fails.</summary>
    void DeleteKey();
}
