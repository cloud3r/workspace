using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using SheriffServer.Models;
using Sheriff.Protocol;

namespace SheriffServer.Services;

public class NetworkServer
{
    private readonly TcpListener _listener;
    private readonly List<Player> _players = new();
    private readonly List<TcpClient> _clients = new();
    private readonly object _playersLock = new();
    private readonly CardDeck _deck = new();
    private readonly Dictionary<TcpClient, Player> _playerConnections = new();
    private int _currentMarketPlayerIndex = 0;
    private int _sheriffIndex = 0;
    private bool _bagsSentToSheriff;
    private readonly RoomLock _room = new();
    private int _round;
    private bool _finished;

    // Для локальных проверок сервер может слушать только loopback на свободном порту.
    public NetworkServer(IPAddress address, int port) => _listener = new TcpListener(address, port);
    public int Port => ((IPEndPoint)_listener.LocalEndpoint).Port;

    public NetworkServer(int port)
    {
        _listener = new TcpListener(IPAddress.Any, port);
    }

    public async Task StartAsync()
    {
        _listener.Start();

        Console.WriteLine("Сервер запущен! Ожидание игроков...");

        while (true)
        {
            TcpClient client = await _listener.AcceptTcpClientAsync();

            Console.WriteLine($"Подключился игрок: {client.Client.RemoteEndPoint}");

            _ = HandleClientAsync(client);
        }
    }

