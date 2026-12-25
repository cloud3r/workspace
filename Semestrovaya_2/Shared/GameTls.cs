using System.Security.Authentication;

namespace Sheriff.Protocol;

public static class GameTls
{
    // IP узла может меняться. Конкретный сервер клиент узнаёт по отпечатку сертификата.
    public const string ServiceName = "sheriff.invalid";
    public const SslProtocols Versions = SslProtocols.Tls12 | SslProtocols.Tls13;
    public static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);

    // Сервер и клиент одного пользователя обмениваются только публичным отпечатком.
    public static string FingerprintPath(int port) => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "SheriffOfNottingham", $"server-{port}.sha256");
}
