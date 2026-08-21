using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using YamlDotNet.Core;
using YamlDotNet.RepresentationModel;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// Reads the GitHub workflows and reports every pull-request workflow that can
/// still spend runner minutes it does not owe. Backs the CI gate in
/// <see cref="WorkflowDraftGuardTests"/>.
/// </summary>
/// <remarks>
/// <para>Three rules, all derived from the files.</para>
/// <list type="number">
/// <item>Every job in a pull-request workflow carries the draft guard, so a
/// draft pull request starts nothing.</item>
/// <item>Every such workflow lists <c>ready_for_review</c> among its activity
/// types, so marking a draft ready starts the run the guard deferred.</item>
/// <item>Every such workflow declares a per-ref concurrency group that cancels
/// in progress, so a superseded head stops instead of finishing.</item>
/// </list>
/// <para>
/// <b>Rules 1 and 2 are one mitigation, and either alone is worse than
/// neither.</b> The guard with the default activity types is the dangerous
/// half: <c>ready_for_review</c> is not a default, so the run the guard defers
/// is never started by anything, and a pull request reaches review with no CI
/// at all. The gate therefore refuses to accept either half on its own.
/// </para>
/// <para>
/// The guard reads <c>false</c> on a push too, and that is why the jobs stay
/// live outside pull requests. GitHub coerces both sides of <c>==</c> to a
/// number when their types differ, and casts <c>null</c> and <c>false</c> alike
/// to <c>0</c>. On a push there is no <c>pull_request</c> object, so the guard
/// compares <c>0 == 0</c> and the job runs.
/// </para>
/// <para>
/// Every expression is compared as exact literal text, against a named set of
/// spellings. A condition outside that set is refused and reported, never
/// interpreted. A gate that guessed at an expression would credit a job whose
/// guard does not hold, and a wrong credit here stops CI everywhere without
/// saying so. Reading an expression properly needs #833.
/// </para>
/// <para>
/// The detector is the one place that leans the other way. Deciding whether a
/// workflow runs on pull requests must never under-detect, because a workflow
/// the gate drops is a workflow with no gate. So an <c>on:</c> block in a shape
/// this reader cannot classify is reported rather than skipped. That is the
/// opposite lean from <see cref="WorkflowCrashDumps"/>, whose detector must
/// tolerate hidden commands; here nothing is hidden, so nothing is excused.
/// </para>
/// </remarks>
internal static class WorkflowDraftGuards
{
    /// <summary>
    /// Stands in for a value that is present and unreadable. It can never equal
    /// a real activity type, a real condition or a real group, so a shape the
    /// reader does not understand is refused rather than matched.
    /// </summary>
    private const string UnknownMarker = "\u0002";

    /// <summary>The activity type that starts the run the draft guard defers.</summary>
    private const string ReadyForReview = "ready_for_review";

    /// <summary>
    /// The triggers that fire on a pull request. Both carry
    /// <c>github.event.pull_request</c>, so both can start a run on a draft.
    /// </summary>
    /// <remarks>
    /// <c>pull_request_target</c> is here even though this repo declares none.
    /// A gate that only knows the triggers already committed is a gate that a
    /// new workflow walks past.
    /// </remarks>
    private static readonly HashSet<string> PullRequestTriggers = new(StringComparer.Ordinal)
    {
        "pull_request",
        "pull_request_target",
    };

    /// <summary>
    /// The conditions that skip a draft pull request, each matched whole.
    /// </summary>
    /// <remarks>
    /// A condition the gate cannot classify exactly is one it cannot vouch for,
    /// so it is refused rather than read. A second clause is refused too: the
    /// gate cannot tell whether <c>A &amp;&amp; B</c> still skips a draft
    /// without evaluating it, and evaluating expressions needs #833.
    /// </remarks>
    private static readonly HashSet<string> DraftGuards = new(StringComparer.Ordinal)
    {
        "github.event.pull_request.draft == false",
        "${{ github.event.pull_request.draft == false }}",
    };

