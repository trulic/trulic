using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using YamlDotNet.Core;
using YamlDotNet.RepresentationModel;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// Reads the GitHub workflows it is handed and reports every way each one can
/// still spend runner minutes it does not owe. Backs the CI gate in
/// <see cref="WorkflowDraftGuardTests"/>.
/// </summary>
/// <remarks>
/// <para>Three rules, all read from the files.</para>
/// <list type="number">
/// <item>Every job carries the draft guard, so a draft pull request starts
/// nothing.</item>
/// <item>The workflow declares <c>pull_request</c> and names every activity
/// type that must start a run, so marking a draft ready starts the run the
/// guard deferred and converting one back to draft starts the run that cancels
/// the head left in flight.</item>
/// <item>The workflow declares a concurrency group that holds one pull request
/// and cancels in progress, so a superseded head stops instead of
/// finishing.</item>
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
/// <b>Which files are subject to these rules is not a question this reader
/// answers.</b> It applies them to every workflow it is given, and the caller
/// commits the subject set: the workflow directory minus a table of named
/// exemptions, each carrying its reason. Subjecthood is a committed fact, so
/// nothing a file says about itself can move it out of the gate — and a
/// workflow that left the gate would leave no line in the report to notice.
/// </para>
/// <para>
/// Every expression is compared as exact literal text, against a named set of
/// spellings. A condition outside that set is refused and reported, never
/// interpreted. A gate that guessed at an expression would credit a job whose
/// guard does not hold, and a wrong credit here stops CI everywhere without
/// saying so. Reading an expression properly needs #833.
/// </para>
/// </remarks>
internal static class WorkflowDraftGuards
{
    /// <summary>
    /// Stands in for a value that is present and unreadable. It can never equal
    /// a real name, a real activity type, a real condition or a real group, so a
    /// shape the reader does not understand is refused rather than matched.
    /// </summary>
    private const string UnknownMarker = "\u0002";

    /// <summary>
    /// The activity types that must start a run, read as a lower bound.
    /// </summary>
    /// <remarks>
    /// Declaring <c>types</c> replaces GitHub's defaults rather than adding to
    /// them, so each default has to be named again beside the two this gate
    /// depends on. A type beyond this set can only add a run, never remove one,
    /// so a longer list is accepted. <c>converted_to_draft</c> is here because
    /// the run it creates is what cancels the run still in flight on a head
    /// that has just become a draft; the draft guard then skips its jobs.
    /// </remarks>
    private static readonly string[] RequiredActivityTypes =
    [
        "opened",
        "synchronize",
        "reopened",
        "ready_for_review",
        "converted_to_draft",
    ];

    /// <summary>The required set as a workflow author writes it.</summary>
    private static readonly string RequiredTypesList = string.Join(", ", RequiredActivityTypes);

    /// <summary>The trigger every gated workflow must declare.</summary>
    private const string PullRequest = "pull_request";

    /// <summary>
    /// The trigger that runs against the base branch rather than the merge ref.
    /// It is looked up as a key, never enumerated: its presence picks which
    /// concurrency group <see cref="ConcurrencyFaults"/> requires.
    /// </summary>
    private const string PullRequestTarget = "pull_request_target";

    /// <summary>
    /// The conditions that skip a draft pull request, each matched whole.
    /// </summary>
    /// <remarks>
    /// <para>
    /// A condition the gate cannot classify exactly is one it cannot vouch for,
    /// so it is refused rather than read. A second clause is refused too: the
    /// gate cannot tell whether <c>A &amp;&amp; B</c> still skips a draft
    /// without evaluating it, and evaluating expressions needs #833.
    /// </para>
    /// <para>
    /// The <c>!cancelled()</c> pair is named rather than read. GitHub documents
    /// <c>cancelled()</c> as returning <c>true</c> only when the workflow was
    /// cancelled, so those two spellings skip a draft exactly when the bare
    /// guard does, and a job needs one of them to run at all once a job it
    /// depends on has failed. Naming two more exact spellings is not the gate
    /// starting to read conjunctions: every other second clause is refused.
    /// </para>
    /// <para>
    /// <b><c>always()</c> is refused, and deliberately.</b> Cancelling a run
    /// re-evaluates each running job's <c>if</c>, and a condition true at that
    /// moment keeps the job alive — so a guard built on <c>always()</c> outlives
    /// the cancellation the concurrency rule above exists to cause, and the
    /// third rule quietly stops holding for that job. <c>success()</c> is
    /// refused from the other side: it is false once a needed job has failed,
    /// so it skips exactly when the job would have had something to report.
    /// </para>
    /// </remarks>
    private static readonly HashSet<string> DraftGuards = new(StringComparer.Ordinal)
    {
        "github.event.pull_request.draft == false",
        "${{ github.event.pull_request.draft == false }}",
        "!cancelled() && github.event.pull_request.draft == false",
        "${{ !cancelled() && github.event.pull_request.draft == false }}",
    };

