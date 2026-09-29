using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;

namespace Trulic.Compiler.Analysis;

/// <summary>
/// Refuses an alias chain that never ends, at each alias on the cycle, because
/// the emitters assume every chain ends (#968, TRULIC2127). An alias named after
/// a built-in type binds its base to itself and is left to TRULIC2003.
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
