namespace WatchTower15.Internal;

/// <summary>
/// A query by PHP's rule (D9): keys sorted ordinal, unset and null left out, a list as <c>name[]=v</c> per item (a null item skipped), a bool as
/// <c>1</c> or <c>0</c>, an instant as epoch milliseconds, numbers invariant, names and values percent-encoded as <c>rawurlencode</c> does.
/// </summary>
internal sealed class QueryBuilder
{
    /// <summary>A text value (a string, a uuid, a date, an enum's text).</summary>
    internal void Add(string name, string? value) => throw new NotImplementedException();

    /// <summary>An integer, as its digits.</summary>
    internal void Add(string name, long? value) => throw new NotImplementedException();

    /// <summary>A number, round-trip and invariant.</summary>
    internal void Add(string name, double? value) => throw new NotImplementedException();

    /// <summary>A boolean (a boolean-like flag among them), as <c>1</c> or <c>0</c>.</summary>
    internal void Add(string name, bool? value) => throw new NotImplementedException();

    /// <summary>An instant, as epoch milliseconds.</summary>
    internal void Add(string name, DateTimeOffset? value) => throw new NotImplementedException();

    /// <summary>A list of texts, <c>name[]=v</c> per item, a null item skipped.</summary>
    internal void AddList(string name, IEnumerable<string?>? values) => throw new NotImplementedException();

    /// <summary>A list of integers.</summary>
    internal void AddList(string name, IEnumerable<long>? values) => throw new NotImplementedException();

    /// <summary>A list of numbers.</summary>
    internal void AddList(string name, IEnumerable<double>? values) => throw new NotImplementedException();

    /// <summary>A list of booleans.</summary>
    internal void AddList(string name, IEnumerable<bool>? values) => throw new NotImplementedException();

    /// <summary>A list of instants.</summary>
    internal void AddList(string name, IEnumerable<DateTimeOffset>? values) => throw new NotImplementedException();

    /// <summary>A list of open enums, each by its text.</summary>
    internal void AddList<T>(string name, IEnumerable<T>? values)
        where T : struct, IEquatable<T> => throw new NotImplementedException();
}
