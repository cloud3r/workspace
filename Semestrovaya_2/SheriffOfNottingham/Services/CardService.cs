using SheriffOfNottingham.Models;

namespace SheriffOfNottingham.Services;

public class CardService
{
    private Stack<Card> _deck = new();

    private void AddCards(string name, int value, int penalty,
        bool isContraband, int count)
    {
        for (int i = 0; i < count; i++)
        {
            _deck.Push(new Card(name, value, penalty, isContraband));
        }
    }
    
    public void ShuffleDeck()
    {
        Random random = new();

        List<Card> cards = _deck.OrderBy(card => random.Next()).ToList();

        _deck = new Stack<Card>(cards);
    }

    public void CreateDeck()
    {
        _deck.Clear();
        
        AddCards("Яблоки",2,2,false,48);
        AddCards("Сыр", 3, 2, false, 36);
        AddCards("Хлеб", 3, 2, false, 36);
        AddCards("Курица", 4, 2, false, 24);
        AddCards("Перец", 6, 4, true, 22);
        AddCards("Медовуха", 7, 4, true, 21);
        AddCards("Шёлк", 8, 4, true, 12);
        AddCards("Арбалеты", 9, 4, true, 10);

        ShuffleDeck();
    }
    
    public Card? DrawCard()
    {
        if (_deck.Count == 0)
            return null;

        return _deck.Pop();
    }
    
    public void AddToDiscard(Card card)
    {
        _deck.Push(card);
    }
}