    /// <summary>
    /// The concurrency group a workflow needs when it declares no
    /// <see cref="PullRequestTarget"/>: this workflow, on this ref.
    /// </summary>
    /// <remarks>
    /// A <c>pull_request</c> run carries <c>refs/pull/&lt;number&gt;/merge</c>,
    /// so per-ref is already one group per pull request. Narrower shares a group
    /// across workflows, so one workflow's new head cancels another's. Wider — a
    /// constant, or a group keyed on the run id — either cancels an unrelated
    /// branch or cancels nothing.
    /// </remarks>
    private const string PerRefGroup = "${{ github.workflow }}-${{ github.ref }}";

    private const string PerRefGroupShape =
        @"^\$\{\{\s*github\.workflow\s*\}\}-\$\{\{\s*github\.ref\s*\}\}\z";

    /// <summary>
    /// The concurrency group a workflow needs once <see cref="PullRequestTarget"/>
    /// is among its triggers.
    /// </summary>
    /// <remarks>
    /// That event runs against the base branch, so <c>github.ref</c> is
    /// <c>refs/heads/main</c> for every pull request onto main; one per-ref
    /// group would hold them all and cancelling in progress would cancel
    /// unrelated pull requests. The pull-request number keys them apart, and
    /// falls back to the ref for the events that carry no pull request, so a
    /// push or a manual run keeps a group of its own.
    /// </remarks>
    private const string PerPullRequestGroup =
        "${{ github.workflow }}-${{ github.event.pull_request.number || github.ref }}";

    private const string PerPullRequestGroupShape =
        @"^\$\{\{\s*github\.workflow\s*\}\}-\$\{\{\s*github\.event\."
        + @"pull_request\.number\s*\|\|\s*github\.ref\s*\}\}\z";

    /// <summary>
    /// Reports one line for each fault in each workflow given. An empty string
    /// means every one of them starts nothing on a draft, resumes when the draft
    /// is marked ready, and cancels a superseded head.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Every fault leaves through this method, and <see cref="OneLine"/> is
    /// applied here rather than where each message is built. A report is one
    /// line per fault, and a value read out of a file can carry a newline; one
    /// call on the way out holds that for every message, including the ones
    /// nobody has written yet.
    /// </para>
    /// <para>
    /// <paramref name="guardExemptJobs"/> names jobs — as
    /// <c>&lt;workflow&gt; job '&lt;name&gt;'</c> — that must run on a draft, and
    /// excuses each of them from the draft guard and from nothing else. The
    /// caller commits that list; no job earns the exemption by what it says
    /// about itself.
    /// </para>
    /// </remarks>
    public static string UnguardedJobReport(
        IEnumerable<(string Workflow, string Yaml)> workflows,
        IEnumerable<string> guardExemptJobs)
    {
        var exempt = guardExemptJobs.ToHashSet(StringComparer.Ordinal);
        var lines = new List<string>();

        foreach (var (name, yaml) in workflows)
        {
            var workflow = Workflow.Parse(yaml);
            IEnumerable<string> faults = workflow.Unreadable is not null
                ? ["cannot be read as YAML: " + workflow.Unreadable]
                : Faults(workflow, job => exempt.Contains(Name(name, job)));

            lines.AddRange(faults.Select(fault => OneLine(name + " " + fault)));
        }

        return string.Join("\n", lines);
    }

