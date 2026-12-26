using System.Net;
using System.Net.Sockets;
using Sheriff.Protocol;
using SheriffOfNottingham.Models;
using SheriffOfNottingham.Services;
using SheriffServer.Services;

// Запуск из Semestrovaya_2: dotnet run --project GameChecks
// Подключаем настоящие сетевые клиенты без графической оболочки и без внешней сети.
using var certificate = ServerCertificate.Create();
var server = new NetworkServer(IPAddress.Loopback, 0, certificate);
var running = server.StartAsync();
if (running.IsCompleted) await running;

// Старый клиент без TLS не должен получить список игроков или занять место.
using (var plain = new TcpClient())
using (var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5)))
{
    await plain.ConnectAsync(IPAddress.Loopback, server.Port, timeout.Token);
    var wire = plain.GetStream();
    await wire.WriteAsync("{\"type\":\"Join\",\"data\":{\"nickname\":\"plain\",\"email\":\"p@example.org\"}}\n"u8.ToArray(), timeout.Token);
    try
    {
        byte[] first = new byte[1];
        // TLS может вернуть предупреждение (тип записи 21) перед закрытием.
        if (await wire.ReadAsync(first, timeout.Token) != 0 && first[0] != 21)
            throw new Exception("Сервер ответил на открытый Join игровыми данными");
    }
    catch (IOException)
    {
        // Система может сбросить TCP вместо обычного окончания потока.
    }
}

// Подменяем одну цифру корректного отпечатка. До отправки Join дело дойти не должно.
var probe = new NetworkService();
string? status = null;
probe.ConnectionStatusChanged += value => status = value;
string wrong = (server.Fingerprint[0] == '0' ? "1" : "0") + server.Fingerprint[1..];
await probe.ConnectAsync("127.0.0.1", server.Port, "Проверка", "test@example.org", wrong);
if (status?.Contains("Не удалось установить TLS") != true)
    throw new Exception("Клиент принял неверный отпечаток");
Console.WriteLine("PASS: открытый Join и неверный отпечаток отклонены.");
await ProtocolChecks.RunAsync(server);

var clients = Enumerable.Range(0, 4).Select(_ => new NetworkService()).ToArray();
var states = new GameState?[4];
var hands = new List<Card>[4];
int bags = 0, rejected = 0;

async Task WaitFor(Func<bool> condition, string step)
{
    using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
    while (!condition())
    {
        if (timeout.IsCancellationRequested) throw new Exception($"Не пройдена проверка: {step}");
        await Task.Delay(10);
    }
}

Task All(Func<GameState, bool> match, string step) =>
    WaitFor(() => states.All(s => s != null && match(s)), step);

for (int i = 0; i < clients.Length; i++)
{
    int seat = i;
    var client = clients[i];
    client.StateReceived += s => states[seat] = s;
    client.HandReceived += h => hands[seat] = h;
    client.BagsReceived += list => { if (list.Count == 3) Interlocked.Increment(ref bags); };
    client.BagResultReceived += ok => { if (!ok) Interlocked.Increment(ref rejected); };
    client.ConnectionStatusChanged += value => Console.WriteLine(value);
    await client.ConnectAsync("127.0.0.1", server.Port, $"Игрок {i}", $"p{i}@example.org", server.Fingerprint);
    await WaitFor(() => states[seat]?.YourIndex == seat, "место игрока");
}

await All(s => s.Phase == GamePhase.Market && s.Round == 1 && s.ActiveIndex == 1
    && s.Players.All(p => p.Coins == 50), "начало партии");

// Пятое подключение получает причину отказа. Четыре участника продолжают партию.
var extra = new NetworkService();
ProtocolError? full = null;
extra.ErrorReceived += e => full = e;
await extra.ConnectAsync("127.0.0.1", server.Port, "Гость", "guest@example.org", server.Fingerprint);
await WaitFor(() => full?.Code == "RoomFull" && full.Command == "Join", "отказ пятому игроку");

var errors = System.Threading.Channels.Channel.CreateUnbounded<ProtocolError>();
int otherErrors = 0;
clients[1].ErrorReceived += e => errors.Writer.TryWrite(e);
foreach (var other in clients.Where(c => c != clients[1]))
    other.ErrorReceived += _ => Interlocked.Increment(ref otherErrors);

async Task CheckError(string json, string code, string? command = null)
{
    await clients[1].SendAsync(json);
    var error = await errors.Reader.ReadAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(5));
    if (error.Code != code || error.Command != command || string.IsNullOrWhiteSpace(error.Message))
        throw new Exception($"Неожиданный ответ: {error}");
}