    private async Task HandleClientAsync(TcpClient client)
    {
        Player? connectedPlayer = null;

        lock (_playersLock)
        {
            _clients.Add(client);
        }

        using (client)
        {
            NetworkStream stream = client.GetStream();

            using StreamReader reader = new StreamReader(stream, Encoding.UTF8);

            try
            {
                while (true)
                {
                    string? message = await reader.ReadLineAsync();

                    Console.WriteLine($"Получено сообщение: {message}");

                    if (message == null)
                        break;

                    JsonDocument document = JsonDocument.Parse(message);

                    string? type = document.RootElement
                        .GetProperty("type")
                        .GetString();

                    // Ждём данные вне очереди, чтобы медленный игрок не останавливал остальных.
                    using var turn = await _room.EnterAsync();
                    // После последнего решения шерифа команды старой партии больше не принимаются.
                    if (_finished) break;

                    if (type == "Join" && connectedPlayer != null)
                        continue;

                    if (type != "Join" && !CanAct(connectedPlayer, type))
                    {
                        if (type == "Bag")
                            await SendBagResultAsync(client);
                        continue;
                    }

                    if (type == "Join")
                    {
                        NetworkMessage<JoinData>? networkMessage =
                            JsonSerializer.Deserialize<NetworkMessage<JoinData>>(
                                message,
                                new JsonSerializerOptions
                                {
                                    PropertyNameCaseInsensitive = true
                                });

                        if (networkMessage?.Data == null)
                            continue;

                        Player player = new Player(
                            networkMessage.Data.Nickname,
                            networkMessage.Data.Email);

                        lock (_playersLock)
                        {
                            if (_players.Count >= 4)
                            {
                                Console.WriteLine("Комната уже заполнена!");
                                client.Close();
                                break;
                            }

                            _players.Add(player);
                            _playerConnections[client] = player;
                            connectedPlayer = player;
                        }

                        Console.WriteLine($"Игрок зарегистрирован: {player.Nickname}");

                        await SendPlayersAsync();

                        int playerCount;

                        lock (_playersLock)
                        {
                            playerCount = _players.Count;
                        }

                        Console.WriteLine($"Игроков в комнате: {playerCount}/4");

                        if (playerCount == 4)
                        {
                            Console.WriteLine("Все игроки подключились! Начинаем игру.");

                            lock (_playersLock)
                            {
                                foreach (Player currentPlayer in _players)
                                {
                                    for (int i = 0; i < 6; i++)
                                    {
                                        Card? card = _deck.DrawCard();

                                        if (card != null)
                                            currentPlayer.Hand.Add(card);
                                    }

                                    Console.WriteLine(
                                        $"{currentPlayer.Nickname} получил {currentPlayer.Hand.Count} карт.");
                                }
                            }

                            List<KeyValuePair<TcpClient, Player>> connections;

                            lock (_playersLock)
                            {
                                connections = _playerConnections.ToList();
                            }

                            foreach (var connection in connections)
                            {
                                await SendHandAsync(connection.Key, connection.Value);
                            }

                            await SendStartAsync();
                            StartMarket();
                            await SendRolesAsync();
                        }
                    }
                    else if (type == "Market")
                    {
                        NetworkMessage<MarketData>? marketMessage =
                            JsonSerializer.Deserialize<NetworkMessage<MarketData>>(
                                message,
                                new JsonSerializerOptions
                                {
                                    PropertyNameCaseInsensitive = true
                                });

                        if (marketMessage?.Data != null)
                        {
                            await HandleMarketAsync(client, marketMessage.Data);
                        }
                    }
                    
                    else if (type == "Bag")
                    {
                        NetworkMessage<BagData>? bagMessage = 
                            JsonSerializer.Deserialize<NetworkMessage<BagData>>(
                            message,
                            new JsonSerializerOptions
                            {
                                PropertyNameCaseInsensitive = true
                            });
                        
                        if (bagMessage?.Data != null)
                        {
                            await HandleBagAsync(client, bagMessage.Data);
                        }
                    }
                    
                    else if (type == "Inspect")
                    {
                        NetworkMessage<InspectData>? inspectMessage =
                            JsonSerializer.Deserialize<NetworkMessage<InspectData>>(
                                message,
                                new JsonSerializerOptions
                                {
                                    PropertyNameCaseInsensitive = true
                                });

                        if (inspectMessage?.Data != null)
                        {
                            await HandleInspectAsync(client, inspectMessage.Data);
                        }
                    }
                    else if (type == "SkipInspect")
                    {
                        NetworkMessage<InspectData>? skipInspectMessage =
                            JsonSerializer.Deserialize<NetworkMessage<InspectData>>(
                                message,
                                new JsonSerializerOptions
                                {
                                    PropertyNameCaseInsensitive = true
                                });

                        if (skipInspectMessage?.Data != null)
                        {
                            await HandleSkipInspectAsync(client, skipInspectMessage.Data);
                        }
                    }

                    // Рассылаем уже согласованное состояние после всех изменений текущего хода.
                    await SendStateAsync();
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine($"Ошибка соединения: {ex.Message}");
            }
            finally
            {
                using var departure = await _room.EnterAsync();
                if (connectedPlayer != null && _round > 0)
                    ResetTable();

                lock (_playersLock)
                {
                    _clients.Remove(client);
                    _playerConnections.Remove(client);

                    if (connectedPlayer != null)
                    {
                        _players.Remove(connectedPlayer);
                    }
                }

                Console.WriteLine("Игрок отключился.");

                if (_players.Count == 0)
                    _finished = false;

                await SendPlayersAsync();
                await SendStateAsync();
            }
        }
    }

    // Фазу определяем по выполненным действиям. Отдельный счётчик ходов здесь не нужен.
    private GamePhase Phase
    {
        get
        {
            if (_round == 0) return GamePhase.Waiting;
            if (!AllPlayersMarketed()) return GamePhase.Market;
            return AllPlayersSubmittedBag() ? GamePhase.Inspection : GamePhase.Packing;
        }
    }

    private bool CanAct(Player? player, string? type)
    {
        if (player == null) return false;

        // Проверяем права на сервере, даже если клиент прислал команду в обход кнопок.
        return Phase switch
        {
            GamePhase.Market => type == "Market" && _players[_currentMarketPlayerIndex] == player,
            GamePhase.Packing => type == "Bag" && !player.IsSheriff && !player.HasSubmittedBag,
            GamePhase.Inspection => player.IsSheriff && type is "Inspect" or "SkipInspect",
            _ => false
        };
    }

    private async Task SendStateAsync()
    {
        if (_finished) return;

        var phase = Phase;
        int? active = phase switch
        {
            GamePhase.Market => _currentMarketPlayerIndex,
            GamePhase.Inspection => _sheriffIndex,
            _ => null // При сборе мешков все торговцы действуют одновременно.
        };
        var players = _players.Select(p => new PlayerState(p.Nickname, p.Coins,
            p.IsSheriff, p.HasSubmittedBag, p.HasBeenInspected)).ToArray();

        foreach (var (client, player) in _playerConnections)
        {
            var message = new NetworkMessage<GameState>
            {
                Type = "GameState",
                Data = new GameState(_round, phase, _players.IndexOf(player), active, players)
            };
            byte[] bytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(message) + "\n");
            try
            {
                await client.GetStream().WriteAsync(bytes);
            }
            catch (Exception ex) when (ex is IOException or SocketException or InvalidOperationException)
            {
                // Ошибка одного соединения не должна прерывать рассылку другим игрокам.
                client.Close();
            }
        }
    }

