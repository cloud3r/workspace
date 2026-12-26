using Sheriff.Protocol;

namespace SheriffOfNottingham;

public partial class MainPage
{
    private readonly Dictionary<int, Border> _bagRows = new();
    private bool _bagPending;
    private bool _resultsShown;
    private GameState? _lastState;
    private string? _joinError;

    private void InitializeGameState()
    {
        SetBagControlsEnabled(false);
        _networkService.ErrorReceived += error => OnUi(() =>
        {
            if (_resultsShown) return;
            if (_lastState == null)
            {
                // При отказе во входе возвращаем форму с причиной, сохранив введённые поля.
                _joinError = error.Message;
                _networkService.Disconnect();
                return;
            }
            if (_lastState.Phase == GamePhase.Waiting)
            {
                WaitingError.Text = error.Message;
                WaitingError.IsVisible = true;
                return;
            }

            // Разблокируем только те действия, которые разрешены последним состоянием сервера.
            if (error.Command is "Market" or "Inspect" or "SkipInspect")
                ShowState(_lastState);
            ActionError.Text = error.Message;
            ActionError.IsVisible = true;
        });
        _networkService.StateReceived += state => OnUi(() => ShowState(state));
        _networkService.GameOverReceived += result => OnUi(async () => await ShowResultsAsync(result));
        _networkService.ConnectionClosed += () => OnUi(() =>
        {
            // Разрешаем новый вход только после закрытия TLS-соединения прошлой партии.
            if (_resultsShown)
            {
                PlayAgainButton.IsEnabled = true;
                return;
            }
            ClearTable();
            ConnectionLayout.IsVisible = ConnectButton.IsEnabled = true;
            WaitingLayout.IsVisible = false;
            _lastState = null;
            StatusLabel.Text = _joinError ?? "Соединение с сервером закрыто.";
            _joinError = null;
            StatusLabel.IsVisible = true;
        });
    }

    private async void OnPlayAgainClicked(object sender, EventArgs e)
    {
        if (!_resultsShown || !PlayAgainButton.IsEnabled) return;
        PlayAgainButton.IsEnabled = false;
        _resultsShown = false;
        _lastState = null;
        _joinError = null;
        FinalPanel.IsVisible = false;
        Results.Children.Clear();
        ClearTable();

        // Если сервер недоступен, в форме останутся введённые данные и причина ошибки.
        WaitingLayout.IsVisible = false;
        ConnectionLayout.IsVisible = true;
        await PageScroll.ScrollToAsync(0, 0, false);
        await ConnectToTableAsync();
    }

    private void ClearTable()
    {
        ResetAnimations();
        SetBagControlsEnabled(false);
        Stage.VerticalOptions = LayoutOptions.Center;
        Lobby.IsVisible = true;
        TableLayout.IsVisible = false;
        _bagPending = false;
        _hand.Clear();
        _bagRows.Clear();
        _discards.Clear();
        _selectedCardIndexes.Clear();
        PlayersLayout.Children.Clear();
        Seats.Children.Clear();
        HandLayout.Children.Clear();
        DiscardLayout.Children.Clear();
        BagsLayout.Children.Clear();
        InspectLayout.Children.Clear();
        DiscardLayout.IsVisible = DiscardButton.IsVisible = InspectionResult.IsVisible = false;
    }

