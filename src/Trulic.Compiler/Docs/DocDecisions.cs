using System.Text.Json.Serialization;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Syntax.Tree;
using Trulic.Compiler.Syntax.Views;

namespace Trulic.Compiler.Docs;

[JsonConverter(typeof(DocEnumConverter<DocDecisionStatus>))]
public enum DocDecisionStatus { Open, Settled }

[JsonConverter(typeof(DocEnumConverter<DocReviewStatus>))]
public enum DocReviewStatus { NeedsReview, Unconfirmed, Current }

public sealed record DocDecisionReview(DocReviewStatus Status, IReadOnlyList<string> Reasons);

public sealed record DocDecision(DocDecisionStatus Status, bool Restricted)
{
    [DocOptional] public DocDecisionReview? Review { get; init; }
    [DocOptional] public string? Id { get; init; }
    [DocOptional] public string? Question { get; init; }
    [DocOptional] public DocDecisionLocation? Definition { get; init; }
    [DocOptional] public IReadOnlyList<DocDecisionField> Fields { get; init; } = [];
    [DocOptional] public IReadOnlyList<DocDecisionTarget> Targets { get; init; } = [];
}

public sealed record DocDecisionLocation(string Module, int Line, int Column);

public sealed record DocDecisionTarget(DocDecisionLocation Location, string Kind,
    [property: DocOptional] string? Declaration)
{
    [DocOptional] public DocDecisionReview? Review { get; init; }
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
        var location = new DocDecisionLocation(scope.Name, target.Location.Line, target.Location.Column);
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
                        t.Owner.Kind.ToString(), t.Declaration) { Review = t.Review })],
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
