using System.Text.Json;

namespace WatchTower15.Internal;

/// <summary>The IR's <c>house</c> block (<see cref="House.HouseJson"/>), read once: the defaults and caps every SDK shares, so the runtime reads one table.</summary>
internal static class HouseData
{
    private static readonly Lazy<ClientDefaults> LazyClient = new(ReadClient);

    /// <summary>The client's defaults and bounds (SDK 02 D2).</summary>
    internal static ClientDefaults Client => LazyClient.Value;

    private static ClientDefaults ReadClient()
    {
        using var document = JsonDocument.Parse(House.HouseJson);
        var client = document.RootElement.GetProperty("client");
        var bounds = client.GetProperty("bounds");
        return new ClientDefaults(
            client.GetProperty("api_url").GetString()!,
            client.GetProperty("ingest_url").GetString()!,
            TimeSpan.FromSeconds(bounds.GetProperty("timeout_s").GetProperty("max").GetDouble()),
            bounds.GetProperty("max_retries").GetProperty("min").GetInt32(),
            bounds.GetProperty("max_retries").GetProperty("max").GetInt32());
    }

    /// <summary>The client's default URLs and the bounds of its options.</summary>
    internal sealed class ClientDefaults
    {
        internal ClientDefaults(string apiUrl, string ingestUrl, TimeSpan timeoutMax, int maxRetriesMin, int maxRetriesMax)
        {
            ApiUrl = apiUrl;
            IngestUrl = ingestUrl;
            TimeoutMax = timeoutMax;
            MaxRetriesMin = maxRetriesMin;
            MaxRetriesMax = maxRetriesMax;
        }

        internal string ApiUrl { get; }

        internal string IngestUrl { get; }

        internal TimeSpan TimeoutMax { get; }

        internal int MaxRetriesMin { get; }

        internal int MaxRetriesMax { get; }
    }
}
