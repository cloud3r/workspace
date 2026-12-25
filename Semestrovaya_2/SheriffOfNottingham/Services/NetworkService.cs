using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using SheriffOfNottingham.Models;
using Sheriff.Protocol;


namespace SheriffOfNottingham.Services;

public class NetworkService
{
    private TcpClient? _client;
    private StreamWriter? _writer;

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

    public async Task ConnectAsync(string ip, int port, string nickname, string email)
    {
        try
        {
            _client = new TcpClient();

            await _client.ConnectAsync(ip, port);

            NetworkStream stream = _client.GetStream();
            
            StreamReader reader = new StreamReader(stream, Encoding.UTF8);

            _ = ReceiveMessagesAsync(reader);

            _writer = new StreamWriter(stream, Encoding.UTF8)
            {
                AutoFlush = true
            };

            ConnectionStatusChanged?.Invoke("Подключено к серверу!");

            await SendJoinAsync(nickname, email);
        }
        catch (Exception ex)
        {
            ConnectionStatusChanged?.Invoke($"Ошибка подключения: {ex.Message}");
        }
    }

    public async Task SendAsync(string message)
    {
        if (_writer == null)
            return;

        await _writer.WriteLineAsync(message);
    }

    public void Disconnect()
    {
        _writer?.Dispose();
        _client?.Close();

        _writer = null;
        _client = null;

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
    
    private async Task ReceiveMessagesAsync(StreamReader reader)
    {
        try
        {
            while (true)
            {
                string? json = await reader.ReadLineAsync();

                if (json == null)
                    break;

                Console.WriteLine($"Получено от сервера: {json}");

                NetworkMessage<JsonElement>? message =
                    JsonSerializer.Deserialize<NetworkMessage<JsonElement>>(json);
                
                // После итоговой таблицы ходов больше нет. Не ждём следующей раздачи.
                if (message?.Type == "GameOver" && message.Data.Deserialize<GameResult>() is { } result)
                {
                    GameOverReceived?.Invoke(result);
                    _client?.Close();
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
            ConnectionClosed?.Invoke();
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
        if (_writer == null)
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