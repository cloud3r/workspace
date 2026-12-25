namespace SheriffOfNottingham.Models;

// Карты остаются на сервере. Клиент передаёт только их позиции в руке и объявление торговца.
public class BagData
{
    public List<int> CardIndexes { get; init; } = new();
    public string AnnouncedProduct { get; init; } = "";

    // Блефовать можно о товаре, но количество всегда совпадает с числом выбранных карт.
    public int AnnouncedCount => CardIndexes.Count;
}
