using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using UniBackup.Core.Interfaces;
using UniBackup.Core.Models;

namespace UniBackup.Infrastructure.Security;

public class CredentialProtector : ICredentialProtector
{
    public const string EncPrefix = "enc:";
    public const string AesGcmPrefix = "aesgcm:";

    private const byte EnvelopeVersion = 1;
    private const int DekSize = 32;   // AES-256
    private const int NonceSize = 12; // 96-bit GCM nonce
    private const int TagSize = 16;   // 128-bit GCM auth tag

    private static readonly byte[] DpapiEntropy = Encoding.UTF8.GetBytes("UniBackup.CredentialProtector.v1");
    private static readonly byte[] LegacyKey = MD5.HashData(Encoding.UTF8.GetBytes("ERP")); // 16 bytes

    // 16-byte 3DES key needs to be 24 bytes in .NET (Key1 + Key2 + Key1)
    private static byte[] GetTripleDesKey()
    {
        var key24 = new byte[24];
        Buffer.BlockCopy(LegacyKey, 0, key24, 0, 16);
        Buffer.BlockCopy(LegacyKey, 0, key24, 16, 8); // duplicate first 8 bytes
        return key24;
    }

    /// <summary>Legacy 3DES-ECB encryption kept only for backward-compatibility tests.</summary>
    public string Encrypt(string plainText)
    {
        if (string.IsNullOrEmpty(plainText)) return "";

        using var des = TripleDES.Create();
        des.Key = GetTripleDesKey();
        des.Mode = CipherMode.ECB;
        des.Padding = PaddingMode.PKCS7;

        using var encryptor = des.CreateEncryptor();
        var plainBytes = Encoding.UTF8.GetBytes(plainText);
        var cipherBytes = encryptor.TransformFinalBlock(plainBytes, 0, plainBytes.Length);
        return Convert.ToBase64String(cipherBytes);
    }

    /// <summary>Legacy 3DES-ECB decryption kept for read-only migration of old enc: configs.</summary>
    public string Decrypt(string cipherText)
    {
        if (string.IsNullOrEmpty(cipherText)) return "";

        try
        {
            using var des = TripleDES.Create();
            des.Key = GetTripleDesKey();
            des.Mode = CipherMode.ECB;
            des.Padding = PaddingMode.PKCS7;

            using var decryptor = des.CreateDecryptor();
            var cipherBytes = Convert.FromBase64String(cipherText);
            var plainBytes = decryptor.TransformFinalBlock(cipherBytes, 0, cipherBytes.Length);
            return Encoding.UTF8.GetString(plainBytes);
        }
        catch
        {
            return "";
        }
    }

    /// <summary>
    /// Seals a secret using envelope encryption: AES-256-GCM with a per-value random DEK
    /// wrapped by Windows DPAPI (LocalMachine scope so both the UI and Windows Service can unseal).
    /// Idempotent if the value already carries the aesgcm: or legacy enc: prefix.
    /// </summary>
    public string Seal(string plainText)
    {
        if (string.IsNullOrEmpty(plainText)
            || plainText.StartsWith(AesGcmPrefix, StringComparison.Ordinal)
            || plainText.StartsWith(EncPrefix, StringComparison.Ordinal))
        {
            return plainText ?? "";
        }

        var dek = new byte[DekSize];
        var nonce = new byte[NonceSize];
        var tag = new byte[TagSize];
        var plainBytes = Encoding.UTF8.GetBytes(plainText);
        var cipherBytes = new byte[plainBytes.Length];

        try
        {
            RandomNumberGenerator.Fill(dek);
            RandomNumberGenerator.Fill(nonce);

            using (var gcm = new AesGcm(dek, TagSize))
            {
                gcm.Encrypt(nonce, plainBytes, cipherBytes, tag, DpapiEntropy);
            }

            var wrappedDek = DpapiProtect(dek, DpapiEntropy);
            if (wrappedDek.Length > ushort.MaxValue)
                throw new CryptographicException("DPAPI-wrapped key exceeded envelope length limit.");

            // [version:1][wrappedDekLen:2 LE][wrappedDek][nonce:12][tag:16][ciphertext]
            var envelope = new byte[1 + 2 + wrappedDek.Length + NonceSize + TagSize + cipherBytes.Length];
            var offset = 0;
            envelope[offset++] = EnvelopeVersion;
            BinaryPrimitives.WriteUInt16LittleEndian(envelope.AsSpan(offset, 2), (ushort)wrappedDek.Length);
            offset += 2;
            Buffer.BlockCopy(wrappedDek, 0, envelope, offset, wrappedDek.Length);
            offset += wrappedDek.Length;
            Buffer.BlockCopy(nonce, 0, envelope, offset, NonceSize);
            offset += NonceSize;
            Buffer.BlockCopy(tag, 0, envelope, offset, TagSize);
            offset += TagSize;
            Buffer.BlockCopy(cipherBytes, 0, envelope, offset, cipherBytes.Length);

            return AesGcmPrefix + Convert.ToBase64String(envelope);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(dek);
            CryptographicOperations.ZeroMemory(plainBytes);
        }
    }