    /// <summary>
    /// Names each job in the workflows given, as
    /// <c>&lt;workflow&gt; job '&lt;name&gt;'</c>. An empty result means the
    /// gate asserts nothing about them, so callers must refuse it.
    /// </summary>
    public static IReadOnlyList<string> GuardedJobs(
        IEnumerable<(string Workflow, string Yaml)> workflows) =>
        workflows
            .SelectMany(entry =>
                Workflow.Parse(entry.Yaml).Jobs.Select(job => Name(entry.Workflow, job)))
            .ToList();

    /// <summary>
    /// Names every job the workflow declares, in file order.
    /// </summary>
    public static IReadOnlyList<string> JobNames(string yaml) =>
        Workflow.Parse(yaml).Jobs.Select(job => Describe(job.Name)).ToList();

    /// <summary>
    /// Every key the committed pull-request triggers declare, tagged by the
    /// trigger that declares it. The keys come from the workflow files, not from
    /// this reader, so a key the reader never mentions still appears.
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
            .SelectMany(entry => Workflow.Parse(entry.Yaml).Events.Keys)
            .Distinct(StringComparer.Ordinal)
            .OrderBy(key => key, StringComparer.Ordinal)
            .ToList();

    private static string Name(string workflow, Job job) =>
        workflow + " job '" + Describe(job.Name) + "'";

    /// <summary>
    /// Names what a workflow misses. Every workflow handed to this reader is
    /// subject to every rule; nothing here decides whether it is.
    /// </summary>
    private static List<string> Faults(Workflow workflow, Func<Job, bool> guardExempt)
    {
        // A file the reader cannot get an `on:` mapping out of is reported once
        // and nothing else is claimed about it: the required concurrency group
        // depends on which triggers the file declares, so a claim about it here
        // would rest on triggers the reader never read.
        if (workflow.Fault is not null)
        {
            return [workflow.Fault];
        }

        var faults = new List<string>();
        faults.AddRange(EventFaults(workflow.Events));
        faults.AddRange(ConcurrencyFaults(workflow));

        // A workflow whose jobs cannot be read has no job the gate can credit.
        // Reporting that is the only honest answer, because the alternative is
        // an empty job list that passes every job-level rule vacuously.
        if (workflow.Jobs.Count == 0)
        {
            faults.Add("declares no job the gate can read, so the draft guard cannot be checked");
        }

        faults.AddRange(workflow.Jobs.SelectMany(job => JobFaults(job, guardExempt(job))));

        return faults;
    }

    /// <summary>
    /// Names what the <c>on:</c> block misses. The activity types decide
    /// whether the run the draft guard defers is ever started.
    /// </summary>
    /// <remarks>
    /// Each message says what the gate could not read, never what the workflow
    /// does when it runs. A shorthand <c>on: pull_request</c> does start on a
    /// pull request, with GitHub's default activity types; what it cannot do is
    /// carry the list this gate requires. A report that told its reader the
    /// workflow runs on nothing would be false for exactly that file.
    /// </remarks>
    private static IEnumerable<string> EventFaults(Events events)
    {
        if (!events.DeclaresPullRequest)
        {
            yield return "declares no `on: " + PullRequest + "` key, so the gate cannot tell "
                + "that marking a draft ready starts a run. Add `" + PullRequest
                + ":` with `types: [" + RequiredTypesList + "]`";
            yield break;
        }

        if (events.Unreadable is not null)
        {
            yield return "declares `on: " + PullRequest + "` as " + events.Unreadable
                + ", so the gate cannot read its activity types";
            yield break;
        }

        if (events.TypesUnreadable is not null)
        {
            yield return "declares `on: " + PullRequest + "` with a `types` value the gate "
                + "cannot read (" + events.TypesUnreadable + "), so it cannot tell which "
                + "activity types start a run. Write it as a list: [" + RequiredTypesList + "]";
            yield break;
        }

        if (events.Types is null)
        {
            yield return "declares `on: " + PullRequest + "` with no `types`, so it keeps "
                + "GitHub's defaults (opened, synchronize, reopened) and never fires when a "
                + "draft is marked ready or converted back to draft. Add `types: ["
                + RequiredTypesList + "]`";
            yield break;
        }

        var missing = RequiredActivityTypes
            .Where(type => !events.Types.Contains(type, StringComparer.Ordinal))
            .ToList();

        if (missing.Count > 0)
        {
            yield return "lists `on: " + PullRequest + "` types ["
                + string.Join(", ", events.Types) + "], which leave out ["
                + string.Join(", ", missing) + "]. Listing `types` replaces GitHub's "
                + "defaults, so every type that must start a run has to be named. Write "
                + "`types: [" + RequiredTypesList + "]`";
        }
    }

