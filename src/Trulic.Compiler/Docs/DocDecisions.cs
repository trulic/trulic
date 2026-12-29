using System.ComponentModel;
using System.Text.Json.Serialization;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Syntax.Tree;
using Trulic.Compiler.Syntax.Views;

namespace Trulic.Compiler.Docs;

[JsonConverter(typeof(DocEnumConverter<DocDecisionStatus>))]
public enum DocDecisionStatus { Open, Settled }

[JsonConverter(typeof(DocEnumConverter<DocReviewStatus>))]
public enum DocReviewStatus { NeedsReview, Unconfirmed, Current }

public sealed record DocDecisionReview(DocReviewStatus Status, IReadOnlyList<string> Reasons)
{
    internal const string UnavailableReference = "A reference is unavailable.";
}

[JsonConverter(typeof(DocEnumConverter<DocApprovalStatus>))]
public enum DocApprovalStatus { NotApproved, Lost, Unconfirmed, Approved }

[Description("A person's approval of one linked example. A change to the decision's answer or references leaves it alone.")]
public sealed record DocApproval(DocApprovalStatus Status,
    [property: Description("Why the approval is lost or unconfirmed.")] IReadOnlyList<string> Reasons)
{
    [DocOptional]
    [Description("The example as the person approved it. Absent when Trulic has no public text for it.")]
    public string? Text { get; init; }
}

[Description("A linked example, its result in this build and its approval.")]
public sealed record DocDecisionExample(
    [property: Description("What one approval covers, such as `one example` or `every input of the claim`.")] string Scope,
    ClaimResult Result,
    [property: Description("How the example's call ended. Unknown when no single call gives the result.")] DocExecution Execution,
    DocApproval Approval)
{
    [DocOptional]
    [Description("The example as the source states it now, one line for each step or row.")]
    public string? Text { get; init; }

    [DocOptional]
    [Description("The value that the call returned, or the rejection.")]
    public string? Observed { get; init; }

    [DocOptional]
    [Description("The result of each row of a block or each step of a history. Absent for one row and for a claim.")]
    public IReadOnlyList<DocDecisionCase> Cases { get; init; } = [];

    /// <summary>The approval in words, with what it covers.</summary>
    internal string ApprovalText() => Approval.Status switch
    {
        DocApprovalStatus.NotApproved => "Not approved",
        DocApprovalStatus.Lost => "Approval lost",
        DocApprovalStatus.Unconfirmed => "Approval unconfirmed",
        DocApprovalStatus.Approved => "Approved",
        _ => throw new ArgumentOutOfRangeException(nameof(Approval)),
    } + $" ({Scope})";

    internal string? OutcomeText(Func<string, string>? code = null) => OutcomeText(Execution, Observed, code);

    /// <summary>The end of a call in words, with <paramref name="code"/> around the value. Null when it is unknown.</summary>
    internal static string? OutcomeText(DocExecution execution, string? observed, Func<string, string>? code = null) => execution switch
    {
        DocExecution.Returned => "returned " + (observed is null ? "a value" : code?.Invoke(observed) ?? observed),
        DocExecution.Rejected => "rejected" + (observed is null ? "" : " with " + (code?.Invoke(observed) ?? observed)),
        DocExecution.Threw => "threw an exception",
        _ => null,
    };
}

[Description("One row of a linked block or one step of a linked history.")]
public sealed record DocDecisionCase(ClaimResult Result,
    [property: Description("How the call ended.")] DocExecution Execution)
{
    [DocOptional]
    [Description("The row as the source states it. Absent when a tag protects a value in it.")]
    public string? Text { get; init; }

    [DocOptional]
    [Description("The value that the call returned, or the rejection.")]
    public string? Observed { get; init; }
}

[Description("An approved example without a single match among the current examples.")]
public sealed record DocLostApproval(string Reason)
{
    [DocOptional]
    [Description("The example as the person approved it. Absent when Trulic has no public text for it.")]
    public string? Text { get; init; }
}

public sealed record DocDecision(DocDecisionStatus Status, bool Restricted)
{
    [DocOptional] public DocDecisionReview? Review { get; init; }
    [DocOptional] public string? Id { get; init; }
    [DocOptional] public string? Question { get; init; }
    [DocOptional] public DocDecisionLocation? Definition { get; init; }
    [DocOptional] public IReadOnlyList<DocDecisionField> Fields { get; init; } = [];
    [DocOptional] public IReadOnlyList<DocDecisionTarget> Targets { get; init; } = [];

    [DocOptional]
    public IReadOnlyList<DocLostApproval> LostApprovals { get; init; } = [];

    [DocOptional]
    [Description("True for a settled answer when no linked example or claim states an expected result.")]
    public bool? MissingExpectation { get; init; }
}

