namespace SheriffOfNottingham.Models;

public class BagInfo
{
    public string Nickname { get; set; } = "";
    public int AnnouncedCount { get; set; }
    public string AnnouncedProduct { get; set; } = "";
    
    [System.Text.Json.Serialization.JsonRequired]
    public int PlayerIndex { get; set; }
}
