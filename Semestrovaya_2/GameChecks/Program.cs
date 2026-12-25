using System.Net;
using Sheriff.Protocol;
using SheriffOfNottingham.Models;
using SheriffOfNottingham.Services;
using SheriffServer.Services;

// Запуск из Semestrovaya_2: dotnet run --project GameChecks
// Подключаем настоящие сетевые клиенты без графической оболочки и без внешней сети.
var server = new NetworkServer(IPAddress.Loopback, 0);
var running = server.StartAsync();
if (running.IsCompleted) await running;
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
    await client.ConnectAsync("127.0.0.1", server.Port, $"Игрок {i}", $"p{i}@example.org");
    await WaitFor(() => states[seat]?.YourIndex == seat, "место игрока");
}

await All(s => s.Phase == GamePhase.Market && s.Round == 1 && s.ActiveIndex == 1
    && s.Players.All(p => p.Coins == 50), "начало партии");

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
