using Microsoft.Maui.Controls.Shapes;
using SheriffOfNottingham.Models;

namespace SheriffOfNottingham;

public partial class MainPage
{
    private static Label Line(string text, double size, string color, bool bold = false) => new()
    {
        Text = text, FontSize = size, TextColor = Color.FromArgb(color),
        FontFamily = bold ? "OpenSansSemibold" : "OpenSansRegular", VerticalOptions = LayoutOptions.Center
    };

    private static Image Icon(string file, double size) => new()
    {
        Source = file, WidthRequest = size, HeightRequest = size, Aspect = Aspect.AspectFit
    };

    private static Border Panel(View content, string fill, string outline) => new()
    {
        BackgroundColor = Color.FromArgb(fill), Stroke = new SolidColorBrush(Color.FromArgb(outline)),
        StrokeShape = new RoundRectangle { CornerRadius = 11 }, Padding = 11, Content = content
    };

    private static string Picture(Card card) => card.Name switch
    {
        "Яблоко" => "apple.png", "Хлеб" => "bread.png", "Курица" => "chicken.png",
        "Сыр" => "cheese.png", "Медовуха" => "mead.png", "Перец" => "pepper.png",
        "Шёлк" => "silk.png", "Арбалет" => "crossbow.png", _ => "satchel.png"
    };

    private static Grid Row() => new()
    {
        ColumnDefinitions = { new ColumnDefinition(GridLength.Auto), new ColumnDefinition(GridLength.Star),
            new ColumnDefinition(GridLength.Auto) }, ColumnSpacing = 8
    };

    private static View Seat(int index, string name, bool mine, bool empty, int? coins = null,
        string status = "", bool active = false)
    {
        bool dark = coins.HasValue;
        string ink = dark ? "#FFF5D8" : empty ? "#6B736B" : "#16373A";
        var row = Row();
        row.Add(Line($"{index + 1}", 15, dark ? "#EFC176" : "#805422", true));
        var details = new VerticalStackLayout { Spacing = 2, VerticalOptions = LayoutOptions.Center };
        details.Children.Add(Line(name + (mine ? " (вы)" : ""), 15, ink, true));
        row.Add(details, 1);
        if (dark)
        {
            details.Children.Add(Line(status, 12, active ? "#FFE19C" : "#BED6CA"));
            var balance = new HorizontalStackLayout { Spacing = 4, VerticalOptions = LayoutOptions.Center };
            balance.Children.Add(Icon("coin.png", 17));
            balance.Children.Add(Line(coins.ToString()!, 15, ink, true));
            row.Add(balance, 2);
        }
        return Panel(row, dark ? active ? "#235651" : "#102F34" : "#F4ECD9",
            active || (!dark && mine) ? "#D3A14B" : dark ? "#315054" : "#DFD4BC");
    }

    private static View GoodsLine(Card card, bool dark)
    {
        var row = Row();
        row.Add(Icon(Picture(card), 30));
        row.Add(Line(card.Name, 14, dark ? "#FFF6E2" : "#153B40"), 1);
        row.Add(Line($"{card.Value} мон.", 13, dark ? "#FBD597" : "#6C4720", true), 2);
        return row;
    }