    /// <summary>
    /// Unseals an aesgcm: secret via DPAPI + AES-256-GCM, or falls back to read-only
    /// legacy enc: 3DES-ECB decryption for old configuration files.
    /// </summary>
    public string Unseal(string sealedValue)
    {
        if (string.IsNullOrEmpty(sealedValue))
            return sealedValue ?? "";

        if (sealedValue.StartsWith(AesGcmPrefix, StringComparison.Ordinal))
            return UnsealAesGcm(sealedValue[AesGcmPrefix.Length..]);

        if (sealedValue.StartsWith(EncPrefix, StringComparison.Ordinal))
            return Decrypt(sealedValue[EncPrefix.Length..]);

        return sealedValue;
    }

    private static string UnsealAesGcm(string base64Envelope)
    {
        byte[]? dek = null;
        byte[]? plainBytes = null;
        try
        {
            var envelope = Convert.FromBase64String(base64Envelope);
            if (envelope.Length < 1 + 2 + NonceSize + TagSize)
                return "";

            var offset = 0;
            if (envelope[offset++] != EnvelopeVersion)
                return "";

            int wrappedDekLen = BinaryPrimitives.ReadUInt16LittleEndian(envelope.AsSpan(offset, 2));
            offset += 2;

            if (wrappedDekLen <= 0 || envelope.Length < offset + wrappedDekLen + NonceSize + TagSize)
                return "";

            var wrappedDek = new byte[wrappedDekLen];
            Buffer.BlockCopy(envelope, offset, wrappedDek, 0, wrappedDekLen);
            offset += wrappedDekLen;

            var nonce = envelope.AsSpan(offset, NonceSize);
            offset += NonceSize;

            var tag = envelope.AsSpan(offset, TagSize);
            offset += TagSize;

            var cipherBytes = envelope.AsSpan(offset);

            dek = DpapiUnprotect(wrappedDek, DpapiEntropy);
            if (dek.Length != DekSize)
                return "";

            plainBytes = new byte[cipherBytes.Length];
            using var gcm = new AesGcm(dek, TagSize);
            gcm.Decrypt(nonce, cipherBytes, tag, plainBytes, DpapiEntropy);

            return Encoding.UTF8.GetString(plainBytes);
        }
        catch
        {
            return "";
        }
        finally
        {
            if (dek != null) CryptographicOperations.ZeroMemory(dek);
            if (plainBytes != null) CryptographicOperations.ZeroMemory(plainBytes);
        }
    }

    #region Windows DPAPI P/Invoke (crypt32.dll)

    private const uint CRYPTPROTECT_UI_FORBIDDEN = 0x1;
    private const uint CRYPTPROTECT_LOCAL_MACHINE = 0x4;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DATA_BLOB
    {
        public int cbData;
        public IntPtr pbData;
    }