    private void ResetTable()
    {
        // После выхода участника места сдвигаются. Новая четвёрка начинает с чистого стола.
        _round = 0;
        _sheriffIndex = 0;
        _deck.Reset();
        foreach (var player in _players)
        {
            player.Hand.Clear();
            player.Stall.Clear();
            player.Bag = new Bag();
            player.Coins = 50;
            player.IsSheriff = player.HasMarketed = player.HasSubmittedBag = player.HasBeenInspected = false;
        }
    }

    private async Task SendPlayersAsync()
    {
        if (_finished) return;

        List<Player> players;

        lock (_playersLock)
        {
            players = _players.ToList();
        }

        NetworkMessage<List<Player>> message = new NetworkMessage<List<Player>>
        {
            Type = "Players",
            Data = players
        };

        string json = JsonSerializer.Serialize(message);

        byte[] bytes = Encoding.UTF8.GetBytes(json + "\n");

        List<TcpClient> clients;

        lock (_playersLock)
        {
            clients = _clients.ToList();
        }

        foreach (TcpClient client in clients)
        {
            try
            {
                NetworkStream stream = client.GetStream();

                await stream.WriteAsync(bytes);
            }
            catch
            {
                Console.WriteLine("Не удалось отправить список игроков.");
            }
        }
    }

    private async Task SendStartAsync()
    {
        NetworkMessage<List<Player>> message = new NetworkMessage<List<Player>>
        {
            Type = "Start",
            Data = null
        };

        string json = JsonSerializer.Serialize(message);

        byte[] bytes = Encoding.UTF8.GetBytes(json + "\n");

        List<TcpClient> clients;

        lock (_playersLock)
        {
            clients = _clients.ToList();
        }

        foreach (TcpClient client in clients)
        {
            try
            {
                await client.GetStream().WriteAsync(bytes);
            }
            catch
            {
                Console.WriteLine("Не удалось отправить сообщение о начале игры.");
            }
        }
    }

