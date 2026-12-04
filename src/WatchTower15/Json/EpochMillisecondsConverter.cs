using System.Text.Json;
using System.Text.Json.Serialization;

namespace WatchTower15;

/// <summary>An instant (<c>x-wt15-instant</c>) read and written as epoch milliseconds, in UTC.</summary>
public sealed class EpochMillisecondsConverter : JsonConverter<DateTimeOffset>
{
    /// <inheritdoc/>
    public override DateTimeOffset Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType != JsonTokenType.Number)
        {
            throw new JsonException("An instant was expected as epoch milliseconds, a JSON number.");
        }

        if (reader.TryGetInt64(out var milliseconds))
        {
            return FromMilliseconds(milliseconds);
        }

        return FromMilliseconds((long)Math.Round(reader.GetDouble(), MidpointRounding.AwayFromZero));
    }

    /// <inheritdoc/>
    public override void Write(Utf8JsonWriter writer, DateTimeOffset value, JsonSerializerOptions options)
    {
        if (writer is null)
        {
            throw new ArgumentNullException(nameof(writer));
        }

        writer.WriteNumberValue(value.ToUnixTimeMilliseconds());
    }

    /// <summary>Epoch milliseconds as a UTC instant; one out of <see cref="DateTimeOffset"/>'s range is a <see cref="JsonException"/>.</summary>
    internal static DateTimeOffset FromMilliseconds(long milliseconds)
    {
        try
        {
            return DateTimeOffset.FromUnixTimeMilliseconds(milliseconds);
        }
        catch (ArgumentOutOfRangeException e)
        {
            throw new JsonException("An instant's epoch milliseconds are out of range.", e);
        }
    }
}
