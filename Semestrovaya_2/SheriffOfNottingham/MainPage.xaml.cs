using SheriffOfNottingham.Models;
using SheriffOfNottingham.Services;

namespace SheriffOfNottingham;

public partial class MainPage : ContentPage
{
    private readonly NetworkService _networkService = new();
    private readonly List<int> _selectedCardIndexes = new();
    private readonly List<Card> _discards = new();

    public MainPage()
    {
        InitializeComponent();
        InitializeGameState();
        SizeChanged += (_, _) => ArrangeTable();
        BagProductPicker.ItemsSource = new[] { "Яблоко", "Сыр", "Хлеб", "Курица" };

        // Только события сервера меняют состав руки, роли и состояние отправленного мешка.
        _networkService.ConnectionStatusChanged += status => OnUi(() =>
        {
            StatusLabel.Text = status;
            StatusLabel.IsVisible = true;
            ConnectButton.IsEnabled = status.StartsWith("Ошибка");
        });
        _networkService.GameStarted += () => OnUi(() =>
        {
            // Верх стола остаётся на месте при смене высоты панели действий.
            Stage.VerticalOptions = LayoutOptions.Start;
            Lobby.IsVisible = false;
            TableLayout.IsVisible = true;
            _ = PageScroll.ScrollToAsync(0, 0, false);
        });
        _networkService.RoleReceived += isSheriff => OnUi(() =>
        {
            RoleLabel.Text = isSheriff ? "ШЕРИФ" : "ТОРГОВЕЦ";
            _bagRows.Clear();
            _bagPending = false;
            BagsLayout.Children.Clear();
            BagProductPicker.SelectedIndex = -1;
            BagStatusLabel.IsVisible = false;
            SetBagControlsEnabled(false);
        });
        _networkService.HandReceived += cards => OnUi(() => ShowHand(cards));
        _networkService.DiscardReceived += cards => OnUi(() =>
        {
            _discards.InsertRange(0, cards);
            DiscardButton.Text = $"Сброс • {_discards.Count}";
            DiscardButton.IsVisible = true;
            if (DiscardLayout.IsVisible) ShowDiscard();
        });
        _networkService.BagResultReceived += accepted => OnUi(() =>
        {
            _bagPending = false;
            if (accepted) PackGoods();
            _bagPictures.Clear();
            SetBagControlsEnabled(!accepted);
            if (!accepted && !ActionError.IsVisible) ShowBagError("Мешок не принят. Проверьте карты и товар.");
        });
        _networkService.BagsReceived += bags => OnUi(() => ShowBags(bags));
        _networkService.InspectResultReceived += cards => OnUi(() =>
        {
            InspectLayout.Children.Clear();
            foreach (var card in cards)
                InspectLayout.Children.Add(GoodsLine(card, false));
            InspectionResult.IsVisible = true;
        });
    }

    private static void OnUi(Action action) => MainThread.BeginInvokeOnMainThread(action);

    // Переставляем те же элементы, сохраняя введённые данные и выбранные карты при повороте.
    private void ArrangeTable()
    {
        if (Width <= 0) return;
        bool compact = Width < 820;
        Stage.Padding = Width < 560 ? 12 : 24;
        Book.ColumnDefinitions[1].Width = compact ? 0 : GridLength.Star;
        Grid.SetColumn(LobbyPanel, compact ? 0 : 1);
        Grid.SetRow(LobbyPanel, compact ? 1 : 0);
        LobbyPanel.Padding = compact ? 20 : 36;
        Hero.MinimumHeightRequest = compact ? Math.Clamp(Width * 0.78, 300, 530) : 590;
        Masthead.Margin = new Thickness(10, compact ? 8 : 25, 10, 0);
        Crest.HeightRequest = compact ? 28 : 54;
        Brand.FontSize = compact ? Math.Clamp(Width / 14, 19, 32) : Math.Min(38, Width / 29);
        Board.ColumnDefinitions[1].Width = compact ? 0 : 285;
        Board.ColumnSpacing = compact ? 0 : 16;
        Grid.SetColumn(Roster, compact ? 0 : 1);
        Grid.SetRow(Roster, compact ? 1 : 0);
        PlayPanel.Padding = Width < 560 ? 12 : 20;
        ArrangeCards();
    }

    private async void OnConnectClicked(object sender, EventArgs e) => await ConnectToTableAsync();

