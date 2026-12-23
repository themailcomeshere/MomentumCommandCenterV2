using Microsoft.Extensions.Configuration;
using MomentumCommandCenterV2.API.MarketData.AutoScan;
using Xunit;

namespace MomentumCommandCenterV2.Tests;

/// <summary>
/// CLASS: AutoScanLiveFeedTests
/// PURPOSE: The scanner's live requests stay on IEX unless the one feed setting says sip.
/// WHEN CALLED: By xUnit.
/// </summary>
public sealed class AutoScanLiveFeedTests
{
    /// <summary>PURPOSE: Only an explicit sip value selects SIP. WHEN CALLED: By xUnit.</summary>
    [Theory]
    [InlineData(null, "iex")]
    [InlineData("iex", "iex")]
    [InlineData("sipp", "iex")]
    [InlineData(" SIP ", "sip")]
    public async Task SnapshotAndBarRequests_UseTheConfiguredLiveFeed(string? setting, string expected)
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["MarketData:Alpaca:Feed"] = setting }).Build();
        var handler = new Recorder();
        var client = new AlpacaAutoScanClient(new HttpClient(handler) { BaseAddress = new Uri("https://example.test/") }, configuration);
        var log = new List<AutoScanSourceStatus>();
        var now = new DateTimeOffset(2026, 12, 23, 16, 0, 0, TimeSpan.Zero);

        await client.GetLatestTradesAsync(["AAA"], log, default);
        await client.GetFiveMinuteBarsAsync(["AAA"], now.AddDays(-1), now, log, default);
        await client.GetOneMinuteBarsAsync(["AAA"], now.AddHours(-1), now, log, default);

        Assert.Equal(expected, client.LiveFeed);
        Assert.Equal(3, handler.Urls.Count);
        Assert.All(handler.Urls, url => Assert.Contains("feed=" + expected, url));
        Assert.All(log, entry => Assert.Equal(expected, entry.Feed));
    }

    /// <summary>PURPOSE: Records request URLs and returns an empty payload. WHEN CALLED: By the test above.</summary>
    private sealed class Recorder : HttpMessageHandler
    {
        public List<string> Urls { get; } = [];

        /// <summary>PURPOSE: Fake transport. WHEN CALLED: Per request.</summary>
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Urls.Add(request.RequestUri!.ToString());
            return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK) { Content = new StringContent("{\"bars\":{}}") });
        }
    }
}