    private void ShowState(GameState state)
    {
        if (_resultsShown) return;
        _lastState = state;
        WaitingError.IsVisible = ActionError.IsVisible = false;
        var players = state.Players;
        if (state.Phase == GamePhase.Waiting)
        {
            ClearTable();
            ConnectionLayout.IsVisible = false;
            WaitingLayout.IsVisible = true;
            WaitingLabel.Text = $"За столом {players.Length} из 4 игроков";
            for (int i = 0; i < 4; i++)
            {
                string name = i < players.Length ? players[i].Nickname : "Свободное место";
                Seats.Children.Add(Seat(i, name, i == state.YourIndex, i >= players.Length));
            }
            return;
        }

        bool myTurn = state.ActiveIndex == state.YourIndex;
        bool market = state.Phase == GamePhase.Market;
        bool packing = state.Phase == GamePhase.Packing;
        bool inspection = state.Phase == GamePhase.Inspection;
        if (market && state.Round != _dealtRound)
        {
            _dealtRound = state.Round;
            DealCards();
        }
        var me = players[state.YourIndex];
        string phase = market ? "Обмен карт" : packing ? "Сбор мешков" : "Проверка мешков";
        PhaseLabel.Text = $"Раунд {state.Round}/{GameResult.RoundLimit}  ·  {phase}";
        Balance.Text = me.Coins.ToString();

        if (state.ActiveIndex is int index)
        {
            string action = market ? "Выберите карты для обмена или пропустите ход." : "Проверьте мешок или пропустите торговца.";
            TurnLabel.Text = myTurn ? $"Ваш ход. {action}" : $"Сейчас ходит {players[index].Nickname} (№{index + 1}).";
        }
        else
        {
            int ready = players.Count(p => p.HasSubmittedBag);
            string prompt = me.IsSheriff ? "Дождитесь торговцев." : me.HasSubmittedBag
                ? "Ваш мешок принят." : "Выберите от 1 до 5 карт.";
            TurnLabel.Text = $"{prompt} Готово мешков: {ready} из 3.";
        }

        PlayersLayout.Children.Clear();
        for (int i = 0; i < players.Length; i++)
        {
            var p = players[i];
            string status = p.IsSheriff ? "Шериф" : "Торговец";
            if (i == state.ActiveIndex) status += " · ходит";
            if (inspection && p.HasBeenInspected) status += " · прошёл";
            if (packing && p.HasSubmittedBag) status += " · готов";
            PlayersLayout.Children.Add(Seat(i, p.Nickname, i == state.YourIndex, false,
                p.Coins, status, i == state.ActiveIndex));
        }

        // Обновление от другого игрока не должно разрешить повторную отправку мешка.
        bool canPack = packing && !me.IsSheriff && !me.HasSubmittedBag && !_bagPending;
        SetBagControlsEnabled(canPack);
        BagLayout.IsVisible = packing && !me.IsSheriff && !me.HasSubmittedBag;
        MarketActions.IsVisible = MarketActions.IsEnabled = market && myTurn;
        ExchangeButton.IsEnabled = SkipMarketButton.IsEnabled = market && myTurn;
        HandLayout.IsEnabled = BagCountLabel.IsVisible = canPack || (market && myTurn);
        InspectionPanel.IsVisible = inspection && me.IsSheriff;
        foreach (var (seat, row) in _bagRows)
        {
            row.IsEnabled = inspection && myTurn && !players[seat].HasBeenInspected;
            row.Opacity = row.IsEnabled ? 1 : 0.52;
        }
    }

    private async Task ShowResultsAsync(GameResult result)
    {
        if (_resultsShown) return;
        _resultsShown = true;
        ResetAnimations();
        var winners = result.Standings.Where(s => s.IsWinner).ToArray();
        string title = winners.Any(s => s.PlayerIndex == result.YourIndex) ? "Вы победили!" : "Игра завершена";
        string names = string.Join(", ", winners.Select(s => $"№{s.PlayerIndex + 1} {s.Nickname}"));
        string message = winners.Length == 1 ? $"Победитель — {names}" : $"Победу разделили {names}";

        TableLayout.IsVisible = false;
        Stage.VerticalOptions = LayoutOptions.Center;
        FinalPanel.IsVisible = true;
        Results.Children.Add(Icon("crest.png", 58));
        Results.Children.Add(new Label { Text = title, Style = (Style)Resources["TitleStyle"], HorizontalTextAlignment = TextAlignment.Center });
        Results.Children.Add(new Label { Text = message, HorizontalTextAlignment = TextAlignment.Center });
        foreach (var score in result.Standings)
        {
            string name = score.Nickname + (score.PlayerIndex == result.YourIndex ? " (вы)" : "");
            var info = new VerticalStackLayout { Spacing = 4 };
            info.Children.Add(Line($"№{score.PlayerIndex + 1}  {name}  ·  {score.Total} очк.", 18, "#163E39", true));
            info.Children.Add(Line($"Монеты: {score.Coins}   ·   Стоимость товаров: {score.GoodsValue}", 14, "#43574A"));
            info.Children.Add(Line($"Легальные: {score.LegalCount}   ·   Контрабанда: {score.ContrabandCount}", 13, "#526057"));
            Results.Children.Add(Panel(info, score.IsWinner ? "#FBE4A1" : "#F3EBD8", score.IsWinner ? "#CB9236" : "#E2D5BA"));
        }
        Results.Children.Add(new Label { Text = "Очки складываются из монет и стоимости товаров. При равенстве сравниваем число легальных товаров, затем контрабанды. При полном равенстве победа общая." });
        await PageScroll.ScrollToAsync(0, 0, false);
        await DisplayAlertAsync(title, message, "ОК");
    }
}
