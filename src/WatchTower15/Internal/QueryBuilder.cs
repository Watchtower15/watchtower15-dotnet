using System.Globalization;
using System.Text;

namespace WatchTower15.Internal;

/// <summary>
/// A query by PHP's rule (D9): keys sorted ordinal, unset and null left out, a list as <c>name[]=v</c> per item (a null item skipped), a bool as
/// <c>1</c> or <c>0</c>, an instant as epoch milliseconds, numbers invariant, names and values percent-encoded as <c>rawurlencode</c> does.
/// </summary>
internal sealed class QueryBuilder
{
    private readonly List<(string Name, string Pair)> _pairs = new();

    /// <summary>A text value (a string, a uuid, a date, an enum's text).</summary>
    internal void Add(string name, string? value)
    {
        if (value is not null)
        {
            _pairs.Add((name, Encode(name) + "=" + Encode(value)));
        }
    }

    /// <summary>An integer, as its digits.</summary>
    internal void Add(string name, long? value) => Add(name, value is { } v ? Text(v) : null);

    /// <summary>A number, round-trip and invariant.</summary>
    internal void Add(string name, double? value) => Add(name, value is { } v ? Text(v) : null);

    /// <summary>A boolean (a boolean-like flag among them), as <c>1</c> or <c>0</c>.</summary>
    internal void Add(string name, bool? value) => Add(name, value is { } v ? Text(v) : null);

    /// <summary>An instant, as epoch milliseconds.</summary>
    internal void Add(string name, DateTimeOffset? value) => Add(name, value is { } v ? Text(v) : null);

    /// <summary>A list of texts, <c>name[]=v</c> per item, a null item skipped.</summary>
    internal void AddList(string name, IEnumerable<string?>? values)
    {
        if (values is null)
        {
            return;
        }

        var key = Encode(name) + "[]=";
        foreach (var value in values)
        {
            if (value is not null)
            {
                _pairs.Add((name, key + Encode(value)));
            }
        }
    }

    /// <summary>A list of integers.</summary>
    internal void AddList(string name, IEnumerable<long>? values) => AddList(name, values?.Select(Text));

    /// <summary>A list of numbers.</summary>
    internal void AddList(string name, IEnumerable<double>? values) => AddList(name, values?.Select(Text));

    /// <summary>A list of booleans.</summary>
    internal void AddList(string name, IEnumerable<bool>? values) => AddList(name, values?.Select(Text));

    /// <summary>A list of instants.</summary>
    internal void AddList(string name, IEnumerable<DateTimeOffset>? values) => AddList(name, values?.Select(Text));

    /// <summary>A list of open enums, each by its text.</summary>
    internal void AddList<T>(string name, IEnumerable<T>? values)
        where T : struct, IEquatable<T> => AddList(name, values?.Select(v => (string?)v.ToString()));

    /// <summary>Drops every pair of <paramref name="name"/>, a list's items included: what a next page replaces.</summary>
    internal void Remove(string name) => _pairs.RemoveAll(p => string.Equals(p.Name, name, StringComparison.Ordinal));

    /// <summary>Sets <paramref name="name"/> to one value, in place of any it held.</summary>
    internal void Set(string name, string value)
    {
        Remove(name);
        Add(name, value);
    }

    /// <summary>Whether the query holds <paramref name="name"/>.</summary>
    internal bool Holds(string name) => _pairs.Exists(p => string.Equals(p.Name, name, StringComparison.Ordinal));

    /// <summary>The query, without its <c>?</c>: the pairs sorted by name (ordinal), a list's items in their order; empty when nothing is set.</summary>
    internal string Build()
        => string.Join("&", _pairs.Select((p, i) => (p, i)).OrderBy(x => x.p.Name, StringComparer.Ordinal).ThenBy(x => x.i).Select(x => x.p.Pair));

    /// <summary>
    /// <paramref name="text"/> percent-encoded as PHP's <c>rawurlencode</c> (RFC 3986): every UTF-8 byte outside <c>A-Za-z0-9-_.~</c> as <c>%XX</c>,
    /// upper case. The SDK's own encoder, so the two assets agree; paths use it too.
    /// </summary>
    internal static string Encode(string text)
    {
        var bytes = Encoding.UTF8.GetBytes(text);
        var builder = new StringBuilder(bytes.Length);
        foreach (var b in bytes)
        {
            if ((b >= 'A' && b <= 'Z') || (b >= 'a' && b <= 'z') || (b >= '0' && b <= '9') || b == '-' || b == '_' || b == '.' || b == '~')
            {
                builder.Append((char)b);
            }
            else
            {
                builder.Append('%').Append("0123456789ABCDEF"[b >> 4]).Append("0123456789ABCDEF"[b & 0xF]);
            }
        }

        return builder.ToString();
    }

    private static string Text(long value) => value.ToString(CultureInfo.InvariantCulture);

    private static string Text(double value) => value.ToString("R", CultureInfo.InvariantCulture);

    private static string Text(bool value) => value ? "1" : "0";

    private static string Text(DateTimeOffset value) => value.ToUnixTimeMilliseconds().ToString(CultureInfo.InvariantCulture);
}
