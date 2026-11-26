using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using NetworkDiagnostic.Core.Options;
using NetworkDiagnostic.Core.Validation;

namespace NetworkDiagnostic.Infrastructure.Settings;

/// <summary>
/// Password-protected settings export/import (v1.9.0). The whole settings
/// document — including the notification credentials, which are plain in
/// memory — is encrypted with AES-256-CBC under a PBKDF2-SHA256 key derived
/// from the user's password, with an HMAC-SHA256 (encrypt-then-MAC) over the
/// ciphertext so a wrong password or a tampered file fails cleanly instead
/// of producing garbage settings. The envelope is plain JSON with base64
/// fields, so the file is self-describing and portable between machines
/// (unlike the DPAPI protection used for settings at rest, which is tied to
/// one Windows user).
/// </summary>
public static class SettingsTransfer
{
    private const int Iterations = 100_000;
    private const string Format = "ndsp-settings";
    private const int FormatVersion = 1;

    private sealed record Envelope(string Format, int Version, string Salt, string Iv, string Mac, string Data);

    public static string Export(AppSettings settings, string password)
    {
        ArgumentNullException.ThrowIfNull(settings);
        if (string.IsNullOrEmpty(password))
            throw new ArgumentException("A password is required to protect the export.", nameof(password));
        var plain = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(settings, AppSettings.JsonOptions));
        var salt = RandomNumberGenerator.GetBytes(16);
        var iv = RandomNumberGenerator.GetBytes(16);
        var (key, macKey) = DeriveKeys(password, salt);
        byte[] cipher;
        using (var aes = Aes.Create())
        {
            aes.Key = key;
            aes.IV = iv;
            using var encryptor = aes.CreateEncryptor();
            cipher = encryptor.TransformFinalBlock(plain, 0, plain.Length);
        }
        var mac = HMACSHA256.HashData(macKey, cipher);
        var envelope = new Envelope(Format, FormatVersion,
            Convert.ToBase64String(salt), Convert.ToBase64String(iv),
            Convert.ToBase64String(mac), Convert.ToBase64String(cipher));
        return JsonSerializer.Serialize(envelope, AppSettings.JsonOptions);
    }

    /// <summary>Decrypts an export produced by <see cref="Export"/>.
    /// Throws <see cref="InvalidDataException"/> for a wrong password, a
    /// tampered file, or a file that is not a settings export.</summary>
    public static AppSettings Import(string envelopeJson, string password)
    {
        if (string.IsNullOrEmpty(password))
            throw new ArgumentException("The export password is required.", nameof(password));
        Envelope envelope;
        try
        {
            envelope = JsonSerializer.Deserialize<Envelope>(envelopeJson, AppSettings.JsonOptions)
                ?? throw new InvalidDataException("The file is not a settings export.");
        }
        catch (JsonException)
        {
            throw new InvalidDataException("The file is not a settings export.");
        }
        if (envelope.Format != Format || envelope.Version != FormatVersion)
            throw new InvalidDataException("The file is not a supported settings export.");
        byte[] salt, iv, mac, cipher;
        try
        {
            salt = Convert.FromBase64String(envelope.Salt);
            iv = Convert.FromBase64String(envelope.Iv);
            mac = Convert.FromBase64String(envelope.Mac);
            cipher = Convert.FromBase64String(envelope.Data);
        }
        catch (FormatException)
        {
            throw new InvalidDataException("The settings export is corrupted.");
        }
        var (key, macKey) = DeriveKeys(password, salt);
        var expectedMac = HMACSHA256.HashData(macKey, cipher);
        if (!CryptographicOperations.FixedTimeEquals(expectedMac, mac))
            throw new InvalidDataException("Wrong password or corrupted export (integrity check failed).");
        byte[] plain;
        try
        {
            using var aes = Aes.Create();
            aes.Key = key;
            aes.IV = iv;
            using var decryptor = aes.CreateDecryptor();
            plain = decryptor.TransformFinalBlock(cipher, 0, cipher.Length);
        }
        catch (CryptographicException)
        {
            throw new InvalidDataException("Wrong password or corrupted export.");
        }
        var imported = JsonSerializer.Deserialize<AppSettings>(plain, AppSettings.JsonOptions)
            ?? throw new InvalidDataException("The settings export contained no settings.");
        // v2.6.0 (Phase 3, item 4): a decryptable file can still carry values
        // no settings screen would accept (hand-edited / cross-version).
        // Reject it here so every importer gets the same validation.
        var validation = ValidateImported(imported);
        if (!validation.Valid)
            throw new InvalidDataException("The settings export is invalid: " + validation.Error);
        return imported;
    }

    /// <summary>Validates imported settings with the same rules the settings
    /// service applies on save (<see cref="InputValidator.ValidateSettings"/>).</summary>
    public static (bool Valid, string Error) ValidateImported(AppSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        return InputValidator.ValidateSettings(settings);
    }

    private static (byte[] Key, byte[] MacKey) DeriveKeys(string password, byte[] salt)
    {
        var material = Rfc2898DeriveBytes.Pbkdf2(password, salt, Iterations, HashAlgorithmName.SHA256, 64);
        return (material[..32], material[32..]);
    }
}
