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
