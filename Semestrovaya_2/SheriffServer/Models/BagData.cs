namespace SheriffServer.Models;

public class BagData
{
    public required List<int> CardIndexes { get; init; }
    public required int AnnouncedCount { get; init; }
    public required string AnnouncedProduct { get; init; }
}