// После каждого отказа этот же игрок вправе сделать ход на том же соединении.
await CheckError("{", "InvalidJson");
await CheckError("[]", "InvalidMessage");
await CheckError("""{"data":{}}""", "InvalidMessage");
await CheckError("""{"type":"Test","data":{}}""", "UnknownCommand");
await CheckError("""{"type":"Join","data":{}}""", "AlreadyJoined", "Join");
await CheckError("""{"type":"Market","data":{}}""", "InvalidData", "Market");
await CheckError("""{"type":"Market","data":{"cardIndexes":null}}""", "InvalidData", "Market");
await CheckError("""{"type":"Market","data":{"cardIndexes":[-1]}}""", "InvalidData", "Market");
await CheckError("""{"type":"Market","data":{"cardIndexes":[1,1]}}""", "InvalidData", "Market");
await CheckError("""{"type":"Market","data":{"cardIndexes":["a"]}}""", "InvalidData", "Market");
await CheckError("""{"type":"Market","type":"Market","data":{}}""", "InvalidJson");
if (otherErrors != 0 || states.Any(s => s!.ActiveIndex != 1 || s.Players.Length != 4))
    throw new Exception("Ошибка затронула других игроков или изменила очередь");
Console.WriteLine("PASS: адресные ошибки, пятое подключение и сохранение очереди.");

// Получение отказа на том же соединении означает, что предыдущая команда уже обработана.
await clients[0].SendInspectAsync(1);
await clients[0].SendBagAsync(new() { 0 }, "Сыр");
await clients[2].SendMarketAsync(new() { 1 });
await clients[2].SendBagAsync(new() { 0 }, "Сыр");
await WaitFor(() => rejected == 2, "запрет преждевременных действий");
if (states.Any(s => s!.ActiveIndex != 1 || s.Players[1].HasBeenInspected))
    throw new Exception("Команда вне очереди изменила состояние");

await clients[1].SendMarketAsync(new() { 1 });
await All(s => s.ActiveIndex == 2, "обмен");
await clients[2].SendMarketAsync(new());
await All(s => s.ActiveIndex == 3, "пропуск обмена");
await clients[3].SendMarketAsync(new());
await All(s => s.Phase == GamePhase.Packing && s.ActiveIndex == null, "сбор мешков");
await CheckError("""{"type":"Bag","data":{"cardIndexes":[0],"announcedProduct":"Сыр","announcedCount":2}}""",
    "InvalidData", "Bag");
await WaitFor(() => rejected == 3, "отказ мешка вместе с Error");

// Гарантированно ложное объявление позволяет проверить штраф независимо от раздачи.
var card = hands[1][0];
await Task.WhenAll(clients.Skip(1).Select(c =>
    c.SendBagAsync(new() { 0 }, card.Name == "Сыр" ? "Хлеб" : "Сыр")));
await All(s => s.Phase == GamePhase.Inspection && s.ActiveIndex == 0 && bags == 1, "ход шерифа");
await clients[0].SendInspectAsync(1);
await All(s => s.Players[1].HasBeenInspected && s.Players[1].Coins == 50 - card.Penalty
    && s.Players[0].Coins == 50 + card.Penalty, "балансы после штрафа");
await clients[0].SendInspectAsync(1);
await clients[0].SendSkipInspectAsync(2);
await clients[0].SendSkipInspectAsync(3);
await All(s => s.Round == 2 && s.Players[1].IsSheriff && s.ActiveIndex == 0
    && s.Players[0].Coins == 50 + card.Penalty, "смена шерифа без повторного штрафа");

clients[3].Disconnect();
await WaitFor(() => states.Take(3).All(s => s!.Phase == GamePhase.Waiting
    && s.Players.Length == 3 && s.Players.All(p => p.Coins == 50)), "выход участника");
Console.WriteLine("PASS: синхронизация четырёх клиентов, фазы, очередность и монеты.");

// Возвращаем четвёртого участника. После прерванной партии все начинают заново.
clients[3] = new NetworkService();
clients[3].StateReceived += s => states[3] = s;
clients[3].HandReceived += h => hands[3] = h;
var results = new GameResult?[4];
var finished = new int[4];
var closed = new int[4];
for (int i = 0; i < clients.Length; i++)
{
    int seat = i;
    clients[i].ConnectionClosed += () => Interlocked.Increment(ref closed[seat]);
    clients[i].GameOverReceived += result =>
    {
        results[seat] = result;
        Interlocked.Increment(ref finished[seat]);
    };
}
await clients[3].ConnectAsync("127.0.0.1", server.Port, "Игрок 3", "p3@example.org", server.Fingerprint);

