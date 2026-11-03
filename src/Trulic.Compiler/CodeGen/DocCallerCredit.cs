namespace Trulic.Compiler.CodeGen;

/// <summary>
/// What a function's doc page shows of the rows of other functions that took
/// its outcomes (#1278 D): a row counts wherever it runs. <see cref="Summary"/>
/// is the evidence mix with that credit as a sub-count of by example
/// (<c>2 outcomes · 2 by example (1 through callers: Price "Price")</c>), and
/// each of <see cref="Quotes"/> one call such a row made, what it gave and
/// the row (<c>Clamp(3) → 3 (via Price "Price": (3) == 30)</c>). The build
/// renders them from its run; a page rendered without one shows neither.
/// </summary>
public sealed record DocCallerCredit(string Summary, IReadOnlyList<string> Quotes)
{
    /// <summary>The private rejection obligations measured from the same valid caller records.</summary>
    public Trulic.Compiler.Analysis.FunctionObligations? Obligations { get; init; }

    internal static Dictionary<string, Trulic.Compiler.Analysis.FunctionObligations> ObligationsOf(
        Trulic.Compiler.Ast.ModuleDecl module, IReadOnlyList<Trulic.Compiler.Ast.ModuleDecl> modules,
        IReadOnlyDictionary<string, DocCallerCredit>? credit)
    {
        var obligations = Trulic.Compiler.Analysis.ContractValidator.ObligationsOf(module, modules)
            .ToDictionary(o => o.Function, StringComparer.Ordinal);
        foreach (var function in obligations.Keys.ToList())
            if (credit is not null && credit.TryGetValue($"{module.Name}.{function}", out var measured)
                && measured.Obligations is { } observed)
                obligations[function] = observed;
        return obligations;
    }
}
