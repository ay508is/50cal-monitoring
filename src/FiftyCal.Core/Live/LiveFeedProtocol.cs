using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace FiftyCal.Core.Live;

/// <summary>
/// Протокол «агент → оверлей»: named pipe <see cref="PipeName"/>, только чтение для клиента,
/// одна строка UTF-8 JSON (<see cref="LiveSnapshot"/>) на тик, разделитель '\n'.
/// Агент пишет, только если есть подключённые клиенты, так что без оверлея накладных расходов нет.
/// </summary>
public static class LiveFeedProtocol
{
    public const string PipeName = "FiftyCal.Live";
    public const int Version = 1;

    public static byte[] Serialize(LiveSnapshot snapshot)
    {
        var json = JsonSerializer.SerializeToUtf8Bytes(snapshot, LiveJsonContext.Default.LiveSnapshot);
        var line = new byte[json.Length + 1];
        json.CopyTo(line, 0);
        line[^1] = (byte)'\n';
        return line;
    }

    /// <summary>Разбор одной строки; null для мусора и для снимков несовместимой (более новой) версии.</summary>
    public static LiveSnapshot? Parse(string line)
    {
        if (string.IsNullOrWhiteSpace(line)) return null;
        try
        {
            var s = JsonSerializer.Deserialize(line, LiveJsonContext.Default.LiveSnapshot);
            return s is not null && s.V <= Version ? s : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    internal static readonly Encoding Utf8 = new UTF8Encoding(false);
}

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    NumberHandling = JsonNumberHandling.AllowNamedFloatingPointLiterals)]
[JsonSerializable(typeof(LiveSnapshot))]
internal sealed partial class LiveJsonContext : JsonSerializerContext;