    // При повторной игре используем те же поля формы и заново проверяем сертификат сервера.
    private async Task ConnectToTableAsync()
    {
        string nickname = NicknameEntry.Text?.Trim() ?? "";
        string email = EmailEntry.Text?.Trim() ?? "";
        string ip = ServerIpEntry.Text?.Trim() ?? "";
        if (nickname.Length == 0 || email.Length == 0)
        {
            await DisplayAlertAsync("Вход", "Введите никнейм и почту.", "ОК");
            return;
        }
        if (ip.Length == 0 || !int.TryParse(ServerPortEntry.Text, out int port) || port is < 1 or > 65535)
        {
            await DisplayAlertAsync("Вход", "Проверьте адрес и порт сервера.", "ОК");
            return;
        }

        ConnectButton.IsEnabled = false;
        StatusLabel.Text = "Подключаемся…";
        StatusLabel.IsVisible = true;
        await _networkService.ConnectAsync(ip, port, nickname, email, FingerprintEntry.Text);
    }

    private void OnLeaveClicked(object sender, EventArgs e) => _networkService.Disconnect();

    private void UpdateBagCount() =>
        BagCountLabel.Text = $"Выбрано {_selectedCardIndexes.Count} из 5";

    private void SetBagControlsEnabled(bool enabled)
    {
        HandLayout.IsEnabled = enabled;
        ExchangeButton.IsEnabled = enabled;
        BagProductPicker.IsEnabled = enabled;
        SendBagButton.IsEnabled = enabled;
    }

    private void ShowBagError(string message)
    {
        BagStatusLabel.Text = message;
        BagStatusLabel.IsVisible = true;
    }

    private async void OnSendBagClicked(object sender, EventArgs e)
    {
        if (!BagLayout.IsVisible || !SendBagButton.IsEnabled) return;
        if (_selectedCardIndexes.Count is < 1 or > 5)
        {
            ShowBagError("Выберите от 1 до 5 карт.");
            return;
        }
        if (BagProductPicker.SelectedItem is not string product)
        {
            ShowBagError("Выберите товар для объявления.");
            return;
        }

        SetBagControlsEnabled(false);
        _bagPending = true;
        // Ответ сервера заменит руку до события BagResultReceived. Запоминаем картинки заранее.
        _bagPictures = _selectedCardIndexes.Select(index => Picture(_hand[index])).ToList();
        ActionError.IsVisible = false;
        BagStatusLabel.IsVisible = false;
        try
        {
            await _networkService.SendBagAsync(_selectedCardIndexes, product);
        }
        catch (Exception ex)
        {
            _bagPending = false;
            _bagPictures.Clear();
            SetBagControlsEnabled(true);
            ShowBagError($"Не удалось отправить мешок: {ex.Message}");
        }
    }

    private async void OnExchangeClicked(object sender, EventArgs e)
    {
        if (!ExchangeButton.IsEnabled) return;
        if (_selectedCardIndexes.Count == 0)
        {
            await DisplayAlertAsync("Обмен", "Выберите хотя бы одну карту.", "ОК");
            return;
        }
        await MarketAsync(_selectedCardIndexes.ToList());
    }

    private async void OnSkipMarketClicked(object sender, EventArgs e)
    {
        if (SkipMarketButton.IsEnabled) await MarketAsync(new List<int>());
    }

    private async Task MarketAsync(List<int> indexes)
    {
        // Новый ход откроет сервер. Пока ответ в пути, нельзя дважды обменять карты.
        MarketActions.IsEnabled = false;
        HandLayout.IsEnabled = false;
        try
        {
            await _networkService.SendMarketAsync(indexes);
        }
        catch (Exception ex)
        {
            MarketActions.IsEnabled = HandLayout.IsEnabled = true;
            await DisplayAlertAsync("Ошибка обмена", ex.Message, "ОК");
        }
    }

    private void OnToggleDiscard(object sender, EventArgs e)
    {
        DiscardLayout.IsVisible = !DiscardLayout.IsVisible;
        if (DiscardLayout.IsVisible) ShowDiscard();
    }

    private void ShowDiscard()
    {
        DiscardLayout.Children.Clear();
        foreach (var card in _discards)
            DiscardLayout.Children.Add(GoodsLine(card, true));
    }
}
