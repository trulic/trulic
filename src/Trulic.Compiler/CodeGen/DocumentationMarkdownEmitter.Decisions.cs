using System.Text;
using Trulic.Compiler.Docs;

namespace Trulic.Compiler.CodeGen;

public static partial class DocumentationMarkdownEmitter
{
    public const string DecisionLog = "DECISIONS";

    public static string? EmitDecisions(DocSystem docs)
    {
        if (docs is null) throw new ArgumentNullException(nameof(docs));
        if (docs.Decisions.Count == 0) return null;
        var sb = new StringBuilder("# Decision log\n\n");
        foreach (var group in docs.Decisions.GroupBy(d => d.Status).OrderBy(g => g.Key))
        {
            sb.Append(group.Key == DocDecisionStatus.Open ? "## Open questions\n\n" : "## Decision records\n\n");
            foreach (var entry in group)
            {
                if (entry.Restricted)
                {
                    sb.Append("- Restricted decision · ").Append(entry.Status).Append(ReviewText(entry.Review)).Append("\n\n");
                    continue;
                }
                sb.Append("<a id=\"/decision/").Append(entry.Id).Append("\"></a>\n\n### ")
                    .Append(EscapeInline(entry.Question!)).Append("\n\n");
                sb.Append(InlineCode(entry.Id!)).Append(" · ").Append(Location(docs, entry.Definition!)).Append(ReviewText(entry.Review)).Append("\n\n");
                foreach (var field in entry.Fields)
                {
                    var text = EscapeInline(field.Text);
                    var destination = FieldDestination(docs, entry, field);
                    sb.Append("- **").Append(char.ToUpperInvariant(field.Kind[0])).Append(field.Kind.Substring(1)).Append("** ");
                    sb.Append(destination is null ? text : $"[{text}]({destination})");
                    if (field.Reason is { } reason) sb.Append(" — ").Append(EscapeInline(reason));
                    sb.Append('\n');
                }
                if (entry.Fields.Count > 0) sb.Append('\n');
                foreach (var target in entry.Targets)
                {
                    var at = target.Location;
                    sb.Append("- [").Append(TargetName(target)).Append("](").Append(at.Module).Append(".md#")
                        .Append(TargetAnchor(at)).Append(") · ").Append(Location(docs, at));
                    if (target.Example is null) sb.Append(ReviewText(target.Review)).Append('\n');
                    else WriteExample(sb, target.Review, target.Example);
                }
                foreach (var lost in entry.LostApprovals)
                {
                    sb.Append("- **Approval lost** — ").Append(EscapeInline(lost.Reason)).Append(" No current result.\n");
                    if (lost.Text is { } text) WriteText(sb, "Approved", text);
                    else sb.Append(NoApprovedText);
                }
                if (entry.MissingExpectation == true)
                    sb.Append("- No linked example states the expected result.\n");
                sb.Append('\n');
            }
        }
        return sb.ToString();
    }

    private static void WriteExample(StringBuilder sb, DocDecisionReview? review, DocDecisionExample example)
    {
        var approval = example.Approval;
        sb.Append(" · ").Append(EscapeInline(example.ApprovalText()));
        if (approval.Reasons.Count > 0) sb.Append(" — ").Append(string.Join(" ", approval.Reasons.Select(EscapeInline)));
        sb.Append(DecisionReasons(review, example)).Append('\n');
        if (approval.Text is { } approved && approved != example.Text) WriteText(sb, "Approved", approved);
        else if (approval is { Status: DocApprovalStatus.Lost, Text: null }) sb.Append(NoApprovedText);
        if (example.Cases.Count > 0)
        {
            sb.Append("  - Current:\n");
            foreach (var row in example.Cases)
            {
                sb.Append("    - ").Append(row.Text is { } written ? InlineCode(written) : "Text not available")
                    .Append(" _[").Append(row.Result.Label()).Append("]_");
                if (DocDecisionExample.OutcomeText(row.Execution, row.Observed, InlineCode) is { } end) sb.Append(" — ").Append(end);
                sb.Append('\n');
            }
        }
        else if (example.Text is { } text) WriteText(sb, "Current", text);
        sb.Append("  - Result: ").Append(example.Result switch
        {
            ClaimResult.Failed => "disagrees with the rule",
            ClaimResult.NotRun or ClaimResult.NoResult or ClaimResult.Skipped or ClaimResult.Refused or ClaimResult.Unverified => "not available",
            _ => "agrees with the rule",
        }).Append(" _[").Append(example.Result.Label()).Append("]_");
        if (example.Cases.Count == 0 && example.OutcomeText(InlineCode) is { } outcome) sb.Append(" — ").Append(outcome);
        sb.Append('\n');
    }

    private const string NoApprovedText = "  - The approved text is not available.\n";

    private static void WriteText(StringBuilder sb, string label, string text)
    {
        var lines = text.Split('\n');
        sb.Append("  - ").Append(label).Append(':');
        if (lines.Length == 1) sb.Append(' ').Append(InlineCode(text)).Append('\n');
        else
        {
            sb.Append('\n');
            foreach (var line in lines) sb.Append("    - ").Append(InlineCode(line)).Append('\n');
        }
    }

