using System.Net;
using System.Net.Sockets;
using System.Net.Security;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using SheriffServer.Models;
using Sheriff.Protocol;

namespace SheriffServer.Services;

public class NetworkServer
{
    private readonly TcpListener _listener;
    private readonly List<Player> _players = new();
    private readonly X509Certificate2 _certificate;
    private readonly object _playersLock = new();
    private readonly CardDeck _deck = new();
    private readonly Dictionary<SslStream, Player> _playerConnections = new();
    private int _currentMarketPlayerIndex = 0;
    private int _sheriffIndex = 0;
    private bool _bagsSentToSheriff;
    private readonly RoomLock _room = new();
    private int _round;

    // Для локальных проверок сервер может слушать только loopback на свободном порту.
    public NetworkServer(IPAddress address, int port, X509Certificate2 certificate)
    {
        _listener = new TcpListener(address, port);
        _certificate = certificate;
    }

    public int Port => ((IPEndPoint)_listener.LocalEndpoint).Port;
    public string Fingerprint => _certificate.GetCertHashString(HashAlgorithmName.SHA256);

    public async Task StartAsync(bool publishLocalFingerprint = false)
    {
        _listener.Start();

        // Публикуем отпечаток только после успешного захвата порта.
        Console.WriteLine($"SHA-256 сервера: {Fingerprint}");
        if (publishLocalFingerprint)
        {
            try
            {
                string path = GameTls.FingerprintPath(Port);
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                File.WriteAllText(path, Fingerprint);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Console.WriteLine("Введите отпечаток вручную. Не удалось сохранить его в профиле пользователя.");
            }
        }

        Console.WriteLine("Сервер запущен! Ожидание игроков...");

        while (true)
        {
            TcpClient client = await _listener.AcceptTcpClientAsync();

            _ = HandleClientAsync(client);
        }
    }

    private async Task HandleClientAsync(TcpClient socket)
    {
        Player? connectedPlayer = null;

        using (socket)
        using (var client = new SslStream(socket.GetStream()))
        {
            // Рукопожатие проходит вне очереди ходов. В рассылки попадают только участники после Join.
            try
            {
                using var timeout = new CancellationTokenSource(GameTls.Timeout);
                await client.AuthenticateAsServerAsync(new SslServerAuthenticationOptions
                {
                    ServerCertificate = _certificate,
                    EnabledSslProtocols = GameTls.Versions,
                    AllowRenegotiation = false,
                    AllowTlsResume = false
                }, timeout.Token);
            }
            catch (Exception ex) when (ex is AuthenticationException or IOException or OperationCanceledException)
            {
                Console.WriteLine($"Соединение отклонено при установке TLS: {ex.Message}");
                return;
            }

            var reader = new MessageReader(client);
            try
            {
                while (true)
                {
                    try
                    {
                        // Сетевое чтение не занимает очередь ходов. До проверки данных игру не меняем.
                        var json = await reader.ReadAsync();
                        if (json == null) break;
                        var (type, data) = GameProtocol.Parse(json, fromServer: false);

                        using var turn = await _room.EnterAsync();
                        // После GameOver старый поток больше не участвует в работе стола.
                        if (connectedPlayer != null && !_playerConnections.ContainsKey(client)) break;

                        if (type is not ("Join" or "Market" or "Bag" or "Inspect" or "SkipInspect"))
                            throw new ProtocolException("UnknownCommand", "Неизвестная команда.");
                        if (data.ValueKind != JsonValueKind.Object)
                            throw new ProtocolException("InvalidData", "Параметры команды должны быть объектом.", type);
                        if (type == "Join")
                        {
                            if (connectedPlayer != null)
                                throw new ProtocolException("AlreadyJoined", "Вы уже за столом.", type);
                            var join = GameProtocol.Read<JoinData>(data, type);
                            string name = join.Nickname.Trim();
                            string email = join.Email.Trim();
                            if (name.Length is < 1 or > 32 || email.Length is < 1 or > 254 ||
                                name.Any(char.IsControl) || email.Any(char.IsControl))
                                throw new ProtocolException("InvalidData", "Проверьте имя (до 32 символов) и почту (до 254 символов).", type);
                            if (_players.Count >= 4)
                                throw new ProtocolException("RoomFull", "За столом уже четыре игрока.", type);

                            connectedPlayer = new Player(name, email);
                            await JoinAsync(client, connectedPlayer);
                        }
                        else
                        {
                            if (connectedPlayer == null)
                                throw new ProtocolException("NotJoined", "Сначала присоединитесь к игре.", type);
                            if (!CanAct(connectedPlayer, type))
                                throw new ProtocolException("ActionNotAllowed", "Сейчас это действие недоступно.", type);

                            switch (type)
                            {
                                case "Market":
                                    await HandleMarketAsync(client, connectedPlayer, GameProtocol.Read<MarketData>(data, type));
                                    break;
                                case "Bag":
                                    await HandleBagAsync(client, connectedPlayer, GameProtocol.Read<BagData>(data, type));
                                    break;
                                case "Inspect":
                                case "SkipInspect":
                                    var decision = GameProtocol.Read<InspectData>(data, type);
                                    if (decision.PlayerIndex < 0 || decision.PlayerIndex >= _players.Count)
                                        throw new ProtocolException("InvalidData", "Такого места за столом нет.", type);
                                    var seller = _players[decision.PlayerIndex];
                                    if (seller.IsSheriff || seller.HasBeenInspected)
                                        throw new ProtocolException("ActionNotAllowed", "Выберите ещё не проверенного торговца.", type);
                                    if (type == "Inspect")
                                        await HandleInspectAsync(client, connectedPlayer, seller);
                                    else
                                        await HandleSkipInspectAsync(seller);
                                    break;
                            }
                        }
                        await SendStateAsync();
                    }
                    catch (ProtocolException ex)
                    {
                        // Пишем в TLS-поток по очереди с рассылками, только отправителю ошибки.
                        using var turn = await _room.EnterAsync();
                        if (connectedPlayer != null && !_playerConnections.ContainsKey(client)) break;
                        await SendErrorAsync(client, ex.Error);
                        if (ex.Error.Code == "RoomFull")
                        {
                            await client.ShutdownAsync();
                            break;
                        }
                    }
                }
            }
            catch (IOException) when (connectedPlayer == null)
            {
                // Клиент мог отклонить сертификат до отправки Join.
                Console.WriteLine("Соединение закрыто до регистрации игрока.");
            }
            catch (Exception ex)
            {
                Console.WriteLine($"Ошибка соединения: {ex.Message}");
            }
            finally
            {
                // Незавершённый вход не меняет список участников и не вызывает рассылок.
                if (connectedPlayer != null)
                    await RemovePlayerAsync(client, connectedPlayer);
            }
        }
    }

