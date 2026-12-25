using Sheriff.Protocol;

namespace SheriffOfNottingham;

public partial class MainPage
{
    // Индекс торговца связывает кнопки шерифа с конкретным мешком, даже при одинаковых именах.
    private readonly Dictionary<int, HorizontalStackLayout> _bagRows = new();
    private bool _bagPending;
    private bool _resultsShown;

    private void InitializeGameState()
    {
        SetBagControlsEnabled(false);
        ExchangeButton.IsVisible = false;
        _networkService.StateReceived += state =>
            MainThread.BeginInvokeOnMainThread(() => ShowState(state));
        _networkService.GameOverReceived += result =>
            MainThread.BeginInvokeOnMainThread(async () => await ShowResultsAsync(result));
        _networkService.ConnectionClosed += () => MainThread.BeginInvokeOnMainThread(() =>
        {
            // Сервер завершает соединение сразу после итогов. Оставляем их на экране.
            if (_resultsShown) return;
            ClearTable();
            ConnectionLayout.IsVisible = true;
            StatusLabel.Text = "Соединение с сервером закрыто.";
        });
    }

    private void ClearTable()
    {
        SetBagControlsEnabled(false);
        BagLayout.IsVisible = ExchangeButton.IsVisible = SkipMarketButton.IsVisible = false;
        _bagRows.Clear();
        HandLayout.Children.Clear();
        DiscardLayout.Children.Clear();
        BagsLayout.Children.Clear();
        InspectLayout.Children.Clear();
        PlayersLayout.Children.Clear();
        PhaseLabel.Text = TurnLabel.Text = "";
        RoleLabel.Text = "Ожидание начала игры...";
    }

    private void ShowState(GameState state)
    {
        if (_resultsShown) return;

        var players = state.Players;
        var me = players[state.YourIndex];
        bool myTurn = state.ActiveIndex == state.YourIndex;
        bool market = state.Phase == GamePhase.Market;
        bool packing = state.Phase == GamePhase.Packing;
        bool inspection = state.Phase == GamePhase.Inspection;

        if (state.Phase == GamePhase.Waiting)
        {
            ClearTable();
            ConnectionLayout.IsVisible = false;
            StatusLabel.Text = $"Ожидаем игроков • {players.Length}/4";
        }
        else
        {
            StatusLabel.Text = $"Ваши монеты: {me.Coins}";
            string phase = market ? "Обмен карт" : packing ? "Сбор мешков" : "Проверка мешков";
            PhaseLabel.Text = $"Раунд {state.Round} • {phase}";
            StatusLabel.Text += $" • Всего раундов: {GameResult.RoundLimit}";
            if (state.ActiveIndex is int index)
            {
                string action = market ? "Обменяйте карты или пропустите обмен." : "Проверьте или пропустите мешок.";
                TurnLabel.Text = myTurn ? $"Ваш ход. {action}" : $"Ход игрока №{index + 1} — {players[index].Nickname}";
            }
            else
            {
                int ready = players.Count(p => p.HasSubmittedBag);
                TurnLabel.Text = $"Собрано мешков: {ready} из 3";
            }
        }

        PlayersLayout.Children.Clear();
        for (int i = 0; i < players.Length; i++)
        {
            var p = players[i];
            string name = p.Nickname + (i == state.YourIndex ? " (вы)" : "");
            string role = p.IsSheriff ? " • шериф" : "";
            string status = i == state.ActiveIndex ? " • ходит"
                : inspection && p.HasBeenInspected ? " • проверка завершена"
                : packing && p.HasSubmittedBag ? " • мешок готов" : "";
            PlayersLayout.Children.Add(new Label
            {
                Text = $"№{i + 1} {name}{role} • монеты: {p.Coins}{status}",
                HorizontalOptions = LayoutOptions.Center
            });
        }

        // Чужое обновление не должно разблокировать повторную отправку нашего мешка.
        bool canPack = packing && !me.IsSheriff && !me.HasSubmittedBag && !_bagPending;
        SetBagControlsEnabled(canPack);
        BagLayout.IsVisible = packing && !me.IsSheriff;
        HandLayout.IsEnabled = canPack || (market && myTurn);
        ExchangeButton.IsVisible = ExchangeButton.IsEnabled = market && myTurn;
        SkipMarketButton.IsVisible = SkipMarketButton.IsEnabled = market && myTurn;
        foreach (var (index, row) in _bagRows)
            row.IsEnabled = inspection && myTurn && !players[index].HasBeenInspected;
    }

    private async Task ShowResultsAsync(GameResult result)
    {
        if (_resultsShown) return;
        _resultsShown = true;

        var winners = result.Standings.Where(s => s.IsWinner).ToArray();
        bool won = winners.Any(s => s.PlayerIndex == result.YourIndex);
        string title = won ? "Вы победили!" : "Игра завершена";
        string names = string.Join(", ", winners.Select(s => $"№{s.PlayerIndex + 1} {s.Nickname}"));
        string message = winners.Length == 1 ? $"Победитель — {names}" : $"Победу разделили {names}";

        // Вместо кнопок завершённой партии оставляем только итоговую таблицу.
        TableLayout.Children.Clear();
        TableLayout.Children.Add(new Label { Text = title, FontSize = 28, FontAttributes = FontAttributes.Bold });
        TableLayout.Children.Add(new Label { Text = message, FontSize = 20 });
        TableLayout.Children.Add(new Label { Text = "Итоговые очки складываются из монет и стоимости товаров в лавке." });
        foreach (var score in result.Standings)
        {
            string you = score.PlayerIndex == result.YourIndex ? " (вы)" : "";
            TableLayout.Children.Add(new Label
            {
                Text = $"№{score.PlayerIndex + 1} {score.Nickname}{you} • {score.Total} очк.\n" +
                       $"Монеты: {score.Coins} • Товары: {score.GoodsValue}\n" +
                       $"Легальные: {score.LegalCount} • Контрабанда: {score.ContrabandCount}",
                FontSize = 17,
                FontAttributes = score.IsWinner ? FontAttributes.Bold : FontAttributes.None
            });
        }
        TableLayout.Children.Add(new Label
        {
            Text = "При равенстве очков сравниваем число легальных товаров, затем контрабанды. При полном равенстве победа общая."
        });
        if (Content is ScrollView scroll)
            await scroll.ScrollToAsync(0, 0, false);
        await DisplayAlertAsync(title, message, "ОК");
    }

    private async void OnSkipMarketClicked(object sender, EventArgs e)
    {
        if (!SkipMarketButton.IsEnabled) return;
        try
        {
            // Пустой список завершает ход на рынке без сброса карт.
            await _networkService.SendMarketAsync(new List<int>());
        }
        catch (Exception ex)
        {
            await DisplayAlertAsync("Ошибка обмена", ex.Message, "ОК");
        }
    }
}
