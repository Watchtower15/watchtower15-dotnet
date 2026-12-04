using System.Text.Json;
using System.Text.Json.Serialization;

namespace WatchTower15;

/// <summary>An instant (<c>x-wt15-instant</c>) read and written as epoch milliseconds, in UTC.</summary>
public sealed class EpochMillisecondsConverter : JsonConverter<DateTimeOffset>
{
    /// <inheritdoc/>
    public override DateTimeOffset Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) => throw new NotImplementedException();

    /// <inheritdoc/>
    public override void Write(Utf8JsonWriter writer, DateTimeOffset value, JsonSerializerOptions options) => throw new NotImplementedException();
}
