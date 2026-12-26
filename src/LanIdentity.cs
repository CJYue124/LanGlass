using System;
using System.IO;
using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace LanGlass
{
    // The private key belongs to this Windows user. No changes to the machine's
    // root store and no shared certificate or private key in the distribution.
    internal sealed class LanIdentity : IDisposable
    {
        public readonly X509Certificate2 Certificate;
        public readonly string Fingerprint;
        public readonly bool Saved;

        public LanIdentity(IPAddress ip)
        {
            string directory = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            string path = String.IsNullOrEmpty(directory) || IPAddress.IsLoopback(ip) ? null :
                Path.Combine(directory, "LanGlass", "tls", ip + ".dpapi");
            Certificate = Load(ip, path);
            Saved = Certificate != null;
            if (!Saved)
            {
                byte[] pfx = Create(ip);
                try
                {
                    Certificate = new X509Certificate2(pfx, "", X509KeyStorageFlags.UserKeySet);
                    if (path != null) Saved = Store(ip, path, pfx);
                }
                finally { Array.Clear(pfx, 0, pfx.Length); }
            }
            Fingerprint = Hash(Certificate);
        }

        public static string Hash(X509Certificate cert)
        {
            using (var sha = SHA256.Create())
                return BitConverter.ToString(sha.ComputeHash(cert.GetRawCertData())).Replace("-", "");
        }

        private static X509Certificate2 Load(IPAddress ip, string path)
        {
            if (path == null || !File.Exists(path)) return null;
            try
            {
                byte[] data = ProtectedData.Unprotect(File.ReadAllBytes(path), ip.GetAddressBytes(), DataProtectionScope.CurrentUser);
                try
                {
                    var cert = new X509Certificate2(data, "", X509KeyStorageFlags.UserKeySet);
                    using (var key = cert.GetRSAPublicKey())
                        if (key != null && key.KeySize >= 2048 && cert.HasPrivateKey &&
                            cert.NotBefore <= DateTime.Now && cert.NotAfter > DateTime.Now.AddDays(1)) return cert;
                    cert.Dispose();
                }
                finally { Array.Clear(data, 0, data.Length); }
            }
            catch (CryptographicException) { }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            return null;
        }

        private static bool Store(IPAddress ip, string path, byte[] pfx)
        {
            try
            {
                byte[] box = ProtectedData.Protect(pfx, ip.GetAddressBytes(), DataProtectionScope.CurrentUser);
                Directory.CreateDirectory(Path.GetDirectoryName(path));
                File.WriteAllBytes(path, box);
                return true;
            }
            catch (CryptographicException) { }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            // No write access. Use the in-memory certificate for this run only.
            return false;
        }

        private static byte[] Create(IPAddress ip)
        {
            using (var rsa = new RSACng(2048))
            {
                var req = new CertificateRequest("CN=LanGlass", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
                var names = new SubjectAlternativeNameBuilder();
                names.AddIpAddress(ip);
                req.CertificateExtensions.Add(names.Build());
                req.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, true));
                req.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature |
                    X509KeyUsageFlags.KeyEncipherment, true));
                req.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(
                    new OidCollection { new Oid("1.3.6.1.5.5.7.3.1") }, false));
                using (var cert = req.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(364)))
                    return cert.Export(X509ContentType.Pfx, "");
            }
        }

        public void Dispose() { Certificate.Dispose(); }
    }
}