    /// <summary>
    /// The one concurrency group the gate reads: this workflow, on this ref.
    /// </summary>
    /// <remarks>
    /// Narrower than per-ref shares a group across workflows, so one workflow's
    /// new head cancels another's. Wider than per-ref — a constant, or a group
    /// keyed on the run id — either cancels an unrelated branch or cancels
    /// nothing. Only this shape cancels exactly the superseded head.
    /// </remarks>
    private const string ConcurrencyGroupShape =
        @"^\$\{\{\s*github\.workflow\s*\}\}-\$\{\{\s*github\.ref\s*\}\}$";

    /// <summary>
    /// The shape of an event name: lowercase letters and underscores. Every
    /// event GitHub defines is written this way.
    /// </summary>
    /// <remarks>
    /// This decides whether a value in event-name position is a name at all,
    /// not whether it is an event GitHub defines. Answering the second question
    /// needs the list of events, and a hand-kept copy of an external contract
    /// is exactly what #846 warns decays. A shape refuses `42` without pretending
    /// to know what `push` means.
    /// </remarks>
    private const string EventNameShape = "^[a-z][a-z_]*$";

    /// <summary>
    /// The words YAML 1.1 resolves to a boolean or to null. Each one matches
    /// the shape above and names no event, so a bare <c>on: true</c> is refused
    /// rather than read as an event called "true".
    /// </summary>
    private static readonly HashSet<string> YamlWordsThatNameNoEvent = new(StringComparer.Ordinal)
    {
        "true",
        "false",
        "null",
        "on",
        "off",
        "yes",
        "no",
    };

    /// <summary>
    /// The one fault for an <c>on:</c> entry the reader cannot read as a name.
    /// A sequence entry and a mapping key reach it the same way.
    /// </summary>
    private const string UnreadableEventEntry =
        "lists an `on:` entry the gate cannot read as an event name, so it cannot tell "
        + "whether it runs on pull requests";

    /// <summary>
    /// Reports one line for each fault in a pull-request workflow. An empty
    /// string means every such workflow starts nothing on a draft, resumes when
    /// the draft is marked ready, and cancels a superseded head.
    /// </summary>
    public static string UnguardedJobReport(IEnumerable<(string Workflow, string Yaml)> workflows)
    {
        var lines = new List<string>();

        foreach (var (name, yaml) in workflows)
        {
            var workflow = Workflow.Parse(yaml);
            if (workflow.Unreadable is not null)
            {
                lines.Add(name + " cannot be read as YAML: " + workflow.Unreadable);
                continue;
            }

            lines.AddRange(Faults(workflow).Select(fault => name + " " + fault));
        }

        return string.Join("\n", lines);
    }

    /// <summary>
    /// Names each job the gate checks, as <c>&lt;workflow&gt; job '&lt;name&gt;'</c>.
    /// An empty result means the gate asserts nothing, so callers must refuse it.
    /// </summary>
    public static IReadOnlyList<string> GuardedJobs(IEnumerable<(string Workflow, string Yaml)> workflows) =>
        workflows
            .SelectMany(entry => Workflow.Parse(entry.Yaml) is { Triggers.Count: > 0 } workflow
                ? workflow.Jobs.Select(job => Name(entry.Workflow, job))
                : [])
            .ToList();

    /// <summary>
    /// Reports whether the workflow fires on a pull request. Backs the
    /// per-workflow guard against a gate that quietly stops checking.
    /// A mention in a comment is not a trigger, so the parsed mapping decides.
    /// </summary>
    public static bool RunsOnPullRequests(string yaml) => Workflow.Parse(yaml).Triggers.Count > 0;

    /// <summary>
    /// Names every job the workflow declares, in file order.
    /// </summary>
    public static IReadOnlyList<string> JobNames(string yaml) =>
        Workflow.Parse(yaml).Jobs.Select(job => job.Name).ToList();

