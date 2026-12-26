using System.Net.Sockets;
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

    public event Action<ProtocolError>? ErrorReceived;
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
            await stream.WriteAsync(GameProtocol.Encode(message));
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
        var reader = new MessageReader(stream);
        try
        {
            while (true)
            {
                try
                {
                    string? json = await reader.ReadAsync();
                    if (json == null) break;
                    if (!ProcessMessage(json)) continue;
                }
                catch (ProtocolException ex)
                {
                    // Некорректный ответ пропускаем, не отправляя встречную ошибку серверу.
                    ErrorReceived?.Invoke(ex.Error);
                    continue;
                }

                // После GameOver ждём close_notify, чтобы не сбросить TCP с непрочитанными данными.
                using var timeout = new CancellationTokenSource(GameTls.Timeout);
                await reader.ReadAsync(timeout.Token);
                await stream.ShutdownAsync();
                return;
            }
        }
        catch (IOException) when (!stream.CanRead)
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
    
    // Возвращаем true только после корректной итоговой таблицы.
    internal bool ProcessMessage(string json)
    {
        var (type, data) = GameProtocol.Parse(json, fromServer: true);
        switch (type)
        {
            case "Error":
                var error = GameProtocol.Read<ProtocolError>(data);
                if (string.IsNullOrWhiteSpace(error.Code) || string.IsNullOrWhiteSpace(error.Message))
                    throw InvalidResponse();
                ErrorReceived?.Invoke(error);
                break;
            case "Players":
                var players = GameProtocol.Read<List<PlayerInfo>>(data);
                if (players.Count is < 1 or > 4 || players.Any(p => p == null || string.IsNullOrWhiteSpace(p.Nickname)))
                    throw InvalidResponse();
                PlayersReceived?.Invoke(players);
                break;
            case "Start":
                if (data.ValueKind != JsonValueKind.Null) throw InvalidResponse();
                GameStarted?.Invoke();
                break;
            case "Role":
                bool isSheriff = GameProtocol.Read<bool>(data);
                RoleReceived?.Invoke(isSheriff);
                break;
            case "Hand":
            case "Discard":
            case "InspectResult":
                // Проверяем ответ даже без подписчиков на конкретное событие.
                var cards = ReadCards(data);
                if (type == "Hand") HandReceived?.Invoke(cards);
                else if (type == "Discard") DiscardReceived?.Invoke(cards);
                else InspectResultReceived?.Invoke(cards);
                break;
            case "BagResult":
                // При отказе сохраняем текущую руку и выбор торговца.
                var remaining = data.ValueKind == JsonValueKind.Null ? null : ReadCards(data);
                if (remaining != null) HandReceived?.Invoke(remaining);
                BagResultReceived?.Invoke(remaining != null);
                break;
            case "Bags":
                var bags = GameProtocol.Read<List<BagInfo>>(data);
                if (bags.Count != 3 || bags.Any(b => b == null || b.PlayerIndex is < 0 or > 3 ||
                    b.AnnouncedCount is < 1 or > 5 || string.IsNullOrWhiteSpace(b.Nickname) ||
                    string.IsNullOrWhiteSpace(b.AnnouncedProduct)) ||
                    bags.Select(b => b.PlayerIndex).Distinct().Count() != 3)
                    throw InvalidResponse();
                BagsReceived?.Invoke(bags);
                break;
            case "GameState":
                var state = GameProtocol.Read<GameState>(data);
                // Индексы используются интерфейсом напрямую. Проверяем их до вызова обработчиков.
                int count = state.Players.Length;
                if (count is < 1 or > 4 || state.YourIndex < 0 || state.YourIndex >= count ||
                    state.Players.Any(p => p == null || string.IsNullOrWhiteSpace(p.Nickname)) ||
                    !Enum.IsDefined(state.Phase) || state.ActiveIndex < 0 || state.ActiveIndex >= count ||
                    state.ActiveIndex.HasValue != (state.Phase is GamePhase.Market or GamePhase.Inspection) ||
                    (state.Phase == GamePhase.Waiting ? state.Round != 0 :
                        count != 4 || state.Round is < 1 or > GameResult.RoundLimit))
                    throw InvalidResponse();
                StateReceived?.Invoke(state);
                break;
            case "GameOver":
                var result = GameProtocol.Read<GameResult>(data);
                if (result.YourIndex is < 0 or > 3 || result.Standings.Length != 4 ||
                    result.Standings.Any(s => s == null || s.PlayerIndex is < 0 or > 3 || string.IsNullOrWhiteSpace(s.Nickname)) ||
                    result.Standings.Select(s => s.PlayerIndex).Distinct().Count() != 4 ||
                    !result.Standings.Any(s => s.IsWinner))
                    throw InvalidResponse();
                GameOverReceived?.Invoke(result);
                return true;
            default:
                throw InvalidResponse();
        }
        return false;
    }

    private static List<Card> ReadCards(JsonElement data)
    {
        var cards = GameProtocol.Read<List<Card>>(data);
        if (cards.Count is < 1 or > 6 || cards.Any(c => c == null || string.IsNullOrWhiteSpace(c.Name)))
            throw InvalidResponse();
        return cards;
    }

    private static ProtocolException InvalidResponse() =>
        new("InvalidResponse", "Получены некорректные данные от сервера.");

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