    [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CryptProtectData(
        ref DATA_BLOB pDataIn,
        string? szDataDescr,
        ref DATA_BLOB pOptionalEntropy,
        IntPtr pvReserved,
        IntPtr pPromptStruct,
        uint dwFlags,
        out DATA_BLOB pDataOut);

    [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CryptUnprotectData(
        ref DATA_BLOB pDataIn,
        IntPtr ppszDataDescr,
        ref DATA_BLOB pOptionalEntropy,
        IntPtr pvReserved,
        IntPtr pPromptStruct,
        uint dwFlags,
        out DATA_BLOB pDataOut);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr LocalFree(IntPtr hMem);

    private static byte[] DpapiProtect(byte[] data, byte[] entropy)
    {
        var dataIn = CreateBlob(data);
        var entropyBlob = CreateBlob(entropy);
        DATA_BLOB dataOut = default;
        try
        {
            if (!CryptProtectData(
                ref dataIn,
                null,
                ref entropyBlob,
                IntPtr.Zero,
                IntPtr.Zero,
                CRYPTPROTECT_UI_FORBIDDEN | CRYPTPROTECT_LOCAL_MACHINE,
                out dataOut))
            {
                throw new CryptographicException(Marshal.GetLastWin32Error());
            }

            var result = new byte[dataOut.cbData];
            Marshal.Copy(dataOut.pbData, result, 0, dataOut.cbData);
            return result;
        }
        finally
        {
            FreeInputBlob(ref dataIn);
            FreeInputBlob(ref entropyBlob);
            if (dataOut.pbData != IntPtr.Zero) LocalFree(dataOut.pbData);
        }
    }

    private static byte[] DpapiUnprotect(byte[] protectedData, byte[] entropy)
    {
        var dataIn = CreateBlob(protectedData);
        var entropyBlob = CreateBlob(entropy);
        DATA_BLOB dataOut = default;
        try
        {
            if (!CryptUnprotectData(
                ref dataIn,
                IntPtr.Zero,
                ref entropyBlob,
                IntPtr.Zero,
                IntPtr.Zero,
                CRYPTPROTECT_UI_FORBIDDEN | CRYPTPROTECT_LOCAL_MACHINE,
                out dataOut))
            {
                throw new CryptographicException(Marshal.GetLastWin32Error());
            }

            var result = new byte[dataOut.cbData];
            Marshal.Copy(dataOut.pbData, result, 0, dataOut.cbData);
            return result;
        }
        finally
        {
            FreeInputBlob(ref dataIn);
            FreeInputBlob(ref entropyBlob);
            if (dataOut.pbData != IntPtr.Zero) LocalFree(dataOut.pbData);
        }
    }

    private static DATA_BLOB CreateBlob(byte[] bytes)
    {
        var ptr = Marshal.AllocHGlobal(bytes.Length);
        Marshal.Copy(bytes, 0, ptr, bytes.Length);
        return new DATA_BLOB { cbData = bytes.Length, pbData = ptr };
    }

    private static void FreeInputBlob(ref DATA_BLOB blob)
    {
        if (blob.pbData != IntPtr.Zero)
        {
            // Zero sensitive key material before freeing
            var zeros = new byte[blob.cbData];
            Marshal.Copy(zeros, 0, blob.pbData, blob.cbData);
            Marshal.FreeHGlobal(blob.pbData);
            blob.pbData = IntPtr.Zero;
            blob.cbData = 0;
        }
    }

    #endregion

    public void SealConfig(AppConfig config)
    {
        if (!string.IsNullOrEmpty(config.Aws.AccessKeyId))
            config.Aws.AccessKeyId = Seal(config.Aws.AccessKeyId);

        if (!string.IsNullOrEmpty(config.Aws.SecretAccessKey))
            config.Aws.SecretAccessKey = Seal(config.Aws.SecretAccessKey);

        if (!string.IsNullOrEmpty(config.GDrive?.ClientSecret))
            config.GDrive.ClientSecret = Seal(config.GDrive.ClientSecret);

        if (!string.IsNullOrEmpty(config.Email.Password))
            config.Email.Password = Seal(config.Email.Password);

        if (!string.IsNullOrEmpty(config.Security?.AccessPassword))
            config.Security.AccessPassword = Seal(config.Security.AccessPassword);

        if (!string.IsNullOrEmpty(config.Azure?.ConnectionString))
            config.Azure.ConnectionString = Seal(config.Azure.ConnectionString);

        if (!string.IsNullOrEmpty(config.Sftp?.Password))
            config.Sftp.Password = Seal(config.Sftp.Password);

        if (!string.IsNullOrEmpty(config.Ftp?.Password))
            config.Ftp.Password = Seal(config.Ftp.Password);

        if (!string.IsNullOrEmpty(config.WebDav?.Password))
            config.WebDav.Password = Seal(config.WebDav.Password);

        if (!string.IsNullOrEmpty(config.Dropbox?.AccessToken))
            config.Dropbox.AccessToken = Seal(config.Dropbox.AccessToken);

        if (!string.IsNullOrEmpty(config.OneDrive?.AccessToken))
            config.OneDrive.AccessToken = Seal(config.OneDrive.AccessToken);

        if (!string.IsNullOrEmpty(config.Box?.AccessToken))
            config.Box.AccessToken = Seal(config.Box.AccessToken);

        if (!string.IsNullOrEmpty(config.Proxy?.Password))
            config.Proxy.Password = Seal(config.Proxy.Password);
    }

    public void UnsealConfig(AppConfig config)
    {
        if (!string.IsNullOrEmpty(config.Aws.AccessKeyId))
            config.Aws.AccessKeyId = Unseal(config.Aws.AccessKeyId);

        if (!string.IsNullOrEmpty(config.Aws.SecretAccessKey))
            config.Aws.SecretAccessKey = Unseal(config.Aws.SecretAccessKey);

        if (!string.IsNullOrEmpty(config.GDrive?.ClientSecret))
            config.GDrive.ClientSecret = Unseal(config.GDrive.ClientSecret);

        if (!string.IsNullOrEmpty(config.Email.Password))
            config.Email.Password = Unseal(config.Email.Password);

        if (!string.IsNullOrEmpty(config.Security?.AccessPassword))
            config.Security.AccessPassword = Unseal(config.Security.AccessPassword);

        if (!string.IsNullOrEmpty(config.Azure?.ConnectionString))
            config.Azure.ConnectionString = Unseal(config.Azure.ConnectionString);

        if (!string.IsNullOrEmpty(config.Sftp?.Password))
            config.Sftp.Password = Unseal(config.Sftp.Password);

        if (!string.IsNullOrEmpty(config.Ftp?.Password))
            config.Ftp.Password = Unseal(config.Ftp.Password);

        if (!string.IsNullOrEmpty(config.WebDav?.Password))
            config.WebDav.Password = Unseal(config.WebDav.Password);

        if (!string.IsNullOrEmpty(config.Dropbox?.AccessToken))
            config.Dropbox.AccessToken = Unseal(config.Dropbox.AccessToken);

        if (!string.IsNullOrEmpty(config.OneDrive?.AccessToken))
            config.OneDrive.AccessToken = Unseal(config.OneDrive.AccessToken);

        if (!string.IsNullOrEmpty(config.Box?.AccessToken))
            config.Box.AccessToken = Unseal(config.Box.AccessToken);

        if (!string.IsNullOrEmpty(config.Proxy?.Password))
            config.Proxy.Password = Unseal(config.Proxy.Password);
    }

    public string ExpectedPassword(DateTime? when = null)
    {
        var targetDate = when ?? DateTime.Now;
        // adminups + ddMMyyyy (zero padded)
        return $"adminups{targetDate:ddMMyyyy}";
    }

    public bool CheckPassword(string? candidate, DateTime? when = null)
    {
        if (string.IsNullOrWhiteSpace(candidate)) return false;
        var clean = candidate.Trim();
        var expected = ExpectedPassword(when);
        return string.Equals(clean, expected, StringComparison.Ordinal);
    }
}
