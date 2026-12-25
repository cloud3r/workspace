using Sheriff.Protocol;

namespace SheriffOfNottingham;

public partial class MainPage
{
    // Индекс торговца связывает кнопки шерифа с конкретным мешком, даже при одинаковых именах.
    private readonly Dictionary<int, HorizontalStackLayout> _bagRows = new();
    private bool _bagPending;

    private void InitializeGameState()
    {
        SetBagControlsEnabled(false);
        ExchangeButton.IsVisible = false;
        _networkService.StateReceived += state =>
            MainThread.BeginInvokeOnMainThread(() => ShowState(state));
        _networkService.ConnectionClosed += () => MainThread.BeginInvokeOnMainThread(() =>
        {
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