    private void ArrangeCards()
    {
        // Меняем только координаты. Повторная сборка карт сбросила бы выбор пользователя.
        var count = HandLayout.Children.Count;
        int columns = Width < 320 ? 1 : Width < 500 ? 2 : Width >= 1150 ? 6 : 3;
        HandLayout.ColumnDefinitions.Clear();
        HandLayout.RowDefinitions.Clear();
        for (int i = 0; i < columns; i++)
            HandLayout.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Star));
        for (int i = 0; i < count; i++)
        {
            if (i % columns == 0) HandLayout.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
            var view = (View)HandLayout.Children[i];
            Grid.SetColumn(view, i % columns);
            Grid.SetRow(view, i / columns);
        }
    }

    private void ShowHand(List<Card> cards)
    {
        // Обмен может прийти до конца раздачи. Отменяем движение прежней руки.
        HandLayout.AbortAnimation(DealKey);
        _hand = cards;
        HandLayout.Children.Clear();
        _selectedCardIndexes.Clear();
        UpdateBagCount();
        for (int i = 0; i < cards.Count; i++)
            HandLayout.Children.Add(GoodsCard(cards[i], i));
        ArrangeCards();
    }

    private Border GoodsCard(Card card, int index)
    {
        const string legal = "#EEF2DA", contraband = "#FAE1D5";
        string paper = card.IsContraband ? contraband : legal;
        string accent = card.IsContraband ? "#922F27" : "#2C5B40";
        var face = new VerticalStackLayout { Spacing = 3 };
        var top = new Grid { ColumnDefinitions = { new ColumnDefinition(GridLength.Star), new ColumnDefinition(GridLength.Auto) } };
        var price = new HorizontalStackLayout { Spacing = 3 };
        price.Children.Add(Icon("coin.png", 18));
        price.Children.Add(Line(card.Value.ToString(), 16, "#714721", true));
        top.Add(price);
        var check = new CheckBox { Color = Color.FromArgb("#116558"), MinimumWidthRequest = 30,
            MinimumHeightRequest = 32, WidthRequest = 38, HeightRequest = 32 };
        SemanticProperties.SetDescription(check, $"{card.Name}, цена {card.Value}, штраф {card.Penalty}");
        top.Add(check, 1);
        face.Children.Add(top);
        var body = new VerticalStackLayout { Spacing = 3 };
        body.Children.Add(Icon(Picture(card), 64));
        foreach (var label in new[] { Line(card.Name, 15, "#263831", true),
                     Line(card.IsContraband ? "Контрабанда" : "Легальный", 12, accent),
                     Line($"Штраф {card.Penalty}", 12, "#545B4E") })
        {
            label.HorizontalTextAlignment = TextAlignment.Center;
            body.Children.Add(label);
        }
        var frame = Panel(face, paper, "#D5C7A7");
        frame.Padding = new Thickness(6, 3, 6, 10);
        frame.StrokeThickness = 2;
        // Галочка поддерживает клавиатуру. Нажатие на рисунок или подпись делает тот же выбор.
        var tap = new TapGestureRecognizer();
        tap.Tapped += (_, _) => { if (HandLayout.IsEnabled) check.IsChecked = !check.IsChecked; };
        body.GestureRecognizers.Add(tap);
        face.Children.Add(body);
        check.CheckedChanged += (_, e) =>
        {
            if (e.Value && _selectedCardIndexes.Count >= 5)
            {
                check.IsChecked = false;
                return;
            }
            if (e.Value) _selectedCardIndexes.Add(index);
            else _selectedCardIndexes.Remove(index);
            frame.BackgroundColor = Color.FromArgb(e.Value ? "#FFE59D" : paper);
            frame.Stroke = new SolidColorBrush(Color.FromArgb(e.Value ? "#BC741F" : "#D5C7A7"));
            UpdateBagCount();
        };
        return frame;
    }

    private void ShowBags(List<BagInfo> bags)
    {
        BagsLayout.Children.Clear();
        InspectionResult.IsVisible = false;
        foreach (var bag in bags)
        {
            var stack = new VerticalStackLayout { Spacing = 7 };
            var info = Row();
            info.Add(Icon("satchel.png", 34));
            info.Add(Line($"{bag.Nickname}  ·  {bag.AnnouncedProduct} × {bag.AnnouncedCount}", 15, "#16373A", true), 1);
            stack.Children.Add(info);
            var actions = new Grid { ColumnDefinitions = { new ColumnDefinition(), new ColumnDefinition() }, ColumnSpacing = 8 };
            var inspect = new Button { Text = "Проверить", Style = (Style)Resources["Action"] };
            var skip = new Button { Text = "Пропустить", Style = (Style)Resources["Quiet"] };
            actions.Add(inspect);
            actions.Add(skip, 1);
            stack.Children.Add(actions);
            var panel = Panel(stack, "#F4EDDA", "#D9C9A6");
            panel.IsEnabled = false;
            _bagRows[bag.PlayerIndex] = panel;
            inspect.Clicked += async (_, _) => await DecideAsync(panel, bag.PlayerIndex, true);
            skip.Clicked += async (_, _) => await DecideAsync(panel, bag.PlayerIndex, false);
            BagsLayout.Children.Add(panel);
        }
    }

    private async Task DecideAsync(Border panel, int index, bool inspect)
    {
        panel.IsEnabled = false;
        try
        {
            if (inspect) await _networkService.SendInspectAsync(index);
            else await _networkService.SendSkipInspectAsync(index);
        }
        catch (Exception ex)
        {
            panel.IsEnabled = true;
            await DisplayAlertAsync("Ошибка проверки", ex.Message, "ОК");
        }
    }
}
