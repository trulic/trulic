using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Hir;
using Trulic.Compiler.Syntax;
using Trulic.Compiler.Syntax.Tree;
using Trulic.Compiler.Syntax.Views;

namespace Trulic.Compiler.Analysis;

/// <summary>The rules for how a function's verify row and <c>assert</c> law are written: a row applies its subject
/// with <c>(…)</c> (TRULIC2214), an <c>is { … }</c> expectation reads the result or the payload (TRULIC2215), a law applies its
/// subject (TRULIC2216), and no comparison sets the subject against itself on the same inputs (TRULIC2188). Each rule
/// reads how the row is written; none of them decides what a predicate can prove.</summary>
internal static class RowVacuityAnalyzer
{
    /// <param name="hidden">The values a page hides; a message quotes the row with each of them replaced.</param>
    internal static IEnumerable<Diagnostic> Analyze(BoundModule hir, Docs.DocHiddenSource? hidden = null)
    {
        string Spell(BoundNode node) => hidden?.Spell(hir.Syntax, node) ?? SyntaxSpelling.Spell(node.Syntax);
        foreach (var function in hir.Declarations.OfType<BoundFunctionDecl>())
        {
            if (function.Synthesized)
                continue;
            var subject = new BoundDeclarationSymbol(hir.Name, function.Name);
            foreach (var row in function.Verify.SelectMany(block => block.Rows).Concat(function.Forall.SelectMany(block => block.Rows)))
            {
                if (row.Synthesized)
                    continue;
                if (LeadingSubject(row) is { } leading)
                    yield return leading;
                foreach (var diagnostic in RowDiagnostics(row, function, subject, Spell))
                    yield return diagnostic;
            }
        }
    }

    private static Diagnostic? LeadingSubject(BoundVerifyRow row)
    {
        if (row.WrittenSyntax is not { LeadingSubject: { } keyword } written
            || LeadingSubjectRows.Plan(written) is not { } change)
            return null;
        var tree = written.Node.Tree;
        return new Diagnostic(
            DiagnosticCodes.RowLeadingSubject,
            "a verify row applies its subject with `(…)`; the `it` before it repeats that",
            DiagnosticSeverity.Error,
            keyword.Location)
        {
            Length = keyword.Span.Length,
            Label = "repeats the row's application",
            Help = "remove `it` and start the row with `(`; `trulic compile fix` removes it. Use `it(…)` inside the expectation or an `assert` law",
            Fix = new SourceFix(
                "Start the row with `(`",
                [new SourceChange(tree.GetLocation(change.Span.Start), tree.GetLocation(change.Span.End), change.NewText)]),
        };
    }

