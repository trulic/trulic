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
    /// <summary>The happy paths a row covers, capped at the requirement.</summary>
    public int HappyPathsMet => Math.Min(HappyPathRows, RequiredHappyPaths);

    /// <summary>The rejection kinds a row demonstrates.</summary>
    public int RejectionsDemonstrated => Rejections.Count - Missing.Count;

    /// <summary>Whether every obligation has a row.</summary>
    public bool IsMet => HappyPathsMet == RequiredHappyPaths && Missing.Count == 0;

    /// <summary>
    /// The one-line summary the docs and the CodeLens show:
    /// <c>Happy paths 1/1 · Rejections 2/3 (missing: TooManyItems)</c>. The
    /// rejection part is left out for a function that can produce none.
    /// </summary>
    public string Summary
    {
        get
        {
            var line = $"Happy paths {HappyPathsMet}/{RequiredHappyPaths}";
            if (Rejections.Count == 0) return line;
            line += $" · Rejections {RejectionsDemonstrated}/{Rejections.Count}";
            return Missing.Count == 0 ? line : line + $" (missing: {string.Join(", ", Missing)})";
        }
    }
}
