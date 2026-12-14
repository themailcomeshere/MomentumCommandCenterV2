using MomentumCommandCenterV2.API.MarketData;
using Xunit;

namespace MomentumCommandCenterV2.Tests;

/// <summary>
/// TYPE: CatalystReReviewTests
/// PURPOSE: Blind re-review queue and agreement rules.
/// WHEN CALLED: By the test runner.
/// </summary>
public sealed class CatalystReReviewTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 14, 0, 0, 0, TimeSpan.Zero);

    /// <summary>PURPOSE: Builds a synthetic review. WHEN CALLED: By tests.</summary>
    private static CatalystHumanReviewRecord Review(string id, string article, string label, int daysAgo, params string[] supersedes) =>
        new(id, "TSTA", article, "Headline " + article, "https://example.test/" + article, null, "Test Wire", label,
            "RULES-1", null, Now.AddDays(-daysAgo), "MATERIAL", null, supersedes);

    /// <summary>PURPOSE: Only old-enough, not yet repeated articles are queued, without labels. WHEN CALLED: Test run.</summary>
    [Fact]
    public void Queue_SkipsRecentAndAlreadyRepeated()
    {
        var first = new[] { Review("a", "1", "NON_MATERIAL", 10), Review("b", "2", "MATERIAL_RISK", 2), Review("c", "3", "IRRELEVANT", 30) };
        var second = new[] { Review("z", "3", "IRRELEVANT", 1) };

        var item = Assert.Single(CatalystReReview.Queue(first, second, Now, 20, 7));

        Assert.Equal("1", item.ArticleId);
        Assert.DoesNotContain(typeof(CatalystReReviewItem).GetProperties(), p => p.Name is "Label" or "Notes" or "PredictedSeverity");
    }

    /// <summary>PURPOSE: Agreement uses the newest active first label and computes kappa. WHEN CALLED: Test run.</summary>
    [Fact]
    public void Agreement_ComparesActiveLabels()
    {
        var first = new[]
        {
            Review("a", "1", "MATERIAL_RISK", 20), Review("b", "1", "NON_MATERIAL", 10, "a"),
            Review("c", "2", "MATERIAL_RISK", 10)
        };
        var second = new[] { Review("x", "1", "NON_MATERIAL", 1), Review("y", "2", "MATERIAL_RISK", 1), Review("w", "9", "IRRELEVANT", 1) };

        var result = CatalystReReview.Agreement(first, second);

        Assert.Equal(2, result.Pairs);
        Assert.Equal(2, result.Matches);
        Assert.Equal(100m, result.PercentAgreement);
        Assert.Equal(1m, result.CohensKappa);
    }

    /// <summary>PURPOSE: No pairs gives no numbers rather than zero. WHEN CALLED: Test run.</summary>
    [Fact]
    public void Agreement_WithoutPairs_IsUnknown()
    {
        var result = CatalystReReview.Agreement(new[] { Review("a", "1", "NON_MATERIAL", 10) }, Array.Empty<CatalystHumanReviewRecord>());

        Assert.Null(result.PercentAgreement);
        Assert.Null(result.CohensKappa);
    }
}