    private static IEnumerable<Diagnostic> RowDiagnostics(
        BoundVerifyRow row, BoundFunctionDecl function, BoundDeclarationSymbol subject, Func<BoundNode, string> spell)
    {
        var expected = row.Expectation;
        if (expected.Law is { } law)
        {
            if (!HirWalk.DescendantsAndSelf(law).Any(node => node is BoundIt || AppliesByName(node, subject)))
                yield return new Diagnostic(
                    DiagnosticCodes.LawWithoutSubject,
                    $"the law `{spell(law)}` does not apply `{function.Name}` itself, with `it(…)` "
                    + "or by its name",
                    DiagnosticSeverity.Error,
                    law.Location)
                {
                    Label = "no `it(…)` in the law",
                    Help = "apply the function with `it(…)` in the law, as in `assert it(a, b) == it(b, a)`; a law that "
                    + "calls a helper which applies it states the helper's claim, so inline the helper's condition",
                };
            if (SelfComparison(law, function, subject, spell) is { } self)
                yield return self;
            yield break;
        }

        if (expected.Equality is { } equality
            && Application(equality, function, subject) is { } applied
            && Same(RowArguments(row), Inherit(applied, row)))
        {
            var op = expected.Comparison;
            yield return new Diagnostic(
                DiagnosticCodes.SelfComparison,
                $"`{op}` compares the row's call of `{function.Name}` with `{spell(equality)}`, the "
                + "same call on the same inputs, so the row holds or fails whatever the function does",
                DiagnosticSeverity.Error,
                equality.Location)
            {
                Label = "the row's own call",
                Help = "compare the result with a value, or apply the function to other inputs",
            };
        }

        foreach (var payload in expected.ExpectedPayloads)
            foreach (var item in payload.Items)
                if (item is { Field: null, BoundPath: null, Predicate: { } predicate } && item.WrittenSyntax?.ColonBound != true
                    && !ReadsPayload(predicate))
                    yield return new Diagnostic(
                        DiagnosticCodes.PatternChecksNothing,
                        $"the predicate `{spell(predicate)}` reads no field of `{payload.Written.Spelling}`, "
                        + "so it checks nothing about it",
                        DiagnosticSeverity.Error,
                        predicate.Location)
                    {
                        Label = "reads nothing of the payload",
                        Help = $"name a field of `{payload.Written.Spelling}`, as in `Field: > 0`, or remove the predicate",
                    };
        if (expected.PatternItems is not { } items)
            yield break;
        if (items.IsEmpty)
        {
            yield return new Diagnostic(
                DiagnosticCodes.PatternChecksNothing,
                "`is { }` names no field and states no predicate, so it checks nothing about the result",
                DiagnosticSeverity.Error,
                expected.Location)
            {
                Label = "an empty pattern",
                Help = "name a field of the result, as in `is { Total: 10 }`, or compare the result with a value",
            };
            yield break;
        }
        foreach (var item in items)
        {
            if (item.Predicate is not { } predicate)
                continue;
            if (item.Field is null && item.BoundPath is null && item.WrittenSyntax?.ColonBound != true
                && !ReadsResult(predicate, subject))
                yield return new Diagnostic(
                    DiagnosticCodes.PatternChecksNothing,
                    $"the predicate `{spell(predicate)}` reads no field of the result and does not "
                    + $"apply `{function.Name}`, so it checks nothing about the result",
                    DiagnosticSeverity.Error,
                    predicate.Location)
                {
                    Label = "reads nothing of the result",
                    Help = "name a field of the result, as in `Total: > 0`, or state the claim as an `assert` law",
                };
            else if (SelfComparison(predicate, function, subject, spell, row) is { } self)
                yield return self;
        }
    }

    private static Diagnostic? SelfComparison(
        BoundExpr condition, BoundFunctionDecl function, BoundDeclarationSymbol subject, Func<BoundNode, string> spell, BoundVerifyRow? row = null)
    {
        if (HirBinder.Unwrap(condition) is not BoundBinary { Operator: "==" or "!=" or "<" or "<=" or ">" or ">=" } comparison
            || Application(comparison.Left, function, subject) is not { } left
            || Application(comparison.Right, function, subject) is not { } right
            || !Same(Inherit(left, row), Inherit(right, row)))
            return null;
        return new Diagnostic(
            DiagnosticCodes.SelfComparison,
            $"`{comparison.Operator}` compares `{spell(comparison.Left)}` with the same call on the same "
            + "inputs, so the claim holds or fails whatever the function does",
            DiagnosticSeverity.Error,
            comparison.Location)
        {
            Label = "the same call on both sides",
            Help = "apply the function to other inputs on one side, as in `it(a, b) == it(b, a)`, or compare with a value",
        };
    }

