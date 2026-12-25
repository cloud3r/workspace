namespace SheriffOfNottingham.Models;

public class Market
{
    public List<Card> Goods { get; set; }

    public Market()
    {
        Goods = new List<Card>();
    }

    public void AddGoods(List<Card> cards)
    {
        Goods.AddRange(cards);
    }
}