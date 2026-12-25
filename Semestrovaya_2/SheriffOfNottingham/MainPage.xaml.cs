using SheriffOfNottingham.Models;
using SheriffOfNottingham.Services;

namespace SheriffOfNottingham;

public partial class MainPage : ContentPage
{
    private NetworkService _networkService = new();
    private List<int> _selectedCardIndexes = new();

    public MainPage()
    {
        InitializeComponent();

        _networkService.ConnectionStatusChanged += status =>
        {
            MainThread.BeginInvokeOnMainThread(() =>
            {
                StatusLabel.Text = status;
            });
        };

        _networkService.PlayersReceived += players =>
        {
            MainThread.BeginInvokeOnMainThread(() =>
            {
                StatusLabel.Text = $"Получено игроков: {players.Count}";
                PlayersLayout.Children.Clear();

                foreach (var player in players)
                {
                    PlayersLayout.Children.Add(new Label
                    {
                        Text = player.Nickname,
                        FontSize = 18,
                        HorizontalOptions = LayoutOptions.Center
                    });
                }
            });
        };

        _networkService.GameStarted += () =>
        {
            MainThread.BeginInvokeOnMainThread(async () =>
            {
                ConnectionLayout.IsVisible = false;

                RoleLabel.Text = "Игра началась! Ожидание назначения роли...";

                await DisplayAlert(
                    "Игра началась!",
                    "Все четыре игрока подключились.",
                    "OK");
            });
        };

        _networkService.HandReceived += cards =>
        {
            MainThread.BeginInvokeOnMainThread(() =>
            {
                HandLayout.Children.Clear();
                _selectedCardIndexes.Clear();

                for (int i = 0; i < cards.Count; i++)
                {
                    int index = i;
                    Card card = cards[i];

                    CheckBox checkBox = new CheckBox();

                    checkBox.CheckedChanged += (_, e) =>
                    {
                        if (e.Value)
                        {
                            if (_selectedCardIndexes.Count < 5)
                                _selectedCardIndexes.Add(index);
                            else
                                checkBox.IsChecked = false;
                        }
                        else
                        {
                            _selectedCardIndexes.Remove(index);
                        }
                    };

                    Label label = new Label
                    {
                        Text = $"{card.Name} | Стоимость: {card.Value}",
                        VerticalOptions = LayoutOptions.Center
                    };

                    HorizontalStackLayout cardLayout = new HorizontalStackLayout
                    {
                        Children = { checkBox, label },
                        Spacing = 10
                    };

                    HandLayout.Children.Add(cardLayout);
                }
            });
        };

        _networkService.DiscardReceived += cards =>
        {
            MainThread.BeginInvokeOnMainThread(() =>
            {
                foreach (Card card in cards)
                {
                    DiscardLayout.Children.Add(new Label
                    {
                        Text = $"{card.Name} | Стоимость: {card.Value}",
                        FontSize = 14
                    });
                }
            });
        };

        _networkService.BagsReceived += bags =>
        {
            MainThread.BeginInvokeOnMainThread(() =>
            {
                BagsLayout.Children.Clear();
                InspectLayout.Children.Clear();

                foreach (var bag in bags)
                {
                    Button button = new Button
                    {
                        Text = $"Мешок игрока {bag.Nickname} | Количество: {bag.AnnouncedCount} | Название продукта: {bag.AnnouncedProduct}",
                        FontSize = 16
                    };

                    Button inspectButton = new Button
                    {
                        Text = "Check",
                        FontSize = 12
                    };

                    Button skipButton = new Button
                    {
                        Text = "Skip",
                        FontSize = 12
                    };

                    HorizontalStackLayout buttonsLayout = new HorizontalStackLayout();

                    buttonsLayout.Children.Add(button);
                    buttonsLayout.Children.Add(inspectButton);
                    buttonsLayout.Children.Add(skipButton);

                    inspectButton.Clicked += async (sender, e) =>
                    {
                        try
                        {
                            await _networkService.SendInspectAsync(bag.PlayerIndex);
                        }
                        catch (Exception ex)
                        {
                            await DisplayAlertAsync("Ошибка", ex.Message, "OK");
                        }
                    };

                    skipButton.Clicked += async (sender, e) =>
                    {
                        try
                        {
                            await _networkService.SendSkipInspectAsync(bag.PlayerIndex);
                        }
                        catch (Exception ex)
                        {
                            await DisplayAlertAsync("Ошибка", ex.Message, "OK");
                        }
                    };

                    BagsLayout.Children.Add(buttonsLayout);
                }
            });
        };

        _networkService.InspectResultReceived += cards =>
        {
            MainThread.BeginInvokeOnMainThread(() =>
            {
                InspectLayout.Children.Clear();

                foreach (var card in cards)
                {
                    InspectLayout.Children.Add(new Label
                    {
                        Text = $"{card.Name} | Стоимость: {card.Value}",
                        FontSize = 14
                    });
                }
            });
        };
    }

    private async void OnConnectClicked(object sender, EventArgs e)
    {
        string nickname = NicknameEntry.Text ?? "";
        string email = EmailEntry.Text ?? "";
        string ip = ServerIpEntry.Text ?? "";
        string portText = ServerPortEntry.Text ?? "";

        if (string.IsNullOrWhiteSpace(nickname) ||
            string.IsNullOrWhiteSpace(email))
        {
            await DisplayAlertAsync("Ошибка", "Введите никнейм и почту", "OK");
            return;
        }

        if (!int.TryParse(portText, out int port))
        {
            await DisplayAlertAsync("Ошибка", "Некорректный порт", "OK");
            return;
        }

        await _networkService.ConnectAsync(ip, port, nickname, email);
    }

    private async void OnExchangeClicked(object sender, EventArgs e)
    {
        if (_selectedCardIndexes.Count == 0)
        {
            await DisplayAlertAsync("Обмен", "Выберите хотя бы одну карту.", "ОК");
            return;
        }

        await _networkService.SendMarketAsync(_selectedCardIndexes);

        _selectedCardIndexes.Clear();
    }
}