    /// <summary>
    /// Names what the concurrency block misses. Both the group and the cancel
    /// switch are read as exact text; either one wrong keeps the waste.
    /// </summary>
    /// <remarks>
    /// Which group is required depends on the triggers, because the ref a run
    /// carries does. <see cref="PerRefGroup"/> and
    /// <see cref="PerPullRequestGroup"/> state the two cases.
    /// </remarks>
    private static IEnumerable<string> ConcurrencyFaults(Workflow workflow)
    {
        var againstBaseBranch = workflow.Events.AgainstBaseBranch;
        var required = againstBaseBranch ? PerPullRequestGroup : PerRefGroup;
        var shape = againstBaseBranch ? PerPullRequestGroupShape : PerRefGroupShape;

        if (workflow.Concurrency is not { } concurrency)
        {
            yield return "declares no `concurrency` block, so a superseded head runs to "
                + "completion beside the head that replaced it";
            yield break;
        }

        if (concurrency.Group is null || !Regex.IsMatch(concurrency.Group, shape))
        {
            yield return "declares a `concurrency.group` the gate does not read, so it cannot "
                + "tell which runs it cancels. Write it exactly as `" + required + "`";
        }

        foreach (var fault in CancelFaults(concurrency))
        {
            yield return fault;
        }
    }

    /// <summary>
    /// Names what the cancel switch says. Absent, off, unreadable and
    /// unevaluable are four answers, and the gate owes each its own sentence:
    /// only the first two let it claim what the superseded head does.
    /// </summary>
    private static IEnumerable<string> CancelFaults(Concurrency concurrency)
    {
        const string RunsToCompletion =
            ", so the superseded head runs to completion while the head that replaced it "
            + "waits behind it";

        if (concurrency.CancelUnreadable is not null)
        {
            yield return "sets `concurrency.cancel-in-progress` to " + concurrency.CancelUnreadable
                + ", so the gate cannot tell whether a superseded head stops. Write it as the "
                + "literal `true`";
            yield break;
        }

        if (concurrency.CancelInProgress is not { } cancel)
        {
            yield return "declares no `concurrency.cancel-in-progress`" + RunsToCompletion;
            yield break;
        }

        if (cancel.Equals("false", StringComparison.OrdinalIgnoreCase))
        {
            yield return "sets `concurrency.cancel-in-progress: false`" + RunsToCompletion;
            yield break;
        }

        if (!cancel.Equals("true", StringComparison.OrdinalIgnoreCase))
        {
            yield return "sets `concurrency.cancel-in-progress` to `" + cancel
                + "`, which the gate cannot evaluate. Write it as the literal `true`";
        }
    }

