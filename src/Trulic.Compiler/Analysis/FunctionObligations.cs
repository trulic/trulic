namespace Trulic.Compiler.Analysis;

public sealed record FunctionObligations(
    string Function,
    int HappyPathRows,
    int RequiredHappyPaths,
    IReadOnlyList<string> Rejections,
    IReadOnlyList<string> Missing)
{
    internal IReadOnlyDictionary<string, string>? MissingHelp { get; init; }

    public int HappyPathsMet => Math.Min(HappyPathRows, RequiredHappyPaths);

    public int RejectionsDemonstrated => Rejections.Count - Missing.Count;

    public bool IsMet => HappyPathsMet == RequiredHappyPaths && Missing.Count == 0;

    public string Summary => FormatSummary(HappyPathSummary);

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