    /// <summary>
    /// Every key the pull-request triggers declare, tagged by the trigger that
    /// declares it. The keys come from the committed workflows, not from this
    /// reader, so a key the reader never mentions still appears.
    /// </summary>
    /// <remarks>
    /// The completeness check over this reader's own members cannot see a key
    /// the reader never reads. No mention, no member, and so no missing row.
    /// This is the other side of that comparison, and it comes from the files.
    /// A key that narrows when a workflow fires — <c>paths</c>, say — changes
    /// what the gate is claiming, and has to be answered rather than absorbed.
    /// </remarks>
    public static IReadOnlyList<string> KeysOnPullRequestTriggers(
        IEnumerable<(string Workflow, string Yaml)> workflows) =>
        workflows
            .SelectMany(entry => Workflow.Parse(entry.Yaml).Triggers)
            .SelectMany(trigger => trigger.Keys.Select(key => trigger.Name + ":" + key))
            .Distinct(StringComparer.Ordinal)
            .OrderBy(key => key, StringComparer.Ordinal)
            .ToList();

    private static string Name(string workflow, Job job) => workflow + " job '" + job.Name + "'";

    /// <summary>
    /// Names what a pull-request workflow misses. A workflow with no
    /// pull-request trigger is not this gate's subject and reports nothing.
    /// </summary>
    private static List<string> Faults(Workflow workflow)
    {
        // A workflow the reader cannot classify is reported and nothing else is
        // claimed about it. Falling through would run the job and concurrency
        // rules over a file whose triggers were never established, and a rule
        // that passes over an empty trigger list passes vacuously.
        if (workflow.Fault is not null)
        {
            return [workflow.Fault];
        }

        var faults = new List<string>();
        if (workflow.Triggers.Count == 0)
        {
            return faults;
        }

        faults.AddRange(workflow.Triggers.SelectMany(TriggerFaults));
        faults.AddRange(ConcurrencyFaults(workflow.Concurrency));

        // A workflow whose jobs cannot be read has no job the gate can credit.
        // Reporting that is the only honest answer, because the alternative is
        // an empty job list that passes every job-level rule vacuously.
        if (workflow.Jobs.Count == 0)
        {
            faults.Add("declares no job the gate can read, so the draft guard cannot be checked");
        }

        faults.AddRange(workflow.Jobs.SelectMany(JobFaults));

        return faults;
    }

    /// <summary>
    /// Names what a trigger misses. The activity types decide whether the run
    /// the draft guard defers is ever started.
    /// </summary>
    private static IEnumerable<string> TriggerFaults(Trigger trigger)
    {
        if (trigger.Unreadable is not null)
        {
            yield return "declares `on: " + trigger.Name + "` as " + trigger.Unreadable
                + ", so the gate cannot read its activity types";
            yield break;
        }

        if (trigger.TypesUnreadable is not null)
        {
            yield return "declares `on: " + trigger.Name + "` with a `types` value the gate "
                + "cannot read (" + trigger.TypesUnreadable + "), so it cannot tell which "
                + "activity types start a run. Write it as a list: [opened, synchronize, "
                + "reopened, " + ReadyForReview + "]";
            yield break;
        }

        if (trigger.Types is null)
        {
            yield return "declares `on: " + trigger.Name + "` with no `types`, so it keeps "
                + "GitHub's defaults (opened, synchronize, reopened) and never fires when a "
                + "draft is marked ready. Add `types: [opened, synchronize, reopened, "
                + ReadyForReview + "]`";
            yield break;
        }

        if (!trigger.Types.Contains(ReadyForReview, StringComparer.Ordinal))
        {
            yield return "lists `on: " + trigger.Name + "` types [" + string.Join(", ", trigger.Types)
                + "], and " + ReadyForReview + " is not among them, so marking a draft ready "
                + "fires nothing and the guarded jobs never run";
        }
    }

    /// <summary>
    /// Names what the concurrency block misses. Both the group and the cancel
    /// switch are read as exact text; either one wrong keeps the waste.
    /// </summary>
    private static IEnumerable<string> ConcurrencyFaults(Concurrency? concurrency)
    {
        if (concurrency is null)
        {
            yield return "declares no `concurrency` block, so a superseded head runs to "
                + "completion beside the head that replaced it";
            yield break;
        }

        if (concurrency.Group is null
            || !Regex.IsMatch(concurrency.Group, ConcurrencyGroupShape))
        {
            yield return "declares a `concurrency.group` the gate does not read, so it cannot "
                + "tell which runs it cancels. Write it exactly as "
                + "`${{ github.workflow }}-${{ github.ref }}`";
        }

        if (!IsTrue(concurrency.CancelInProgress))
        {
            yield return "does not set `concurrency.cancel-in-progress: true`, so a superseded "
                + "head queues behind its replacement instead of stopping";
        }
    }

