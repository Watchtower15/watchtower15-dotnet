using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;

namespace WatchTower15.Internal;

/// <summary>What the generated converters, models and model factory read and write through (D8): no reflection.</summary>
internal static class JsonSupport
{
    private static readonly IReadOnlyDictionary<string, JsonElement> NoProperties = new Dictionary<string, JsonElement>(0, StringComparer.Ordinal);

    /// <summary>An enum's value as its JSON text: a string as itself, a number its digits, a boolean <c>true</c> or <c>false</c>.</summary>
    internal static string ReadEnumText(ref Utf8JsonReader reader)
    {
        switch (reader.TokenType)
        {
            case JsonTokenType.String:
                return reader.GetString()!;
            case JsonTokenType.Number:
                return Encoding.UTF8.GetString(reader.HasValueSequence ? System.Buffers.BuffersExtensions.ToArray(reader.ValueSequence) : reader.ValueSpan.ToArray());
            case JsonTokenType.True:
                return "true";
            case JsonTokenType.False:
                return "false";
            default:
                throw new JsonException("An enum's value was expected as a JSON string, number or boolean, not " + reader.TokenType + ".");
        }
    }

    /// <summary>An element read as <typeparamref name="T"/> through the generated context.</summary>
    internal static T? Read<T>(JsonElement element, JsonTypeInfo<T> typeInfo) => element.Deserialize(typeInfo);

    /// <summary>An epoch-milliseconds element as a UTC instant.</summary>
    internal static DateTimeOffset ReadInstant(JsonElement element)
    {
        if (element.ValueKind != JsonValueKind.Number)
        {
            throw new JsonException("An instant was expected as epoch milliseconds, a JSON number.");
        }

        return EpochMillisecondsConverter.FromMilliseconds(
            element.TryGetInt64(out var milliseconds) ? milliseconds : (long)Math.Round(element.GetDouble(), MidpointRounding.AwayFromZero));
    }

    /// <summary>A string property's value (a union's <c>const</c> tag), null when absent or not a string.</summary>
    internal static string? Tag(JsonElement element, string name)
        => element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    /// <summary>Whether an object holds every one of the properties.</summary>
    internal static bool Has(JsonElement element, params string[] names)
    {
        if (element.ValueKind != JsonValueKind.Object)
        {
            return false;
        }

        foreach (var name in names)
        {
            if (!element.TryGetProperty(name, out _))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>A model's unknown fields, empty when none.</summary>
    internal static IReadOnlyDictionary<string, JsonElement> Properties(Dictionary<string, JsonElement>? store) => store ?? NoProperties;

    /// <summary>A copy of unknown fields given to the model factory.</summary>
    internal static Dictionary<string, JsonElement>? CopyProperties(IReadOnlyDictionary<string, JsonElement>? properties)
    {
        if (properties is null || properties.Count == 0)
        {
            return null;
        }

        var copy = new Dictionary<string, JsonElement>(properties.Count, StringComparer.Ordinal);
        foreach (var pair in properties)
        {
            copy[pair.Key] = pair.Value.ValueKind == JsonValueKind.Undefined ? Null() : pair.Value.Clone();
        }

        return copy;
    }

    /// <summary>A value written through the generated context, as an element.</summary>
    internal static JsonElement ToElement<T>(T value, JsonTypeInfo<T> typeInfo) => JsonSerializer.SerializeToElement(value, typeInfo);

    /// <summary>A text as an element.</summary>
    internal static JsonElement ToElement(string? value) => Write(w =>
    {
        if (value is null)
        {
            w.WriteNullValue();
        }
        else
        {
            w.WriteStringValue(value);
        }
    });

    /// <summary>An integer as an element.</summary>
    internal static JsonElement ToElement(long? value) => Write(w =>
    {
        if (value is { } v)
        {
            w.WriteNumberValue(v);
        }
        else
        {
            w.WriteNullValue();
        }
    });

    /// <summary>A number as an element.</summary>
    internal static JsonElement ToElement(double? value) => Write(w =>
    {
        if (value is { } v)
        {
            w.WriteNumberValue(v);
        }
        else
        {
            w.WriteNullValue();
        }
    });

    /// <summary>A boolean as an element.</summary>
    internal static JsonElement ToElement(bool? value) => Write(w =>
    {
        if (value is { } v)
        {
            w.WriteBooleanValue(v);
        }
        else
        {
            w.WriteNullValue();
        }
    });

    /// <summary>An instant as an epoch-milliseconds element.</summary>
    internal static JsonElement ToElement(DateTimeOffset? value) => Write(w =>
    {
        if (value is { } v)
        {
            w.WriteNumberValue(v.ToUnixTimeMilliseconds());
        }
        else
        {
            w.WriteNullValue();
        }
    });

    /// <summary>An element as itself.</summary>
    internal static JsonElement ToElement(JsonElement? value)
        => value is { } v && v.ValueKind != JsonValueKind.Undefined ? v.Clone() : Null();

    /// <summary>A JSON array of the elements.</summary>
    internal static JsonElement ArrayOf(params JsonElement[] items) => Write(w =>
    {
        w.WriteStartArray();
        foreach (var item in items)
        {
            if (item.ValueKind == JsonValueKind.Undefined)
            {
                w.WriteNullValue();
            }
            else
            {
                item.WriteTo(w);
            }
        }

        w.WriteEndArray();
    });

    private static JsonElement Null() => Write(w => w.WriteNullValue());

    private static JsonElement Write(Action<Utf8JsonWriter> write)
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream))
        {
            write(writer);
        }

        using var document = JsonDocument.Parse(stream.ToArray());
        return document.RootElement.Clone();
    }
}