public sealed record DocDecisionLocation(string Module, int Line, int Column);

public sealed record DocDecisionTarget(DocDecisionLocation Location, string Kind,
    [property: DocOptional] string? Declaration)
{
    internal bool OnValue { get; init; }
    [DocOptional] public DocDecisionReview? Review { get; init; }

    [DocOptional]
    [Description("Present for an example, a verification block or a claim after verification ran.")]
    public DocDecisionExample? Example { get; init; }

    /// <summary>The part of the review that the approval of the example does not state. Null when nothing is left.</summary>
    internal static DocDecisionReview? OwnReview(DocDecisionReview? review, DocDecisionExample? example)
    {
        if (review is null || example is null) return review;
        var reasons = review.Reasons.Except(example.Approval.Reasons, StringComparer.Ordinal).ToArray();
        return reasons.Length == 0 ? null
            : new(reasons is [DocDecisionReview.UnavailableReference] ? DocReviewStatus.Unconfirmed : DocReviewStatus.NeedsReview, reasons);
    }
}

public sealed record DocDecisionField(string Kind, string Text,
    [property: DocOptional] string? Reason,
    [property: DocOptional] string? Destination,
    [property: DocOptional] string? Decision);

public static partial class DocSystemBuilder
{
    internal static string DecisionId(BusinessDecision decision) =>
        decision.Module + "." + (decision.Marker.Name ?? $"inline-{decision.Marker.Location.Line}-{decision.Marker.Location.Column}");

    private static DocDecisionLocation? Attached(ModuleScope scope, SyntaxNode target)
    {
        if (scope.Context.DecisionTargets is not { } targets || target.ChildNode(SyntaxKind.DecisionGroup) is null)
            return null;
        // An inherited transition keeps the union's syntax, even on a shape in another module.
        var module = target.Tree == scope.Hir.SyntaxTree ? scope.Name : ModuleSyntax.Of(target.Tree)?.Name;
        if (module is null) return null;
        var location = new DocDecisionLocation(module, target.Location.Line, target.Location.Column);
        return targets.Contains(location) ? location : null;
    }

    internal static List<DocDecision> Decisions(DecisionIndex index, ISet<string>? documented)
    {
        var entries = new List<DocDecision>();
        foreach (var decision in index.Entries)
        {
            if (documented is not null && !documented.Contains(decision.Module)) continue;
            var status = decision.Settled ? DocDecisionStatus.Settled : DocDecisionStatus.Open;
            var review = decision.Review;
            if (decision.Restricted)
            {
                entries.Add(new DocDecision(status, true) { Review = review is null ? null : new(review.Status, []) });
                continue;
            }
            var location = decision.Marker.Location;
            entries.Add(new DocDecision(status, false)
            {
                Review = review,
                Id = DecisionId(decision),
                Question = decision.Question,
                Definition = new(decision.Module, location.Line, location.Column),
                Fields = [.. (decision.Definition?.Details ?? []).Select(Field)
                    .OrderBy(f => Array.IndexOf(DecisionFieldOrder, f.Kind))],
                Targets = [.. decision.Targets.Where(t => documented is null || documented.Contains(t.Module))
                    .OrderBy(t => t.Module, StringComparer.Ordinal).ThenBy(t => t.Owner.Span.Start)
                    .Select(t => new DocDecisionTarget(new(t.Module, t.Owner.Location.Line, t.Owner.Location.Column),
                        t.Owner.Kind.ToString(), t.Declaration) { OnValue = t.OnValue, Review = t.Review, Example = t.Example })],
                LostApprovals = [.. decision.LostApprovals],
                MissingExpectation = decision.Settled && !decision.Targets.Any(t => t.StatesExpectation) &&
                    decision.LostApprovals.Count == 0 ? true : null,
            });
        }
        return [.. entries.OrderBy(e => e.Status).ThenBy(e => e.Id, StringComparer.Ordinal)];

        DocDecisionField Field(DecisionFieldSyntax field)
        {
            if (field.Reference is not { } citation)
                return new(field.Key!, field.Text!, field.Reason, index.Destination(field.Node), null);
            if (index.Resolve(citation.Node) is not { } other)
                return new("reference", "Unresolved decision", null, null, null);
            if (other.Restricted)
                return new("reference", "Restricted decision", null, null, null);
            if (documented is not null && !documented.Contains(other.Module))
                return new("reference", "Unavailable decision", null, null, null);
            return new("reference", other.Question, null, null, DecisionId(other));
        }
    }

    private static readonly string[] DecisionFieldOrder =
        ["decision", "team", "date", "because", "context", "method", "alternative", "consequence", "reference"];
}