    // The approval names its own reasons. The answer of the decision can still ask for a review.
    private static string DecisionReasons(DocDecisionReview? review, DocDecisionExample example) =>
        example.Approval.Status == DocApprovalStatus.NotApproved ? "" : ReviewText(DocDecisionTarget.OwnReview(review, example));

    private static string ReviewText(DocDecisionReview? review)
    {
        if (review is null) return "";
        var status = review.Status == DocReviewStatus.NeedsReview ? "Needs review" : review.Status.ToString();
        return " · " + status + (review.Reasons.Count == 0 ? "" : " — " + string.Join(" ", review.Reasons.Select(EscapeInline)));
    }

    private static string TargetName(DocDecisionTarget target) =>
        (target.Declaration ?? target.Location.Module) + " · " +
        System.Text.RegularExpressions.Regex.Replace(target.Kind, "(?<=[a-z])(?=[A-Z])", " ").ToLowerInvariant();

    private static string TargetAnchor(DocDecisionLocation at) => $"/target/{at.Line}-{at.Column}";

    private static string DecisionLink(DocSystem docs, string id) => ViewFile(docs, DecisionLog) + "#/decision/" + id;

    private static string Location(DocSystem docs, DocDecisionLocation at)
    {
        var label = $"{at.Module} ({at.Line},{at.Column})";
        return LocationUrl(docs, at) is { } url ? $"[{label}]({url})" : label;
    }

    private static string? LocationUrl(DocSystem docs, DocDecisionLocation at) =>
        docs.Modules.FirstOrDefault(m => m.Name == at.Module) is { } module && SourceUrl(module) is { } url
            ? url + "#L" + at.Line : null;

    private static string? FieldDestination(DocSystem docs, DocDecision entry, DocDecisionField field)
    {
        if (field.Decision is { } id)
            return docs.Decisions.Any(d => d.Id == id) ? DecisionLink(docs, id) : null;
        if (field.Destination is not { } destination) return null;
        if (Uri.TryCreate(destination, UriKind.Absolute, out var url))
            return url.Scheme is "http" or "https" ? url.AbsoluteUri.Replace("(", "%28").Replace(")", "%29") : null;
        var project = docs.Modules.FirstOrDefault(m => m.Name == entry.Definition?.Module)?.Project;
        var path = project is null ? destination : project + "/" + destination;
        return "../../" + string.Join("/", path.Split('/').Select(Uri.EscapeDataString));
    }

    internal static HashSet<string> DecisionUrls(DocSystem docs)
    {
        var urls = new HashSet<string>(StringComparer.Ordinal);
        foreach (var entry in docs.Decisions.Where(d => !d.Restricted))
        {
            foreach (var target in entry.Targets.Select(t => t.Location).Append(entry.Definition!))
                if (LocationUrl(docs, target) is { } source) urls.Add(source);
            foreach (var field in entry.Fields)
                if (field.Decision is null && FieldDestination(docs, entry, field) is { } url) urls.Add(url);
        }
        return urls;
    }

    private sealed class DecisionPassages(DocSystem docs, string module)
    {
        private readonly ILookup<DocDecisionLocation, (DocDecisionTarget Target, DocDecision Decision)> _targets =
            docs.Decisions.SelectMany(d => d.Targets.Where(t => t.Location.Module == module)
                .Select(t => (Target: t, Decision: d))).ToLookup(item => item.Target.Location);
        private readonly HashSet<DocDecisionLocation> _written = [];

        public string At(Page page, DocDecisionLocation? location)
        {
            if (location is null || !_targets.Contains(location)) return "";
            var sb = new StringBuilder();
            if (_written.Add(location)) sb.Append(page.Anchor(TargetAnchor(location)));
            foreach (var (target, entry) in _targets[location])
                sb.Append(" · ").Append(entry.Status).Append(" [").Append(EscapeInline(entry.Question!)).Append("](")
                    .Append(DecisionLink(docs, entry.Id!)).Append(')').Append(Status(target));
            return sb.ToString();

            static string Status(DocDecisionTarget target)
            {
                if (target.Example is not { } example) return ReviewText(target.Review);
                var approval = example.Approval;
                return " · " + EscapeInline(example.ApprovalText())
                    + (approval.Reasons.Count == 0 ? "" : " — " + string.Join(" ", approval.Reasons.Select(EscapeInline)))
                    + (approval.Text is { } approved && approved != example.Text ? " Approved: " + InlineCode(approved.Replace("\n", "; ")) : "")
                    + DecisionReasons(target.Review, example);
            }
        }

        public void Remaining(Page page, string? declaration = null)
        {
            var first = true;
            foreach (var group in _targets.OrderBy(g => g.Key.Line).ThenBy(g => g.Key.Column))
            {
                if (_written.Contains(group.Key)) continue;
                var target = group.First().Target;
                if (declaration is not null && (target.Declaration != declaration ||
                    target.Kind is "VerifyRow" or "CheckClause" or "VerifyBlock" or "VerifyForallBlock"))
                    continue;
                if (first) page.Builder.Append(declaration is null ? "## Business decisions\n\n" : "**Business decisions**\n\n");
                first = false;
                page.Builder.Append("- ").Append(TargetName(target)).Append(" · ").Append(Location(docs, group.Key))
                    .Append(At(page, group.Key)).Append('\n');
            }
            if (!first) page.Builder.Append('\n');
        }
    }
}
