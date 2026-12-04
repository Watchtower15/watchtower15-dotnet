using System.Text.Json;
using System.Text.Json.Serialization.Metadata;

namespace WatchTower15.Internal;

/// <summary>What the generated converters, models and model factory read and write through (D8): no reflection.</summary>
internal static class JsonSupport
{
    /// <summary>An enum's value as its JSON text: a string as itself, a number its digits, a boolean <c>true</c> or <c>false</c>.</summary>
    internal static string ReadEnumText(ref Utf8JsonReader reader) => throw new NotImplementedException();

    /// <summary>An element read as <typeparamref name="T"/> through the generated context.</summary>
    internal static T? Read<T>(JsonElement element, JsonTypeInfo<T> typeInfo) => throw new NotImplementedException();

    /// <summary>An epoch-milliseconds element as a UTC instant.</summary>
    internal static DateTimeOffset ReadInstant(JsonElement element) => throw new NotImplementedException();

    /// <summary>A string property's value (a union's <c>const</c> tag), null when absent or not a string.</summary>
    internal static string? Tag(JsonElement element, string name) => throw new NotImplementedException();

    /// <summary>Whether an object holds every one of the properties.</summary>
    internal static bool Has(JsonElement element, params string[] names) => throw new NotImplementedException();

    /// <summary>A model's unknown fields, empty when none.</summary>
    internal static IReadOnlyDictionary<string, JsonElement> Properties(Dictionary<string, JsonElement>? store) => throw new NotImplementedException();

    /// <summary>A copy of unknown fields given to the model factory.</summary>
    internal static Dictionary<string, JsonElement>? CopyProperties(IReadOnlyDictionary<string, JsonElement>? properties) => throw new NotImplementedException();

    /// <summary>A value written through the generated context, as an element.</summary>
    internal static JsonElement ToElement<T>(T value, JsonTypeInfo<T> typeInfo) => throw new NotImplementedException();

    /// <summary>A text as an element.</summary>
    internal static JsonElement ToElement(string? value) => throw new NotImplementedException();

    /// <summary>An integer as an element.</summary>
    internal static JsonElement ToElement(long? value) => throw new NotImplementedException();

    /// <summary>A number as an element.</summary>
    internal static JsonElement ToElement(double? value) => throw new NotImplementedException();

    /// <summary>A boolean as an element.</summary>
    internal static JsonElement ToElement(bool? value) => throw new NotImplementedException();

    /// <summary>An instant as an epoch-milliseconds element.</summary>
    internal static JsonElement ToElement(DateTimeOffset? value) => throw new NotImplementedException();

    /// <summary>An element as itself.</summary>
    internal static JsonElement ToElement(JsonElement? value) => throw new NotImplementedException();

    /// <summary>A JSON array of the elements.</summary>
    internal static JsonElement ArrayOf(params JsonElement[] items) => throw new NotImplementedException();
}
