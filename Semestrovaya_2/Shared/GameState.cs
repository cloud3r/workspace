using System.Text.Json.Serialization;

namespace Sheriff.Protocol;

// Оба проекта используют один формат сообщения. В сети фазы передаются по имени.
[JsonConverter(typeof(JsonStringEnumConverter<GamePhase>))]
public enum GamePhase { Waiting, Market, Packing, Inspection }

// Здесь только открытые данные. Содержимое руки и мешка другим игрокам не передаём.
public record PlayerState(string Nickname, int Coins, bool IsSheriff,
    bool HasSubmittedBag, bool HasBeenInspected);

// Индексы соответствуют местам за столом, поэтому одинаковые никнеймы не путают игроков.
public record GameState(int Round, GamePhase Phase, int YourIndex, int? ActiveIndex,
    PlayerState[] Players);

// Итог считается один раз на сервере. Место за столом отличает даже игроков с одинаковыми именами.
public record Score(int PlayerIndex, string Nickname, int Coins, int GoodsValue,
    int LegalCount, int ContrabandCount, bool IsWinner)
{
    public int Total => Coins + GoodsValue;
}

public record GameResult(int YourIndex, Score[] Standings)
{
    // За восемь раундов каждый из четырёх игроков дважды становится шерифом.
    public const int RoundLimit = 8;
}
