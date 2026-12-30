using System;
using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Docs;
using Trulic.Compiler.Formatting;
using Trulic.Compiler.Hir;
using Trulic.Compiler.Syntax;
using Trulic.Compiler.Syntax.Tree;
using Trulic.Compiler.Syntax.Views;
using Trulic.Runtime.Internal.Verification;
using static Trulic.Verification.DecisionFingerprintBuilder;

namespace Trulic.Verification;

/// <summary>What a reviewer reads about an example: its text, what an approval of it covers and its result.</summary>
internal sealed class DecisionExamples(AnalysisResult analysis)
{
    private readonly Lazy<DocDiagnosticRedaction> _redaction = new(() => DocDiagnosticRedaction.ForBoundModules(analysis.Hir));

    private readonly Lazy<string?> _protection = new(() => ProtectedPlaces(analysis));

    /// <summary>A digest of the places that a tag protects in the project. Null when there are none.</summary>
    internal string? Protection => _protection.Value;

    internal bool Hides(string module, SourceLocation at, string? text, string? observed = null, bool rejected = false, bool generated = false) =>
        _redaction.Value.ProtectsResult(module, at, text, observed, null, rejected, generated);

    /// <summary>How the call of a public row ended and what it gave. A reused row states what its own run recorded.</summary>
    internal (CallExit? Exit, string? Shown) Outcome(string module, VerificationResult row)
    {
        var (exit, shown) = row.ReviewObservation?.Reused ??
            (DocClaimStatusMap.SubjectCall(row, analysis.Hir) is { } call
                ? (call.Exit, call.Capabilities.Count == 0 && call.Exit != CallExit.Threw ? call.Result : null) : default);
        return (exit, shown is not null && Hides(module, new(row.Line, row.Column), null, shown, exit == CallExit.Rejected) ? null : shown);
    }

    internal DocDecisionExample Describe(BusinessDecision decision, DecisionTarget target, DecisionEvidence evidence, string? text, DocApproval approval)
    {
        var rows = decision.Restricted ? [] : Rows(target.Owner).ToArray();
        var cases = rows.Length < 2 ? [] : rows.Select((row, i) =>
        {
            var (execution, observed) = Ending(evidence.Runs[i].Run);
            return new DocDecisionCase(evidence.Runs[i].Result, execution) { Text = Public(target, row), Observed = observed };
        }).ToArray();
        // One call gives the result of a row. The last step gives the result of a history. A block has no single call.
        var (exit, shown) = target.Owner.Kind == SyntaxKind.VerifyBlock && rows.Length != 1 || evidence.Runs.Length == 0
            ? (DocExecution.Unknown, null) : Ending(evidence.Runs[^1].Run);
        return new(Scope(target, evidence.Result), evidence.Result, exit, approval)
        { Text = text, Observed = shown, Cases = cases };

        (DocExecution, string?) Ending(VerificationResult? run)
        {
            var (end, value) = decision.Restricted || run is null ? default : Outcome(target.Module, run);
            return (end switch
            {
                CallExit.Returned => DocExecution.Returned,
                CallExit.Rejected => DocExecution.Rejected,
                CallExit.Threw => DocExecution.Threw,
                _ => DocExecution.Unknown,
            }, value);
        }
    }

    /// <summary>The example of a public decision, or null when a part of it can state a protected value.</summary>
    internal string? Text(BusinessDecision decision, DecisionTarget target)
    {
        if (decision.Restricted) return null;
        var text = Written(target);
        var parts = Rows(target.Owner).Concat(target.Owner.ChildNodes(SyntaxKind.VerifyRow));
        return Hidden(target.Owner) || parts.Any(Hidden) ? null : text;

        bool Hidden(SyntaxNode part) => Hides(target.Module, SyntaxView.Of(part)?.Location ?? part.Location, text);
    }

    private string? Public(DecisionTarget target, SyntaxNode row)
    {
        var text = Row(target, row);
        return Hides(target.Module, SyntaxView.Of(row)?.Location ?? row.Location, text) ? null : text;
    }

    /// <summary>The approved text, while the tags protect the same places as at the approval. The old values have no place in
    /// the current source, so nothing can tell whether another tag covers one of them.</summary>
    internal string? Stored(ReviewedTarget review, BusinessDecision decision, string? current = null) =>
        review.Example is { } text && !decision.Restricted && (text == current || review.Fingerprint.Protection == Protection) ? text : null;

