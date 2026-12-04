using System.Text;
using System.Text.Json;
using WatchTower15.Ingest;
using WatchTower15.Tests.Support;
using Xunit;

namespace WatchTower15.Tests;

/// <summary>§9.4 I5's logs half and I7: the log publisher, the line's wire form, the UTF-8 cut and the surrogate rule (D16).</summary>
public class LogsIngestTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static JsonElement[] SentLines(RecordedRequest request)
        => JsonDocument.Parse(IngestTests.Gunzip(request.Body)).RootElement.GetProperty("lines").EnumerateArray().ToArray();

    [Fact]
    public async Task I5AnEmptyLogPushSendsNothing()
    {
        var (client, handler, _) = IngestTests.Client();
        var result = await client.Ingest.Logs.PushAsync(Array.Empty<LogLine>(), cancellationToken: Ct);
        Assert.Equal("logs", result.Kind);
        Assert.Equal(0, result.Chunks);
        Assert.Equal(0, result.Count);
        Assert.Empty(result.Rejected);
        Assert.Empty(handler.Requests);
    }

    [Fact]
    public async Task ALineIsSentInItsWireFormGzippedAndKeyedInChunksOfAThousand()
    {
        var (client, handler, _) = IngestTests.Client();
        var line = new LogLine
        {
            Message = "Order 1042 shipped – ok",
            LogLevel = IngestLogLevel.Warning,
            StreamName = "checkout",
            LogSource = "ls-1",
            RawLine = "raw",
            LoggedAt = new DateTimeOffset(2026, 12, 4, 13, 5, 9, 7, TimeSpan.FromHours(2)),
        };
        var result = await client.Ingest.Logs.PushAsync(new[] { line, new LogLine { Message = "untimed" } }, cancellationToken: Ct);
        var sent = Assert.Single(handler.Requests);
        Assert.Equal("https://ingest.example.test/api/log-sources/ingest", sent.Url.ToString());
        Assert.Equal("Bearer " + Keys.Logs(), sent.Header("Authorization"));
        Assert.Null(sent.Header("Content-Encoding"));
        Assert.Equal(0x1f, sent.Body[0]);
        Assert.Equal(
            "{\"lines\":[{\"log_level\":\"warning\",\"log_source\":\"ls-1\",\"logged_at\":\"2026-12-04T11:05:09.007Z\",\"message\":\"Order 1042 shipped – ok\","
            + "\"raw_line\":\"raw\",\"stream_name\":\"checkout\"},{\"message\":\"untimed\"}]}",
            Encoding.UTF8.GetString(IngestTests.Gunzip(sent.Body)));
        Assert.Matches("^wt15dotnet-[0-9a-f]{64}$", Assert.Single(result.IdempotencyKeys));
        Assert.Equal(2, result.Count);
        Assert.Equal("b-2", Assert.Single(result.BatchIds));
        Assert.Empty(result.Rejected);

        var many = await client.Ingest.Logs.PushAsync(Enumerable.Range(0, 2500).Select(i => new LogLine { Message = "line " + i }), cancellationToken: Ct);
        Assert.Equal(3, many.Chunks);
        Assert.Equal(3, many.IdempotencyKeys.Distinct().Count());
        Assert.Equal("1000,1000,500", string.Join(",", handler.Requests.Skip(1).Select(r => SentLines(r).Length)));

        // 200 lines of 60,000 bytes: cut by the 5,000,000-byte cap, 83 lines to a chunk.
        var big = await client.Ingest.Logs.PushAsync(Enumerable.Range(0, 200).Select(_ => new LogLine { Message = new string('m', 60_000) }), cancellationToken: Ct);
        Assert.Equal(200, big.Count);
        Assert.Equal(3, big.Chunks);
        Assert.Equal("83,83,34", string.Join(",", handler.Requests.Skip(handler.Requests.Count - 3).Select(r => SentLines(r).Length)));
    }

    [Fact]
    public async Task I7ABlankMessageIsRefusedTheTextIsCutOnACharacterBoundaryAndALoneSurrogateBecomesTheReplacementCharacter()
    {
        var (client, handler, _) = IngestTests.Client();
        foreach (var blank in new[] { "   ", string.Empty, null })
        {
            var e = await Assert.ThrowsAsync<InvalidPayloadException>(() => client.Ingest.Logs.PushAsync(
                new[] { new LogLine { Message = "fine" }, new LogLine { Message = blank } }, cancellationToken: Ct));
            Assert.Equal(1, e.Index);
            Assert.Contains("Line 1", e.Message, StringComparison.Ordinal);
        }

        var key = await Assert.ThrowsAsync<InvalidPayloadException>(() => client.Ingest.Logs.PushAsync(
            new[] { new LogLine { Message = "fine" } }, new RequestOptions { IdempotencyKey = "has space" }, Ct));
        Assert.Equal(-1, key.Index);
        Assert.Empty(handler.Requests);

        // 65,534 bytes, then a 4-byte character across the 65,536-byte cut, then more: the character is left out whole.
        var emoji = char.ConvertFromUtf32(0x1F600);
        var message = new string('a', 65_534) + emoji + new string('b', 4_462);
        Assert.Equal(70_000, Encoding.UTF8.GetByteCount(message));
        var raw = new string('é', 40_000);
        await client.Ingest.Logs.PushAsync(new[] { new LogLine { Message = message, RawLine = raw } }, cancellationToken: Ct);
        var cut = Assert.Single(SentLines(handler.Requests[^1]));
        Assert.Equal(new string('a', 65_534), cut.GetProperty("message").GetString());
        Assert.Equal(new string('é', 32_768), cut.GetProperty("raw_line").GetString());

        // A 4-byte character ending at the cut is kept whole.
        await client.Ingest.Logs.PushAsync(new[] { new LogLine { Message = new string('a', 65_532) + emoji + "z" } }, cancellationToken: Ct);
        Assert.Equal(new string('a', 65_532) + emoji, Assert.Single(SentLines(handler.Requests[^1])).GetProperty("message").GetString());

        await client.Ingest.Logs.PushAsync(
            new[] { new LogLine { Message = "a\uD800b\uDC00c" + emoji, StreamName = "s\uDBFF", RawLine = "\uDFFFr" } }, cancellationToken: Ct);
        var whole = Assert.Single(SentLines(handler.Requests[^1]));
        Assert.Equal("a�b�c" + emoji, whole.GetProperty("message").GetString());
        Assert.Equal("s�", whole.GetProperty("stream_name").GetString());
        Assert.Equal("�r", whole.GetProperty("raw_line").GetString());
    }

    [Fact]
    public async Task AFailingChunkThrowsWithThePartialResult()
    {
        var (client, handler, _) = IngestTests.Client((request, n) => n == 2 ? IngestTests.Failure(503, "{}") : IngestTests.Accepted(request));
        var e = await Assert.ThrowsAsync<ServiceUnavailableException>(() => client.Ingest.Logs.PushAsync(
            Enumerable.Range(0, 2500).Select(i => new LogLine { Message = "line " + i }), new RequestOptions { MaxRetries = 0 }, Ct));
        var partial = Assert.IsType<IngestResult>(e.PartialResult);
        Assert.Equal(2, partial.Chunks);
        Assert.Equal(2000, partial.Sent);
        Assert.Equal("ingest.logs.push", e.Operation);
        Assert.Equal(3, handler.Requests.Count);
    }
}
