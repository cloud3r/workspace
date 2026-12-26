using System.Text;
using System.Text.Json;

namespace Sheriff.Protocol;

// Код нужен программе, сообщение показываем игроку. Не возвращаем исходный JSON и личные данные.
public record ProtocolError(string Code, string Message, string? Command = null);

public sealed class ProtocolException : Exception
{
    public ProtocolError Error { get; }

    public ProtocolException(string code, string message, string? command = null) : base(message)
    {
        Error = new ProtocolError(code, message, command);
    }
}

public static class GameProtocol
{
    public const int MaxBytes = 16 * 1024;
    internal static readonly UTF8Encoding Utf8 = new(false, true);

    private static readonly JsonSerializerOptions Options = new()
    {
        RespectNullableAnnotations = true,
        RespectRequiredConstructorParameters = true
    };

    private static readonly JsonSerializerOptions CommandOptions = new(Options)
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    public static byte[] Encode(string json)
    {
        // Считаем байты до добавления LF. Одна отправка не может содержать несколько команд.
        if (json.Contains('\n') || json.Contains('\r'))
            throw new ProtocolException("InvalidMessage", "Сообщение должно занимать одну строку.");
        if (Utf8.GetByteCount(json) > MaxBytes) throw TooLarge();
        return Utf8.GetBytes(json + "\n");
    }

    internal static ProtocolException TooLarge() =>
        new("MessageTooLarge", $"Размер сообщения превышает {MaxBytes} байт.");

    public static (string Type, JsonElement Data) Parse(string json, bool fromServer)
    {
        JsonElement root;
        try
        {
            root = JsonElement.Parse(json, new JsonDocumentOptions
            {
                AllowDuplicateProperties = false,
                MaxDepth = 16
            });
        }
        catch (JsonException)
        {
            throw new ProtocolException("InvalidJson", "Некорректный JSON.");
        }

        // Направления отличаются регистром полей. Не подставляем значения по умолчанию.
        if (root.ValueKind != JsonValueKind.Object ||
            !root.TryGetProperty(fromServer ? "Type" : "type", out var name) ||
            name.ValueKind != JsonValueKind.String ||
            !root.TryGetProperty(fromServer ? "Data" : "data", out var data))
            throw new ProtocolException("InvalidMessage", "Проверьте тип и данные сообщения.");

        var type = Read<string>(name);
        if (string.IsNullOrWhiteSpace(type))
            throw new ProtocolException("InvalidMessage", "Не указан тип сообщения.");
        return (type, data);
    }

    public static T Read<T>(JsonElement data, string? command = null)
    {
        try
        {
            return data.Deserialize<T>(command == null ? Options : CommandOptions) ?? throw new JsonException();
        }
        catch (JsonException)
        {
            throw new ProtocolException("InvalidData", "Проверьте обязательные поля и типы данных.", command);
        }
    }
}

// Один экземпляр на соединение. Границы чтений TLS могут не совпадать с границами строк.
public sealed class MessageReader
{
    private readonly Stream _stream;
    private readonly byte[] _chunk = new byte[4096];
    private readonly byte[] _line = new byte[GameProtocol.MaxBytes];
    private int _position, _end;
    private bool _discard;

    public MessageReader(Stream stream) => _stream = stream;

    public async Task<string?> ReadAsync(CancellationToken token = default)
    {
        int length = 0;
        while (true)
        {
            if (_position == _end)
            {
                _position = 0;
                _end = await _stream.ReadAsync(_chunk.AsMemory(), token).ConfigureAwait(false);
                if (_end == 0) return null; // Незавершённая строка не является командой.
            }

            int lf = Array.IndexOf(_chunk, (byte)'\n', _position, _end - _position);
            int start = _position;
            int count = (lf < 0 ? _end : lf) - start;
            _position = lf < 0 ? _end : lf + 1;
            if (_discard)
            {
                if (lf >= 0) _discard = false;
                continue;
            }

            // Сообщаем о превышении сразу и пропускаем хвост до LF без роста буфера.
            if (length + count > _line.Length)
            {
                _discard = lf < 0;
                throw GameProtocol.TooLarge();
            }
            Buffer.BlockCopy(_chunk, start, _line, length, count);
            length += count;
            if (lf < 0) continue;

            try
            {
                return GameProtocol.Utf8.GetString(_line, 0, length);
            }
            catch (DecoderFallbackException)
            {
                throw new ProtocolException("InvalidEncoding", "Ожидается текст в кодировке UTF-8.");
            }
        }
    }
}
