using System.Text.Json;

namespace WatchTower15.Internal;

/// <summary>What every generated options class gives the runner (D9): its query pairs and its body, which never mix.</summary>
internal interface IOperationOptions
{
    /// <summary>Adds the operation's query parameters that are set and not null.</summary>
    /// <param name="query">The query being built.</param>
    void WriteQuery(QueryBuilder query);

    /// <summary>Writes the body's object: every required field, and each optional one that was set (null written as null).</summary>
    /// <param name="writer">The body's writer.</param>
    void WriteBody(Utf8JsonWriter writer);
}
