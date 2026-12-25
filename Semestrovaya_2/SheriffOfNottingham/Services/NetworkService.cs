using System.Net.Sockets;
using System.Text;
using System.Net;
using System.Net.Security;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using SheriffOfNottingham.Models;
using Sheriff.Protocol;


namespace SheriffOfNottingham.Services;

public class NetworkService
{
    private SslStream? _stream;
    private readonly SemaphoreSlim _sendLock = new(1, 1);

    public event Action<List<PlayerInfo>>? PlayersReceived;
    public event Action<string>? ConnectionStatusChanged;
    public event Action? GameStarted;
    public event Action<GameState>? StateReceived;
    public event Action<GameResult>? GameOverReceived;
    public event Action? ConnectionClosed;
    public event Action<bool>? RoleReceived;
    public event Action<List<Card>>? HandReceived;
    public event Action<List<Card>>? DiscardReceived;
    public event Action<List<BagInfo>>? BagsReceived;
    public event Action<bool>? BagResultReceived;
    public event Action<List<Card>>? InspectResultReceived;

    public async Task ConnectAsync(string ip, int port, string nickname, string email,
        string? fingerprint = null)
    {
        var socket = new TcpClient();
        SslStream? stream = null;
        try
        {
            using var timeout = new CancellationTokenSource(GameTls.Timeout);
            await socket.ConnectAsync(ip, port, timeout.Token);
            var remote = (IPEndPoint)socket.Client.RemoteEndPoint!;
            byte[] expected = ReadFingerprint(remote, fingerprint);
            stream = new SslStream(socket.GetStream());
            await stream.AuthenticateAsClientAsync(new SslClientAuthenticationOptions
            {
                TargetHost = GameTls.ServiceName,
                EnabledSslProtocols = GameTls.Versions,
                AllowRenegotiation = false,
                AllowTlsResume = false,
                RemoteCertificateValidationCallback = (_, cert, chain, errors) =>
                    VerifyServer(cert, chain, errors, expected)
            }, timeout.Token);

            // Ник и почта уходят только после проверки сертификата и установки шифрования.
            _stream = stream;
            await SendJoinAsync(nickname, email);
            ConnectionStatusChanged?.Invoke("Подключено по TLS");
            _ = ReceiveMessagesAsync(socket, stream);
        }
        catch (Exception ex)
        {
            _stream = null;
            stream?.Dispose();
            socket.Dispose();
            string reason = ex switch
            {
                AuthenticationException => "Не удалось установить TLS. Проверьте отпечаток сервера.",
                OperationCanceledException => "Истекло время подключения.",
                _ => ex.Message
            };
            ConnectionStatusChanged?.Invoke($"Ошибка подключения: {reason}");
        }
    }

    private static byte[] ReadFingerprint(IPEndPoint remote, string? fingerprint)
    {
        // Смотрим фактический адрес соединения, в том числе IPv4 внутри IPv6.
        var address = remote.Address;
        if (address.IsIPv4MappedToIPv6) address = address.MapToIPv4();
        if (string.IsNullOrWhiteSpace(fingerprint) && IPAddress.IsLoopback(address))
        {
            string path = GameTls.FingerprintPath(remote.Port);
            if (File.Exists(path)) fingerprint = File.ReadAllText(path);
        }

        string hex = fingerprint?.Trim() ?? "";
        if (hex.Length != 64 || !hex.All(Uri.IsHexDigit))
            throw new FormatException("Введите отпечаток SHA-256 из консоли сервера (64 символа).");
        return Convert.FromHexString(hex);
    }

    private static bool VerifyServer(X509Certificate? certificate, X509Chain? chain,
        SslPolicyErrors errors, byte[] expected)
    {
        // Для самоподписанного сертификата допустим только неизвестный корень.
        // Имя, срок действия и точный отпечаток проверяем при каждом подключении.
        return certificate is X509Certificate2 server && chain != null
            && (errors & ~SslPolicyErrors.RemoteCertificateChainErrors) == SslPolicyErrors.None
            && chain.ChainStatus.All(s => (s.Status & ~X509ChainStatusFlags.UntrustedRoot) == 0)
            && DateTime.UtcNow >= server.NotBefore.ToUniversalTime()
            && DateTime.UtcNow <= server.NotAfter.ToUniversalTime()
            && CryptographicOperations.FixedTimeEquals(expected, server.GetCertHash(HashAlgorithmName.SHA256));
    }

    public async Task SendAsync(string message)
    {
        var stream = _stream;
        if (stream == null) return;

        // SslStream допускает лишь одну запись одновременно. Строки команд не перемешиваются.
        await _sendLock.WaitAsync();
        try
        {
            await stream.WriteAsync(Encoding.UTF8.GetBytes(message + "\n"));
        }
        finally
        {
            _sendLock.Release();
        }
    }

    public void Disconnect()
    {
        _stream?.Close();

        ConnectionStatusChanged?.Invoke("Отключено от сервера");
    }
    
    public async Task SendJoinAsync(string nickname, string email)
    {
        JoinData joinData = new JoinData
        {
            Nickname = nickname,
            Email = email
        };

        NetworkMessage<JoinData> message = new NetworkMessage<JoinData>
        {
            Type = "Join",
            Data = joinData
        };

        string json = JsonSerializer.Serialize(message, new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase
        });

