namespace SheriffOfNottingham.Models;

public class CardDeck
{
    private List<Card> _cards = new();

    public CardDeck()
    {
        CreateCards();
        Shuffle();
    }

    private void CreateCards()
    {
        _cards.Add(new Card("Яблоки", 2, 2, false));
        _cards.Add(new Card("Сыр", 3, 2, false));
        _cards.Add(new Card("Хлеб", 3, 2, false));
        _cards.Add(new Card("Курица", 4, 2, false));

        _cards.Add(new Card("Перец", 6, 4, true));
        _cards.Add(new Card("Медовуха", 7, 4, true));
        _cards.Add(new Card("Шёлк", 8, 4, true));
        _cards.Add(new Card("Арбалет", 9, 4, true));
    }

    private void Shuffle()
    {
        Random random = new Random();

        _cards = _cards.OrderBy(card => random.Next()).ToList();
    }

    public Card? DrawCard()
    {
        if (_cards.Count == 0)
            return null;

        Card card = _cards[0];
        _cards.RemoveAt(0);

        return card;
    }
}