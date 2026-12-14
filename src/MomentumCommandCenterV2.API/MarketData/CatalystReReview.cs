namespace MomentumCommandCenterV2.API.MarketData;

/// <summary>
/// TYPE: CatalystReReviewStore
/// PURPOSE: Blind second labels for intra-rater agreement, kept in their own append-only file so they never change
/// READY, the validation metrics or the first labels.
/// WHEN CALLED: By the catalyst re-review endpoints.
/// </summary>
public sealed class CatalystReReviewStore(string? path = null)
{
    /// <summary>PURPOSE: The append-only file of second labels. WHEN CALLED: By the endpoints.</summary>
    public CatalystHumanReviewStore Store { get; } = new(path
        ?? Environment.GetEnvironmentVariable("MCC_CATALYST_REREVIEW_PATH")
        ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "MomentumCommandCenterV2", "catalyst-human-rereviews.jsonl"));
}

/// <summary>
/// TYPE: CatalystReReviewItem
/// PURPOSE: One article to label again. It deliberately carries no label, notes or triage prediction.
/// WHEN CALLED: Returned by <see cref="CatalystReReview.Queue"/>.
/// </summary>
public sealed record CatalystReReviewItem(
    string Symbol, string? ArticleId, string Headline, string Url, DateTimeOffset? PublishedAtUtc, string Source);

/// <summary>
/// TYPE: CatalystReviewAgreementResult
/// PURPOSE: How often the second label matched the first. Kappa is null when it cannot be computed.
/// WHEN CALLED: Returned by <see cref="CatalystReReview.Agreement"/>.
/// </summary>
public sealed record CatalystReviewAgreementResult(int Pairs, int Matches, decimal? PercentAgreement, decimal? CohensKappa, string Note);

/// <summary>
/// TYPE: CatalystReReview
/// PURPOSE: Pure rules for blind re-review: which articles to show again and how well the two labels agree.
/// WHEN CALLED: By the catalyst re-review endpoints and unit tests.
/// </summary>
public static class CatalystReReview
{
    /// <summary>PURPOSE: One article's identity. WHEN CALLED: To pair first and second labels.</summary>
    public static string Key(string symbol, string? articleId, string url) =>
        symbol.Trim().ToUpperInvariant() + "|" + (string.IsNullOrWhiteSpace(articleId) ? url.Trim() : articleId.Trim()).ToUpperInvariant();

    /// <summary>PURPOSE: The newest review per article that no other review supersedes. WHEN CALLED: By the queue and agreement.</summary>
    private static Dictionary<string, CatalystHumanReviewRecord> Active(IReadOnlyCollection<CatalystHumanReviewRecord> records)
    {
        var superseded = records.SelectMany(r => r.SupersedesReviewIds ?? Array.Empty<string>()).ToHashSet(StringComparer.Ordinal);
        return records.Where(r => !superseded.Contains(r.ReviewId))
            .GroupBy(r => Key(r.Symbol, r.ArticleId, r.Url))
            .ToDictionary(g => g.Key, g => g.OrderByDescending(r => r.ReviewedAtUtc).First());
    }

    /// <summary>
    /// PURPOSE: Articles first labelled at least <paramref name="minDays"/> days ago and not yet labelled again,
    /// in review-ID order (random IDs, so not the order they were first labelled).
    /// WHEN CALLED: By the queue endpoint.
    /// </summary>
    public static IReadOnlyList<CatalystReReviewItem> Queue(
        IReadOnlyCollection<CatalystHumanReviewRecord> first, IReadOnlyCollection<CatalystHumanReviewRecord> second,
        DateTimeOffset nowUtc, int count, int minDays)
    {
        var done = Active(second);
        return Active(first).Where(p => !done.ContainsKey(p.Key) && p.Value.ReviewedAtUtc <= nowUtc.AddDays(-minDays))
            .OrderBy(p => p.Value.ReviewId, StringComparer.Ordinal)
            .Take(count)
            .Select(p => new CatalystReReviewItem(p.Value.Symbol, p.Value.ArticleId, p.Value.Headline, p.Value.Url,
                p.Value.PublishedAtUtc, p.Value.Source))
            .ToList();
    }

    /// <summary>
    /// PURPOSE: Percent agreement and Cohen's kappa over articles with both labels.
    /// WHEN CALLED: By the agreement endpoint.
    /// </summary>
    public static CatalystReviewAgreementResult Agreement(
        IReadOnlyCollection<CatalystHumanReviewRecord> first, IReadOnlyCollection<CatalystHumanReviewRecord> second)
    {
        var a = Active(first);
        var pairs = Active(second).Where(p => a.ContainsKey(p.Key))
            .Select(p => (First: a[p.Key].Label, Second: p.Value.Label)).ToList();
        const string note = "Same reviewer, blind second label. Labels are compared exactly. This measures consistency, not correctness.";
        if (pairs.Count == 0) return new(0, 0, null, null, note);
        var matches = pairs.Count(p => p.First == p.Second);
        var observed = (decimal)matches / pairs.Count;
        var expected = pairs.Select(p => p.First).Concat(pairs.Select(p => p.Second)).Distinct()
            .Sum(label => (decimal)pairs.Count(p => p.First == label) / pairs.Count * pairs.Count(p => p.Second == label) / pairs.Count);
        decimal? kappa = pairs.Count < 2 || expected == 1m ? null : Math.Round((observed - expected) / (1m - expected), 3);
        return new(pairs.Count, matches, Math.Round(observed * 100m, 1), kappa, note);
    }
}
