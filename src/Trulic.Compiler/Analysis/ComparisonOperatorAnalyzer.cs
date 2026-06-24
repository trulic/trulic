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

    public static IReadOnlyList<Diagnostic> Analyze(ModuleDecl module) =>
        Analyze(module, [module]);

    /// <summary>
    /// Analyze <paramref name="module"/>'s verify / conjecture rows, resolving
    /// alias base types across <paramref name="allModules"/> so an alias over
    /// Bytes declared in another module (<c>type Digest: Bytes</c>) is still
    /// recognised as orderless.
    /// </summary>
    public static IReadOnlyList<Diagnostic> Analyze(ModuleDecl module, IReadOnlyList<ModuleDecl> allModules)
    {
        if (module is null) throw new System.ArgumentNullException(nameof(module));
        if (allModules is null) throw new System.ArgumentNullException(nameof(allModules));

        // Resolve every visible alias name to its base type, following
        // alias-of-alias chains with a cycle guard. Last-wins on duplicate keys
        // (duplicates are reported as TRULIC2003 elsewhere; this analyzer must
        // not crash on them).
        var direct = new Dictionary<string, string>(System.StringComparer.Ordinal);
        foreach (var m in allModules)
            foreach (var a in m.Declarations.OfType<TypeAliasDecl>())
                direct[a.Name] = a.BaseType.Name;

        var diagnostics = new List<Diagnostic>();

        foreach (var fn in module.Declarations.OfType<FunctionDecl>())
        {
            var successBase = ResolveBase(ExternContracts.GetSuccessType(fn).Name, direct);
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

    private static string ResolveBase(string name, Dictionary<string, string> aliasBase)
    {
        var current = name;
        var seen = new HashSet<string>(System.StringComparer.Ordinal);
        while (aliasBase.TryGetValue(current, out var next) && seen.Add(current))
            current = next;
        return current;
    }
}
