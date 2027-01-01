using System.ComponentModel;
using System.Text.Json;
using System.Text.Json.Serialization;
using Spectre.Console;
using Spectre.Console.Cli;
using Trulic.Cli.CommandPolicy;
using Trulic.Cli.Output;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Config;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Docs;
using Trulic.Compiler.Syntax;
using Trulic.Compiler.Syntax.Tree;
using Trulic.Verification;
using static Trulic.Verification.DecisionFingerprintBuilder;

namespace Trulic.Cli.Commands;

public sealed class ListDecisionsCommand : DecisionCommand<DecisionCommands.ListSettings>;
public sealed class ShowDecisionCommand : DecisionCommand<DecisionCommands.ShowSettings>;
public sealed class CheckDecisionsCommand : DecisionCommand<DecisionCommands.Settings>;
public sealed class ReviewDecisionCommand : DecisionCommand<DecisionCommands.ReviewSettings>;
public sealed class AcknowledgeDecisionCommand : DecisionCommand<DecisionCommands.ChangeSettings>;

public abstract class DecisionCommand<T> : Command<T> where T : DecisionCommands.Settings
{
    protected override int Execute(CommandContext context, T settings, CancellationToken cancellationToken) =>
        DecisionCommands.Run(context.Name, settings, cancellationToken);
}

public static class DecisionCommands
{
    public class Settings : CommandSettings
    {
        [CommandOption("--json"), Description("Print the result as JSON")]
        public bool Json { get; init; }
    }

    public sealed class ListSettings : Settings
    {
        [CommandOption("--open"), Description("Include open questions")] public bool Open { get; init; }
        [CommandOption("--needs-review"), Description("Include changed or unreviewed targets")] public bool NeedsReview { get; init; }
        [CommandOption("--unconfirmed"), Description("Include decisions with missing evidence")] public bool Unconfirmed { get; init; }
    }

    public sealed class ShowSettings : Settings
    {
        [CommandArgument(0, "<ID>"), Description("The decision ID from the list")]
        public required string Id { get; init; }
    }

    public class ChangeSettings : Settings
    {
        [CommandArgument(0, "<SELECTION>"), Description("Target selectors or pending changes from the list")]
        public string[] Selection { get; init; } = [];
        [CommandOption("--reviewer <NAME>"), Description("Identify the reviewer")] public string? Reviewer { get; init; }
        [CommandOption("--reason <TEXT>"), Description("Supply a comment or the required acknowledgement reason")] public string? Reason { get; init; }
        [CommandOption("--confirm <TOKEN>"), Description("Record the change shown in this preview")] public string? Confirm { get; init; }
    }