    /// <summary>
    /// Names what a job misses. Every job in a gated workflow is the subject,
    /// including one that only gathers other jobs' results.
    /// </summary>
    /// <remarks>
    /// A job that only waits on others would already skip when they skip, so
    /// its own guard changes no run. It is still required, because that reason
    /// is a fact about today's <c>needs</c> graph rather than about the job,
    /// and the gate must not depend on a graph it does not read.
    /// <para>
    /// <paramref name="guardExempt"/> excuses one job from the draft guard and
    /// from nothing else: it is still read, still has to be a mapping the gate
    /// can find, and its workflow still owes every other rule.
    /// </para>
    /// </remarks>
    private static IEnumerable<string> JobFaults(Job job, bool guardExempt)
    {
        if (job.Name.Contains(UnknownMarker, StringComparison.Ordinal))
        {
            yield return "declares a job under a key the gate cannot read as a name, so it "
                + "cannot check that job's draft guard";
            yield break;
        }

        if (!job.IsMapping)
        {
            yield return "job '" + job.Name + "' is not a mapping, so the gate cannot read its "
                + "condition";
            yield break;
        }

        if (guardExempt)
        {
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
    /// Renders one fault as one printable line: runs of whitespace collapse to
    /// a space, and any character left that the reader could not see becomes
    /// its own escape.
    /// </summary>
    /// <remarks>
    /// Both hazards arrive the same way — a value read out of a file and
    /// interpolated into a message — so both are answered once, here, where
    /// every fault leaves. A message written next year is inside this and
    /// outside any list of the values the gate quotes today. Two sources reach
    /// it: <see cref="UnknownMarker"/>, and a workflow that writes a control
    /// character itself, which YAML allows. <see cref="Describe"/> still names
    /// the shape at the sites that know it; this holds where nothing does.
    /// </remarks>
    private static string OneLine(string message) =>
        Regex.Replace(
            Regex.Replace(message, @"\s+", " ").Trim(),
            @"\p{Cc}",
            match => "\\u" + ((int)match.Value[0]).ToString("x4", CultureInfo.InvariantCulture));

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
            : value;

    private sealed record Job(string Name, string? If, bool IsMapping);

    /// <summary>
    /// What the <c>on:</c> block says, read as the lookups the rules need
    /// rather than as a classification of the events it names.
    /// </summary>
    private sealed record Events(
        bool DeclaresPullRequest,
        bool AgainstBaseBranch,
        IReadOnlyList<string>? Types,
        string? TypesUnreadable,
        string? Unreadable,
        List<string> Keys);

    private sealed record Concurrency(
        string? Group,
        string? CancelInProgress,
        string? CancelUnreadable);

    private sealed record Workflow(
        Events Events,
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
        /// YAML 1.1 resolves a bare <c>on</c> to a boolean, and the
        /// representation model keeps the scalar text instead, which is what
        /// lets <see cref="ReadEvents"/> find the key. A reader that lost it
        /// would report every gated workflow as declaring no <c>on:</c> block.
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
                return new Workflow(NoEvents, null, [], error.Message, null);
            }

            // A document that parses is not yet a workflow. None of the three
            // shapes below gives the reader one `on:` and one `jobs:` to read.
            // Picking the first of several documents would be a guess about
            // which one Actions runs.
            if (stream.Documents.Count == 0)
            {
                return new Workflow(NoEvents, null, [], null,
                    "is empty, so the gate can read no trigger and no job from it");
            }

            if (stream.Documents.Count > 1)
            {
                return new Workflow(NoEvents, null, [], null,
                    "holds " + stream.Documents.Count + " YAML documents, so the gate cannot "
                    + "tell which one is the workflow");
            }

            if (stream.Documents[0].RootNode is not YamlMappingNode root)
            {
                return new Workflow(NoEvents, null, [], null,
                    "is not a mapping at its root, so the gate can read no trigger and no "
                    + "job from it");
            }

            var (events, fault) = ReadEvents(root);

            return new Workflow(
                events,
                ReadConcurrency(root),
                ReadJobs(root),
                null,
                fault);
        }

        /// <summary>An <c>on:</c> block the reader got nothing out of.</summary>
        private static Events NoEvents => new(false, false, null, null, null, []);

        /// <summary>
        /// Looks the two triggers the rules need out of the <c>on:</c> mapping,
        /// or gives the one fault that stops the reader looking.
        /// </summary>
        /// <remarks>
        /// This is a lookup, not a classification: it asks for the two keys the
        /// rules need and never asks what the other keys name. Whether this
        /// file is subject to the rules at all is settled before the reader
        /// sees it, so no shape of an <c>on:</c> block can take it out.
        /// </remarks>
        private static (Events Events, string? Fault) ReadEvents(YamlMappingNode root)
        {
            if (!root.Children.TryGetValue(new YamlScalarNode("on"), out var node))
            {
                return (NoEvents, "declares no `on:` block, so the gate can read no trigger "
                    + "from it. Add `on:` with `" + PullRequest + ":` under it");
            }

            if (node is not YamlMappingNode on)
            {
                return (NoEvents, "declares an `on:` block the gate cannot read as a mapping, "
                    + "so it can read no `" + PullRequest + "` activity types from it. Write "
                    + "it as `on:` with `" + PullRequest + ":` under it, and `types:` under "
                    + "that");
            }

            var againstBaseBranch = on.Children.ContainsKey(new YamlScalarNode(PullRequestTarget));
            var keys = TriggerKeys(on);

            if (!on.Children.TryGetValue(new YamlScalarNode(PullRequest), out var trigger))
            {
                return (new Events(false, againstBaseBranch, null, null, null, keys), null);
            }

            var unreadable = trigger switch
            {
                YamlMappingNode mapping when Entries(mapping).Any(entry =>
                    entry.Key.Equals(UnknownMarker, StringComparison.Ordinal)) =>
                    "a mapping with a key the gate cannot read as a name",
                YamlMappingNode => null,

                // `pull_request:` with nothing under it is the default configuration.
                YamlScalarNode { Value: null or "" } => null,
                YamlScalarNode => "a scalar",
                YamlSequenceNode => "a sequence",
                _ => "a shape the gate does not read",
            };

            var (types, typesUnreadable) = unreadable is null && trigger is YamlMappingNode config
                ? ReadTypes(config)
                : (null, null);

            return (
                new Events(true, againstBaseBranch, types, typesUnreadable, unreadable, keys),
                null);
        }

        /// <summary>
        /// Every key the pull-request triggers declare, tagged by the trigger
        /// that declares it. A key that narrows when a workflow fires changes
        /// what the gate is claiming, so the caller has to answer for it.
        /// </summary>
        private static List<string> TriggerKeys(YamlMappingNode on)
        {
            var keys = new List<string>();

            foreach (var name in new[] { PullRequest, PullRequestTarget })
            {
                if (on.Children.TryGetValue(new YamlScalarNode(name), out var node)
                    && node is YamlMappingNode trigger)
                {
                    keys.AddRange(Entries(trigger).Select(entry => name + ":" + entry.Key));
                }
            }

            return keys;
        }

        /// <summary>
        /// The activity types the trigger lists, or the shape that stopped the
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

            if (node is not YamlMappingNode mapping)
            {
                return node is YamlScalarNode { Value: not null } scalar
                    ? new Concurrency(scalar.Value, null, null)
                    : new Concurrency(UnknownMarker, null, null);
            }

            var (cancel, unreadable) = CancelSwitch(mapping);

            return new Concurrency(Scalar(mapping, "group"), cancel, unreadable);
        }

