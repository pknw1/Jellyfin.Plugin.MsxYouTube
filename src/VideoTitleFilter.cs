namespace Jellyfin.Plugin.MsxYouTube;

/// <summary>
/// Binds the filter-related query parameters of a page:
/// inc / exc = the keyword lists currently applied (comma separated),
/// addinc / addexc = a keyword typed by the user to add to one of those lists.
/// </summary>
public class VideoFilterQuery
{
    public string? Inc { get; set; }

    public string? Exc { get; set; }

    public string? AddInc { get; set; }

    public string? AddExc { get; set; }

    public VideoTitleFilter ToFilter() => VideoTitleFilter.Parse(Inc, Exc, AddInc, AddExc);
}

/// <summary>
/// Keeps only videos whose title contains at least one "include" keyword (if any are set)
/// and none of the "exclude" keywords. Matching ignores upper/lower case.
/// The state travels in page URLs, so no server-side session is needed.
/// </summary>
public class VideoTitleFilter
{
    private VideoTitleFilter(List<string> includeKeywords, List<string> excludeKeywords)
    {
        IncludeKeywords = includeKeywords;
        ExcludeKeywords = excludeKeywords;
    }

    /// <summary>A filter that lets every video through.</summary>
    public static VideoTitleFilter None { get; } = new(new List<string>(), new List<string>());

    public IReadOnlyList<string> IncludeKeywords { get; }

    public IReadOnlyList<string> ExcludeKeywords { get; }

    public bool IsActive => IncludeKeywords.Count > 0 || ExcludeKeywords.Count > 0;

    /// <summary>Combines the keywords already applied with any newly typed ones.</summary>
    public static VideoTitleFilter Parse(string? include, string? exclude, string? addInclude, string? addExclude) =>
        new(
            SplitKeywords(include, addInclude),
            SplitKeywords(exclude, addExclude));

    /// <summary>True when the title passes both the include and the exclude lists.</summary>
    public bool Matches(string title)
    {
        var passesInclude = IncludeKeywords.Count == 0 ||
            IncludeKeywords.Any(keyword => title.Contains(keyword, StringComparison.OrdinalIgnoreCase));

        var hitsExclude = ExcludeKeywords.Any(keyword => title.Contains(keyword, StringComparison.OrdinalIgnoreCase));

        return passesInclude && !hitsExclude;
    }

    /// <summary>The filter as query parameters, so links to other pages keep it. Empty lists are skipped by BuildUrl.</summary>
    public (string Name, string? Value)[] ToQueryParameters() => new (string Name, string? Value)[]
    {
        ("inc", string.Join(",", IncludeKeywords)),
        ("exc", string.Join(",", ExcludeKeywords))
    };

    /// <summary>Short human-readable summary, e.g. "only: live, music | hide: shorts".</summary>
    public string Describe()
    {
        var parts = new List<string>();
        if (IncludeKeywords.Count > 0)
        {
            parts.Add("only: " + string.Join(", ", IncludeKeywords));
        }

        if (ExcludeKeywords.Count > 0)
        {
            parts.Add("hide: " + string.Join(", ", ExcludeKeywords));
        }

        return string.Join(" | ", parts);
    }

    /// <summary>Splits comma-separated text into trimmed, de-duplicated (case-insensitive) keywords.</summary>
    private static List<string> SplitKeywords(params string?[] sources) =>
        sources
            .Where(source => !string.IsNullOrWhiteSpace(source))
            .SelectMany(source => source!.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
}