        await SendAsync(json);
    }
    
    private async Task ReceiveMessagesAsync(TcpClient socket, SslStream stream)
    {
        using var reader = new StreamReader(stream, Encoding.UTF8, leaveOpen: true);
        try
        {
            while (true)
            {
                string? json = await reader.ReadLineAsync();

                if (json == null)
                    break;

                NetworkMessage<JsonElement>? message =
                    JsonSerializer.Deserialize<NetworkMessage<JsonElement>>(json);
                
                // После итоговой таблицы ходов больше нет. Не ждём следующей раздачи.
                if (message?.Type == "GameOver" && message.Data.Deserialize<GameResult>() is { } result)
                {
                    GameOverReceived?.Invoke(result);
                    // Дожидаемся close_notify сервера, иначе непрочитанные данные вызовут сброс TCP.
                    using var timeout = new CancellationTokenSource(GameTls.Timeout);
                    await reader.ReadLineAsync(timeout.Token);
                    await stream.ShutdownAsync();
                    return;
                }

                // Личные карты приходят отдельно. Здесь получаем общую картину хода и балансы.
                if (message?.Type == "GameState" && message.Data.Deserialize<GameState>() is { } state)
                    StateReceived?.Invoke(state);

                if (message?.Type == "Start")
                {
                    GameStarted?.Invoke();
                }

                if (message?.Type == "Role" &&
                    message.Data.ValueKind is JsonValueKind.True or JsonValueKind.False)
                {
                    RoleReceived?.Invoke(message.Data.GetBoolean());
                }

                if (message?.Type == "Players")
                {
                    List<PlayerInfo>? players =
                        JsonSerializer.Deserialize<List<PlayerInfo>>(message.Data.GetRawText());

                    if (players != null)
                        PlayersReceived?.Invoke(players);
                }

                if (message?.Type == "Hand")
                {
                    List<Card>? cards =
                        JsonSerializer.Deserialize<List<Card>>(message.Data.GetRawText());

                    if (cards != null)
                        HandReceived?.Invoke(cards);
                }
                
                if (message?.Type == "Discard" && message.Data.ValueKind == JsonValueKind.Array)
                {
                    List<Card>? cards = message.Data.Deserialize<List<Card>>();

                    if (cards != null)
                        DiscardReceived?.Invoke(cards);
                }

                // BagResult предназначен только отправителю. Шериф получает отдельный список Bags.
                if (message?.Type == "BagResult")
                {
                    if (message.Data.ValueKind == JsonValueKind.Array)
                    {
                        var remainingCards = message.Data.Deserialize<List<Card>>();
                        if (remainingCards != null)
                            HandReceived?.Invoke(remainingCards);
                    }

                    BagResultReceived?.Invoke(message.Data.ValueKind == JsonValueKind.Array);
                }

                if (message?.Type == "Bags")
                {
                    List<BagInfo>? bags = message.Data.Deserialize<List<BagInfo>>();
                    if (bags != null)
                    {
                        BagsReceived?.Invoke(bags);
                    }
                }

                if (message?.Type == "InspectResult")
                {
                    List<Card>? cards = message.Data.Deserialize<List<Card>>();

                        if (cards != null)
                        {
                            InspectResultReceived?.Invoke(cards);
                        }
                }
            }
        }
        catch (IOException) when (!reader.BaseStream.CanRead)
        {
            // При локальном отключении закрытый поток прерывает ожидающее чтение.
        }
        catch (Exception ex)
        {
            Console.WriteLine($"Ошибка получения сообщений: {ex.Message}");
        }
        finally
        {
            stream.Dispose();
            socket.Dispose();
            // Завершение старого чтения не должно закрыть уже открытое новое соединение.
            if (ReferenceEquals(_stream, stream))
            {
                _stream = null;
                ConnectionClosed?.Invoke();
            }
        }
    }
    
    public async Task SendMarketAsync(List<int> cardIndexes)
    {
        MarketData marketData = new MarketData
        {
            CardIndexes = cardIndexes
        };

        NetworkMessage<MarketData> message = new NetworkMessage<MarketData>
        {
            Type = "Market",
            Data = marketData
        };

        string json = JsonSerializer.Serialize(message, new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase
        });

        await SendAsync(json);
    }

    public async Task SendBagAsync(List<int> cardIndexes, string announcedProduct)
    {
        if (_stream == null)
            throw new InvalidOperationException("Нет подключения к серверу.");

        // Копируем выбор до отправки, так как при обновлении руки интерфейс очищает список.
        var message = new NetworkMessage<BagData>
        {
            Type = "Bag",
            Data = new BagData
            {
                CardIndexes = cardIndexes.ToList(),
                AnnouncedProduct = announcedProduct
            }
        };

        string json = JsonSerializer.Serialize(message, new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase
        });

        await SendAsync(json);
    }

    public async Task SendInspectAsync(int playerIndex)
    {
        NetworkMessage<InspectData> message = new NetworkMessage<InspectData>
        {
            Type = "Inspect",
            Data = new InspectData
            {
                PlayerIndex = playerIndex
            }
        };

        string json = JsonSerializer.Serialize(message, new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase
        });
        
        await SendAsync(json);
    }

    public async Task SendSkipInspectAsync(int playerIndex)
    {
        NetworkMessage<InspectData> message = new NetworkMessage<InspectData>
        {
            Type = "SkipInspect",
            Data = new InspectData
            {
                PlayerIndex = playerIndex
            }
        };

        string json = JsonSerializer.Serialize(message, new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase
        });
        await SendAsync(json);
    }
}