var goods = new int[4];
var coins = Enumerable.Repeat(50, 4).ToArray();
var rotations = new int[4];
for (int round = 1; round <= GameResult.RoundLimit; round++)
{
    int sheriff = (round - 1) % 4;
    rotations[sheriff]++;
    int[] sellers = Enumerable.Range(0, 4).Where(i => i != sheriff).ToArray();
    foreach (int seat in sellers)
    {
        await All(s => s.Round == round && s.Phase == GamePhase.Market && s.ActiveIndex == seat
            && s.Players[sheriff].IsSheriff, $"раунд {round}, обмен игрока {seat}");
        await clients[seat].SendMarketAsync(new());
    }
    await All(s => s.Phase == GamePhase.Packing, "упаковка");
    var firstCards = sellers.ToDictionary(i => i, i => hands[i][0]);
    await Task.WhenAll(sellers.Select(i => clients[i].SendBagAsync(new() { 0 },
        firstCards[i].Name == "Сыр" ? "Хлеб" : "Сыр")));
    await All(s => s.Phase == GamePhase.Inspection && s.ActiveIndex == sheriff, "проверка");

    // Самостоятельно считаем ожидаемый результат. Последнее решение тоже влияет на него.
    foreach (int seat in sellers)
    {
        var item = firstCards[seat];
        if (seat == sellers[^1] && (round < GameResult.RoundLimit || !args.Contains("--skip-last")))
        {
            coins[seat] -= item.Penalty;
            coins[sheriff] += item.Penalty;
            await clients[sheriff].SendInspectAsync(seat);
        }
        else
        {
            goods[seat] += item.Value;
            await clients[sheriff].SendSkipInspectAsync(seat);
        }
    }
}
await WaitFor(() => finished.All(n => n == 1), "итоги у каждого игрока");
await WaitFor(() => closed.All(n => n == 1), "завершение всех TLS-соединений");
if (rotations.Any(n => n != 2) || states.Any(s => s!.Round != 8))
    throw new Exception("Неверное число раундов");
for (int i = 0; i < clients.Length; i++)
{
    var result = results[i]!;
    if (result.YourIndex != i || !result.Standings.SequenceEqual(results[0]!.Standings)
        || result.Standings.Length != 4 || !result.Standings[0].IsWinner)
        throw new Exception("Результаты клиентов расходятся");
    var score = result.Standings.Single(s => s.PlayerIndex == i);
    if (score.Coins != coins[i] || score.GoodsValue != goods[i] || score.Total != goods[i] + coins[i])
        throw new Exception("Ошибка в итоговой сумме");
}
Console.WriteLine("PASS: восемь раундов, последняя проверка, четыре одинаковых таблицы.");

// «Сыграть ещё раз» использует те же клиенты. Возвращаемся в обратном порядке,
// чтобы проверить, что места и роли назначаются заново, а старые балансы не переносятся.
Array.Clear(states);
Array.Clear(hands);
for (int seat = 0; seat < clients.Length; seat++)
{
    int i = clients.Length - 1 - seat;
    await clients[i].ConnectAsync("127.0.0.1", server.Port, $"Игрок {i}", $"p{i}@example.org", server.Fingerprint);
    await WaitFor(() => states[i]?.YourIndex == seat, "повторный вход за стол");
    if (seat < 3 && (states[i]!.Phase != GamePhase.Waiting || states[i]!.Players.Length != seat + 1))
        throw new Exception("За столом остались участники завершённой партии");
}
await All(s => s.Round == 1 && s.Phase == GamePhase.Market && s.ActiveIndex == 1
    && s.Players[0].IsSheriff && s.Players[0].Nickname == "Игрок 3"
    && s.Players.All(p => p.Coins == 50 && !p.HasSubmittedBag && !p.HasBeenInspected), "новая партия");
if (hands.Any(h => h?.Count != 6)) throw new Exception("Не получена новая раздача");
await clients[2].SendMarketAsync(new());
await All(s => s.ActiveIndex == 2, "первый ход повторной партии");
Console.WriteLine("PASS: повторная игра на том же сервере, новая раздача, роли и первый ход.");

// Равные суммы: проверяем оба дополнительных критерия и разделённую победу.
var sample = Enumerable.Range(0, 4).Select(i => new SheriffServer.Models.Player("Игрок", "")).ToArray();
sample[1].Stall.Add(new SheriffServer.Models.Card("Сыр", 3, 2, false));
sample[1].Coins -= 3;
if (Scoring.Rank(sample).Single(s => s.IsWinner).PlayerIndex != 1) throw new Exception("Легальные товары");
sample[2].Stall.AddRange(sample[1].Stall);
sample[2].Stall.Add(new SheriffServer.Models.Card("Перец", 6, 4, true));
sample[2].Coins -= 9;
if (Scoring.Rank(sample).Single(s => s.IsWinner).PlayerIndex != 2) throw new Exception("Контрабанда");
sample[3].Stall.AddRange(sample[2].Stall);
sample[3].Coins -= 9;
if (Scoring.Rank(sample).Count(s => s.IsWinner) != 2) throw new Exception("Общая победа");
Console.WriteLine("PASS: разрешение равенства очков и общая победа.");