    private async Task SendRolesAsync()
    {
        List<(TcpClient Client, bool IsSheriff)> roles;
        lock (_playersLock)
        {
            roles = _playerConnections
                .Select(pair => (pair.Key, pair.Value.IsSheriff))
                .ToList();
        }

        foreach (var (client, isSheriff) in roles)
        {
            var message = new NetworkMessage<bool>
            {
                Type = "Role",
                Data = isSheriff
            };

            byte[] bytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(message) + "\n");
            try
            {
                await client.GetStream().WriteAsync(bytes);
            }
            catch (Exception ex) when (ex is IOException or SocketException or InvalidOperationException)
            {
                Console.WriteLine($"Не удалось отправить роль игроку: {ex.Message}");
            }
        }
    }

    private async Task SendHandAsync(TcpClient client, Player player)
    {
        NetworkMessage<List<Card>> message = new NetworkMessage<List<Card>>
        {
            Type = "Hand",
            Data = player.Hand
        };

        string json = JsonSerializer.Serialize(message);

        byte[] bytes = Encoding.UTF8.GetBytes(json + "\n");

        await client.GetStream().WriteAsync(bytes);
    }

    private async Task HandleMarketAsync(TcpClient client, MarketData data)
    {
        Player? player;
        
        lock (_playersLock)
        {
            if (!_playerConnections.TryGetValue(client, out player))
                return;
        }

        // После упаковки торговец уже не может обменивать оставшиеся карты в этом раунде.
        if (player.HasSubmittedBag || player.IsSheriff)
            return;

        // Торговец может сразу упаковать карты, пропустив обмен. Не задерживаем очередь на нём.
        lock (_playersLock)
        {
            if (_players.Count != 4)
                return;

            while (_players[_currentMarketPlayerIndex].HasSubmittedBag)
                NextPlayerMarket();
        }

        if (player.HasMarketed || _players[_currentMarketPlayerIndex] != player)
        {
            return;
        }

        List<int> indexes = data.CardIndexes
            .Distinct()
            .OrderByDescending(index => index)
            .ToList();

        if (indexes.Count > 5)
            return;

        foreach (int index in indexes)
        {
            if (index < 0 || index >= player.Hand.Count)
                return;
        }
        
        int handSize = player.Hand.Count;
        
        List<Card> discardedCards = indexes
            .Select(index => player.Hand[index])
            .ToList();
        
        foreach (int index in indexes)
        {
            player.Hand.RemoveAt(index);
        }
        
        while (player.Hand.Count < handSize)
        {
            Card? card = _deck.DrawCard();

            if (card == null)
                break;

            player.Hand.Add(card);
        }
        
        _deck.AddToDiscard(discardedCards);
        
        if (discardedCards.Count > 0)
            await SendDiscardAsync(discardedCards);
        
        await SendHandAsync(client, player);
        
        player.HasMarketed = true;
        if (AllPlayersMarketed() == false)
        {
            NextPlayerMarket();
        }
        
        Console.WriteLine(
            $"{player.Nickname} сбросил {discardedCards.Count} карт.");
    }

    // Только торговец получает свою оставшуюся руку. При отказе возвращаем null и сохраняем выбор.
    private async Task SendBagResultAsync(TcpClient client, Player? player = null)
    {
        var message = new NetworkMessage<List<Card?>>
        {
            Type = "BagResult",
            Data = player?.Hand
        };

        byte[] bytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(message) + "\n");
        await client.GetStream().WriteAsync(bytes);
    }

    private async Task HandleBagAsync(TcpClient client, BagData data)
    {
        Player? player;
        
        lock (_playersLock)
        {
            if (!_playerConnections.TryGetValue(client, out player))
                return;
        }

        // Объявлять разрешено только легальный товар. Содержимое мешка может отличаться.
        if (data.AnnouncedProduct is not ("Яблоко" or "Сыр" or "Хлеб" or "Курица")
            || data.CardIndexes == null)
        {
            await SendBagResultAsync(client);
            return;
        }

        if (player.IsSheriff == true || player.HasSubmittedBag == true)
        {
            await SendBagResultAsync(client);
            return;
        }

        if (data.CardIndexes.Count < 1 || data.CardIndexes.Count > 5)
        {
            await SendBagResultAsync(client);
            return;
        }

        if (data.CardIndexes.Count != data.AnnouncedCount)
        {
            await SendBagResultAsync(client);
            return;
        }
        
        // Удаляем карты с конца руки, чтобы позиции остальных выбранных карт не смещались.
        List<int> indexes = data.CardIndexes
            .OrderByDescending(index => index)
            .ToList();
        
        foreach (int index in indexes)
        {
            if (index < 0 || index >= player.Hand.Count)
            {
                await SendBagResultAsync(client);
                return;
            }
        }

        if (indexes.Count() != indexes.Distinct().Count())
        {
            await SendBagResultAsync(client);
            return;
        }
        
        List<Card> bagCards = indexes.Select(index => player.Hand[index]).ToList();
        
        player.Bag.Cards.AddRange(bagCards);

        foreach (int index in indexes)
        {
            player.Hand.RemoveAt(index);
        }
        
        player.Bag.AnnouncedCount = data.AnnouncedCount;
        player.Bag.AnnouncedProduct = data.AnnouncedProduct;
        player.HasSubmittedBag = true;
        await SendBagResultAsync(client, player);

        if (AllPlayersSubmittedBag() == true)
        {
            // При одновременной отправке несколько обработчиков могут увидеть три готовых мешка.
            // Только один из них должен отправить шерифу список объявлений.
            lock (_playersLock)
            {
                if (_bagsSentToSheriff)
                    return;

                _bagsSentToSheriff = true;
            }

            Console.WriteLine("Все игроки подготовили свои мешки");
            
            List<BagInfo> listReadyBags = new List<BagInfo>();

            for (int i = 0; i < _players.Count; i++)
            {
                if (_players[i].IsSheriff == true)
                {
                    continue;
                }
                BagInfo info = new BagInfo
                {
                    Nickname =  _players[i].Nickname,
                    AnnouncedCount = _players[i].Bag.AnnouncedCount,
                    AnnouncedProduct = _players[i].Bag.AnnouncedProduct,
                    PlayerIndex = i
                };
                listReadyBags.Add(info);
            }
            
            TcpClient? sheriffClient = null;
            
            foreach (var players in _playerConnections)
            {
                if (players.Value.IsSheriff == true)
                {
                    sheriffClient = players.Key;
                    break;
                }
            }

            if (sheriffClient != null)
            {
                NetworkMessage<List<BagInfo>> message = new NetworkMessage<List<BagInfo>>
                {
                    Type = "Bags",
                    Data = listReadyBags
                };
                
                string jsonMessage = JsonSerializer.Serialize(message);
                byte[] jsonBytes = Encoding.UTF8.GetBytes(jsonMessage+"\n");
                NetworkStream stream = sheriffClient.GetStream();
                await stream.WriteAsync(jsonBytes, 0, jsonBytes.Length);
            }
        }
    }
        
    private async Task SendDiscardAsync(List<Card> cards)
    {
        NetworkMessage<List<Card>> message = new NetworkMessage<List<Card>>
        {
            Type = "Discard",
            Data = cards
        };

        string json = JsonSerializer.Serialize(message);

        List<TcpClient> clients;

        lock (_playersLock)
        {
            clients = _clients.ToList();
        }

        foreach (TcpClient client in clients)
        {
            if (!client.Connected)
                continue;

            try
            {
                NetworkStream stream = client.GetStream();

                byte[] data = Encoding.UTF8.GetBytes(json + "\n");

                await stream.WriteAsync(data);
            }
            catch {}
        }
    }
    
    private async Task HandleInspectAsync(TcpClient client, InspectData inspectMessageData)
    {
        Player? sheriff;

        lock (_playersLock)
        {
            _playerConnections.TryGetValue(client, out sheriff);
        }

        if (sheriff == null || !sheriff.IsSheriff)
        {
            return;
        }
        
        if (inspectMessageData.PlayerIndex < 0 || inspectMessageData.PlayerIndex >= _players.Count)
        {
            return;
        }
        
        Player seller = _players[inspectMessageData.PlayerIndex];

        if (seller.IsSheriff)
        {
            return;
        }

        if (seller.HasBeenInspected)
        {
            return;
        }
        
        List<Card> bagsCards = seller.Bag.Cards.ToList();

        bool hasDifferentProduct = seller.Bag.Cards.Any(s => s.Name != seller.Bag.AnnouncedProduct);

        if (hasDifferentProduct)
        {
            Console.WriteLine($"{seller.Nickname} обманул шерифа");
            
            List<Card> confiscatedCards = seller.Bag.Cards.Where(s => s.Name != seller.Bag.AnnouncedProduct).ToList();

            int sum = confiscatedCards.Sum(s => s.Penalty);
            
            seller.Coins -= sum;
            sheriff.Coins += sum;
            
            seller.Bag.Cards.RemoveAll(s => confiscatedCards.Contains(s));
            _deck.AddToDiscard(confiscatedCards);
            
            seller.Stall.AddRange(seller.Bag.Cards);
            seller.Bag.Cards.Clear();
        }
        else
        {
            Console.WriteLine($"{seller.Nickname} не обманул шерифа");
            
            int totalPenalty = seller.Bag.Cards.Sum(s => s.Penalty);
            sheriff.Coins -= totalPenalty;
            seller.Coins += totalPenalty;
            seller.Stall.AddRange(seller.Bag.Cards);
            seller.Bag.Cards.Clear();
        }
        
        seller.HasBeenInspected = true;
        
        TcpClient? sheriffClient = null;

        foreach (var player in _playerConnections)
        {
            if (player.Value.IsSheriff == true)
            {
                sheriffClient = player.Key;
                break;
            }
        }

        if (sheriffClient != null)
        {
            NetworkMessage<List<Card>> msg = new NetworkMessage<List<Card>>
            {
                Type = "InspectResult",
                Data = bagsCards
            };
            
            string jsonMessage = JsonSerializer.Serialize(msg);
            byte[] jsonBytes = Encoding.UTF8.GetBytes(jsonMessage + "\n");
            NetworkStream stream = sheriffClient.GetStream();
            await stream.WriteAsync(jsonBytes, 0, jsonBytes.Length);
        }  
        
        if (AllBagsProcessed())
        {
            await NextRound();
        }
    }

    private async Task HandleSkipInspectAsync(TcpClient client, InspectData inspectMessageData)
    {
        Player? sheriff;
        lock (_playersLock)
        {
            _playerConnections.TryGetValue(client, out sheriff);
        }

        if (sheriff == null || !sheriff.IsSheriff)
        {
            return;
        }

        if (inspectMessageData.PlayerIndex < 0 || inspectMessageData.PlayerIndex >= _players.Count)
        {
            return;
        }
        
        Player seller = _players[inspectMessageData.PlayerIndex];

        if (seller.IsSheriff || seller.HasBeenInspected)
        {
            return;
        }
        
        seller.Stall.AddRange(seller.Bag.Cards);
        seller.Bag.Cards.Clear();
        seller.HasBeenInspected = true;

        if (AllBagsProcessed())
        {
            await NextRound();
        }
    }
    
    private void StartMarket()
    {
        _round++;
        _bagsSentToSheriff = false;

        for (int i = 0; i < _players.Count; i++)
        {
            _players[i].IsSheriff = false;
        }
        
       _players[_sheriffIndex].IsSheriff = true;

       for (int i = 0; i < _players.Count; i++)
       {
           if (_players[i].IsSheriff == false)
           {
               _currentMarketPlayerIndex = i;
               break;
           }
       }
    }
    
    private async Task FinishGameAsync()
    {
        _finished = true;
        var standings = Scoring.Rank(_players);
        foreach (var (client, player) in _playerConnections)
        {
            var message = new NetworkMessage<GameResult>
            {
                Type = "GameOver",
                Data = new GameResult(_players.IndexOf(player), standings)
            };
            try
            {
                byte[] bytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(message) + "\n");
                await client.GetStream().WriteAsync(bytes);
                // Завершаем только отправку. Клиент прочитает итог и закроет свою сторону TCP.
                client.Client.Shutdown(SocketShutdown.Send);
            }
            catch (Exception ex) when (ex is IOException or SocketException or InvalidOperationException)
            {
                Console.WriteLine($"Не удалось доставить итог игроку {player.Nickname}: {ex.Message}");
                client.Close();
            }
        }
    }

    private async Task NextRound()
    {
        // Оба решения шерифа попадают сюда после последнего мешка. Новые карты уже не нужны.
        if (_round >= GameResult.RoundLimit)
        {
            await FinishGameAsync();
            return;
        }

        _sheriffIndex++;

        if (_sheriffIndex >= _players.Count)
        {
            _sheriffIndex = 0;
        }
        
        for (int i = 0; i < _players.Count; i++)
        {
            _players[i].HasMarketed = false;
            _players[i].HasSubmittedBag = false;
            _players[i].HasBeenInspected = false;
            
            _players[i].Bag.Cards.Clear();
            _players[i].Bag.AnnouncedCount = 0;
            _players[i].Bag.AnnouncedProduct = "";
            
            while (_players[i].Hand.Count < 6)
            {
                _players[i].Hand.Add(_deck.DrawCard());
            }
        }
        
        StartMarket();
        await SendRolesAsync();
        await SendHandsAsync(); 
    }

    private void NextPlayerMarket()
    {
        if ((_currentMarketPlayerIndex + 1)%_players.Count != 0)
        {
            _currentMarketPlayerIndex++;
        }
        else
        {
            _currentMarketPlayerIndex = 0;
        }

        if (_players[_currentMarketPlayerIndex].IsSheriff == true)
        {
            if ((_currentMarketPlayerIndex + 1) % _players.Count != 0)
            {
                _currentMarketPlayerIndex++;
            }
            else
            {
                _currentMarketPlayerIndex = 0;
            }
        }
    }

    private bool AllPlayersMarketed()
    {
        for (int i = 0; i < _players.Count; i++)
        {
            if (_players[i].IsSheriff == true)
            {
                continue;
            }

            if (_players[i].HasMarketed == false)
            {
                return false;
            }
        }
        return true;
    }
    
    private bool AllPlayersSubmittedBag()
    {
        for (int i = 0; i < _players.Count; i++)
        {
            if (_players[i].IsSheriff == true)
            {
                continue;
            }

            if (_players[i].HasSubmittedBag == false)
            {
                return false;
            }
        }
        return true;
    }
    
    private bool AllBagsProcessed()
    {
        for (int i = 0; i < _players.Count; i++)
        {
            if (_players[i].IsSheriff)
            {
                continue;
            }

            if (_players[i].HasBeenInspected == false)
            {
                return false;
            }
        }
        return true;
    }

    private async Task SendHandsAsync()
    {
        foreach (var player in _playerConnections.Values)
        {
            var hand = player.Hand;

            NetworkMessage<List<Card>> message = new NetworkMessage<List<Card>>
            {
                Type = "Hand",
                Data = hand
            };
            
            string json = JsonSerializer.Serialize(message);
            byte[] messageBytes = Encoding.UTF8.GetBytes(json + "\n");
            TcpClient client = _playerConnections.FirstOrDefault(x => x.Value == player).Key;
            NetworkStream stream = client.GetStream();
            await stream.WriteAsync(messageBytes, 0, messageBytes.Length);
        }
    }
}