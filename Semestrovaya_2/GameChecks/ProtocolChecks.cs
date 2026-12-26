using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using Sheriff.Protocol;
using SheriffOfNottingham.Services;
using SheriffServer.Services;

internal static class ProtocolChecks
{
    public static async Task RunAsync(NetworkServer server)
    {
        // Кириллица занимает по два байта. Ограничение не должно зависеть от числа символов.
        string exact = new string('я', GameProtocol.MaxBytes / 2);
        if (GameProtocol.Encode(exact).Length != GameProtocol.MaxBytes + 1)
            throw new Exception("Неверный учёт LF при отправке");
        ExpectError(() => GameProtocol.Encode(exact + "x"), "MessageTooLarge");
        ExpectError(() => GameProtocol.Encode("{}\n{}"), "InvalidMessage");

        // После ошибочного ответа клиент должен принять следующий корректный ответ.
        var service = new NetworkService();
        bool started = false;
        service.GameStarted += () => started = true;
        ExpectError(() => service.ProcessMessage("""{"Type":"Hand","Data":[null]}"""), "InvalidResponse");
        ExpectError(() => service.ProcessMessage("""{"Type":"GameOver","Data":{}}"""), "InvalidData");
        ExpectError(() => service.ProcessMessage("""{"Type":"GameState","Data":{"Round":0,"Phase":"Waiting","YourIndex":0,"ActiveIndex":null,"Players":null}}"""), "InvalidData");
        service.ProcessMessage("""{"Type":"Start","Data":null}""");
        if (!started) throw new Exception("Пропущен Start");

        // Через отдельное TLS-соединение проверяем входной лимит сервера независимо от клиентского.
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        using var socket = new TcpClient();
        await socket.ConnectAsync(IPAddress.Loopback, server.Port, timeout.Token);
        using var stream = new SslStream(socket.GetStream());
        await stream.AuthenticateAsClientAsync(new SslClientAuthenticationOptions
        {
            TargetHost = GameTls.ServiceName,
            EnabledSslProtocols = GameTls.Versions,
            RemoteCertificateValidationCallback = (_, cert, _, _) =>
                cert?.GetCertHashString(HashAlgorithmName.SHA256) == server.Fingerprint
        }, timeout.Token);
        var reader = new MessageReader(stream);
        async Task AssertCode(string code)
        {
            var json = await reader.ReadAsync(timeout.Token) ?? throw new Exception("Сервер закрыл соединение");
            var (type, data) = GameProtocol.Parse(json, fromServer: true);
            if (type != "Error" || GameProtocol.Read<ProtocolError>(data).Code != code)
                throw new Exception($"Ожидалась ошибка {code}, получено {json}");
        }

        // Ровно 16 КиБ проходят разбор. При превышении ответ приходит ещё до конца строки.
        string valid = """{"type":"Market","data":{"cardIndexes":[]}}""";
        await stream.WriteAsync(GameProtocol.Encode(valid.PadRight(GameProtocol.MaxBytes)), timeout.Token);
        await AssertCode("NotJoined");
        await stream.WriteAsync(Encoding.UTF8.GetBytes(exact + "x"), timeout.Token);
        await AssertCode("MessageTooLarge");
        // Хвост отброшенной строки и следующая команда могут прийти одним чтением.
        await stream.WriteAsync(Encoding.UTF8.GetBytes("хвост\n" + valid + "\n"), timeout.Token);
        await AssertCode("NotJoined");
        await stream.WriteAsync(new byte[] { 0xff, 10 }, timeout.Token);
        await AssertCode("InvalidEncoding");
        await stream.WriteAsync(GameProtocol.Encode("""{"type":"Join","data":{"nickname":" ","email":"a@example.org"}}"""), timeout.Token);
        await AssertCode("InvalidData");
        await stream.ShutdownAsync();
        Console.WriteLine("PASS: размер в байтах, восстановление после длинной строки и ошибочных данных.");
    }

    private static void ExpectError(Action action, string code)
    {
        try { action(); }
        catch (ProtocolException ex) when (ex.Error.Code == code) { return; }
        throw new Exception($"Ожидалась ошибка {code}");
    }
}