    /// <summary>The inputs <paramref name="expression"/> passes to the function under test, by slot, when it applies
    /// it: <c>it(…)</c> with optional overrides, a bare <c>it</c> with none, or a call of the function by its name.</summary>
    private static Dictionary<(BoundRowSlotKind, string), string>? Application(
        BoundExpr expression, BoundFunctionDecl function, BoundDeclarationSymbol subject)
    {
        var unwrapped = HirBinder.Unwrap(expression);
        if (unwrapped is BoundIt)
            return [];
        if (unwrapped is not BoundCall call)
            return null;
        if (!(call.Receiver is null && HirBinder.Unwrap(call.Callee) is BoundIt) && !AppliesByName(call, subject))
            return null;
        var written = call.AllArguments;
        var arguments = new Dictionary<(BoundRowSlotKind, string), string>();
        for (var i = 0; i < written.Length; i++)
        {
            if (HirBinder.Unwrap(written[i]) is BoundFieldInit { Path: [var label] } named)
            {
                arguments[(BoundRowSlotKind.Capability, label)] = SyntaxSpelling.Spell(named.Value.Syntax);
                continue;
            }
            (BoundRowSlotKind, string) slot = i < function.Parameters.Length
                ? (BoundRowSlotKind.Parameter, function.Parameters[i].Name)
                : i - function.Parameters.Length < function.Capabilities.Length
                    ? (BoundRowSlotKind.Capability, function.Capabilities[i - function.Parameters.Length])
                    : (BoundRowSlotKind.Parameter, "#" + i);
            arguments[slot] = SyntaxSpelling.Spell(written[i].Syntax);
        }
        return arguments;
    }

    /// <summary>Whether <paramref name="node"/> calls the function under test by its name, as <c>Max(a, b)</c>.</summary>
    private static bool AppliesByName(BoundNode node, BoundDeclarationSymbol subject) =>
        node is BoundCall { Target: BoundDeclarationSymbol target } && target == subject;

    private static Dictionary<(BoundRowSlotKind, string), string>? RowArguments(BoundVerifyRow row)
    {
        var arguments = new Dictionary<(BoundRowSlotKind, string), string>();
        foreach (var input in row.Inputs)
        {
            if (input.Slot is not { } slot)
                return null;
            var value = HirBinder.Unwrap(input.Value) is BoundFieldInit { IsMapEntry: false } named ? named.Value : input.Value;
            arguments[(slot.Kind, slot.Name)] = SyntaxSpelling.Spell(value.Syntax);
        }
        return arguments;
    }

    private static Dictionary<(BoundRowSlotKind, string), string> Inherit(
        Dictionary<(BoundRowSlotKind, string), string> arguments, BoundVerifyRow? row)
    {
        if (row is null) return arguments;
        foreach (var input in row.Inputs)
            if (input.Slot is { Kind: BoundRowSlotKind.Capability } slot && !arguments.ContainsKey((slot.Kind, slot.Name)))
            {
                var value = HirBinder.Unwrap(input.Value) is BoundFieldInit named ? named.Value : input.Value;
                arguments[(slot.Kind, slot.Name)] = SyntaxSpelling.Spell(value.Syntax);
            }
        return arguments;
    }

    private static bool Same(Dictionary<(BoundRowSlotKind, string), string>? left, Dictionary<(BoundRowSlotKind, string), string> right) =>
        left is not null
        && left.Count == right.Count
        && left.All(pair => right.TryGetValue(pair.Key, out var other) && string.Equals(pair.Value, other, StringComparison.Ordinal));

    /// <summary>Whether <paramref name="predicate"/> reads the result of the row's call: a field or member of it by its
    /// bare name, or an application of the function.</summary>
    private static bool ReadsPayload(BoundExpr predicate) =>
        HirWalk.DescendantsAndSelf(predicate).Any(node => node is BoundIt
            or BoundFieldReference { WrittenWithSelf: false, SelfObject: null }
            or BoundReference { Symbol: BoundFieldSymbol, SelfObject: null }
            or BoundPath { Head: BoundFieldSymbol });

    private static bool ReadsResult(BoundExpr predicate, BoundDeclarationSymbol subject) =>
        HirWalk.DescendantsAndSelf(predicate).Any(node => node switch
        {
            BoundIt => true,
            BoundFieldReference { WrittenWithSelf: false, SelfObject: null } => true,
            BoundReference { Symbol: BoundFieldSymbol, SelfObject: null } => true,
            BoundPath { Head: BoundFieldSymbol } => true,
            _ => AppliesByName(node, subject),
        });
}