    /// <summary>
    /// Names what a job misses. Every job in a pull-request workflow is the
    /// subject, including one that only gathers other jobs' results.
    /// </summary>
    /// <remarks>
    /// A job that only waits on others would already skip when they skip, so
    /// its own guard changes no run. It is still required, because that reason
    /// is a fact about today's <c>needs</c> graph rather than about the job,
    /// and the gate must not depend on a graph it does not read.
    /// </remarks>
    private static IEnumerable<string> JobFaults(Job job)
    {
        if (!job.IsMapping)
        {
            yield return "job '" + job.Name + "' is not a mapping, so the gate cannot read its "
                + "condition";
            yield break;
        }

        if (job.If is null)
        {
            yield return "job '" + job.Name + "' carries no draft guard, so it runs the full "
                + "matrix on a draft pull request. Add "
                + "`if: github.event.pull_request.draft == false`";
            yield break;
        }

        if (!DraftGuards.Contains(job.If.Trim()))
        {
            yield return "job '" + job.Name + "' carries a condition the gate cannot vouch for: `"
                + Describe(job.If) + "`. The gate reads only "
                + "`github.event.pull_request.draft == false`, with or without `${{ }}`";
        }
    }

    /// <summary>
    /// Reads a switch that must be on. Only the literal <c>true</c> counts, so
    /// an expression the gate cannot evaluate is refused rather than credited.
    /// </summary>
    private static bool IsTrue(string? value) =>
        value is not null && value.Equals("true", StringComparison.OrdinalIgnoreCase);

    /// <summary>The first line of a message, so one fault is one report line.</summary>
    private static string OneLine(string message) =>
        Regex.Replace(message, @"\s+", " ").Trim();

    /// <summary>
    /// Renders a value for the report. The unknown marker is a control
    /// character, so a value carrying it is described in words instead.
    /// </summary>
    /// <remarks>
    /// A report that interpolates the marker prints something the reader cannot
    /// see. The gate would then fail with a message that says nothing at the
    /// moment it matters most.
    /// </remarks>
    private static string Describe(string value) =>
        value.Contains(UnknownMarker, StringComparison.Ordinal)
            ? "a value the gate cannot read as text"
            : OneLine(value);

    /// <summary>
    /// Reports whether a value in event-name position is a name at all.
    /// </summary>
    private static bool NamesAnEvent(string value) =>
        Regex.IsMatch(value, EventNameShape) && !YamlWordsThatNameNoEvent.Contains(value);

    private sealed record Job(string Name, string? If, bool IsMapping);

    private sealed record Trigger(
        string Name,
        IReadOnlyList<string>? Types,
        string? Unreadable,
        string? TypesUnreadable,
        List<string> Keys);

    private sealed record Concurrency(string? Group, string? CancelInProgress);

