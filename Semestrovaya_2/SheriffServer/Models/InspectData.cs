namespace SheriffServer.Models;

public class InspectData
{
    // Без обязательного поля пропущенный индекс превратился бы в выбор игрока № 1.
    public required int PlayerIndex { get; init; }
}
