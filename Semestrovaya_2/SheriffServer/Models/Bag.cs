namespace SheriffServer.Models;

public class Bag
{
    public List<Card> Cards { get; set; } = new();
    public int AnnouncedCount { get; set; }
    public string AnnouncedProduct {get; set;}
}