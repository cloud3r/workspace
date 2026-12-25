namespace SheriffServer.Models;

public class BagData
{
    public List<int> CardIndexes { get; set; } = new();
    public int AnnouncedCount { get; set; }
    public string AnnouncedProduct {get; set;}
}