using System.Text.Json;
using MomentumCommandCenterV2.API.BoringOvernight;
using Xunit;

namespace MomentumCommandCenterV2.Tests;

/// <summary>
/// TYPE: StaleScanGuardTests
/// PURPOSE: Proves the stale-scan guard (operator "Yes, build it" 2026-12-16): a shadow-log entry whose symbols came from a
/// scan of another day is kept for audit but never counted, and an entry with no scan date is unknown, not stale.
/// WHEN CALLED: By xUnit.
/// </summary>
public sealed class StaleScanGuardTests
{
    private static ReadyShadowEntry Entry(string symbol, string buyDate, string? scanDate) =>
        new(Guid.NewGuid().ToString("N"), symbol, DateOnly.Parse(buyDate), DateOnly.Parse(buyDate).AddDays(1),
            DateTimeOffset.Parse(buyDate + "T20:10:00Z"), "NOT_READY", "shadow", null, 10m, null, [], "FINAL_HOUR", null, scanDate);

    /// <summary>PURPOSE: A night is TOP4 if any check came from the Top 4, else SHORTLIST, MANUAL, or UNTAGGED for older entries (wider shadow pool, 2026-12-16). WHEN CALLED: By xUnit.</summary>
    [Fact]
    public void PoolOfPrefersTop4ThenShortlistThenManualThenUntagged()
    {
        ReadyShadowEntry With(string? pool) => Entry("AAON", "2026-12-16", "2026-12-16") with { Pool = pool };
        Assert.Equal("TOP4", ReadyShadowSummary.PoolOf([With("SHORTLIST"), With("TOP4")]));
        Assert.Equal("SHORTLIST", ReadyShadowSummary.PoolOf([With(null), With("SHORTLIST")]));
        Assert.Equal("MANUAL", ReadyShadowSummary.PoolOf([With("MANUAL")]));
        Assert.Equal("UNTAGGED", ReadyShadowSummary.PoolOf([With(null)]));
    }

    /// <summary>PURPOSE: Stale means a known scan date that differs from the buy session; null is unknown. WHEN CALLED: By xUnit.</summary>
    [Fact]
    public void StaleOnlyWhenTheScanDateIsKnownAndDiffers()
    {
        Assert.False(Entry("AAON", "2026-12-16", null).IsStaleSource);
        Assert.False(Entry("AAON", "2026-12-16", "2026-12-16").IsStaleSource);
        Assert.True(Entry("AAON", "2026-12-16", "2026-12-15").IsStaleSource);
    }

    /// <summary>PURPOSE: The counted view drops stale-source entries, the full view keeps them, and session counts ignore them. WHEN CALLED: By xUnit.</summary>
    [Fact]
    public async Task CountedViewLeavesOutStaleEntriesButTheFileKeepsThem()
    {
        var folder = Directory.CreateTempSubdirectory("mcc-stale-").FullName;
        try
        {
            var path = Path.Combine(folder, "shadow.jsonl");
            var options = new JsonSerializerOptions(JsonSerializerDefaults.Web);
            File.WriteAllLines(path, new[]
            {
                Entry("AAON", "2026-12-15", "2026-12-15"),
                Entry("DPC", "2026-12-15", null),
                Entry("AAON", "2026-12-16", "2026-12-15"),
                Entry("ZTO", "2026-12-16", "2026-12-15"),
            }.Select(e => JsonSerializer.Serialize(e, options)));
            var store = new ReadyShadowLogStore(path);

            var all = await store.GetAllAsync(default);
            var counted = await store.GetCountedAsync(default);

            Assert.Equal(4, all.Count);
            Assert.Equal(2, counted.Count);
            Assert.Equal(2, ReadyShadowSummary.CountLoggedSessions(all));
            Assert.Equal(1, ReadyShadowSummary.CountLoggedSessions(counted));
        }
        finally { Directory.Delete(folder, true); }
    }
}