        /// <summary>
        /// The cancel switch as written, or the shape that stopped the reader.
        /// Both <c>null</c> means the key is absent.
        /// </summary>
        /// <remarks>
        /// Absent, off, unreadable and unevaluable are four answers and each
        /// owes its own sentence. The gate can say what a superseded head does
        /// for the first two only; for the others it can say just that it
        /// cannot tell, and a claim about a run does not belong in a report
        /// about a file.
        /// </remarks>
        private static (string? Value, string? Unreadable) CancelSwitch(YamlMappingNode block)
        {
            if (!block.Children.TryGetValue(new YamlScalarNode("cancel-in-progress"), out var node))
            {
                return (null, null);
            }

            return node is YamlScalarNode { Value: not null } scalar
                ? (scalar.Value, null)
                : (null, "a value the gate cannot read as text");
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

        /// <summary>
        /// Every entry of a mapping, in file order. A key that is not a scalar
        /// keeps its place under <see cref="UnknownMarker"/>.
        /// </summary>
        /// <remarks>
        /// Filtering such a key away would leave the caller a mapping that
        /// looks complete, and the entry under it would be neither read nor
        /// reported.
        /// </remarks>
        private static IEnumerable<(string Key, YamlNode Node)> Entries(YamlMappingNode node) =>
            node.Children.Select(entry => (
                entry.Key is YamlScalarNode { Value: not null } key ? key.Value : UnknownMarker,
                entry.Value));
    }
}
