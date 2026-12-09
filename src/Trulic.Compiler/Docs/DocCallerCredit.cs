namespace Trulic.Compiler.Docs;

public sealed record DocCallerCredit(string Summary, IReadOnlyList<string> Quotes)
{
    public Trulic.Compiler.Analysis.FunctionObligations? Obligations { get; init; }

    internal static Dictionary<string, Trulic.Compiler.Analysis.FunctionObligations> ObligationsOf(
        Trulic.Compiler.Ast.ModuleDecl module, Trulic.Compiler.Analysis.ModuleAnalysis analysis,
        IReadOnlyDictionary<string, DocCallerCredit>? credit)
    {
        var obligations = Trulic.Compiler.Analysis.ContractValidator.ObligationsOf(module, analysis)
            .ToDictionary(o => o.Function, StringComparer.Ordinal);
        foreach (var function in obligations.Keys.ToList())
            if (credit is not null && credit.TryGetValue($"{module.Name}.{function}", out var measured)
                && measured.Obligations is { } observed)
                obligations[function] = observed;
        return obligations;
    }
}