    private static string? ProtectedPlaces(AnalysisResult analysis)
    {
        var redaction = DocRedaction.ForBoundModules(analysis.Hir);
        var places = (from module in analysis.Hir
                      from declaration in module.Declarations
                      where redaction.Restricts(module, declaration)
                      from node in declaration.Syntax.DescendantNodesAndSelf().Where(redaction.HasProtectedTag).Prepend(declaration.Syntax)
                      select module.Name + "." + Place(node, declaration.Syntax)).Distinct().Order(StringComparer.Ordinal).ToArray();
        return places.Length == 0 ? null : DecisionFingerprintBuilder.Digest(places);

        // The names around a tag. A digest must not hold a value that the tag protects.
        static string Place(SyntaxNode node, SyntaxNode declaration) =>
            (node == declaration || node.Parent is not { } parent ? "" : Place(parent, declaration) + "/") + node.Kind + " " +
            (node.ChildToken(TokenKind.TypeIdentifier) ?? node.ChildToken(TokenKind.Identifier))?.Value;
    }

    /// <summary>The rows of a block or a history. Each has a result of its own.</summary>
    internal static IEnumerable<SyntaxNode> Rows(SyntaxNode owner) =>
        owner.Kind == SyntaxKind.VerifyBlock ? owner.ChildNodes(SyntaxKind.VerifyRow) : History(owner);

    internal static string Scope(DecisionTarget target, ClaimResult result)
    {
        var owner = target.Owner;
        if (owner.Kind == SyntaxKind.ExampleBlock) return "one named example";
        if (owner.Kind == SyntaxKind.VerifyForallBlock || owner.FirstAncestor(SyntaxKind.VerifyForallBlock) is not null)
            return result switch
            {
                ClaimResult.Proven => "every input of the claim",
                ClaimResult.Sampled sampled => FormattableString.Invariant($"{sampled.Cases} sampled inputs of the claim"),
                _ => "the claim",
            };
        var rows = Rows(owner).Count();
        return rows == 1 ? "one example"
            : FormattableString.Invariant($"{(owner.Kind == SyntaxKind.VerifyBlock ? "a block" : "a history")} of {rows} {(owner.Kind == SyntaxKind.VerifyBlock ? "examples" : "steps")}");
    }

    private string Written(DecisionTarget target)
    {
        var owner = target.Owner;
        if (owner.Kind == SyntaxKind.ExampleBlock)
            return target.Declaration + "." + (SyntaxView.Of(owner) as ExampleBlockSyntax)?.Name + " { " + string.Join(", ",
                owner.ChildNodes(SyntaxKind.FieldAssignment).Select(SyntaxSpelling.Spell)) + " }";
        if (owner.Kind == SyntaxKind.VerifyForallBlock || owner.FirstAncestor(SyntaxKind.VerifyForallBlock) is not null)
        {
            var claim = owner.Kind == SyntaxKind.VerifyForallBlock ? owner : owner.FirstAncestor(SyntaxKind.VerifyForallBlock)!;
            var bound = analysis.Hir.First(m => m.Name == target.Module).Declarations.SelectMany(HirWalk.DescendantsAndSelf)
                .OfType<BoundForall>().First(f => f.Syntax == claim);
            var domain = "forall (" + string.Join(", ", bound.Bindings.Select(b => b.TypeSpelling is { } type ? $"{b.Name}: {type}" : b.Name)) + ")"
                + (bound.Where is null ? "" : " where " + SyntaxSpelling.Spell(bound.Where.Syntax));
            var assertions = (owner == claim ? claim.ChildNodes(SyntaxKind.VerifyRow) : [owner]).Select(row => Row(target, row)).ToArray();
            return domain + (assertions.Length == 1 ? ": " : ":\n") + string.Join("\n", assertions);
        }
        return string.Join("\n", Rows(owner).Select(row => Row(target, row)));
    }

    private static string Row(DecisionTarget target, SyntaxNode row)
    {
        var transitions = row.FirstAncestor(SyntaxKind.TransitionsBlock) is not null;
        var text = Formatter.FormatVerifyRowNode(row, transitions ? VerifyRowOwner.Transitions : VerifyRowOwner.Function);
        // A record keeps the line breaks of its source, which take the place of commas.
        text = text.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).Aggregate((left, right) =>
            left + (left[^1] is '{' or '[' or '(' or ',' || right[0] is '}' or ']' or ')' ? " " : ", ") + right);
        // A row of a function or a type starts with its inputs. Outside the declaration the reader needs the name.
        return transitions || !text.StartsWith("it(", StringComparison.Ordinal) && !text.StartsWith('(') ? text
            : target.Declaration + text[text.IndexOf('(', StringComparison.Ordinal)..];
    }
}
