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
    private readonly Lazy<DocRedaction> _declarations = new(() => new DocRedaction(analysis.Hir));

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

    internal DocDecisionExample Describe(BusinessDecision decision, DecisionTarget target, DecisionEvidence evidence, DocApproval approval)
    {
        var (exit, shown) = decision.Restricted || evidence.Run is not { } run ? default : Outcome(target.Module, run);
        return new(Scope(target, evidence.Result), evidence.Result, exit switch
        {
            CallExit.Returned => DocExecution.Returned,
            CallExit.Rejected => DocExecution.Rejected,
            CallExit.Threw => DocExecution.Threw,
            _ => DocExecution.Unknown,
        }, approval) { Text = Text(decision, target), Observed = shown };
    }

    /// <summary>The example of a public decision, or null when its text can state a protected value.</summary>
    internal string? Text(BusinessDecision decision, DecisionTarget target)
    {
        if (decision.Restricted) return null;
        var text = Written(target);
        return Hides(target.Module, SyntaxView.Of(target.Owner)?.Location ?? target.Owner.Location, text) ? null : text;
    }

    /// <summary>The approved text, unless the example or its subject has since become protected. Without the subject,
    /// nothing says which of the old values a tag would protect now.</summary>
    internal string? Stored(ReviewedTarget review, BusinessDecision decision)
    {
        if (review.Example is not { } text || decision.Restricted) return null;
        var module = analysis.Hir.FirstOrDefault(m => Digest(m.Name) == review.Fingerprint.Module);
        var subject = module?.Declarations.FirstOrDefault(d => Digest(d.Name) == review.Fingerprint.Declaration);
        if (subject is null)
            return analysis.Hir.Any(m => m.Declarations.Any(d => _declarations.Value.Restricts(m, d))) ? null : text;
        return _declarations.Value.Restricts(module!, subject) || Hides(module!.Name, subject.Location, text) ? null : text;
    }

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
        var rows = owner.Kind == SyntaxKind.VerifyBlock ? owner.ChildNodes(SyntaxKind.VerifyRow).Count() : History(owner).Count();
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
                + (bound.Where is null ? "" : " where " + Formatter.FormatExpressionNode(bound.Where.Syntax));
            var assertions = (owner == claim ? claim.ChildNodes(SyntaxKind.VerifyRow) : [owner]).Select(Row).ToArray();
            return domain + (assertions.Length == 1 ? ": " : ":\n") + string.Join("\n", assertions);
        }
        return string.Join("\n", (owner.Kind == SyntaxKind.VerifyBlock ? owner.ChildNodes(SyntaxKind.VerifyRow) : History(owner)).Select(Row));

        string Row(SyntaxNode row)
        {
            var transitions = row.FirstAncestor(SyntaxKind.TransitionsBlock) is not null;
            var text = Formatter.FormatVerifyRowNode(row, transitions ? VerifyRowOwner.Transitions : VerifyRowOwner.Function);
            // A row of a function or a type starts with its inputs. Outside the declaration the reader needs the name.
            return transitions || !text.StartsWith("it(", StringComparison.Ordinal) && !text.StartsWith('(') ? text
                : target.Declaration + text[text.IndexOf('(', StringComparison.Ordinal)..];
        }
    }
}
