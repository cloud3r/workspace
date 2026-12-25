namespace SheriffServer.Models;

public class CardDeck
{
    private Stack<Card> _cards = new();
    private List<Card> _discardPile = new();

    public CardDeck()
    {
        CreateCards();
        Shuffle();
    }

    // При прерывании партии возвращаем в колоду и карты, которые уже лежали в лавках.
    public void Reset()
    {
        _cards.Clear();
        _discardPile.Clear();
        CreateCards();
        Shuffle();
    }

    private void CreateCards()
    {
        for (int i = 0; i < 48; i++)
            _cards.Push(new Card("Яблоко", 2, 2, false));

        for (int i = 0; i < 36; i++)
            _cards.Push(new Card("Сыр", 3, 2, false));

        for (int i = 0; i < 36; i++)
            _cards.Push(new Card("Хлеб", 3, 2, false));

        for (int i = 0; i < 24; i++)
            _cards.Push(new Card("Курица", 4, 2, false));
        
        for (int i = 0; i < 22; i++)
            _cards.Push(new Card("Перец", 6, 4, true));

        for (int i = 0; i < 21; i++)
            _cards.Push(new Card("Медовуха", 7, 4, true));

        for (int i = 0; i < 12; i++)
            _cards.Push(new Card("Шёлк", 8, 4, true));

        for (int i = 0; i < 5; i++)
            _cards.Push(new Card("Арбалет", 9, 4, true));
    }

    private void Shuffle()
    {
        Random random = new Random();

        List<Card> shuffled = _cards
            .OrderBy(card => random.Next())
            .ToList();

        _cards = new Stack<Card>(shuffled);
    }

    private void ShuffleDiscardPile()
    {
        if (_discardPile.Count == 0)
            return;

        Random random = new Random();

        List<Card> shuffled = _discardPile
            .OrderBy(card => random.Next())
            .ToList();

        _cards = new Stack<Card>(shuffled);
        _discardPile.Clear();
    }

    public Card? DrawCard()
    {
        if (_cards.Count == 0)
            ShuffleDiscardPile();

        if (_cards.Count == 0)
            return null;

        return _cards.Pop();
    }

    public void AddToDiscard(List<Card> cards)
    {
        _discardPile.AddRange(cards);
    }
}