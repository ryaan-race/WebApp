using System.Security.Cryptography;
using System.Text;
using System.Xml.Linq;
using Microsoft.AspNetCore.DataProtection.XmlEncryption;

namespace MdmServer.Services;

/// <summary>
/// Encrypts secrets at rest with AES-256-GCM. The 32-byte master key is taken from the
/// Mdm:MasterKey config/env value (a 32-byte base64 key, or any passphrase that is hashed
/// to 32 bytes) when set; otherwise it is generated once into {DataDir}/secret.key with
/// owner-only file permissions. Protected values carry an "enc:v1:" prefix so plaintext
/// written by older builds is still read transparently and upgraded on next write.
/// </summary>
public class SecretProtector
{
    private const string Prefix = "enc:v1:";
    private readonly byte[] _key;

    /// <summary>The raw 32-byte master key (used by the DataProtection XML encryptor).</summary>
    public byte[] MasterKey => _key;

    public SecretProtector(string dataRoot, string? configuredKey)
    {
        if (!string.IsNullOrWhiteSpace(configuredKey))
        {
            _key = DeriveFrom(configuredKey);
            return;
        }

        var path = Path.Combine(dataRoot, "secret.key");
        if (File.Exists(path))
        {
            var raw = Convert.FromBase64String(File.ReadAllText(path).Trim());
            _key = raw.Length == 32 ? raw : SHA256.HashData(raw);
        }
        else
        {
            _key = RandomNumberGenerator.GetBytes(32);
            File.WriteAllText(path, Convert.ToBase64String(_key));
            LockDown(path);
        }
    }

    private static byte[] DeriveFrom(string s)
    {
        // A 32-byte base64 key is used directly; anything else is hashed to a stable 32-byte key.
        try { var b = Convert.FromBase64String(s.Trim()); if (b.Length == 32) return b; } catch { /* not base64 */ }
        return SHA256.HashData(Encoding.UTF8.GetBytes(s));
    }

    public bool IsProtected(string? v) => v != null && v.StartsWith(Prefix, StringComparison.Ordinal);

    public string Protect(string plain)
    {
        var nonce = RandomNumberGenerator.GetBytes(12);
        var pt = Encoding.UTF8.GetBytes(plain);
        var ct = new byte[pt.Length];
        var tag = new byte[16];
        using var gcm = new AesGcm(_key, 16);
        gcm.Encrypt(nonce, pt, ct, tag);
        var blob = new byte[12 + 16 + ct.Length];
        Buffer.BlockCopy(nonce, 0, blob, 0, 12);
        Buffer.BlockCopy(tag, 0, blob, 12, 16);
        Buffer.BlockCopy(ct, 0, blob, 28, ct.Length);
        return Prefix + Convert.ToBase64String(blob);
    }

    public string Unprotect(string value)
    {
        if (!IsProtected(value)) return value; // back-compat: plaintext passes through unchanged
        var blob = Convert.FromBase64String(value.Substring(Prefix.Length));
        var nonce = blob.AsSpan(0, 12);
        var tag = blob.AsSpan(12, 16);
        var ct = blob.AsSpan(28);
        var pt = new byte[ct.Length];
        using var gcm = new AesGcm(_key, 16);
        gcm.Decrypt(nonce, ct, tag, pt);
        return Encoding.UTF8.GetString(pt);
    }

    private static void LockDown(string path)
    {
        try
        {
            if (!OperatingSystem.IsWindows())
                File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        }
        catch { /* best effort — directory perms still apply */ }
    }
}

/// <summary>Encrypts the DataProtection key ring at rest with the app master key (fixes the
/// "No XML encryptor configured — key may be persisted ... unencrypted" warning on Linux).</summary>
public sealed class AesGcmXmlEncryptor(SecretProtector protector) : IXmlEncryptor
{
    public EncryptedXmlInfo Encrypt(XElement plaintextElement)
    {
        var enc = protector.Protect(plaintextElement.ToString(SaveOptions.DisableFormatting));
        var el = new XElement("encryptedKey", new XElement("value", enc));
        return new EncryptedXmlInfo(el, typeof(AesGcmXmlDecryptor));
    }
}

/// <summary>Decrypts the DataProtection key ring. The DataProtection activator instantiates this
/// via a parameterless constructor (not DI), so the master-key protector is held statically — one
/// per process, set at startup.</summary>
public sealed class AesGcmXmlDecryptor : IXmlDecryptor
{
    internal static SecretProtector? Protector;

    public XElement Decrypt(XElement encryptedElement)
    {
        var enc = encryptedElement.Element("value")!.Value;
        return XElement.Parse(Protector!.Unprotect(enc));
    }
}