    private static async Task SendErrorAsync(SslStream client, ProtocolError error)
    {
        var message = new NetworkMessage<ProtocolError> { Type = "Error", Data = error };
        await client.WriteAsync(GameProtocol.Encode(JsonSerializer.Serialize(message)));
        // Сохраняем подтверждение отказа для клиентов, ожидающих ответ на отправку мешка.
        if (error.Command == "Bag") await SendBagResultAsync(client);
    }

    private async Task JoinAsync(SslStream client, Player player)
    {
        lock (_playersLock)
        {
            _players.Add(player);
            _playerConnections[client] = player;
        }
        await SendPlayersAsync();
        Console.WriteLine($"Игроков в комнате: {_players.Count}/4");
        if (_players.Count != 4) return;

        // Все четыре места заняты. Раздачу и назначение ролей завершаем до следующего хода.
        foreach (var current in _players)
        {
            for (int i = 0; i < 6; i++)
            {
                if (_deck.DrawCard() is { } card) current.Hand.Add(card);
            }
        }
        await SendHandsAsync();
        await SendStartAsync();
        StartMarket();
        await SendRolesAsync();
    }

    private async Task RemovePlayerAsync(SslStream client, Player player)
    {
        using var departure = await _room.EnterAsync();
        // Запоздалое закрытие старого соединения не должно сбрасывать новую партию.
        if (!_playerConnections.ContainsKey(client)) return;
        if (_round > 0) ResetTable();
        lock (_playersLock)
        {
            _playerConnections.Remove(client);
            _players.Remove(player);
        }
        Console.WriteLine("Игрок отключился.");
        await SendPlayersAsync();
        await SendStateAsync();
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
        if (_players.Count == 0) return;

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
            byte[] bytes = GameProtocol.Encode(JsonSerializer.Serialize(message));
            try
            {
                await client.WriteAsync(bytes);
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
        if (_players.Count == 0) return;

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

        byte[] bytes = GameProtocol.Encode(json);

        List<SslStream> clients;

        lock (_playersLock)
        {
            clients = _playerConnections.Keys.ToList();
        }

        foreach (SslStream client in clients)
        {
            try
            {
                await client.WriteAsync(bytes);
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

        byte[] bytes = GameProtocol.Encode(json);

        List<SslStream> clients;

        lock (_playersLock)
        {
            clients = _playerConnections.Keys.ToList();
        }

        foreach (SslStream client in clients)
        {
            try
            {
                await client.WriteAsync(bytes);
            }
            catch
            {
                Console.WriteLine("Не удалось отправить сообщение о начале игры.");
            }
        }
    }

    private async Task SendRolesAsync()
    {
        List<(SslStream Client, bool IsSheriff)> roles;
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

            byte[] bytes = GameProtocol.Encode(JsonSerializer.Serialize(message));
            try
            {
                await client.WriteAsync(bytes);
            }
            catch (Exception ex) when (ex is IOException or SocketException or InvalidOperationException)
            {
                Console.WriteLine($"Не удалось отправить роль игроку: {ex.Message}");
            }
        }
    }

    private async Task SendHandAsync(SslStream client, Player player)
    {
        NetworkMessage<List<Card>> message = new NetworkMessage<List<Card>>
        {
            Type = "Hand",
            Data = player.Hand
        };

        string json = JsonSerializer.Serialize(message);

        byte[] bytes = GameProtocol.Encode(json);

        await client.WriteAsync(bytes);
    }

    // Проверка общая для обмена и упаковки. Не удаляем карты до проверки всего списка.
    private static List<int> CheckCards(Player player, List<int> indexes, string command)
    {
        if (indexes.Count > 5 || (command == "Bag" && indexes.Count == 0) ||
            indexes.Any(i => i < 0 || i >= player.Hand.Count) ||
            indexes.Distinct().Count() != indexes.Count)
            throw new ProtocolException("InvalidData", "Проверьте количество и позиции выбранных карт.", command);

        // Удаляем карты с конца руки, чтобы индексы остальных не смещались.
        return indexes.OrderByDescending(i => i).ToList();
    }

    private async Task HandleMarketAsync(SslStream client, Player player, MarketData data)
    {
        var indexes = CheckCards(player, data.CardIndexes, "Market");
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
    private static async Task SendBagResultAsync(SslStream client, Player? player = null)
    {
        var message = new NetworkMessage<List<Card?>>
        {
            Type = "BagResult",
            Data = player?.Hand
        };

        byte[] bytes = GameProtocol.Encode(JsonSerializer.Serialize(message));
        await client.WriteAsync(bytes);
    }

    private async Task HandleBagAsync(SslStream client, Player player, BagData data)
    {
        var indexes = CheckCards(player, data.CardIndexes, "Bag");
        // Сам товар может отличаться от объявления, количество всегда должно совпадать.
        if (data.AnnouncedProduct is not ("Яблоко" or "Сыр" or "Хлеб" or "Курица")
            || indexes.Count != data.AnnouncedCount)
            throw new ProtocolException("InvalidData", "Проверьте объявленный товар и число карт.", "Bag");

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
            
            SslStream? sheriffClient = null;
            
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
                byte[] jsonBytes = GameProtocol.Encode(jsonMessage);
                await sheriffClient.WriteAsync(jsonBytes, 0, jsonBytes.Length);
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

        List<SslStream> clients;

        lock (_playersLock)
        {
            clients = _playerConnections.Keys.ToList();
        }

        foreach (SslStream client in clients)
        {
            if (!client.CanWrite)
                continue;

            try
            {
                byte[] data = GameProtocol.Encode(json);

                await client.WriteAsync(data);
            }
            catch {}
        }
    }
    
    private async Task HandleInspectAsync(SslStream client, Player sheriff, Player seller)
    {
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
        
        // Увидеть вскрытые карты может только шериф, отправивший команду.
        var result = new NetworkMessage<List<Card>> { Type = "InspectResult", Data = bagsCards };
        await client.WriteAsync(GameProtocol.Encode(JsonSerializer.Serialize(result)));

        if (AllBagsProcessed())
        {
            await NextRound();
        }
    }

    private async Task HandleSkipInspectAsync(Player seller)
    {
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
                byte[] bytes = GameProtocol.Encode(JsonSerializer.Serialize(message));
                await client.WriteAsync(bytes);
                // После итогов передаём TLS-уведомление о завершении потока.
                await client.ShutdownAsync();
            }
            catch (Exception ex) when (ex is IOException or SocketException or InvalidOperationException)
            {
                Console.WriteLine($"Не удалось доставить итог игроку {player.Nickname}: {ex.Message}");
                client.Close();
            }
        }

        // Итоги уже отправлены. Освобождаем все места в рамках последнего хода,
        // чтобы первый желающий мог сразу вернуться, пока остальные смотрят результаты.
        lock (_playersLock)
        {
            _playerConnections.Clear();
            _players.Clear();
        }
        ResetTable();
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
        foreach (var (client, player) in _playerConnections)
            await SendHandAsync(client, player);
    }
}
