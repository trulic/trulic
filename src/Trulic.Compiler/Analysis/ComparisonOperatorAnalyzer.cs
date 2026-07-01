using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;

namespace Trulic.Compiler.Analysis;

/// <summary>
/// Rejects ordering operators (<c>&lt;</c>, <c>&lt;=</c>, <c>&gt;</c>,
/// <c>&gt;=</c>) in <c>verify</c> / <c>conjecture</c> rows whose verified
/// function's success type has no defined ordering (#404).
///
/// <para>Today the only such type is <c>Bytes</c> (an opaque byte blob whose
/// only meaningful comparisons are structural <c>==</c>/<c>!=</c>) and aliases
/// over it. The manifest emitter can lower <c>==</c>/<c>!=</c> on Bytes
/// structurally but throws <see cref="System.InvalidOperationException"/> on an
/// ordering operator. This analyzer turns that hard codegen crash into a located
/// <c>TRULIC2055</c> diagnostic naming the type, operator, and source location,
/// in the spirit of the other "fail closed with a diagnostic, not a throw"
/// analyzers — leaving the emitter's <c>throw</c> as unreachable
/// defense-in-depth.</para>
/// </summary>
public static class ComparisonOperatorAnalyzer
{
    private static readonly HashSet<string> OrderingOperators =
        new(System.StringComparer.Ordinal) { "<", "<=", ">", ">=" };

    /// <summary>Base types that have no defined ordering — ordering operators
    /// against a verified result of one of these types are rejected.</summary>
    private static readonly HashSet<string> OrderlessBaseTypes =
        new(System.StringComparer.Ordinal) { "Bytes" };

    /// <summary>
    /// Analyze <paramref name="module"/>'s verify / conjecture rows, resolving
    /// each verified function's success type to its base through
    /// <paramref name="table"/> — the same symbol table the type checker and
    /// importer populate. Resolving through the table (rather than a bespoke
    /// module-name→alias map) means an imported alias over Bytes is recognised
    /// however it is referenced: bare (<c>Digest</c>), qualified by the import
    /// alias (<c>Shared.Digest</c> from <c>import … as Shared</c>), or as an
    /// alias-of-alias chain. The emitter's <c>BuildAliasBaseMap</c> resolves the
    /// same imported aliases, so a row that would crash the emitter is the same
    /// row this pass flags.
    /// </summary>
    public static IReadOnlyList<Diagnostic> Analyze(ModuleDecl module, SymbolTable table)
    {
        if (module is null) throw new System.ArgumentNullException(nameof(module));
        if (table is null) throw new System.ArgumentNullException(nameof(table));

        var diagnostics = new List<Diagnostic>();

        foreach (var fn in module.Declarations.OfType<FunctionDecl>())
        {
            var successBase = ResolveBase(ExternContracts.GetSuccessType(fn).Name, table);
            if (!OrderlessBaseTypes.Contains(successBase))
                continue;

            foreach (var block in fn.VerifyBlocks)
                CheckAssertions(block.Assertions, successBase, diagnostics);
            foreach (var block in fn.ConjectureBlocks)
                CheckAssertions(block.Assertions, successBase, diagnostics);
        }

        return diagnostics;
    }

    private static void CheckAssertions(
        IReadOnlyList<VerifyAssertion> assertions, string typeName, List<Diagnostic> diagnostics)
    {
        foreach (var assertion in assertions)
        {
            var op = assertion.Expected.ComparisonOp;
            if (!OrderingOperators.Contains(op))
                continue;

            diagnostics.Add(new Diagnostic(
                DiagnosticCodes.UnsupportedComparisonOperator,
                $"operator `{op}` is not defined on type `{typeName}` — it has no ordering, " +
                $"so only `==` and `!=` (structural comparison) are allowed in a verify or conjecture row",
                DiagnosticSeverity.Error,
                assertion.Location));
        }
    }

    /// <summary>
    /// Resolve a (possibly module-qualified) type name to its base type by
    /// walking alias declarations through <paramref name="table"/>, with a cycle
    /// guard. Each hop re-resolves the alias's declared base name in the same
    /// table, so a chain (<c>D2 → Shared.Digest → Bytes</c>) collapses to its
    /// root. A name that resolves to a non-alias (a built-in, shape, union, …)
    /// or that the table cannot resolve terminates the walk and is returned
    /// verbatim.
    /// </summary>
    private static string ResolveBase(string name, SymbolTable table)
    {
        var current = name;
        var seen = new HashSet<string>(System.StringComparer.Ordinal);
        while (seen.Add(current))
        {
            if (table.ResolveType(current)?.Declaration is TypeAliasDecl alias)
                current = alias.BaseType.Name;
            else
                break;
        }
        return current;
    }
}
