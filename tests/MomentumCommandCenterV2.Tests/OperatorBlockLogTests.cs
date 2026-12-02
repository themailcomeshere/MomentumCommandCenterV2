using Xunit;
using MomentumCommandCenterV2.API.BoringOvernight;

namespace MomentumCommandCenterV2.Tests;

/// <summary>
/// TYPE: OperatorBlockLogTests
/// PURPOSE: Verifies the append-only Top 4 block log: valid events round-trip, invalid input fails closed.
/// WHEN CALLED: By xUnit. Synthetic test data only.
/// </summary>
public sealed class OperatorBlockLogTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 2, 20, 0, 0, TimeSpan.Zero);

    /// <summary>A SET and a LIFT are stored in order with a normalised symbol and can be filtered by buy-session date.</summary>
    [Fact]
    public async Task SetAndLift_RoundTripAndFilterByDate()
    {
        var path = Path.Combine(Path.GetTempPath(), "opblocks-" + Guid.NewGuid().ToString("N") + ".jsonl");
        try
        {
            var store = new OperatorBlockLogStore(path);
            await store.AppendAsync(new(" nat ", "set", "operator_qualification", "operator_form", "2026-12-02", "overnight move 3%+, too hot"), Now, CancellationToken.None);
            await store.AppendAsync(new("NAT", "LIFT", "OPERATOR_QUALIFICATION", "OPERATOR_LIFT", "2026-12-02", ""), Now.AddMinutes(5), CancellationToken.None);
            await store.AppendAsync(new("HUM", "SET", "QUALIFICATION", "AUTO_READY_CHECK", "2026-12-03", "Price is not above the 20-day SMA."), Now, CancellationToken.None);

            var all = await store.GetAllAsync(null, CancellationToken.None);
            var day = await store.GetAllAsync("2026-12-02", CancellationToken.None);

            Assert.Equal(3, all.Count);
            Assert.Equal(new[] { "SET", "LIFT" }, day.Select(e => e.Action).ToArray());
            Assert.All(day, e => Assert.Equal("NAT", e.Symbol));
        }
        finally { if (File.Exists(path)) File.Delete(path); }
    }

    /// <summary>Bad symbol, action, kind, source, date or a SET without a reason is rejected and nothing is written; so is an over-long reason.</summary>
    [Theory]
    [InlineData("TOOLONGSYM", "SET", "CATALYST", "AUTO_READY_CHECK", "2026-12-02", "r")]
    [InlineData("NAT", "DELETE", "CATALYST", "AUTO_READY_CHECK", "2026-12-02", "r")]
    [InlineData("NAT", "SET", "OTHER", "AUTO_READY_CHECK", "2026-12-02", "r")]
    [InlineData("NAT", "SET", "CATALYST", "WEB", "2026-12-02", "r")]
    [InlineData("NAT", "SET", "CATALYST", "AUTO_READY_CHECK", "12/02/2026", "r")]
    [InlineData("NAT", "SET", "CATALYST", "AUTO_READY_CHECK", "2026-12-02", "")]
    public async Task InvalidInput_IsRejected(string symbol, string action, string kind, string source, string date, string reason)
    {
        var path = Path.Combine(Path.GetTempPath(), "opblocks-" + Guid.NewGuid().ToString("N") + ".jsonl");
        var store = new OperatorBlockLogStore(path);
        await Assert.ThrowsAsync<ArgumentException>(() => store.AppendAsync(new(symbol, action, kind, source, date, reason), Now, CancellationToken.None));
        await Assert.ThrowsAsync<ArgumentException>(() => store.AppendAsync(new("NAT", "SET", "CATALYST", "AUTO_READY_CHECK", "2026-12-02", new string('x', 601)), Now, CancellationToken.None));
        Assert.False(File.Exists(path));
    }
}
