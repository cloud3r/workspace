using SheriffOfNottingham.Models;

namespace SheriffOfNottingham;

public partial class MainPage
{
    private const string DealKey = "DealCards";
    private const string BagKey = "PackGoods";
    private int _dealtRound;
    private List<Card> _hand = new();
    private List<string> _bagPictures = new();

    // Каждая карта стартует чуть позже предыдущей. Координаты берём из текущей сетки,
    // чтобы раздача работала и в один ряд на компьютере, и в несколько рядов на телефоне.
    private void DealCards()
    {
        BagFlight.AbortAnimation(BagKey);
        var cards = HandLayout.Children.OfType<View>().ToArray();
        if (cards.Length == 0) return;

        void Draw(double time)
        {
            for (int i = 0; i < cards.Length; i++)
            {
                var card = cards[i];
                double progress = Math.Clamp((time - i * 0.085) / 0.55, 0, 1);
                double left = Math.Pow(1 - progress, 3);
                card.TranslationX = -(card.X + 26) * left;
                card.TranslationY = -(card.Y + 44) * left - 24 * Math.Sin(Math.PI * progress);
                card.Rotation = -12 * left;
                card.Scale = 1 - 0.36 * left;
                card.Opacity = Math.Min(1, progress * 4);
            }
        }

        Draw(0);
        new Animation(Draw).Commit(HandLayout, DealKey, length: 880,
            finished: (_, _) => Draw(1));
    }

    // Товары падают за край мешка, затем он слегка подпрыгивает от удара.
    // Анимация не меняет игровые данные и не задерживает получение следующего сообщения.
    private void PackGoods()
    {
        if (_bagPictures.Count == 0) return;
        BagFlight.AbortAnimation(BagKey);
        var goods = _bagPictures.Select(file => Icon(file, 38)).ToArray();
        foreach (var item in goods) FlyingGoods.Children.Add(item);
        BagFlight.IsVisible = true;
        void Draw(double time)
        {
            BagFlight.Opacity = Math.Clamp(Math.Min(time * 10, (1 - time) * 6), 0, 1);
            for (int i = 0; i < goods.Length; i++)
            {
                double t = Math.Clamp((time - 0.09 - i * 0.075) / 0.32, 0, 1);
                double offset = (i - (goods.Length - 1) / 2.0) * 42;
                goods[i].TranslationX = offset * (1 - t);
                goods[i].TranslationY = -61 + 70 * t * t;
                goods[i].Rotation = offset * (1 - t) / 2;
                goods[i].Scale = 1 - 0.55 * t;
            }
            double bounce = Math.Clamp((time - 0.4 - (goods.Length - 1) * 0.075) / 0.2, 0, 1);
            Satchel.TranslationY = 14 - 11 * Math.Sin(Math.PI * bounce);
            Satchel.Scale = 1 + 0.12 * Math.Sin(Math.PI * bounce);
        }

        Draw(0);
        new Animation(Draw).Commit(BagFlight, BagKey, length: 1350, finished: (_, _) =>
        {
            BagFlight.IsVisible = false;
            FlyingGoods.Children.Clear();
        });
    }

    private void ResetAnimations()
    {
        HandLayout.AbortAnimation(DealKey);
        BagFlight.AbortAnimation(BagKey);
        _bagPictures.Clear();
        _dealtRound = 0;
    }
}
