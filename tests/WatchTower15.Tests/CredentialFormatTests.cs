using WatchTower15.Tests.Support;
using Xunit;

namespace WatchTower15.Tests;

/// <summary>§9.2 C3: PHP's C3-C5 credential cases (tests/Unit/Credentials/CredentialFormatTest.php).</summary>
public class CredentialFormatTests
{
    public static TheoryData<string> BadApiKeys()
    {
        var good = Keys.ApiKey();
        var flippedChecksum = good.ToCharArray();
        flippedChecksum[75] = flippedChecksum[75] == 'x' ? 'y' : 'x';
        var flippedHex = good.ToCharArray();
        flippedHex[10] = flippedHex[10] == 'a' ? 'b' : 'a';
        return new TheoryData<string>
        {
            string.Concat("wt15AK_", good.AsSpan(7)),
            good.Substring(0, 76),
            string.Concat(good, "a"),
            string.Concat(good.AsSpan(0, 7), good.Substring(7, 64).ToUpperInvariant(), good.AsSpan(71)),
            string.Concat(good.AsSpan(0, 72), "_", good.AsSpan(73)),
            new string(flippedChecksum),
            new string(flippedHex),
        };
    }

    [Fact]
    public void C3AValidApiKeyIsAccepted()
    {
        Assert.True(CredentialFormat.IsApiKey(Keys.ApiKey()));
        Assert.True(CredentialFormat.IsApiKey(Keys.ApiKey('0')));
        _ = new WatchTower15Client(Keys.ApiKey('0'));
    }

    [Fact]
    public void C3TheConformanceFixtureKeyIsAccepted()
    {
        // The key SDK 10's scenarios hold valid (CRED-03) and the two they hold broken (CRED-04).
        Assert.True(CredentialFormat.IsApiKey("wt15ak_77db32f1ae8bff905ba26bea5c6ea364db4b6972a77cd6acdb3a8517ae0982fe2do6eY"));
        Assert.False(CredentialFormat.IsApiKey("wt15ak_77db32f1ae8bff905ba26bea5c6ea364db4b6972a77cd6acdb3a8517ae0982fe2do6e0"));
        Assert.False(CredentialFormat.IsApiKey("wt15ak_77d032f1ae8bff905ba26bea5c6ea364db4b6972a77cd6acdb3a8517ae0982fe2do6eY"));
    }

    [Theory]
    [MemberData(nameof(BadApiKeys))]
    public void C3BadApiKeysAreRefusedAndMasked(string bad)
    {
        Assert.False(CredentialFormat.IsApiKey(bad));
        var e = Assert.Throws<ClientConfigurationException>(() => new WatchTower15Client(bad));
        Assert.DoesNotContain(bad.Substring(20, 40), e.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(bad, e.Message, StringComparison.Ordinal);
        Assert.Contains("`ApiKey`", e.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void C3TheMaskShowsThePrefixAndTheFourCharactersBeforeTheChecksum()
    {
        var key = Keys.ApiKey();
        Assert.Equal(string.Concat("wt15ak_…", key.AsSpan(67, 4)), CredentialFormat.Mask(key));
        Assert.Equal("wt15ms_…bbbb", CredentialFormat.Mask(Keys.Metrics()));
        Assert.Equal("…", CredentialFormat.Mask("no prefix at all"));
    }

    [Theory]
    [InlineData("wt15ms_", true, 64, false)]
    [InlineData("wt15ms_", false, 63, false)]
    [InlineData("wt15ms_", false, 65, false)]
    [InlineData("wt15ms_", false, 64, true)]
    [InlineData("", false, 64, false)]
    [InlineData("wt15ls_", true, 64, false)]
    [InlineData("wt15ls_", false, 63, false)]
    [InlineData("wt15ls_", false, 65, false)]
    [InlineData("wt15ls_", false, 64, true)]
    public void C3TokenShapes(string prefix, bool valid, int hexLength, bool upper)
    {
        var hex = string.Concat(Enumerable.Repeat("a1", 33)).Substring(0, hexLength);
        var value = string.Concat(prefix, upper ? hex.ToUpperInvariant() : hex);
        Assert.Equal(valid, prefix == "wt15ls_" ? CredentialFormat.IsLogsToken(value) : CredentialFormat.IsMetricsToken(value));
        if (prefix.Length == 0)
        {
            Assert.False(CredentialFormat.IsLogsToken(value));
        }
    }

    [Fact]
    public void C3SurroundingWhitespaceIsTrimmed()
    {
        var client = new WatchTower15Client(new WatchTower15ClientOptions
        {
            MetricsToken = " \t" + Keys.Metrics() + "\n",
            LogsToken = "\0" + Keys.Logs() + "\r\n\v",
        });
        Assert.Contains("MetricsToken = wt15ms_…bbbb", client.ToString(), StringComparison.Ordinal);
        Assert.Contains("LogsToken = wt15ls_…cccc", client.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void C3AMalformedTokenIsRefusedNamingItsSlot()
    {
        var e = Assert.Throws<ClientConfigurationException>(() => new WatchTower15Client(new WatchTower15ClientOptions { MetricsToken = "wt15ms_" + new string('a', 63) }));
        Assert.Contains("`MetricsToken`", e.Message, StringComparison.Ordinal);
        Assert.Contains("wt15ms_…", e.Message, StringComparison.Ordinal);
    }

    public static TheoryData<string, string, string, string, string> WrongSlots() => new()
    {
        { "ApiKey", Keys.Metrics(), "metric source token", "`MetricsToken`", "WT15_METRICS_TOKEN" },
        { "MetricsToken", Keys.Logs(), "log source token", "`LogsToken`", "WT15_LOGS_TOKEN" },
        { "LogsToken", Keys.ApiKey(), "API key", "`ApiKey`", "WT15_API_KEY" },
    };

    [Theory]
    [MemberData(nameof(WrongSlots))]
    public void C3ACredentialInTheWrongSlotIsNamed(string slot, string value, string what, string option, string variable)
    {
        var options = new WatchTower15ClientOptions();
        switch (slot)
        {
            case "ApiKey":
                options.ApiKey = value;
                break;
            case "MetricsToken":
                options.MetricsToken = value;
                break;
            default:
                options.LogsToken = value;
                break;
        }

        var e = Assert.Throws<ClientConfigurationException>(() => new WatchTower15Client(options));
        Assert.Contains(what, e.Message, StringComparison.Ordinal);
        Assert.Contains(option, e.Message, StringComparison.Ordinal);
        Assert.Contains(variable, e.Message, StringComparison.Ordinal);
        Assert.Contains("…", e.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(value, e.Message, StringComparison.Ordinal);
    }
}
