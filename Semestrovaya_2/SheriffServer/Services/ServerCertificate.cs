using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Sheriff.Protocol;

namespace SheriffServer.Services;

public static class ServerCertificate
{
    // У каждого запуска свой ключ. В репозитории и в клиенте нет общего секрета.
    public static X509Certificate2 Create()
    {
        using var key = RSA.Create(2048);
        var request = new CertificateRequest($"CN={GameTls.ServiceName}", key,
            HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        var names = new SubjectAlternativeNameBuilder();
        names.AddDnsName(GameTls.ServiceName);
        request.CertificateExtensions.Add(names.Build());
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, true));
        request.CertificateExtensions.Add(new X509KeyUsageExtension(
            X509KeyUsageFlags.DigitalSignature | X509KeyUsageFlags.KeyEncipherment, true));
        // Сертификат предназначен для подтверждения подлинности TLS-сервера.
        request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(
            new OidCollection { new Oid("1.3.6.1.5.5.7.3.1") }, false));
        var now = DateTimeOffset.UtcNow;
        var certificate = request.CreateSelfSigned(now.AddMinutes(-5), now.AddDays(30));
        if (!OperatingSystem.IsWindows()) return certificate;

        // Windows Schannel требует ключ из системного хранилища ключей.
        // Импортируем PFX через память без PersistKeySet и очищаем временную копию.
        using (certificate)
        {
            byte[] pfx = certificate.Export(X509ContentType.Pkcs12);
            try
            {
                return X509CertificateLoader.LoadPkcs12(pfx, null);
            }
            finally
            {
                CryptographicOperations.ZeroMemory(pfx);
            }
        }
    }
}