    public sealed class ReviewSettings : ChangeSettings
    {
        [CommandOption("--accept-sampled"), Description("Accept successful sampled evidence on confirmation")]
        public bool AcceptSampled { get; init; }
    }

    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new JsonStringEnumConverter() },
    };

    private sealed record Target(string Selector, DocDecisionLocation Location, string Kind, string? Declaration,
        string Status, IReadOnlyList<string> Reasons, bool Sampled, bool Eligible)
    {
        public Example? Example { get; init; }

        /// <summary>The review without the reasons that the approval of the example states.</summary>
        [JsonIgnore] public string Summary { get; init; } = "";
    }

    private sealed record Case(string? Text, string Result, string? Outcome);

    private sealed record Example(string? Text, string Scope, string Result, string? Outcome, string Approval,
        IReadOnlyList<string> Reasons, string? Approved)
    {
        [JsonIgnore] public string Summary { get; init; } = "";
        public IReadOnlyList<Case>? Cases { get; init; }

        internal static Example? Of(DocDecisionExample? example) => example is null ? null : new(example.Text, example.Scope,
            example.Result.Label(), example.OutcomeText(), example.Approval.Status.ToString(), example.Approval.Reasons, example.Approval.Text)
        {
            Summary = $"{example.ApprovalText()}. {string.Join(" ", example.Approval.Reasons)}".TrimEnd(),
            Cases = example.Cases.Count == 0 ? null : [.. example.Cases.Select(row =>
                new Case(row.Text, row.Result.Label(), DocDecisionExample.OutcomeText(row.Execution, row.Observed)))],
        };
    }

    private static string Remaining(DocDecisionReview? review, DocDecisionExample? example) =>
        review is null ? "" : DocDecisionTarget.OwnReview(review, example) is not { } own ? review.Status.ToString()
            : $"{own.Status}  {string.Join(" ", own.Reasons)}".TrimEnd();

    private sealed record Entry(string Status, bool Restricted, string? Id = null, string? Question = null,
        DocDecisionLocation? Definition = null, IReadOnlyList<DocDecisionField>? Fields = null,
        IReadOnlyList<string>? Reasons = null, Target[]? Targets = null)
    {
        internal bool Unconfirmed { get; init; }
    }
    private sealed record Finding(string Code, string Severity, string Message,
        DocDecisionLocation? Location = null, string? File = null);
    private sealed record Change(string Selector, string ChangeKind, string? Decision = null, string? Approved = null, string? Reason = null);
    private sealed record Choice(string Id, string Selector, string Path, ReviewFile File, DecisionComparison Item, DecisionLedger Project);
    private sealed record Removal(Change Summary, PendingReview Pending, ReviewFile File, DecisionLedger Project);

    private sealed class Report
    {
        internal readonly List<Entry> Entries = [];
        internal readonly List<Finding> Diagnostics = [];
        internal readonly List<Choice> Choices = [];
        internal readonly List<Removal> Removals = [];
        internal bool Incomplete;
        internal int Reused;

        internal void Add(TrulicRoot project, string prefix, CancellationToken cancellationToken)
        {
            if (project.Diagnostics.Any(d => d.Severity == DiagnosticSeverity.Error &&
                (d.Code != DiagnosticCodes.ConfigNoSources || project.ReviewFiles.Count == 0)))
                throw new InvalidDataException("Check the project configuration.");
            var projects = ProjectBoundaries.For(project);
            var sourcePaths = projects is null
                ? [.. project.Sources]
                : project.Sources.Concat(projects.ReferenceFiles).ToArray();
            var sources = new ParsedSource[sourcePaths.Length];
            if (sourcePaths.Length >= 4)
            {
                Parallel.For(0, sourcePaths.Length, new ParallelOptions { CancellationToken = cancellationToken }, i =>
                {
                    var path = sourcePaths[i];
                    sources[i] = ParsedSource.Parse(path, File.ReadAllText(path));
                });
            }
            else
            {
                for (var i = 0; i < sourcePaths.Length; i++)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var path = sourcePaths[i];
                    sources[i] = ParsedSource.Parse(path, File.ReadAllText(path));
                }
            }
            var hidden = new HashSet<Finding>();
            if (sources.Length == 0)
            {
                var orphaned = new DecisionLedger();
                void ReportOrphan(ModuleDiagnostic md) => AddFinding(md, project.Config, hidden);
                orphaned.Load(project.ReviewFiles, ReportOrphan);
                orphaned.FindPending(DecisionIndex.Empty, ReportOrphan);
                AddRemovals(orphaned, prefix);
                return;
            }
            var run = VerifyRunner.RunParsed(sources, project.Directory, project.Config, project.Directory, null,
                cancellationToken, projects: projects, claimedSubdirectories: project.ClaimedSubdirectories,
                reviewFiles: project.ReviewFiles, decisionsOnly: true);
            foreach (var diagnostic in run.ModuleDiagnostics)
            {
                string? file = null;
                if (diagnostic.ModuleName is { } module && run.ModuleFiles.TryGetValue(module, out var source))
                    file = prefix + Path.GetRelativePath(project.Directory, source).Replace('\\', '/');
                AddFinding(diagnostic, project.Config, hidden, file);
            }
            if (run.Analysis is not { } analysis || sources.Any(s => s.Module is null) ||
                run.Diagnostics.Any(d => d.Code == DiagnosticCodes.DuplicateModule))
            {
                Incomplete = true;
                return;
            }
            Reused += run.ReusedRows;
            AddRemovals(run.Ledger, prefix);
            var own = run.ModuleFiles.Keys.ToHashSet(StringComparer.Ordinal);
            var docs = DocSystemBuilder.Decisions(analysis.Decisions, own)
                .Where(d => !d.Restricted).ToDictionary(d => d.Id!, StringComparer.Ordinal);
            foreach (var decision in analysis.Decisions.Entries.Where(d => own.Contains(d.Module)))
            {
                var name = DocSystemBuilder.DecisionId(decision);
                var id = prefix + name;
                var status = decision.Review?.Status.ToString() ?? (decision.Settled ? "Unconfirmed" : "Open");
                var path = Path.ChangeExtension(run.ModuleFiles[decision.Module], ".decisions.json");
                var targets = new List<Target>();
                foreach (var target in decision.Targets)
                {
                    var at = target.Owner.Location;
                    var selector = $"{id}@{target.Module}:{at.Line}:{at.Column}";
                    var item = run.DecisionReviews.SingleOrDefault(r => r.Target == target);
                    if (item is not null && run.Ledger.Files.TryGetValue(path, out var file))
                        Choices.Add(new(id, selector, path, file, item, run.Ledger));
                    targets.Add(new(selector, new(target.Module, at.Line, at.Column), target.Owner.Kind.ToString(),
                        target.Declaration, target.Review?.Status.ToString() ?? status, target.Review?.Reasons ?? [],
                        item?.Evidence?.Sampled == true, item?.Eligible == true)
                    { Example = Example.Of(target.Example), Summary = target.Review is null ? status : Remaining(target.Review, target.Example) });
                }
                var unconfirmed = status == "Unconfirmed" || run.DecisionReviews.Any(r => r.Decision == decision && r.Unconfirmed);
                if (decision.Restricted) Entries.Add(new(status, true) { Unconfirmed = unconfirmed });
                else
                {
                    var doc = docs[name];
                    Entries.Add(new(status, false, id, doc.Question, doc.Definition, doc.Fields, doc.Review?.Reasons, [.. targets]) { Unconfirmed = unconfirmed });
                }
            }
        }

        private void AddRemovals(DecisionLedger ledger, string prefix)
        {
            foreach (var change in ledger.Pending)
                Removals.Add(new(new(prefix + change.Selector, change.Change,
                    change.Decision is { } decision ? prefix + DocSystemBuilder.DecisionId(decision) : null, change.Approval?.Text, change.Approval?.Reason),
                    change, ledger.Files[change.Path], ledger));
        }

        private void AddFinding(ModuleDiagnostic md, TrulicProjectConfig config, HashSet<Finding> hidden, string? file = null)
        {
            var d = md.Diagnostic;
            var decision = d.Code is DiagnosticCodes.InvalidDecision or DiagnosticCodes.InvalidDecisionReference
                or DiagnosticCodes.OpenBusinessQuestion or DiagnosticCodes.RestrictedDecision
                or DiagnosticCodes.DecisionNeedsReview or DiagnosticCodes.DecisionApprovalLost
                or DiagnosticCodes.DecisionUnconfirmed or DiagnosticCodes.InvalidDecisionReview
                || d.Code == DiagnosticCodes.FulfillsUnknownTracker && d.Message.Contains("decision", StringComparison.Ordinal);
            if (!decision)
            {
                if (d.Severity == DiagnosticSeverity.Error && md is not VerificationDiagnostic) Incomplete = true;
                return;
            }
            if (d.Severity == DiagnosticSeverity.Error) Incomplete = true;
            if (!TrulicProjectConfigLoader.TryApplyOverride(d, config, out var effective)) return;
            var finding = new Finding(d.Code, effective.Severity.ToString(), d.Message);
            if (!d.RestrictedDecision && md.ModuleName is { } module)
                finding = finding with { File = file, Location = new(module, d.Location.Line, d.Location.Column) };
            if (d.RestrictedDecision && !hidden.Add(finding)) return;
            Diagnostics.Add(finding);
        }
    }

    private static void Write(string line) => CliOutput.WriteUnwrapped(AnsiConsole.Console, line);

    internal static int Run(string action, Settings settings, CancellationToken cancellationToken)
    {
        try
        {
            if (settings is ChangeSettings changeSettings)
            {
                var missing = CommandPolicyFunctions.Review(changeSettings.Selection.Length > 0,
                    !string.IsNullOrWhiteSpace(changeSettings.Reviewer), action == "acknowledge",
                    !string.IsNullOrWhiteSpace(changeSettings.Reason));
                if (missing == Missing.SelectionOrReviewer)
                    throw new InvalidDataException("Select the targets and supply --reviewer.");
                if (missing == Missing.Reason)
                    throw new InvalidDataException("Supply --reason for the acknowledgement.");
            }
            var root = TrulicRoot.Find(CommandInput.StartDirectory) ?? throw new InvalidDataException("No trulic.json found.");
            var report = new Report();
            if (root.IsWorkspace)
            {
                if (root.HasErrors) throw new InvalidDataException("Check the workspace configuration.");
                foreach (var member in root.Members)
                    report.Add(member, Path.GetRelativePath(root.Directory, member.Directory).Replace('\\', '/') + "/", cancellationToken);
            }
            else report.Add(root, "", cancellationToken);

            var all = report.Entries.OrderBy(e => e.Id, StringComparer.Ordinal).ToArray();
            var shown = all.Where(e => settings switch
            {
                ShowSettings show => e.Id == show.Id,
                ListSettings list => CommandPolicyFunctions.IncludeDecision(list.Open, list.NeedsReview,
                    list.Unconfirmed, e.Status, e.Unconfirmed),
                _ => true,
            }).ToArray();
            if (action == "show" && shown.Length != 1) throw new InvalidDataException("Unknown decision.");
            if (settings is ChangeSettings mutation)
            {
                if (report.Incomplete) throw new InvalidDataException("The project analysis is incomplete.");
                return Apply(action, mutation.Selection.Distinct(StringComparer.Ordinal).ToArray(), mutation, report, cancellationToken);
            }
            var pending = report.Removals.Select(r => r.Summary).ToArray();
            if (settings.Json)
                Write(JsonSerializer.Serialize(new
                {
                    total = Totals(all), filtered = Totals(shown), decisions = shown,
                    pending, diagnostics = report.Diagnostics, report.Incomplete, report.Reused,
                }, Options));
            else
            {
                if (action != "check")
                    foreach (var entry in shown) Describe(entry);
                Write($"{shown.Length} of {all.Length} decisions, {CountTargets(shown)} of {CountTargets(all)} public targets.");
                foreach (var change in pending)
                {
                    Write($"{change.Selector}  {change.ChangeKind} requires acknowledgement.");
                    if (change.Decision is { } decision) Lines("  ", $"{decision}  Approval lost. {change.Reason} No current result.", Approved(change));
                }
                foreach (var d in report.Diagnostics)
                {
                    var at = d.Location is { } loc ? $"{d.File ?? loc.Module}({loc.Line},{loc.Column}) " : "";
                    Write($"{d.Severity} {d.Code}  {at}{d.Message}");
                }
                if (report.Incomplete) Write("Project analysis incomplete.");
            }
            return CommandPolicyFunctions.DecisionFails(report.Incomplete, action == "check",
                report.Diagnostics.Any(d => d.Severity == "Error")) ? 1 : 0;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            var error = ex is InvalidDataException ? ex.Message : "Could not read or write the project files.";
            Write(settings.Json ? JsonSerializer.Serialize(new { error }, Options) : error);
            return 1;
        }
    }

    private static int CountTargets(Entry[] entries) => entries.Sum(e => e.Targets?.Length ?? 0);
    private static object Totals(Entry[] entries) => new
    {
        decisions = entries.Length, publicTargets = CountTargets(entries),
        open = entries.Count(e => e.Status == "Open"), needsReview = entries.Count(e => e.Status == "NeedsReview"),
        unconfirmed = entries.Count(e => e.Unconfirmed), current = entries.Count(e => e.Status == "Current"),
    };

    private static void Describe(Entry entry)
    {
        if (entry.Restricted) { Write("Restricted decision · " + entry.Status); return; }
        Write($"{entry.Id}  {entry.Status}  {entry.Question}");
        if (entry.Definition is { } at) Write($"  {at.Module}:{at.Line}:{at.Column}");
        foreach (var field in entry.Fields ?? []) Write($"  {field.Kind}  {field.Text} {field.Reason}".TrimEnd());
        foreach (var t in entry.Targets!)
        {
            Write($"  {t.Selector}  {t.Kind} {t.Declaration}  {t.Summary}");
            if (t.Example is { } example) Lines("    ", example.Summary, Texts(example));
        }
    }

    private static (string, string)[] Approved(Change change) => [("Approved", change.Approved ?? "The text is not available.")];

    private static (string, string)[] Texts(Example example)
    {
        var texts = new List<(string, string)>();
        if (example.Approved is { } approved && approved != example.Text) texts.Add(("Approved", approved));
        if (example.Cases is { } cases) texts.Add(("Current", string.Join("\n", cases.Select(row => $"{row.Text ?? "Text not available"} · {Ending(row.Result, row.Outcome)}"))));
        else if (example.Text is { } text) texts.Add(("Current", text));
        texts.Add(("Result", Ending(example.Result, example.Cases is null ? example.Outcome : null)));
        return [.. texts];

        static string Ending(string result, string? outcome) => outcome is null ? result : $"{result}, {outcome}";
    }

    private static void Lines(string indent, string heading, params (string Label, string Text)[] parts)
    {
        foreach (var line in Lines(heading, parts)) Write(indent + line);
    }

    private static IEnumerable<string> Lines(string heading, params (string Label, string Text)[] parts)
    {
        yield return heading;
        foreach (var (label, text) in parts)
        {
            var lines = text.Split('\n');
            for (var i = 0; i < lines.Length; i++)
                yield return (i == 0 ? $"{label}: ".PadRight(10) : new string(' ', 10)) + lines[i];
        }
    }

    private static string Passage(DecisionTarget target)
    {
        var scope = target.Owner;
        if (scope.Kind == SyntaxKind.ModuleHeader) scope = scope.Parent!;
        else if (scope.Kind != SyntaxKind.FieldDeclaration)
            while (scope.Parent is { Kind: not (SyntaxKind.Module or SyntaxKind.SourceFile) } parent)
                scope = parent;
        var tokens = scope.DescendantTokens().Where(t => t.Kind is not (TokenKind.DocComment or TokenKind.Newline)
            && t.FirstAncestor(SyntaxKind.DecisionGroup) is null && t.FirstAncestor(SyntaxKind.DecisionDefinition) is null);
        return string.Join(" ", tokens.Select(t => t.Text));
    }

    private static string Preview(Choice choice)
    {
        var (decision, target) = (choice.Item.Decision, choice.Item.Target);
        var review = target.Review!;
        if (decision.Restricted) return "Restricted decision · " + review.Status;
        var parts = new List<(string, string)>
        {
            ("Question", decision.Question),
            ("Answer", decision.Definition!.Details.First(f => f.Key == "decision").Text!),
        };
        if (Example.Of(target.Example) is { } example)
        {
            parts.AddRange(Texts(example));
            parts.Add(("Approval", example.Summary));
        }
        else parts.Add(("Rule", Passage(target)));
        parts.Add(("Review", Remaining(review, target.Example)));
        return string.Join("\n", Lines(choice.Selector, [.. parts]));
    }

    private static int Apply(string action, string[] ids, ChangeSettings settings, Report report, CancellationToken cancellationToken)
    {
        var choices = new List<Choice>();
        var removals = new List<Removal>();
        foreach (var id in ids)
        {
            if (action == "review")
            {
                var matches = report.Choices.Where(c => c.Id == id || c.Selector == id).ToArray();
                if (matches.Length != 1) throw new InvalidDataException("Select one target per selector. Use the list for exact locations.");
                choices.Add(matches[0]);
            }
            else
            {
                var matches = report.Removals.Where(r => r.Summary.Selector == id).ToArray();
                if (matches.Length != 1) throw new InvalidDataException("Select a pending change from the list.");
                removals.Add(matches[0]);
            }
        }
        if (choices.Distinct().Count() != choices.Count)
            throw new InvalidDataException("Select each target once.");
        var sampled = choices.Any(c => c.Item.Evidence?.Sampled == true);
        var eligible = choices.All(c => c.Item.Eligible);
        var changes = choices.Select(Preview).Concat(removals.Select(r => string.Join("\n", Lines(r.Summary.Selector + " · " + r.Summary.ChangeKind,
            r.Summary.Decision is { } name ? [("Decision", name), .. Approved(r.Summary)] : [])))).ToArray();
        var files = new Dictionary<string, (ReviewFile File, DecisionLedger Project)>(ProjectFolders.Comparer);
        var retained = new Dictionary<ReviewedTarget, DecisionFingerprint>(ReferenceEqualityComparer.Instance);
        foreach (var choice in choices) files[choice.Path] = (choice.File, choice.Project);
        foreach (var removal in removals) files[removal.Pending.Path] = (removal.File, removal.Project);
        var renames = new Dictionary<(string Path, string Definition, string Decision), string>();
        var replaced = new HashSet<(DecisionLedger Project, ReviewSubject Subject)>();
        // A new name on just one approval would make the other matches look like detachments.
        foreach (var other in report.Choices)
        {
            if (other.Item.Previous is not { } prior) continue;
            var old = prior.Fingerprint;
            var now = other.Item.Current;
            var decision = old.Decision != now.Decision && choices.Any(c => c.Item.Decision == other.Item.Decision);
            if (decision) renames[(other.Path, old.Definition, old.Decision)] = now.Decision;
            var declaration = old.Declaration != now.Declaration && !other.Project.LiveSubjects.Contains(ReviewSubject.Of(prior)) &&
                choices.Any(c => c.Project == other.Project &&
                    c.Item.Current.Module == now.Module && c.Item.Current.Declaration == now.Declaration);
            if (declaration) replaced.Add((other.Project, ReviewSubject.Of(prior)));
            if (choices.Contains(other)) continue;
            if (!decision && !declaration) continue;
            files[other.Path] = (other.File, other.Project);
            retained[prior] = old with
            {
                Decision = decision ? now.Decision : old.Decision,
                Declaration = declaration ? now.Declaration : old.Declaration,
            };
        }
        // Another file can still list the old name as a function that exists. The function can get that name back.
        foreach (var (project, subject) in replaced)
            foreach (var (path, file) in project.Files)
                if (file.OtherSubjects.Contains(subject)) files.TryAdd(path, (file, project));
        // The rule of the function and the equal examples only help to find an example. Its approval does not cover them.
        foreach (var other in report.Choices)
        {
            if (other.Item.Previous is not { } prior || other.Item.Evidence is null || choices.Contains(other) || !files.ContainsKey(other.Path)) continue;
            var old = retained.GetValueOrDefault(prior, prior.Fingerprint);
            var now = other.Item.Current;
            if (old.Declaration != now.Declaration) continue;
            retained[prior] = old with
            {
                Subject = now.Subject,
                Peers = old.Content == now.Content ? other.Project.Fingerprints!.Peers(other.Item.Target) : old.Peers,
            };
        }
        // A detached peer still belongs to the renamed decision until the reviewer acknowledges it.
        foreach (var removal in report.Removals)
        {
            var prior = removal.Pending.Previous;
            if (renames.TryGetValue((removal.Pending.Path, prior.Fingerprint.Definition, prior.Fingerprint.Decision), out var name))
                retained[prior] = prior.Fingerprint with { Decision = name };
        }
        foreach (var removal in removals)
        {
            var old = removal.Pending.Previous.Fingerprint;
            foreach (var choice in report.Choices.Where(c => c.Path == removal.Pending.Path))
            {
                if (choice.Item.Previous is not { } prior) continue;
                var kept = prior.Fingerprint;
                if (kept.Definition == old.Definition && kept.Decision == old.Decision &&
                    kept.Module == old.Module && kept.Kind == old.Kind &&
                    (choice.Item.Evidence is null || kept.Declaration == old.Declaration) &&
                    kept.PeerCount > choice.Item.Current.PeerCount)
                    retained[prior] = retained.GetValueOrDefault(prior, kept) with { PeerCount = choice.Item.Current.PeerCount };
            }
        }
        var confirmation = Digest(new
        {
            action, ids, settings.Reviewer, settings.Reason, changes, sampled,
            files = files.Values.Select(f => f.File),
            targets = choices.Select(c => c.Item.Current),
            retained = retained.Select(p => new { p.Key, p.Value }),
            pending = removals.Select(r => r.Pending.Previous),
        });
        var confirmed = settings.Confirm is not null;
        if (confirmed)
        {
            if (!eligible || settings.Confirm != confirmation) throw new InvalidDataException("Review unavailable or stale. Preview the selection again.");
            if (sampled && settings is not ReviewSettings { AcceptSampled: true }) throw new InvalidDataException("Sampled evidence requires --accept-sampled.");
            cancellationToken.ThrowIfCancellationRequested();
            var today = DateOnly.FromDateTime(DateTime.UtcNow);
            var writes = new List<DecisionLedger.Update>();
            foreach (var (path, (file, project)) in files)
            {
                var selected = choices.Where(c => c.Path == path).ToArray();
                var removed = removals.Where(r => r.Pending.Path == path).ToArray();
                var keep = file.Reviews.Where(p => !selected.Any(c => ReferenceEquals(c.Item.Previous, p))
                    && !removed.Any(r => ReferenceEquals(r.Pending.Previous, p)))
                    .Select(p => retained.TryGetValue(p, out var identity) ? p with { Fingerprint = identity } : p);
                var added = selected.Select(c => project.Reviewed(c.Item, settings.Reviewer!, today, settings.Reason));
                var updated = file.WithReviews([.. keep, .. added], project);
                if (removed.Length > 0) updated = updated with
                {
                    LastAcknowledgement = new(removed.Select(r => r.Summary.Selector).ToArray(), settings.Reviewer!, today, settings.Reason!),
                };
                writes.Add(new(path, file, updated));
            }
            DecisionLedger.Save(writes);
        }
        if (settings.Json) Write(JsonSerializer.Serialize(new { changes, eligible, sampled, confirmed, confirmation }, Options));
        else
        {
            foreach (var line in changes.SelectMany(change => change.Split('\n'))) Write(line);
            if (sampled) Write("Sampled evidence. Add --accept-sampled to approve it.");
            Write(confirmed ? "Recorded." : eligible ? $"Repeat the command with --confirm {confirmation}" : "Review unavailable.");
        }
        return eligible ? 0 : 1;
    }
}
