namespace WatchTower15.Internal;

/// <summary>
/// The operation a request message is for (<c>public.servers.list</c>, <c>ingest.metrics.push</c>), carried on the message itself so a handler in the
/// SDK (the test fakes' <see cref="Testing.FakeTransport"/>) can answer by operation; nothing is sent for it.
/// </summary>
internal static class OperationTag
{
    private const string Key = "WatchTower15.Operation";

#if NET
    private static readonly HttpRequestOptionsKey<string> OptionKey = new(Key);
#endif

    internal static void Set(HttpRequestMessage message, string operation)
    {
#if NET
        message.Options.Set(OptionKey, operation);
#else
        message.Properties[Key] = operation;
#endif
    }

    internal static string? Get(HttpRequestMessage message)
    {
#if NET
        return message.Options.TryGetValue(OptionKey, out var operation) ? operation : null;
#else
        return message.Properties.TryGetValue(Key, out var operation) ? operation as string : null;
#endif
    }
}
