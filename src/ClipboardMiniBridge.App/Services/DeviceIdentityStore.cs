using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.RegularExpressions;

namespace ClipboardMiniBridge.Services;

/// <summary>
/// Stable KDE Connect identity. Its private key is protected with Windows DPAPI
/// for the current Windows user and is never persisted as clear-text key material.
/// </summary>
internal sealed class DeviceIdentity
{
    public required string DeviceId { get; init; }
    public required X509Certificate2 Certificate { get; init; }
}

internal static class DeviceIdentityStore
{
    private const string DeviceIdFileName = "device-id.txt";
    private const string CertificateFileName = "certificate.der";
    private const string PrivateKeyFileName = "private-key.pfx.dpapi";
    private const string DpapiEntropy = "ClipboardMiniBridge/KDEConnect/Identity/v1";
    private static readonly Regex DeviceIdPattern = new("^[A-Za-z0-9_-]{32,38}$", RegexOptions.Compiled);

    private static string IdentityDirectory => Path.Combine(SettingsStore.DataDirectory, "identity");
    private static string DeviceIdPath => Path.Combine(IdentityDirectory, DeviceIdFileName);
    private static string CertificatePath => Path.Combine(IdentityDirectory, CertificateFileName);
    private static string PrivateKeyPath => Path.Combine(IdentityDirectory, PrivateKeyFileName);

    public static DeviceIdentity LoadOrCreate()
    {
        Directory.CreateDirectory(IdentityDirectory);

        var hasId = File.Exists(DeviceIdPath);
        var hasCertificate = File.Exists(CertificatePath);
        var hasPrivateKey = File.Exists(PrivateKeyPath);

        if (!hasId && !hasCertificate && !hasPrivateKey)
        {
            return CreateAndPersist();
        }

        if (!hasId || !hasCertificate || !hasPrivateKey)
        {
            throw new InvalidDataException(
                "The device identity is incomplete. Existing identity files were preserved; " +
                "automatic regeneration was stopped to avoid breaking previous pairings.");
        }

        var deviceId = File.ReadAllText(DeviceIdPath).Trim();
        if (!DeviceIdPattern.IsMatch(deviceId))
        {
            throw new InvalidDataException("The stored KDE Connect device ID is invalid.");
        }

        var publicCertificateBytes = File.ReadAllBytes(CertificatePath);
        var encryptedPrivateKey = File.ReadAllBytes(PrivateKeyPath);
        var pfxBytes = Dpapi.Unprotect(encryptedPrivateKey);

        try
        {
            var certificate = LoadCertificateWithSchannelCompatibleKeyStorage(pfxBytes);

            ValidateCertificate(certificate, deviceId, publicCertificateBytes);
            return new DeviceIdentity { DeviceId = deviceId, Certificate = certificate };
        }
        finally
        {
            CryptographicOperations.ZeroMemory(pfxBytes);
        }
    }

    private static DeviceIdentity CreateAndPersist()
    {
        var deviceId = Guid.NewGuid().ToString("N");
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var subject = new X500DistinguishedName($"CN={deviceId}, OU=KDE Connect, O=KDE");
        var request = new CertificateRequest(subject, key, HashAlgorithmName.SHA512);
        using var generatedCertificate = request.CreateSelfSigned(
            DateTimeOffset.UtcNow.AddYears(-1),
            DateTimeOffset.UtcNow.AddYears(10));

        var pfxBytes = generatedCertificate.Export(X509ContentType.Pfx);
        var encryptedPrivateKey = Dpapi.Protect(pfxBytes);
        var publicCertificateBytes = generatedCertificate.Export(X509ContentType.Cert);

        try
        {
            WriteAtomically(DeviceIdPath, System.Text.Encoding.UTF8.GetBytes(deviceId));
            WriteAtomically(CertificatePath, publicCertificateBytes);
            WriteAtomically(PrivateKeyPath, encryptedPrivateKey);

            var certificate = LoadCertificateWithSchannelCompatibleKeyStorage(pfxBytes);
            try
            {
                ValidateCertificate(certificate, deviceId, publicCertificateBytes);
                return new DeviceIdentity { DeviceId = deviceId, Certificate = certificate };
            }
            catch
            {
                certificate.Dispose();
                throw;
            }
        }
        finally
        {
            CryptographicOperations.ZeroMemory(pfxBytes);
        }
    }

