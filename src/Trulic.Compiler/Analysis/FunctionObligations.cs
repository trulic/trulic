namespace Trulic.Compiler.Analysis;

/// <summary>
/// One function's obligation map (#204): its happy-path rows of its own
/// against the rows it owes (one for a public function, #1278), and the rejection kinds it can produce against the
/// ones a verify row demonstrates. <see cref="ContractValidator.ObligationsOf"/>
/// counts it the way the obligation diagnostics judge it.
/// </summary>
/// <param name="Function">The function's name.</param>
/// <param name="HappyPathRows">Verify rows that expect a value.</param>
/// <param name="RequiredHappyPaths">The happy-path rows of its own the function owes.</param>
/// <param name="Rejections">The rejection variants the function can produce, in ordinal order.</param>
/// <param name="Missing">The variants of <paramref name="Rejections"/> no row demonstrates, in ordinal order.</param>
public sealed record FunctionObligations(
    string Function,
    int HappyPathRows,
    int RequiredHappyPaths,
    IReadOnlyList<string> Rejections,
    IReadOnlyList<string> Missing)
{
    internal IReadOnlyDictionary<string, string>? MissingHelp { get; init; }

    /// <summary>The happy paths a row covers, capped at the requirement.</summary>
    public int HappyPathsMet => Math.Min(HappyPathRows, RequiredHappyPaths);

    /// <summary>The rejection kinds a row demonstrates.</summary>
    public int RejectionsDemonstrated => Rejections.Count - Missing.Count;

    /// <summary>Whether every obligation has a row.</summary>
    public bool IsMet => HappyPathsMet == RequiredHappyPaths && Missing.Count == 0;

    /// <summary>The complete one-line count shown by the CodeLens.</summary>
    public string Summary => FormatSummary(HappyPathSummary);

    /// <summary>
    /// The documentation summary: satisfied happy-path counts are omitted.
    /// An empty summary has no presentation line; numeric data remains available.
    /// </summary>
    public string DocumentationSummary => FormatSummary(
        HappyPathsMet < RequiredHappyPaths ? HappyPathSummary : "");

    private string HappyPathSummary => $"Happy paths {HappyPathsMet}/{RequiredHappyPaths}";

    private string FormatSummary(string happyPaths)
    {
        if (Rejections.Count == 0) return happyPaths;
        var rejections = $"Rejections {RejectionsDemonstrated}/{Rejections.Count}";
        if (Missing.Count > 0)
            rejections += $" (missing: {string.Join(", ", Missing)})";
        return happyPaths.Length == 0 ? rejections : happyPaths + " · " + rejections;
    }
}
