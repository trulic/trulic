using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;

namespace Trulic.Compiler.Analysis;

/// <summary>
/// Refuses a type alias chain that never ends (#968, TRULIC2127). The cycle is
/// found by <see cref="ModuleAnalysis.AliasCycleThrough"/>, the bound alias walk
/// every other alias consumer reads, and is reported once at each alias on it.
/// An alias named after a built-in type binds its base to itself; TRULIC2003
/// already refuses that name, so this rule stays silent on it.
/// </summary>
internal static class AliasCycleAnalyzer
{
    public static IEnumerable<Diagnostic> Analyze(ModuleDecl module, ModuleAnalysis analysis)
    {
        foreach (var alias in module.Declarations.OfType<TypeAliasDecl>())
        {
            if (SymbolTable.IsBuiltInTypeName(alias.Name, includeErrorTypes: true)
                || analysis.AliasCycleThrough(alias) is not { } cycle)
                continue;
            var path = string.Join(" → ", cycle.Select(hop => hop.Type.Name));
            yield return new Diagnostic(
                DiagnosticCodes.AliasCycle,
                $"Type alias '{alias.Name}' is part of an alias cycle: {path}. An alias " +
                "chain must end at a type that is not an alias. Change the base type of " +
                "one alias in the cycle.",
                DiagnosticSeverity.Error,
                alias.Location);
        }
    }
}