    private static X509Certificate2 LoadCertificateWithSchannelCompatibleKeyStorage(byte[] pfxBytes)
    {
        // Windows Schannel cannot use an in-memory-only client certificate key.
        // Import into the current user's temporary key store instead. The key
        // remains available to Schannel while this certificate is alive, and
        // .NET removes the temporary key when the certificate is disposed.
        return X509CertificateLoader.LoadPkcs12(
            pfxBytes,
            (string?)null,
            X509KeyStorageFlags.UserKeySet | X509KeyStorageFlags.Exportable);
    }

    private static void ValidateCertificate(
        X509Certificate2 certificate,
        string deviceId,
        byte[] expectedPublicCertificate)
    {
        if (!certificate.HasPrivateKey)
        {
            throw new InvalidDataException("The stored identity certificate has no private key.");
        }

        if (!string.Equals(
                certificate.GetNameInfo(X509NameType.SimpleName, forIssuer: false),
                deviceId,
                StringComparison.Ordinal))
        {
            throw new InvalidDataException("The certificate subject does not match the stored device ID.");
        }

        var now = DateTime.UtcNow;
        if (now < certificate.NotBefore.ToUniversalTime() || now > certificate.NotAfter.ToUniversalTime())
        {
            throw new InvalidDataException("The stored device identity certificate is not currently valid.");
        }

        var actualPublicCertificate = certificate.Export(X509ContentType.Cert);
        if (!CryptographicOperations.FixedTimeEquals(actualPublicCertificate, expectedPublicCertificate))
        {
            throw new InvalidDataException("The public certificate does not match the protected private-key file.");
        }
    }

    private static void WriteAtomically(string path, byte[] data)
    {
        var temporaryPath = path + ".tmp";
        File.WriteAllBytes(temporaryPath, data);
        File.Move(temporaryPath, path, overwrite: true);
    }

    private static class Dpapi
    {
        private static readonly byte[] Entropy = System.Text.Encoding.UTF8.GetBytes(DpapiEntropy);

        public static byte[] Protect(byte[] data) => Transform(data, protect: true);
        public static byte[] Unprotect(byte[] data) => Transform(data, protect: false);

        private static byte[] Transform(byte[] data, bool protect)
        {
            var input = ToBlob(data);
            var entropy = ToBlob(Entropy);
            DataBlob output = default;

            try
            {
                var success = protect
                    ? CryptProtectData(ref input, "Clipboard Mini Bridge device identity", ref entropy,
                        IntPtr.Zero, IntPtr.Zero, 0, out output)
                    : CryptUnprotectData(ref input, IntPtr.Zero, ref entropy,
                        IntPtr.Zero, IntPtr.Zero, 0, out output);

                if (!success)
                {
                    throw new Win32Exception(Marshal.GetLastWin32Error());
                }

                var result = new byte[output.Size];
                Marshal.Copy(output.Data, result, 0, output.Size);
                return result;
            }
            finally
            {
                FreeBlob(ref input);
                FreeBlob(ref entropy);
                if (output.Data != IntPtr.Zero)
                {
                    Marshal.Copy(new byte[output.Size], 0, output.Data, output.Size);
                    LocalFree(output.Data);
                }
            }
        }

        private static DataBlob ToBlob(byte[] data)
        {
            var pointer = Marshal.AllocHGlobal(data.Length);
            Marshal.Copy(data, 0, pointer, data.Length);
            return new DataBlob { Size = data.Length, Data = pointer };
        }

        private static void FreeBlob(ref DataBlob blob)
        {
            if (blob.Data != IntPtr.Zero)
            {
                Marshal.Copy(new byte[blob.Size], 0, blob.Data, blob.Size);
                Marshal.FreeHGlobal(blob.Data);
                blob = default;
            }
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct DataBlob
        {
            public int Size;
            public IntPtr Data;
        }

        [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool CryptProtectData(
            ref DataBlob input,
            string description,
            ref DataBlob optionalEntropy,
            IntPtr reserved,
            IntPtr prompt,
            int flags,
            out DataBlob output);

        [DllImport("crypt32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool CryptUnprotectData(
            ref DataBlob input,
            IntPtr description,
            ref DataBlob optionalEntropy,
            IntPtr reserved,
            IntPtr prompt,
            int flags,
            out DataBlob output);

        [DllImport("kernel32.dll")]
        private static extern IntPtr LocalFree(IntPtr memory);
    }
}