    private sealed record Workflow(
        List<Trigger> Triggers,
        Concurrency? Concurrency,
        List<Job> Jobs,
        string? Unreadable,
        string? Fault)
    {
        /// <summary>
        /// Reads a workflow with a real YAML parser. Comments, quoting, key
        /// order, flow style and block scalars are its problem.
        /// </summary>
        /// <remarks>
        /// The <c>on</c> key is read as the two-letter string it is written as.
        /// YAML 1.1 resolves a bare <c>on</c> to a boolean, and a reader that
        /// let that happen would find no trigger in any file here and pass
        /// every workflow vacuously. The representation model keeps the scalar
        /// text, and <see cref="ReadTriggers"/> is where that is pinned.
        /// </remarks>
        public static Workflow Parse(string yaml)
        {
            var stream = new YamlStream();
            try
            {
                stream.Load(new StringReader(yaml));
            }
            catch (YamlException error)
            {
                // A stack trace is not a refusal. The gate must name the file.
                return new Workflow([], null, [], OneLine(error.Message), null);
            }

            // A document that parses is not yet a workflow. Neither shape below
            // carries an `on:` or a `jobs:` to read, so neither can be credited
            // as a workflow that does not run on pull requests.
            if (stream.Documents.Count == 0)
            {
                return new Workflow([], null, [], null,
                    "is empty, so the gate can read no trigger and no job from it");
            }

            if (stream.Documents[0].RootNode is not YamlMappingNode root)
            {
                return new Workflow([], null, [], null,
                    "is not a mapping at its root, so the gate can read no trigger and no "
                    + "job from it");
            }

            var (triggers, fault) = ReadTriggers(root);

            return new Workflow(
                triggers,
                ReadConcurrency(root),
                ReadJobs(root),
                null,
                fault);
        }

        /// <summary>
        /// Every pull-request trigger the workflow declares, or the one fault
        /// that stops the reader deciding.
        /// </summary>
        /// <remarks>
        /// <para>
        /// This is the detector, and it must never under-report. A workflow it
        /// drops is a workflow with no gate, and it drops with no line in the
        /// report to notice. So every shape it cannot classify returns a fault
        /// rather than an empty list, because an empty list is also what a
        /// correctly classified non-pull-request workflow returns.
        /// </para>
        /// <para>
        /// GitHub allows three shapes for <c>on:</c>. A mapping names each
        /// trigger and can configure it. A sequence and a bare scalar name
        /// triggers and configure nothing, so both take the default activity
        /// types, which is a real answer rather than a refusal.
        /// </para>
        /// <para>
        /// A name that is not a pull-request trigger is classified, not
        /// refused. Membership in a known set is decidable for a name, so
        /// refusing every <c>on: push</c> would fire on valid files and buy
        /// nothing. A value that is not a name at all is a different question,
        /// and that one is refused.
        /// </para>
        /// </remarks>
        private static (List<Trigger> Triggers, string? Fault) ReadTriggers(YamlMappingNode root)
        {
            if (!root.Children.TryGetValue(new YamlScalarNode("on"), out var node))
            {
                return ([], "declares no `on:` block, so the gate cannot tell whether it runs "
                    + "on pull requests");
            }

            var triggers = new List<Trigger>();

            switch (node)
            {
                case YamlMappingNode mapping:
                    foreach (var entry in mapping.Children)
                    {
                        if (entry.Key is not YamlScalarNode { Value: not null } key
                            || !NamesAnEvent(key.Value))
                        {
                            return ([], UnreadableEventEntry);
                        }

                        if (PullRequestTriggers.Contains(key.Value))
                        {
                            triggers.Add(ReadTrigger(key.Value, entry.Value));
                        }
                    }

                    return (triggers, null);

                case YamlSequenceNode sequence:
                    foreach (var entry in sequence.Children)
                    {
                        if (entry is not YamlScalarNode { Value: not null } name
                            || !NamesAnEvent(name.Value))
                        {
                            return ([], UnreadableEventEntry);
                        }

                        if (PullRequestTriggers.Contains(name.Value))
                        {
                            triggers.Add(new Trigger(name.Value, null, null, null, []));
                        }
                    }

                    return (triggers, null);

                // `on:` with nothing under it fires on nothing at all.
                case YamlScalarNode { Value: null or "" }:
                    return ([], "declares an `on:` block with no value, so the gate cannot "
                        + "tell whether it runs on pull requests");

                case YamlScalarNode scalar when !NamesAnEvent(scalar.Value!):
                    return ([], "declares `on: " + scalar.Value + "`, which names no event, "
                        + "so the gate cannot tell whether it runs on pull requests");

                case YamlScalarNode scalar:
                    if (PullRequestTriggers.Contains(scalar.Value!))
                    {
                        triggers.Add(new Trigger(scalar.Value!, null, null, null, []));
                    }

                    return (triggers, null);

                default:
                    return ([], "declares an `on:` block in a shape the gate does not read, "
                        + "so it cannot tell whether it runs on pull requests");
            }
        }

        /// <summary>
        /// Reads one trigger's configuration. A mapping gives its keys and its
        /// activity types. An empty value takes the defaults. Any other shape
        /// is refused, and named in the report.
        /// </summary>
        private static Trigger ReadTrigger(string name, YamlNode node)
        {
            switch (node)
            {
                case YamlMappingNode mapping:
                    var (types, unreadable) = ReadTypes(mapping);

                    return new Trigger(
                        name,
                        types,
                        null,
                        unreadable,
                        Entries(mapping).Select(entry => entry.Key).ToList());

                // `pull_request:` with nothing under it is the default configuration.
                case YamlScalarNode { Value: null or "" }:
                    return new Trigger(name, null, null, null, []);

                case YamlScalarNode:
                    return new Trigger(name, null, "a scalar", null, []);

                case YamlSequenceNode:
                    return new Trigger(name, null, "a sequence", null, []);

                default:
                    return new Trigger(name, null, "a shape the gate does not read", null, []);
            }
        }

        /// <summary>
        /// The activity types a trigger lists, or the shape that stopped the
        /// reader. A <c>null</c> list with no fault means the key is absent, so
        /// GitHub's defaults apply.
        /// </summary>
        /// <remarks>
        /// The two are returned apart so that "absent" and "present and
        /// unreadable" can never arrive as the same value. They call for
        /// opposite answers: one is a default the gate can reason about, the
        /// other is a refusal.
        /// </remarks>
        private static (List<string>? Types, string? Unreadable) ReadTypes(YamlMappingNode trigger)
        {
            if (!trigger.Children.TryGetValue(new YamlScalarNode("types"), out var node))
            {
                return (null, null);
            }

            // GitHub defines `on.<event>.types` as a list. A scalar there is a
            // workflow shape that cannot start the event this gate promises, so
            // reading it as a one-entry list would vouch for a run that never
            // happens.
            if (node is not YamlSequenceNode sequence)
            {
                return (null, node is YamlScalarNode ? "a scalar" : "a mapping");
            }

            var types = new List<string>();
            foreach (var entry in sequence.Children)
            {
                if (entry is not YamlScalarNode { Value: not null } scalar)
                {
                    return (null, "an entry that is not a name");
                }

                types.Add(scalar.Value);
            }

            return (types, null);
        }

        /// <summary>
        /// Reads the workflow-level <c>concurrency</c> block. A shorthand
        /// scalar sets only the group, which leaves the cancel switch off.
        /// </summary>
        private static Concurrency? ReadConcurrency(YamlMappingNode root)
        {
            if (!root.Children.TryGetValue(new YamlScalarNode("concurrency"), out var node))
            {
                return null;
            }

            return node switch
            {
                YamlMappingNode mapping => new Concurrency(
                    Scalar(mapping, "group"),
                    Scalar(mapping, "cancel-in-progress")),
                YamlScalarNode { Value: not null } scalar => new Concurrency(scalar.Value, null),
                _ => new Concurrency(UnknownMarker, null),
            };
        }

        /// <summary>
        /// Every job the workflow declares, in file order. A job whose value is
        /// not a mapping is kept and marked, never dropped.
        /// </summary>
        private static List<Job> ReadJobs(YamlMappingNode root)
        {
            var jobs = new List<Job>();
            if (!root.Children.TryGetValue(new YamlScalarNode("jobs"), out var node)
                || node is not YamlMappingNode mapping)
            {
                return jobs;
            }

            foreach (var (key, value) in Entries(mapping))
            {
                jobs.Add(value is YamlMappingNode job
                    ? new Job(key, Scalar(job, "if"), true)
                    : new Job(key, null, false));
            }

            return jobs;
        }

        /// <summary>
        /// Reads the value under a key. A scalar gives its text. Any other
        /// shape gives the unknown marker, never null.
        /// </summary>
        /// <remarks>
        /// Null means the key is absent. A present key the reader cannot parse
        /// must not look like a missing one. The gate would otherwise guess.
        /// </remarks>
        private static string? Scalar(YamlMappingNode node, string key)
        {
            if (!node.Children.TryGetValue(new YamlScalarNode(key), out var child))
            {
                return null;
            }

            return child is YamlScalarNode { Value: not null } scalar ? scalar.Value : UnknownMarker;
        }

        private static IEnumerable<(string Key, YamlNode Node)> Entries(YamlMappingNode node) =>
            node.Children
                .Where(entry => entry.Key is YamlScalarNode { Value: not null })
                .Select(entry => (((YamlScalarNode)entry.Key).Value!, entry.Value));
    }
}
