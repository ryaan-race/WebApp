using System.Buffers.Binary;
using System.Security.Cryptography;

namespace MdmServer.Services;

/// <summary>
/// Reads the APK v2/v3 Signing Block to recover the signing certificate, so we can hand
/// Android the robust <c>PROVISIONING_DEVICE_ADMIN_SIGNATURE_CHECKSUM</c> during device-owner
/// enrollment. That checksum is the URL-safe base64 SHA-256 of the signing certificate (DER),
/// and unlike the deprecated file-hash PACKAGE_CHECKSUM it keeps working on modern Android and
/// with v2/v3-only signed APKs (no v1/JAR signature required).
/// </summary>
public static class ApkSignature
{
    private const int V2Id = 0x7109871a;
    private const int V3Id = unchecked((int)0xf05368c0);
    private static readonly byte[] Magic = "APK Sig Block 42"u8.ToArray();

    /// <summary>
    /// Returns the URL-safe base64 SHA-256 of the signing certificate, or null if the APK is
    /// not v2/v3 signed or cannot be parsed.
    /// </summary>
    public static string? SignatureChecksum(string apkPath)
    {
        try
        {
            var bytes = File.ReadAllBytes(apkPath);
            var cert = FindCertificate(bytes);
            if (cert == null) return null;
            return Security.Base64Url(SHA256.HashData(cert));
        }
        catch { return null; }
    }

    private static byte[]? FindCertificate(byte[] b)
    {
        // Locate the End Of Central Directory record to find where the central directory starts.
        int eocd = FindEocd(b);
        if (eocd < 0) return null;
        uint cdOffset = BinaryPrimitives.ReadUInt32LittleEndian(b.AsSpan(eocd + 16, 4));
        if (cdOffset < 24 || cdOffset > b.Length) return null;

        // The APK Signing Block sits immediately before the central directory and ends with:
        // uint64 blockSize | 16-byte magic. blockSize covers everything after the first size field.
        int magicStart = (int)cdOffset - 16;
        if (magicStart < 0 || !b.AsSpan(magicStart, 16).SequenceEqual(Magic)) return null;
        long blockSize = BinaryPrimitives.ReadInt64LittleEndian(b.AsSpan(magicStart - 8, 8));
        long blockStart = cdOffset - blockSize - 8; // start of the leading size field
        if (blockStart < 0 || blockStart >= b.Length) return null;

        // Iterate id/value pairs. Pairs live between the two size fields.
        long pos = blockStart + 8;
        long pairsEnd = magicStart - 8;
        while (pos + 8 <= pairsEnd)
        {
            long pairLen = BinaryPrimitives.ReadInt64LittleEndian(b.AsSpan((int)pos, 8));
            if (pairLen < 4 || pos + 8 + pairLen > magicStart) break;
            int id = BinaryPrimitives.ReadInt32LittleEndian(b.AsSpan((int)pos + 8, 4));
            int valStart = (int)pos + 12;
            int valLen = (int)pairLen - 4;
            if (id == V2Id || id == V3Id)
            {
                var cert = CertFromV2V3(b, valStart, valLen);
                if (cert != null) return cert;
            }
            pos += 8 + pairLen;
        }
        return null;
    }

    // v2/v3 value: uint32 length-prefixed sequence of signers; each signer length-prefixed;
    // first inner element is signed_data (length-prefixed); its first element is digests
    // (length-prefixed, skipped), its second is certificates (length-prefixed sequence of
    // length-prefixed DER certs). All lengths are uint32 little-endian.
    private static byte[]? CertFromV2V3(byte[] b, int start, int len)
    {
        int p = start, end = start + len;
        if (!ReadLen(b, ref p, end, out int signersLen)) return null;        // signers sequence
        int signersEnd = p + signersLen;
        if (signersEnd > end) return null;
        if (!ReadLen(b, ref p, signersEnd, out int signerLen)) return null;   // first signer
        int signerEnd = p + signerLen;
        if (signerEnd > signersEnd) return null;
        if (!ReadLen(b, ref p, signerEnd, out int signedDataLen)) return null; // signed_data
        int signedDataEnd = p + signedDataLen;
        if (signedDataEnd > signerEnd) return null;
        if (!ReadLen(b, ref p, signedDataEnd, out int digestsLen)) return null; // digests (skip)
        p += digestsLen;
        if (p > signedDataEnd) return null;
        if (!ReadLen(b, ref p, signedDataEnd, out int certsLen)) return null;   // certificates seq
        int certsEnd = p + certsLen;
        if (certsEnd > signedDataEnd) return null;
        if (!ReadLen(b, ref p, certsEnd, out int certLen)) return null;         // first cert DER
        if (p + certLen > certsEnd) return null;
        var cert = new byte[certLen];
        Array.Copy(b, p, cert, 0, certLen);
        return cert;
    }

    private static bool ReadLen(byte[] b, ref int p, int end, out int len)
    {
        len = 0;
        if (p + 4 > end) return false;
        len = BinaryPrimitives.ReadInt32LittleEndian(b.AsSpan(p, 4));
        p += 4;
        return len >= 0 && p + len <= end;
    }

    private static int FindEocd(byte[] b)
    {
        // EOCD signature 0x06054b50, searched from the end (comment may follow).
        for (int i = b.Length - 22; i >= 0 && i >= b.Length - 22 - 0xFFFF; i--)
            if (b[i] == 0x50 && b[i + 1] == 0x4b && b[i + 2] == 0x05 && b[i + 3] == 0x06)
                return i;
        return -1;
    }
}
