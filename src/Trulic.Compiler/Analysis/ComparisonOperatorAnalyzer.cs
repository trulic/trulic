using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;

namespace Trulic.Compiler.Analysis;

/// <summary>
/// Rejects an ordering operator (<c>&lt;</c>, <c>&lt;=</c>, <c>&gt;</c>,
/// <c>&gt;=</c>) in a <c>verify</c> / <c>proof</c> / <c>conjecture</c> ROW whose
/// verified function's success type carries no ordering (#404).
///
/// <para>A row states its operator in <see cref="VerifyExpectation.ComparisonOp"/>
/// rather than in a <see cref="BinaryExpr"/>, so this rule — not
/// <see cref="ScalarArithmeticAnalyzer"/> — is the one that reads it. The two
/// answer the SAME question about the same operand type and read the SAME table
/// (<see cref="Binding.ExpressionTypes.ClassifyScalarArithmetic"/>), so a
/// program cannot be an error written as a <c>where</c> clause and legal written
/// as a row (#908).</para>
///
/// <para>The manifest emitter can lower <c>==</c>/<c>!=</c> on a
/// <c>Bytes</c> structurally but throws
/// <see cref="System.InvalidOperationException"/> on an ordering operator. This
/// analyzer turns that hard codegen crash into a located <c>TRULIC2055</c>
/// diagnostic naming the type, operator, and source location, in the spirit of
/// the other "fail closed with a diagnostic, not a throw" analyzers — leaving
/// the emitter's <c>throw</c> as unreachable defense-in-depth.</para>
/// </summary>
public static class ComparisonOperatorAnalyzer
{
    private static readonly HashSet<string> OrderingOperators =
        new(System.StringComparer.Ordinal) { "<", "<=", ">", ">=" };

    /// <summary>
    /// Analyze <paramref name="module"/>'s verify / proof / conjecture rows,
    /// resolving each verified function's success type to its base through
    /// <paramref name="table"/> — the same symbol table the type checker and
    /// importer populate. Resolving through the table (rather than a bespoke
    /// module-name→alias map) means an imported alias over an orderless type is
    /// recognised however it is referenced: bare (<c>Digest</c>), qualified by
    /// the import alias (<c>Shared.Digest</c> from <c>import … as Shared</c>),
    /// or as an alias-of-alias chain. The emitter's <c>BuildAliasBaseMap</c>
    /// resolves the same imported aliases, so a row that would crash the emitter
    /// is the same row this pass flags.
    /// </summary>
    public static IReadOnlyList<Diagnostic> Analyze(
        ModuleDecl module, SymbolTable table, IReadOnlyList<ModuleDecl> allModules)
    {
        if (module is null) throw new System.ArgumentNullException(nameof(module));
        if (table is null) throw new System.ArgumentNullException(nameof(table));
        if (allModules is null) throw new System.ArgumentNullException(nameof(allModules));

        var diagnostics = new List<Diagnostic>();
        var analysis = ModuleAnalysis.Build(module, allModules);

        foreach (var fn in module.Declarations.OfType<FunctionDecl>())
        {
            var successBase = ResolveBase(ExternContracts.GetSuccessType(fn).Name, table);

            foreach (var block in fn.VerifyBlocks)
                CheckAssertions(block.Assertions, successBase, analysis, diagnostics);
            foreach (var block in fn.ProofBlocks)
                CheckAssertions(block.Assertions, successBase, analysis, diagnostics);
            foreach (var block in fn.ConjectureBlocks)
                CheckAssertions(block.Assertions, successBase, analysis, diagnostics);
        }

        return diagnostics;
    }

    /// <summary>
    /// Whether the language leaves this operand pair unordered.
    /// <para>
    /// The question goes to the tables that own it, and there are TWO. A
    /// hard-coded orderless set held one name, <c>Bytes</c>, so a
    /// <c>Boolean</c> and a <c>Uuid</c> row went unread — the same defect the
    /// proof tier's ordering guard carried (#908). Asking only the scalar table
    /// left the sibling half of it: that table DECLINES every temporal name so
    /// one fault keeps one cause, and a <c>CalendarDuration</c> carries no
    /// operator at all, a month being no count of ticks (#798).
    /// </para>
    /// <para>
    /// The temporal table answers first, because it is the one that claims a
    /// temporal name. Where neither table governs the name — a shape, a list, a
    /// type parameter — both decline and this rule stays silent, so the proof
    /// tier's refusal is the only report, which is what §6.9.2 says.
    /// </para>
    /// </summary>
    private static bool CarriesNoOrdering(string op, string left, string right)
    {
        var temporal = Binding.ExpressionTypes.ClassifyTemporalArithmetic(op, left, right);
        return temporal.IsTemporal
            ? temporal.Result is null
            : Binding.ExpressionTypes.ClassifyScalarArithmetic(op, left, right)
                is { Governed: true, Result: null };
    }

    private static void CheckAssertions(
        IReadOnlyList<VerifyAssertion> assertions, string typeName,
        ModuleAnalysis analysis, List<Diagnostic> diagnostics)
    {
        foreach (var assertion in assertions)
        {
            var op = assertion.Expected.ComparisonOp;
            if (!OrderingOperators.Contains(op))
                continue;

            // The row's OWN operand pair, from the binder's target-typing owner
            // (#794, #908). Keying on the result alone asked the tables about
            // `(String, String)` for a row that compares a `String` with an
            // `Integer`, so a pair the language refuses went unread. The right
            // side declines where nothing types the expected value, and the
            // result's base answers for both sides then — the question this rule
            // asked before, which is the conservative one.
            var (left, right) = Binding.ExpressionTypes.RowOperandBaseTypes(
                typeName, assertion.Expected.EqualityValue!);
            if (!CarriesNoOrdering(op, left ?? typeName, right ?? left ?? typeName))
                continue;

            diagnostics.Add(new Diagnostic(
                DiagnosticCodes.UnsupportedComparisonOperator,
                $"operator `{op}` is not defined on type `{typeName}` — it has no ordering, " +
                $"so only `==` and `!=` are allowed in a verify, proof or conjecture row",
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
