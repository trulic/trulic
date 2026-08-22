using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using YamlDotNet.RepresentationModel;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// Fails when a gated workflow can spend runner minutes it does not owe: a job
/// that runs on a draft, a trigger that never fires when the draft is marked
/// ready, or a superseded head left to run to completion.
/// </summary>
/// <remarks>
/// <para>
/// The subject set is the workflow directory minus <see cref="ExemptWorkflows"/>.
/// Nothing a file says about itself can move it out: a workflow added and never
/// classified is gated, and fails with a one-line question. A row naming a file
/// that no longer exists fails too, so the table cannot go stale in either
/// direction.
/// </para>
/// <para>
/// The draft guard and the activity types are one mitigation, and
/// <see cref="WorkflowDraftGuards"/> states the whole rule the workflow files
/// cite. The guard alone is the failure this class exists to prevent:
/// <c>ready_for_review</c> is not a default type, so a guarded job whose
/// workflow kept the default types is a job nothing ever starts, and the pull
/// request reaches review with no CI at all. Both halves are asserted on every
/// file, so neither can be added without the other.
/// </para>
/// </remarks>
public class WorkflowDraftGuardTests
{
    private const string CompleteWorkflow = """
        on:
          push:
            branches: [main]
          pull_request:
            branches: [main]
            types: [opened, synchronize, reopened, ready_for_review, converted_to_draft]

        concurrency:
          group: ${{ github.workflow }}-${{ github.ref }}
          cancel-in-progress: true

        jobs:
          suites:
            runs-on: ubuntu-latest
            if: github.event.pull_request.draft == false
            steps:
              - name: Unit Tests
                run: dotnet test src/A/A.csproj
        """;

    private const string NoGuard =
        "ci.yml job 'suites' carries no draft guard, so it runs the full matrix on a draft "
        + "pull request. Add `if: github.event.pull_request.draft == false`";

    private const string NoConcurrency =
        "ci.yml declares no `concurrency` block, so a superseded head runs to completion "
        + "beside the head that replaced it";

    private const string NoCancel =
        "ci.yml declares no `concurrency.cancel-in-progress`, so the superseded head runs to "
        + "completion while the head that replaced it waits behind it";

    private const string CancelOff =
        "ci.yml sets `concurrency.cancel-in-progress: false`, so the superseded head runs to "
        + "completion while the head that replaced it waits behind it";

    private const string CancelUnreadable =
        "ci.yml sets `concurrency.cancel-in-progress` to a value the gate cannot read as text, "
        + "so the gate cannot tell whether a superseded head stops. Write it as the literal "
        + "`true`";

    private const string UnreadableGroup =
        "ci.yml declares a `concurrency.group` the gate does not read, so it cannot tell "
        + "which runs it cancels. Write it exactly as `${{ github.workflow }}-${{ github.ref }}`";

    private const string UnreadableGroupOnTarget =
        "ci.yml declares a `concurrency.group` the gate does not read, so it cannot tell "
        + "which runs it cancels. Write it exactly as `${{ github.workflow }}-"
        + "${{ github.event.pull_request.number || github.ref }}`";

    /// <summary>The concurrency block a <c>pull_request_target</c> workflow needs.</summary>
    private const string PerPullRequestConcurrency =
        """
        concurrency:
          group: ${{ github.workflow }}-${{ github.event.pull_request.number || github.ref }}
          cancel-in-progress: true

        """;

    private const string RequiredTypes =
        "opened, synchronize, reopened, ready_for_review, converted_to_draft";

    private const string DefaultTypes =
        "ci.yml declares `on: pull_request` with no `types`, so it keeps GitHub's defaults "
        + "(opened, synchronize, reopened) and never fires when a draft is marked ready or "
        + "converted back to draft. Add `types: [" + RequiredTypes + "]`";

    private const string NoPullRequestTrigger =
        "ci.yml declares no `on: pull_request` key, so the gate cannot tell that marking a "
        + "draft ready starts a run. Add `pull_request:` with `types: [" + RequiredTypes
        + "]`";

    private const string NoOnBlock =
        "ci.yml declares no `on:` block, so the gate can read no trigger from it. Add `on:` "
        + "with `pull_request:` under it";

    private const string OnBlockThatIsNotAMapping =
        "ci.yml declares an `on:` block the gate cannot read as a mapping, so it can read no "
        + "`pull_request` activity types from it. Write it as `on:` with `pull_request:` "
        + "under it, and `types:` under that";

    private static string MissingTypes(string listed, string missing) =>
        "ci.yml lists `on: pull_request` types [" + listed + "], which leave out ["
        + missing + "]. Listing `types` replaces GitHub's defaults, so every type that must "
        + "start a run has to be named. Write `types: [" + RequiredTypes + "]`";

    private static string UnvouchedCondition(string condition) =>
        "ci.yml job 'suites' carries a condition the gate cannot vouch for: `" + condition
        + "`. The gate reads only `github.event.pull_request.draft == false`, with or "
        + "without `${{ }}`";

    private static string CancelSetTo(string value) =>
        "ci.yml sets `concurrency.cancel-in-progress` to `" + value + "`, which the gate "
        + "cannot evaluate. Write it as the literal `true`";

    /// <summary>
    /// Every rule but the event rule, satisfied, so a report over this fixture
    /// says only what the <c>on:</c> block above it said.
    /// </summary>
    private const string EveryOtherRuleSatisfied =
        "\nconcurrency:\n"
        + "  group: ${{ github.workflow }}-${{ github.ref }}\n"
        + "  cancel-in-progress: true\n"
        + "\njobs:\n"
        + "  suites:\n"
        + "    runs-on: ubuntu-latest\n"
        + "    if: github.event.pull_request.draft == false\n";

    private static string Report(string yaml) =>
        WorkflowDraftGuards.UnguardedJobReport([("ci.yml", yaml)], []);

    /// <summary>Replaces the guard on the one job the sample declares.</summary>
    private static string WithCondition(string condition) =>
        CompleteWorkflow.Replace(
            "    if: github.event.pull_request.draft == false\n",
            condition.Length == 0 ? "" : "    if: " + condition + "\n",
            StringComparison.Ordinal);

    /// <summary>Replaces the whole concurrency block with the given text.</summary>
    private static string WithConcurrency(string block) =>
        CompleteWorkflow.Replace(
            """
            concurrency:
              group: ${{ github.workflow }}-${{ github.ref }}
              cancel-in-progress: true

            """,
            block,
            StringComparison.Ordinal);

    /// <summary>Replaces the activity-type list with the given text.</summary>
    private static string WithTypes(string types) =>
        CompleteWorkflow.Replace(
            "    types: [opened, synchronize, reopened, ready_for_review, converted_to_draft]\n",
            types.Length == 0 ? "" : "    types: " + types + "\n",
            StringComparison.Ordinal);

    /// <summary>Replaces the whole <c>pull_request</c> trigger with the given text.</summary>
    private static string WithPullRequestTrigger(string trigger) =>
        CompleteWorkflow.Replace(
            "  pull_request:\n    branches: [main]\n"
                + "    types: [" + RequiredTypes + "]\n",
            trigger,
            StringComparison.Ordinal);

    /// <summary>The same workflow with <c>pull_request_target</c> declared beside it.</summary>
    private static string AlsoOnPullRequestTarget(string yaml) =>
        yaml.Replace("  pull_request:", "  pull_request_target:\n  pull_request:",
            StringComparison.Ordinal);

    // ---- The subject set is committed, never computed -------------------------

    /// <summary>
    /// The workflow files this gate does not read, and why each one is out.
    /// </summary>
    /// <remarks>
    /// An exemption is a fact somebody committed, not an answer read out of the
    /// file. A file's own text can add faults to the report; it can never take
    /// the file out of the report. Every row is checked in both directions:
    /// <see cref="EveryExemptWorkflow_NamesAFileThatExists"/> retires a row whose
    /// file is gone, and <see cref="EveryExemptWorkflow_StartsOnNoPullRequest"/>
    /// retires a row whose stated reason has stopped being true.
    /// </remarks>
    private static readonly Dictionary<string, string> ExemptWorkflows =
        new(StringComparer.Ordinal)
        {
            ["mutation.yml"] =
                "runs on a weekly schedule and on workflow_dispatch, so no pull request "
                + "starts it",
            ["publish.yml"] =
                "runs when a GitHub Release is published, and on workflow_dispatch",
            ["release.yml"] = "runs when a v* tag is pushed",
        };

    /// <summary>
    /// The jobs that must run on a draft, and why each one is out of rule 1.
    /// </summary>
    /// <remarks>
    /// GitHub counts a skipped job as satisfying a required status check, so a
    /// pull request opened as a draft leaves these checks green having run
    /// nothing. If that same pull request is what breaks a rule here, marking it
    /// ready fires the run that would catch it against a head the rule already
    /// broke — and until then it is mergeable with the gate never having
    /// executed. One job therefore carries no guard, and it is the job that runs
    /// this class.
    /// <para>
    /// That job has to be a required status check, and nothing in this
    /// repository can make it one. A draft that breaks these rules and also
    /// drops <c>ready_for_review</c> starts no run when it is marked ready, so
    /// the draft's own verdict is the one that stands: this job red, and the
    /// aggregate green by having been skipped. The tests below hold everything
    /// up to that line; the line itself is a repository setting.
    /// </para>
    /// </remarks>
    /// <remarks>
    /// <c>FailsInto</c> names the job whose failure the exemption depends on
    /// reaching. It is the aggregate the rest of the run converges on, and it is
    /// named here rather than looked for, because "some job fails when this one
    /// does" is satisfied by any job at all — including one nothing requires.
    /// </remarks>
    private static readonly Dictionary<string, (string Reason, string FailsInto)>
        JobsExemptFromTheDraftGuard = new(StringComparer.Ordinal)
        {
            ["dotnet-tests.yml job 'workflow-gates'"] = (
                "runs these gates, and a gate the draft guard switches off cannot see the "
                + "pull request that breaks it",
                "test"),
        };

    /// <summary>Every workflow file, minus the committed exemptions.</summary>
    private static List<(string Workflow, string Yaml)> GatedWorkflows() =>
        WorkflowCrashDumps.ReadWorkflows(GoldenFile.RepoRoot())
            .Where(entry => !ExemptWorkflows.ContainsKey(entry.Workflow))
            .ToList();

    /// <summary>
    /// Each member of the reader that matches text or reads a node. Each row
    /// names the tests that pin what it understands and what it refuses.
    /// </summary>
    /// <remarks>
    /// The left side is checked against the reader's source. This table can
    /// therefore neither omit a member nor keep a stale one.
    /// </remarks>
    private static readonly Dictionary<string, string[]> PinnedRows = new(StringComparer.Ordinal)
    {
        ["CancelFaults"] =
            ["AConcurrencyBlockThatDoesNotCancel_IsReported", "ACancelInProgressExpression_IsNotVouchedFor",
             "ACancelInProgressOfFalse_IsReportedAsAChoice"],
        ["CancelSwitch"] =
            ["ACancelInProgressTheGateCannotReadAsText_IsReported", "AConcurrencyBlockThatDoesNotCancel_IsReported"],
        ["Concurrency.CancelInProgress"] =
            ["AConcurrencyBlockThatDoesNotCancel_IsReported", "ACancelInProgressExpression_IsNotVouchedFor"],
        ["Concurrency.CancelUnreadable"] =
            ["ACancelInProgressTheGateCannotReadAsText_IsReported", "CompleteWorkflow_IsNotReported"],
        ["Concurrency.Group"] =
            ["AConcurrencyGroupTheGateCannotRead_IsReported", "TheShorthandConcurrencyScalar_IsReportedForTheCancelSwitch"],
        ["ConcurrencyFaults"] =
            ["AWorkflowWithNoConcurrencyBlock_IsReported", "AConcurrencyBlockThatDoesNotCancel_IsReported",
             "PullRequestTarget_WithThePerRefGroup_IsReported"],
        ["Describe"] =
            ["AConditionTheGateCannotReadAsText_IsDescribedInWords", "NoReportCarriesTheUnreadableSentinel"],
        ["DraftGuards"] =
            ["TheGuardInsideAnExpressionBlock_IsAccepted", "AConditionTheGateCannotVouchFor_IsReported"],
        ["Entries"] =
            ["AQuotedJobKeyIsStillAJob", "EveryKeyOnAPullRequestTrigger_IsReadOrDismissed",
             "AJobKeyTheGateCannotRead_IsReported", "ATriggerKeyTheGateCannotRead_IsReported"],
        ["EventFaults"] =
            ["DefaultActivityTypes_AreReported", "AnOnMappingWithNoPullRequestKey_IsReported"],
        ["Events.AgainstBaseBranch"] =
            ["PullRequestTarget_WithThePerRefGroup_IsReported", "APullRequestWorkflow_WithThePullRequestNumberGroup_IsReported"],
        ["Events.DeclaresPullRequest"] =
            ["AnOnMappingWithNoPullRequestKey_IsReported", "CompleteWorkflow_IsNotReported"],
        ["Events.Keys"] =
            ["EveryKeyOnAPullRequestTrigger_IsReadOrDismissed", "ATriggerKeyTheGateCannotRead_IsReported"],
        ["Events.Types"] =
            ["DefaultActivityTypes_AreReported", "ActivityTypesWithoutReadyForReview_AreReported"],
        ["Events.TypesUnreadable"] =
            ["ActivityTypesWrittenAsAScalar_AreReported", "ActivityTypesWithAnEntryTheGateCannotRead_AreReported"],
        ["Events.Unreadable"] =
            ["ATriggerInAShapeTheGateCannotRead_IsReported", "AnEmptyTriggerValue_TakesTheDefaultTypes"],
        ["Faults"] =
            ["CompleteWorkflow_IsNotReported", "EveryFault_IsNamedOnItsOwnLine"],
        ["GuardedJobs"] =
            ["CommittedWorkflows_GiveTheGateAtLeastOneJobToCheck", "EveryGatedWorkflow_ContributesAGuardedJob"],
        ["Job.If"] =
            ["AJobWithNoDraftGuard_IsReported", "AConditionTheGateCannotVouchFor_IsReported"],
        ["Job.IsMapping"] =
            ["AJobThatIsNotAMapping_IsReported", "CompleteWorkflow_IsNotReported"],
        ["Job.Name"] =
            ["AJobWithNoDraftGuard_IsReported", "AQuotedJobKeyIsStillAJob"],
        ["JobFaults"] =
            ["AJobWithNoDraftGuard_IsReported", "AJobThatIsNotAMapping_IsReported",
             "AJobKeyTheGateCannotRead_IsReported", "AnExemptJob_IsNotAskedForTheDraftGuard"],
        ["JobNames"] =
            ["CommittedWorkflow_ParsesEveryJobItDeclares", "AQuotedJobKeyIsStillAJob"],
        ["KeysOnPullRequestTriggers"] =
            ["EveryKeyOnAPullRequestTrigger_IsReadOrDismissed", "CommittedWorkflows_GiveTheGateAtLeastOneJobToCheck"],
        ["NoEvents"] =
            ["AnEmptyDocument_IsReported", "AWorkflowThatIsNotValidYaml_IsReportedByName"],
        ["OneLine"] =
            ["AMultiLineConditionIsReportedOnOneLine", "EveryLineOfAReport_IsOneFaultAboutOneWorkflow"],
        ["Parse"] =
            ["CommittedWorkflow_ParsesEveryJobItDeclares", "AWorkflowThatIsNotValidYaml_IsReportedByName",
             "AnEmptyDocument_IsReported", "AStreamOfSeveralDocuments_IsReported"],
        ["PerPullRequestGroup"] =
            ["PullRequestTarget_WithThePerRefGroup_IsReported", "PullRequestTarget_IsGatedTheSameWay"],
        ["PerPullRequestGroupShape"] =
            ["PullRequestTarget_IsGatedTheSameWay", "ThePerPullRequestGroupWithExtraWhitespace_IsAccepted"],
        ["PerRefGroup"] =
            ["AConcurrencyGroupTheGateCannotRead_IsReported", "APullRequestWorkflow_WithThePullRequestNumberGroup_IsReported"],
        ["PerRefGroupShape"] =
            ["AConcurrencyGroupTheGateCannotRead_IsReported", "AConcurrencyGroupWithExtraWhitespace_IsAccepted",
             "AConcurrencyGroupWithATrailingNewline_IsReported"],
        ["PullRequest"] =
            ["AnOnMappingWithNoPullRequestKey_IsReported", "DefaultActivityTypes_AreReported"],
        ["PullRequestTarget"] =
            ["PullRequestTarget_WithThePerRefGroup_IsReported", "PullRequestTarget_IsGatedTheSameWay"],
        ["ReadConcurrency"] =
            ["TheShorthandConcurrencyScalar_IsReportedForTheCancelSwitch", "AWorkflowWithNoConcurrencyBlock_IsReported"],
        ["ReadEvents"] =
            ["AnOnBlockThatIsAbsent_IsReported", "NothingAboutAFilesContents_MovesItOutOfTheGate",
             "AnOnMappingWithNoPullRequestKey_IsReported", "AnEmptyTriggerValue_TakesTheDefaultTypes"],
        ["ReadJobs"] =
            ["AWorkflowWhoseJobsAreNotAMapping_IsReported", "AJobThatIsNotAMapping_IsReported"],
        ["ReadTypes"] =
            ["ActivityTypesWithoutReadyForReview_AreReported", "ActivityTypesInAShapeTheGateCannotRead_AreReported"],
        ["RequiredActivityTypes"] =
            ["ActivityTypesWithoutReadyForReview_AreReported", "ActivityTypesThatReplaceTheDefaults_AreReported"],
        ["RequiredTypesList"] =
            ["DefaultActivityTypes_AreReported", "ActivityTypesWrittenAsAScalar_AreReported"],
        ["Scalar"] =
            ["AConcurrencyGroupTheGateCannotRead_IsReported", "AConditionTheGateCannotReadAsText_IsDescribedInWords"],
        ["TriggerKeys"] =
            ["EveryKeyOnAPullRequestTrigger_IsReadOrDismissed", "ATriggerKeyTheGateCannotRead_IsReported"],
        ["UnguardedJobReport"] =
            ["CompleteWorkflow_IsNotReported", "EveryFault_IsNamedOnItsOwnLine",
             "AnExemptJob_IsNotAskedForTheDraftGuard"],
        ["UnknownMarker"] =
            ["ActivityTypesInAShapeTheGateCannotRead_AreReported", "AConditionTheGateCannotReadAsText_IsDescribedInWords"],
        ["Workflow.Concurrency"] =
            ["AWorkflowWithNoConcurrencyBlock_IsReported", "CompleteWorkflow_IsNotReported"],
        ["Workflow.Events"] =
            ["AnOnMappingWithNoPullRequestKey_IsReported", "PullRequestTarget_IsGatedTheSameWay"],
        ["Workflow.Fault"] =
            ["AnOnBlockThatIsAbsent_IsReported", "ADocumentWhoseRootIsNotAMapping_IsReported"],
        ["Workflow.Jobs"] =
            ["CommittedWorkflow_ParsesEveryJobItDeclares", "AWorkflowWhoseJobsAreNotAMapping_IsReported"],
        ["Workflow.Unreadable"] =
            ["AWorkflowThatIsNotValidYaml_IsReportedByName", "CompleteWorkflow_IsNotReported"],
    };

    /// <summary>
    /// A member that decides nothing carries an excuse rather than a row.
    /// The excuse names its reason, and pins the member's own text.
    /// </summary>
    /// <remarks>
    /// The pin is the whole member, with whitespace collapsed. Any edit to an
    /// excused member fails, which asks whoever made it to justify the excuse
    /// again. A doc comment is leading trivia, so rewording one is free.
    /// </remarks>
    private static readonly Dictionary<string, (string Reason, string Body)> ExcusedMembers =
        new(StringComparer.Ordinal)
        {
            ["Name"] = (
                "formatting only, decides nothing",
                """private static string Name(string workflow, Job job) => workflow + " job '" + Describe(job.Name) + "'";"""),
        };

    /// <summary>
    /// Every key the committed pull-request triggers declare, and what the gate
    /// does about it. The left side is read from the workflow files.
    /// </summary>
    /// <remarks>
    /// The member table asks the reader about itself, so it cannot see a key
    /// the reader never mentions. This table takes its keys from the files
    /// instead. A key nobody has read about still has to be answered.
    /// <para>
    /// The question each row answers is the one that matters here: can this key
    /// change when the workflow fires, and so change what the gate is claiming?
    /// </para>
    /// </remarks>
    private static readonly Dictionary<string, string> KeysOnPullRequestTriggers =
        new(StringComparer.Ordinal)
        {
            ["pull_request:branches"] = "narrows which base branch fires; the draft guard is read per job, not per branch",
            ["pull_request:types"] = "read: it replaces GitHub's defaults, so every type that must start a run has to be listed",
        };

    private static string ReaderSource() =>
        File.ReadAllText(Path.Combine(
            GoldenFile.RepoRoot(), "src", "Trulic.Compiler.Tests.E2E", "WorkflowDraftGuards.cs"));

    // ---- The committed workflows ---------------------------------------------

    [Fact]
    public void CommittedWorkflows_EveryGatedJobIsGuardedAndResumable()
    {
        var report = WorkflowDraftGuards.UnguardedJobReport(
            GatedWorkflows(), JobsExemptFromTheDraftGuard.Keys);

        Assert.True(
            report.Length == 0,
            "A gated workflow can spend runner minutes it does not owe. Each line below names "
                + "the file and what it misses. The draft guard and the ready_for_review "
                + "activity type must be added together — the guard alone stops CI running at "
                + "all. A workflow that should not be gated at all goes in ExemptWorkflows "
                + "with its reason.\n" + report);
    }

    [Fact]
    public void CommittedWorkflows_GiveTheGateAtLeastOneJobToCheck()
    {
        var guarded = WorkflowDraftGuards.GuardedJobs(GatedWorkflows());

        Assert.True(
            guarded.Count > 0,
            "The gate reads no job at all, so the assertions above hold vacuously. Either "
                + "every workflow is exempt, or the reader stopped finding jobs.");
    }

    /// <summary>
    /// A whole-corpus guard goes coarse as workflows are added: one file alone
    /// keeps it green. This one asks the question of each file.
    /// </summary>
    [Fact]
    public void EveryGatedWorkflow_ContributesAGuardedJob()
    {
        var gated = GatedWorkflows();

        Assert.NotEmpty(gated);

        foreach (var entry in gated)
        {
            Assert.True(
                WorkflowDraftGuards.GuardedJobs([entry]).Count > 0,
                entry.Workflow + " is gated, but the gate reads no job in it. The gate "
                    + "stopped checking that file.");
        }
    }

    /// <summary>
    /// An exemption row that names no file exempts nothing, and hides the fact
    /// that the file it was written for is gone.
    /// </summary>
    [Fact]
    public void EveryExemptWorkflow_NamesAFileThatExists()
    {
        var files = WorkflowCrashDumps.ReadWorkflows(GoldenFile.RepoRoot())
            .Select(entry => entry.Workflow)
            .ToHashSet(StringComparer.Ordinal);

        var gone = ExemptWorkflows.Keys.Where(file => !files.Contains(file))
            .OrderBy(file => file, StringComparer.Ordinal).ToList();

        Assert.True(
            gone.Count == 0,
            "These files are exempt from the gate and no longer exist: "
                + string.Join(", ", gone) + ". Remove the row.");
    }

    /// <summary>
    /// The other side of the same table: every row's stated reason still holds.
    /// </summary>
    /// <remarks>
    /// Each row says some form of "no pull request starts it", so that is what
    /// is checked — not merely that the gate would find <em>something</em> wrong
    /// with the file. A file that grew a complete <c>pull_request</c> trigger
    /// and still lacked a job guard would satisfy a some-fault check on the
    /// missing guard while spending draft minutes the exemption promised it
    /// never spends. The keys are read as a prefix rather than by name, so
    /// <c>pull_request_review</c> and its siblings count too, and no list of
    /// GitHub's events is kept here to go stale.
    /// </remarks>
    [Fact]
    public void EveryExemptWorkflow_StartsOnNoPullRequest()
    {
        foreach (var (file, reason) in ExemptWorkflows)
        {
            Assert.False(
                string.IsNullOrWhiteSpace(reason),
                file + " is exempt with no reason given. A row nobody has to justify is a "
                    + "row nobody rereads.");

            var path = Path.Combine(GoldenFile.RepoRoot(), ".github", "workflows", file);
            if (!File.Exists(path))
            {
                // A row over a file that is gone is the other test's finding,
                // and repeating it here would bury this one's message.
                continue;
            }

            var on = OnMappingOf(file);

            Assert.True(
                on is not null,
                file + " is exempt (\"" + reason + "\"), and the gate cannot read its `on:` "
                    + "block as a mapping, so it cannot confirm that reason. Write the "
                    + "triggers as a mapping, or gate the file.");

            var pullRequest = on!.Children.Keys
                .OfType<YamlScalarNode>()
                .Select(key => key.Value ?? "")
                .Where(key => key.StartsWith("pull_request", StringComparison.Ordinal))
                .ToList();

            Assert.True(
                pullRequest.Count == 0,
                file + " is exempt (\"" + reason + "\"), and it now declares ["
                    + string.Join(", ", pullRequest) + "]. A pull request starts it after "
                    + "all, so the reason no longer holds. Delete the row and let it be "
                    + "gated.");
        }
    }

    /// <summary>The <c>on:</c> mapping of a workflow, or null if it is not one.</summary>
    private static YamlMappingNode? OnMappingOf(string file) =>
        RootOf(file).Children.TryGetValue(new YamlScalarNode("on"), out var node)
            ? node as YamlMappingNode
            : null;

    /// <summary>
    /// The job-level table, both ways. A job that is not there any more, or one
    /// that carries the guard after all, keeps a row nobody rereads.
    /// </summary>
    [Fact]
    public void EveryExemptJob_IsAJobThatStillNeedsTheExemption()
    {
        var jobs = WorkflowDraftGuards.GuardedJobs(GatedWorkflows()).ToHashSet(StringComparer.Ordinal);
        var report = WorkflowDraftGuards.UnguardedJobReport(GatedWorkflows(), []);

        foreach (var (job, row) in JobsExemptFromTheDraftGuard)
        {
            var reason = row.Reason;

            Assert.False(
                string.IsNullOrWhiteSpace(reason),
                job + " is exempt from the draft guard with no reason given. A row nobody "
                    + "has to justify is a row nobody rereads.");

            Assert.True(
                jobs.Contains(job),
                "No such job is gated: " + job + ". Remove the row, or restore the job.");

            Assert.True(
                report.Split('\n').Any(line =>
                    line.StartsWith(job + " carries no draft guard", StringComparison.Ordinal)),
                job + " is exempt from the draft guard (\"" + reason + "\") and now carries "
                    + "one. Delete the row, or delete the guard.");
        }
    }

    /// <summary>The one term the ungated job's committed filter selects on.</summary>
    private const string GateFilterTerm = "Workflow";

    /// <summary>
    /// The command the ungated job must run, exactly as committed.
    /// </summary>
    /// <remarks>
    /// It is compared as text and never parsed. Shell and filter syntax decide
    /// what actually executes — a step condition, an <c>&amp;</c> joining a
    /// second filter clause, a redirect — and re-deriving that from the script
    /// is the same mistake as re-deriving an external contract by reading it:
    /// the escapes are unbounded and each round finds two more. Committing the
    /// command means an edit to it fails here with a one-line question instead.
    /// </remarks>
    private const string TheWorkflowGateCommand =
        "dotnet test src/Trulic.Compiler.Tests.E2E/Trulic.Compiler.Tests.E2E.csproj \\\n"
        + "  -c Release --filter 'FullyQualifiedName~" + GateFilterTerm + "'\n";

    /// <summary>
    /// The ungated job must run every workflow gate this assembly declares.
    /// </summary>
    /// <remarks>
    /// One side is derived and the other is committed. The gate classes come
    /// from the assembly, so a gate written tomorrow is on that side the day it
    /// is written; the command comes from this file, so what the job runs is a
    /// fact somebody wrote down rather than something read back out of a shell
    /// script. The two meet at <see cref="GateFilterTerm"/>: every gate class
    /// carries it in its name, and the committed command filters on it.
    /// </remarks>
    [Fact]
    public void TheUngatedJob_RunsEveryWorkflowGateInThisAssembly()
    {
        var gates = WorkflowGateClasses();

        Assert.NotEmpty(gates);

        var unselected = gates
            .Where(gate => !gate.Contains(GateFilterTerm, StringComparison.Ordinal))
            .ToList();

        Assert.True(
            unselected.Count == 0,
            "The committed filter selects on `" + GateFilterTerm + "`, and these gate "
                + "classes do not carry it: " + string.Join(", ", unselected)
                + ". They would stay draft-only.");

        foreach (var key in JobsExemptFromTheDraftGuard.Keys)
        {
            var (file, job) = NamedJob(key);

            var running = StepsOf(file, job)
                .Where(step => Scalar(step, "run") == TheWorkflowGateCommand
                    && !step.Children.ContainsKey(new YamlScalarNode("if")))
                .ToList();

            Assert.True(
                running.Count == 1,
                key + " carries no draft guard so that it runs the workflow gates on a "
                    + "draft, and it does not run exactly one unconditional step whose "
                    + "command is the committed one. A step carrying an `if:` may not run "
                    + "at all, so the exemption would buy nothing. The command must be:\n"
                    + TheWorkflowGateCommand);
        }
    }

    /// <summary>
    /// Every class in this assembly that gates the workflow directory.
    /// </summary>
    /// <remarks>
    /// A class whose facts are all skipped is not a gate — it runs nothing —
    /// so it does not count here, and it cannot make the ungated job look
    /// busier than it is.
    /// </remarks>
    private static List<string> WorkflowGateClasses() =>
        typeof(WorkflowDraftGuardTests).Assembly.GetTypes()
            .Where(type => type.Name.StartsWith("Workflow", StringComparison.Ordinal)
                && type.Name.EndsWith("Tests", StringComparison.Ordinal)
                && type.GetMethods().Any(IsRunnableTest))
            .Select(type => type.FullName!)
            .OrderBy(name => name, StringComparer.Ordinal)
            .ToList();

    /// <summary>
    /// Reports whether xUnit will actually run this method.
    /// </summary>
    /// <remarks>
    /// A <c>[Fact(Skip = "…")]</c> is a method that exists and asserts nothing.
    /// Counting one would let a skipped test stand in for a pin, which is the
    /// shape this file spends most of its length refusing.
    /// </remarks>
    private static bool IsRunnableTest(MethodInfo method) =>
        method.GetCustomAttributes(typeof(FactAttribute), false)
            .Cast<FactAttribute>()
            .Any(fact => fact.Skip is null);

    /// <summary>The steps a named job declares.</summary>
    private static List<YamlMappingNode> StepsOf(string file, string job) =>
        JobsOf(file).Children[new YamlScalarNode(job)] is YamlMappingNode node
            && node.Children.TryGetValue(new YamlScalarNode("steps"), out var steps)
            && steps is YamlSequenceNode sequence
            ? sequence.OfType<YamlMappingNode>().ToList()
            : [];

    /// <summary>Splits a <c>&lt;file&gt; job '&lt;name&gt;'</c> key.</summary>
    private static (string File, string Job) NamedJob(string key)
    {
        var named = Regex.Match(key, @"^(?<file>\S+) job '(?<job>.*)'\z");
        Assert.True(named.Success, "Not a job key: " + key);

        return (named.Groups["file"].Value, named.Groups["job"].Value);
    }

    /// <summary>The root mapping of a committed workflow file.</summary>
    private static YamlMappingNode RootOf(string file)
    {
        var stream = new YamlStream();
        stream.Load(new StringReader(File.ReadAllText(Path.Combine(
            GoldenFile.RepoRoot(), ".github", "workflows", file))));

        return (YamlMappingNode)stream.Documents[0].RootNode;
    }

    /// <summary>The <c>jobs:</c> mapping of a committed workflow file.</summary>
    private static YamlMappingNode JobsOf(string file) =>
        (YamlMappingNode)RootOf(file).Children[new YamlScalarNode("jobs")];

    /// <summary>The jobs a job waits for.</summary>
    private static List<string> Needs(YamlMappingNode job)
    {
        if (!job.Children.TryGetValue(new YamlScalarNode("needs"), out var node))
        {
            return [];
        }

        return node switch
        {
            YamlSequenceNode sequence =>
                sequence.OfType<YamlScalarNode>().Select(entry => entry.Value ?? "").ToList(),
            YamlScalarNode scalar => [scalar.Value ?? ""],
            _ => [],
        };
    }

    /// <summary>
    /// The conditions under which a job still runs after a job it needs failed.
    /// </summary>
    /// <remarks>
    /// Not <c>always()</c>. Cancelling a run re-evaluates each running job's
    /// <c>if</c>, and a condition true at that moment keeps the job alive, so
    /// <c>always()</c> would carry the aggregate through the cancellation this
    /// workflow's concurrency block exists to cause. <c>!cancelled()</c> is
    /// GitHub's own recommended alternative and is false exactly then.
    /// </remarks>
    private static readonly string[] GuardsThatSurviveAFailedDependency =
    [
        "!cancelled() && github.event.pull_request.draft == false",
        "${{ !cancelled() && github.event.pull_request.draft == false }}",
    ];

    /// <summary>
    /// The step condition that fires on every job result except <c>success</c>.
    /// </summary>
    /// <remarks>
    /// GitHub defines four results for a needed job — success, failure,
    /// cancelled and skipped — so naming the other three is the complement of
    /// success rather than a list of the ones somebody thought of. Cancelled
    /// belongs in it: this workflow cancels superseded runs by design, and a
    /// cancelled gate is not a passed gate.
    /// </remarks>
    private const string ANeedThatDidNotSucceed =
        "contains(needs.*.result, 'failure') || contains(needs.*.result, 'cancelled') "
        + "|| contains(needs.*.result, 'skipped')";

    /// <summary>
    /// A failure in the ungated job must reach a job that fails.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Waiting on it is not enough. GitHub's own guidance is that when "a job
    /// depends on a failed job", "the dependent job is skipped and may not
    /// block merging" — the same skipped-counts-as-satisfied mechanism the
    /// exemption exists to escape, arriving one edge further along. So the
    /// waiting job has to run anyway, and then fail on its own account.
    /// </para>
    /// <para>
    /// Both halves are read as literal text against named spellings, which is
    /// what this gate does with every expression: it does not evaluate them,
    /// and #833 is what evaluating would need. The pin is therefore that the
    /// committed shape is still the committed shape — an edit to either half
    /// fails here and has to be justified.
    /// </para>
    /// </remarks>
    [Fact]
    public void TheUngatedJobsFailure_ReachesTheAggregateThatFails()
    {
        foreach (var (key, row) in JobsExemptFromTheDraftGuard)
        {
            var (file, job) = NamedJob(key);

            Assert.True(
                JobsOf(file).Children.ContainsKey(new YamlScalarNode(row.FailsInto)),
                file + " declares no job named '" + row.FailsInto + "', which the table "
                    + "names as where " + key + "'s failure has to land.");

            var aggregate = (YamlMappingNode)JobsOf(file)
                .Children[new YamlScalarNode(row.FailsInto)];

            Assert.True(
                Needs(aggregate).Contains(job, StringComparer.Ordinal),
                "'" + row.FailsInto + "' does not list '" + job + "' under `needs`, so "
                    + key + " failing leaves it untouched. Nothing fails when the gate "
                    + "fails, and the exemption buys a check nobody waits for.");

            Assert.True(
                RunsAfterAFailedDependency(aggregate),
                "'" + row.FailsInto + "' is skipped when a job it needs fails, and a "
                    + "skipped job satisfies a required check. It needs `if: "
                    + GuardsThatSurviveAFailedDependency[0] + "`.");

            Assert.True(
                FailsOnOne(aggregate),
                "'" + row.FailsInto + "' runs after a failed dependency and then passes. "
                    + "It needs a step with `if: " + ANeedThatDidNotSucceed
                    + "` ending in `exit 1`.");
        }
    }

    /// <summary>Reports whether a failed dependency leaves this job running.</summary>
    private static bool RunsAfterAFailedDependency(YamlMappingNode job) =>
        GuardsThatSurviveAFailedDependency.Contains(
            Scalar(job, "if")?.Trim(), StringComparer.Ordinal);

    /// <summary>
    /// Reports whether the job carries a step that fails it when a needed job
    /// did not succeed. The script is read for the property, not pinned whole:
    /// what it must do is end by failing.
    /// </summary>
    private static bool FailsOnOne(YamlMappingNode job) =>
        job.Children.TryGetValue(new YamlScalarNode("steps"), out var node)
        && node is YamlSequenceNode steps
        && steps.OfType<YamlMappingNode>().Any(step =>
            string.Equals(Scalar(step, "if")?.Trim(), ANeedThatDidNotSucceed, StringComparison.Ordinal)
            && LastCommandOf(Scalar(step, "run")) == "exit 1");

    /// <summary>The last command a shell script runs, ignoring blank lines.</summary>
    private static string? LastCommandOf(string? script) =>
        script?.Split('\n')
            .Select(line => line.Trim())
            .LastOrDefault(line => line.Length > 0);

    /// <summary>The text under a key, or null when the key is absent.</summary>
    private static string? Scalar(YamlMappingNode node, string key) =>
        node.Children.TryGetValue(new YamlScalarNode(key), out var child)
            && child is YamlScalarNode { Value: { } value }
            ? value
            : null;


    /// <summary>
    /// Pins the parse, not the rule. A job the reader silently drops leaves the
    /// rule green, so the reader must name every job the file declares.
    /// </summary>
    [Fact]
    public void CommittedWorkflow_ParsesEveryJobItDeclares()
    {
        string[] expected =
        [
            "suites", "timezone", "verification", "test", "benchmark-smoke", "no-solver-probe",
            "workflow-gates",
        ];

        var actual = WorkflowDraftGuards.JobNames(File.ReadAllText(
            Path.Combine(GoldenFile.RepoRoot(), ".github", "workflows", "dotnet-tests.yml")));

        Assert.True(
            expected.SequenceEqual(actual, StringComparer.Ordinal),
            "dotnet-tests.yml no longer declares the job list this test pins. Add or remove "
                + "the job name here when you add or remove a job.\n"
                + "pinned: " + string.Join(", ", expected) + "\n"
                + "parsed: " + string.Join(", ", actual));
    }

    // ---- The enumeration is derived from the reader --------------------------

    /// <summary>
    /// Every member the reader declares carries a row or an excuse.
    /// </summary>
    /// <remarks>
    /// The left side comes from the reader's syntax tree, and it is every
    /// method, property, field and record parameter. A new member is therefore
    /// in the table on the day it is written. It cannot wait to be listed.
    /// </remarks>
    [Fact]
    public void EveryMemberOfTheReaderIsPinnedOrExcused()
    {
        var declared = WorkflowReaderSurface.DeclaredMembers(ReaderSource());
        var covered = PinnedRows.Keys.Concat(ExcusedMembers.Keys).ToHashSet(StringComparer.Ordinal);

        var empty = PinnedRows.Where(row => row.Value.Length == 0)
            .Select(row => row.Key)
            .OrderBy(name => name, StringComparer.Ordinal)
            .ToList();
        Assert.True(
            empty.Count == 0,
            "These rows name no test at all, so they satisfy this check while pinning "
                + "nothing: " + string.Join(", ", empty)
                + ". Name the tests, or move the member to ExcusedMembers with a reason.");

        var loose = declared.Where(name => !covered.Contains(name)).ToList();
        Assert.True(
            loose.Count == 0,
            "The reader declares these members, and nothing pins them: "
                + string.Join(", ", loose)
                + ". Add a row to PinnedRows naming the tests that pin what each one "
                + "understands and what it refuses. Add it to ExcusedMembers only if it "
                + "decides nothing, and say why.");

        var stale = covered.Where(name => !declared.Contains(name))
            .OrderBy(name => name, StringComparer.Ordinal).ToList();
        Assert.True(
            stale.Count == 0,
            "These rows or excuses name a member the reader no longer has: "
                + string.Join(", ", stale) + ". Remove it, or restore the member.");
    }

    /// <summary>
    /// An excused member must still be the member that was excused.
    /// </summary>
    [Fact]
    public void EveryExcusedMemberIsStillTheMemberThatWasExcused()
    {
        foreach (var (name, excuse) in ExcusedMembers)
        {
            Assert.Equal(excuse.Body, WorkflowReaderSurface.BodyOf(ReaderSource(), name));
        }
    }

    /// <summary>
    /// A row must name a test, and a test is a method xUnit runs.
    /// </summary>
    /// <remarks>
    /// Every method reachable by name is not the same set: a helper, anything
    /// inherited, and a <c>[Fact(Skip = "…")]</c> are all names that resolve
    /// and run nothing. A row pointing at one would report a reader member as
    /// pinned by a test that never executes — and a skipped test is not
    /// hypothetical here, the repository has one.
    /// </remarks>
    [Fact]
    public void EveryPinnedRowNamesTestsThatExist()
    {
        var declared = typeof(WorkflowDraftGuardTests)
            .GetMethods()
            .Where(IsRunnableTest)
            .Select(method => method.Name)
            .ToHashSet(StringComparer.Ordinal);

        var missing = PinnedRows
            .SelectMany(row => row.Value.Select(test => (row.Key, test)))
            .Where(entry => !declared.Contains(entry.test))
            .Select(entry => entry.Key + " -> " + entry.test)
            .ToList();

        Assert.True(
            missing.Count == 0,
            "These rows name a test this class does not declare: " + string.Join(", ", missing));
    }

    /// <summary>
    /// Every key the committed pull-request triggers declare has an answer.
    /// </summary>
    /// <remarks>
    /// This fails when a trigger grows a key nobody has classified. The answer
    /// is one line, and it forces the question that matters. Can this key
    /// change when the workflow fires, and so change what the gate claims?
    /// </remarks>
    [Fact]
    public void EveryKeyOnAPullRequestTrigger_IsReadOrDismissed()
    {
        var declared = WorkflowDraftGuards.KeysOnPullRequestTriggers(GatedWorkflows());

        Assert.NotEmpty(declared);

        var unanswered = declared.Where(key => !KeysOnPullRequestTriggers.ContainsKey(key)).ToList();
        Assert.True(
            unanswered.Count == 0,
            "A pull-request trigger declares these keys, and the table does not answer them: "
                + string.Join(", ", unanswered)
                + ". Say what the gate does about each: read it, or say why it cannot change "
                + "what the gate claims.");

        var gone = KeysOnPullRequestTriggers.Keys.Where(key => !declared.Contains(key))
            .OrderBy(key => key, StringComparer.Ordinal).ToList();
        Assert.True(
            gone.Count == 0,
            "The table answers these keys, and no pull-request trigger declares them any "
                + "more: " + string.Join(", ", gone) + ". Remove the row.");
    }

    // ---- Nothing in a file moves it out of the gate ---------------------------

    /// <summary>
    /// The property the whole gate rests on. Each <c>on:</c> block below parses
    /// cleanly and none of them declares <c>pull_request</c> in a form the rules
    /// can read: a YAML 1.1 boolean spelling, a block scalar carrying a trailing
    /// newline, GitHub's two all-events forms, a typo, other events, and values
    /// that are not names at all. Every one is reported, because whether a file
    /// is read is not a question about the file.
    /// </summary>
    /// <remarks>
    /// The fixture satisfies every rule but the event rule, and the expectation
    /// is the whole report. The event fault is therefore the only thing that can
    /// distinguish these rows: a reader that stopped reading <c>on:</c> at all
    /// would report nothing here and fail every one of them. Over a fixture that
    /// also missed the concurrency block or the job guard, those two faults
    /// would answer for every row whatever <c>on:</c> said.
    /// </remarks>
    [Theory]
    [InlineData("on: y\n", OnBlockThatIsNotAMapping)]
    [InlineData("on: |\n  pull_request\n", OnBlockThatIsNotAMapping)]
    [InlineData("on: {}\n", NoPullRequestTrigger)]
    [InlineData("on: []\n", OnBlockThatIsNotAMapping)]
    [InlineData("on: pull_requst\n", OnBlockThatIsNotAMapping)]
    [InlineData("on: pull_request\n", OnBlockThatIsNotAMapping)]
    [InlineData("on: pull_request_review\n", OnBlockThatIsNotAMapping)]
    [InlineData("on: workflow_call\n", OnBlockThatIsNotAMapping)]
    [InlineData("on: push\n", OnBlockThatIsNotAMapping)]
    [InlineData("on: [push, workflow_dispatch]\n", OnBlockThatIsNotAMapping)]
    [InlineData("on: [push, pull_request]\n", OnBlockThatIsNotAMapping)]
    [InlineData("on: 42\n", OnBlockThatIsNotAMapping)]
    [InlineData("on: true\n", OnBlockThatIsNotAMapping)]
    [InlineData("on:\n\n", OnBlockThatIsNotAMapping)]
    [InlineData("on:\n  - push\n  - { a: b }\n", OnBlockThatIsNotAMapping)]
    [InlineData("on:\n  push:\n    branches: [main]\n", NoPullRequestTrigger)]
    public void NothingAboutAFilesContents_MovesItOutOfTheGate(string on, string expected) =>
        Assert.Equal(expected, Report(on + EveryOtherRuleSatisfied));

    [Fact]
    public void AnOnBlockThatIsAbsent_IsReported() =>
        Assert.Equal(NoOnBlock, Report("jobs:\n  suites:\n    runs-on: ubuntu-latest\n"));

    /// <summary>
    /// A mapping the reader can read, with no <c>pull_request</c> key in it.
    /// The remaining rules are readable, so they are still reported.
    /// </summary>
    [Fact]
    public void AnOnMappingWithNoPullRequestKey_IsReported() =>
        Assert.Equal(
            [NoPullRequestTrigger, NoConcurrency],
            Report("on:\n  push:\n    branches: [main]\n\njobs:\n  suites:\n"
                + "    runs-on: ubuntu-latest\n"
                + "    if: github.event.pull_request.draft == false\n").Split('\n'));

    /// <summary>
    /// A document that parses but is not a workflow. The root must be a
    /// mapping; anything else carries no `on:` and no `jobs:` to read.
    /// </summary>
    [Theory]
    [InlineData("- a\n- b\n")]
    [InlineData("just a string\n")]
    public void ADocumentWhoseRootIsNotAMapping_IsReported(string yaml) =>
        Assert.Equal(
            "ci.yml is not a mapping at its root, so the gate can read no trigger and no job "
                + "from it",
            Report(yaml));

    [Fact]
    public void AnEmptyDocument_IsReported() =>
        Assert.Equal(
            "ci.yml is empty, so the gate can read no trigger and no job from it",
            Report(""));

    /// <summary>
    /// A stream carrying more than one document. Reading the first one is a
    /// guess about which document is the workflow, and the gate makes none.
    /// </summary>
    [Fact]
    public void AStreamOfSeveralDocuments_IsReported() =>
        Assert.Equal(
            "ci.yml holds 2 YAML documents, so the gate cannot tell which one is the workflow",
            Report(CompleteWorkflow + "\n---\non: push\n"));

    // ---- Rule 1: every job carries the draft guard ---------------------------

    [Fact]
    public void CompleteWorkflow_IsNotReported() => Assert.Empty(Report(CompleteWorkflow));

    [Fact]
    public void AJobWithNoDraftGuard_IsReported() =>
        Assert.Equal(NoGuard, Report(WithCondition("")));

    /// <summary>
    /// The one exemption the gate takes, and it is named per job rather than
    /// inferred. Only the named job is excused, and only from rule 1.
    /// </summary>
    [Fact]
    public void AnExemptJob_IsNotAskedForTheDraftGuard()
    {
        var yaml = WithCondition("");

        Assert.Empty(WorkflowDraftGuards.UnguardedJobReport(
            [("ci.yml", yaml)], ["ci.yml job 'suites'"]));
        Assert.Equal(
            NoGuard,
            WorkflowDraftGuards.UnguardedJobReport([("ci.yml", yaml)], ["ci.yml job 'other'"]));
    }

    [Fact]
    public void TheGuardInsideAnExpressionBlock_IsAccepted() =>
        Assert.Empty(Report(WithCondition("${{ github.event.pull_request.draft == false }}")));

    /// <summary>
    /// The guard a job needs when a failed dependency must not skip it.
    /// </summary>
    /// <remarks>
    /// <c>cancelled()</c> is documented as returning <c>true</c> only when the
    /// workflow was cancelled, so <c>!cancelled() &amp;&amp; X</c> skips a draft
    /// exactly when <c>X</c> does and still runs when a job it needs has merely
    /// failed. That is decidable for this one function and this one shape,
    /// which is why two more spellings can be named rather than the gate
    /// starting to read conjunctions.
    /// </remarks>
    /// <remarks>
    /// A leading <c>!</c> opens a YAML tag, so this guard can only be written
    /// inside <c>${{ }}</c> or in quotes — both are here, and the unwritable
    /// bare form is covered by <see cref="ABangConditionIsAYamlTag_AndIsReported"/>.
    /// </remarks>
    [Theory]
    [InlineData("${{ !cancelled() && github.event.pull_request.draft == false }}")]
    [InlineData("\"!cancelled() && github.event.pull_request.draft == false\"")]
    public void TheGuardThatSurvivesAFailedDependency_IsAccepted(string condition) =>
        Assert.Empty(Report(WithCondition(condition)));

    /// <summary>
    /// The near misses, <c>always()</c> among them.
    /// </summary>
    /// <remarks>
    /// <c>always()</c> is the one that matters, and it is refused rather than
    /// named: cancellation re-evaluates a running job's <c>if</c> and a
    /// condition true at that moment keeps the job alive, so a guard built on
    /// it survives the cancellation this gate's own third rule exists to cause.
    /// <c>success()</c> fails the other way — false once a needed job has
    /// failed, so it skips exactly when the job must run. No function rescues
    /// an inverted guard.
    /// </remarks>
    [Theory]
    [InlineData("always() && github.event.pull_request.draft == false")]
    [InlineData("${{ always() && github.event.pull_request.draft == false }}")]
    [InlineData("success() && github.event.pull_request.draft == false")]
    [InlineData("${{ !cancelled() && github.event.pull_request.draft == true }}")]
    [InlineData("${{ !cancelled() }}")]
    [InlineData("${{ !cancelled() && github.event.pull_request.draft == false && success() }}")]
    public void AGuardWrappedInAnotherFunction_IsStillReported(string condition) =>
        Assert.Equal(UnvouchedCondition(condition), Report(WithCondition(condition)));

    /// <summary>
    /// A condition that reads correctly to a human is still refused. The gate
    /// vouches for the spellings it names, and for nothing else.
    /// </summary>
    [Theory]
    [InlineData("${{ !github.event.pull_request.draft }}")]
    [InlineData("github.event.pull_request.draft != true")]
    [InlineData("github.event.pull_request.draft == 'false'")]
    [InlineData("github.event_name == 'push' && github.event.pull_request.draft == false")]
    [InlineData("github.event.pull_request.draft==false")]
    public void AConditionTheGateCannotVouchFor_IsReported(string condition) =>
        Assert.Equal(UnvouchedCondition(condition), Report(WithCondition(condition)));

    /// <summary>
    /// A leading <c>!</c> opens a YAML tag, so <c>if: !github…</c> never
    /// reaches the gate as the text its author typed. The gate reports it
    /// rather than reading the empty scalar YAML hands over.
    /// </summary>
    /// <remarks>
    /// This is why the guard is compared as literal text against named
    /// spellings. A reader that searched the raw file for <c>draft</c> would
    /// credit this job, and the job would run on every draft.
    /// </remarks>
    [Fact]
    public void ABangConditionIsAYamlTag_AndIsReported() =>
        Assert.Equal(
            UnvouchedCondition(""),
            Report(WithCondition("!github.event.pull_request.draft")));

    /// <summary>
    /// The inverted guard is the one that must never be credited: it runs the
    /// matrix on drafts only, which is the exact waste this gate prevents.
    /// </summary>
    [Fact]
    public void TheInvertedGuard_IsReported() =>
        Assert.Equal(
            UnvouchedCondition("github.event.pull_request.draft == true"),
            Report(WithCondition("github.event.pull_request.draft == true")));

    [Fact]
    public void AMultiLineConditionIsReportedOnOneLine()
    {
        var yaml = CompleteWorkflow.Replace(
            "    if: github.event.pull_request.draft == false\n",
            "    if: >-\n      github.event_name == 'push' ||\n      github.event.pull_request.draft\n",
            StringComparison.Ordinal);

        Assert.Equal(
            UnvouchedCondition(
                "github.event_name == 'push' || github.event.pull_request.draft"),
            Report(yaml));
    }

    [Fact]
    public void AJobThatIsNotAMapping_IsReported()
    {
        var yaml = CompleteWorkflow.Replace(
            """
              suites:
                runs-on: ubuntu-latest
                if: github.event.pull_request.draft == false
                steps:
                  - name: Unit Tests
                    run: dotnet test src/A/A.csproj
            """,
            "  suites: not-a-mapping\n",
            StringComparison.Ordinal);

        Assert.Equal(
            "ci.yml job 'suites' is not a mapping, so the gate cannot read its condition",
            Report(yaml));
    }

    [Fact]
    public void AWorkflowWhoseJobsAreNotAMapping_IsReported()
    {
        var yaml = CompleteWorkflow[..CompleteWorkflow.IndexOf("jobs:", StringComparison.Ordinal)]
            + "jobs: []\n";

        Assert.Equal(
            "ci.yml declares no job the gate can read, so the draft guard cannot be checked",
            Report(yaml));
    }

    /// <summary>
    /// A job under a key that is not a scalar. Filtering the key away would
    /// leave a job the gate never checked and never mentioned.
    /// </summary>
    [Fact]
    public void AJobKeyTheGateCannotRead_IsReported()
    {
        var yaml = CompleteWorkflow[..CompleteWorkflow.IndexOf("jobs:", StringComparison.Ordinal)]
            + "jobs:\n  ? [a, b]\n  : { runs-on: ubuntu-latest }\n";

        Assert.Equal(
            "ci.yml declares a job under a key the gate cannot read as a name, so it cannot "
                + "check that job's draft guard",
            Report(yaml));
    }

    /// <summary>
    /// The same key on the pull-request trigger. Filtering it away would leave
    /// the trigger looking complete to both the rule and the key table.
    /// </summary>
    [Fact]
    public void ATriggerKeyTheGateCannotRead_IsReported() =>
        Assert.Equal(
            "ci.yml declares `on: pull_request` as a mapping with a key the gate cannot read "
                + "as a name, so the gate cannot read its activity types",
            Report(WithPullRequestTrigger("  pull_request:\n    ? [a, b]\n    : c\n")));

    [Fact]
    public void AQuotedJobKeyIsStillAJob()
    {
        var yaml = CompleteWorkflow.Replace("  suites:", "  \"suites\":", StringComparison.Ordinal);

        Assert.Equal(["suites"], WorkflowDraftGuards.JobNames(yaml));
        Assert.Empty(Report(yaml));
    }

    // ---- Rule 2: the trigger must fire when the draft is marked ready --------

    [Fact]
    public void DefaultActivityTypes_AreReported() =>
        Assert.Equal(DefaultTypes, Report(WithTypes("")));

    [Fact]
    public void ActivityTypesWithoutReadyForReview_AreReported() =>
        Assert.Equal(
            MissingTypes(
                "opened, synchronize, reopened",
                "ready_for_review, converted_to_draft"),
            Report(WithTypes("[opened, synchronize, reopened]")));

    /// <summary>
    /// The half of rule 2 a containment check misses. A <c>types</c> list
    /// replaces GitHub's defaults, so a list holding only the type this gate
    /// asks for stops a non-draft pull request being tested on open, push and
    /// reopen — the runs the gate exists to keep.
    /// </summary>
    [Fact]
    public void ActivityTypesThatReplaceTheDefaults_AreReported() =>
        Assert.Equal(
            MissingTypes(
                "ready_for_review",
                "opened, synchronize, reopened, converted_to_draft"),
            Report(WithTypes("[ready_for_review]")));

    /// <summary>
    /// A mapping where a list belongs. The fault names the shape, so the report
    /// does not claim a required type is missing from a list the reader never
    /// read — a true sentence about the wrong cause.
    /// </summary>
    [Fact]
    public void ActivityTypesInAShapeTheGateCannotRead_AreReported() =>
        Assert.Equal(
            "ci.yml declares `on: pull_request` with a `types` value the gate cannot read "
                + "(a mapping), so it cannot tell which activity types start a run. Write it "
                + "as a list: [" + RequiredTypes + "]",
            Report(WithTypes("{ opened: true }")));

    [Fact]
    public void AnEmptyTriggerValue_TakesTheDefaultTypes() =>
        Assert.Equal(DefaultTypes, Report(WithPullRequestTrigger("  pull_request:\n")));

    [Fact]
    public void ATriggerInAShapeTheGateCannotRead_IsReported() =>
        Assert.Equal(
            "ci.yml declares `on: pull_request` as a sequence, so the gate cannot read its "
                + "activity types",
            Report(WithPullRequestTrigger("  pull_request: [main]\n")));

    /// <summary>
    /// GitHub defines <c>on.&lt;event&gt;.types</c> as a list. A scalar there
    /// is a workflow shape that cannot start the event the gate promises, so
    /// crediting it would vouch for a run that never happens.
    /// </summary>
    [Fact]
    public void ActivityTypesWrittenAsAScalar_AreReported() =>
        Assert.Equal(
            "ci.yml declares `on: pull_request` with a `types` value the gate cannot read "
                + "(a scalar), so it cannot tell which activity types start a run. Write it "
                + "as a list: [" + RequiredTypes + "]",
            Report(WithTypes("ready_for_review")));

    [Fact]
    public void ActivityTypesWithAnEntryTheGateCannotRead_AreReported() =>
        Assert.Equal(
            "ci.yml declares `on: pull_request` with a `types` value the gate cannot read "
                + "(an entry that is not a name), so it cannot tell which activity types "
                + "start a run. Write it as a list: [" + RequiredTypes + "]",
            Report(WithTypes("[opened, { a: b }]")));

    // ---- Rule 3: a superseded head must stop --------------------------------

    [Fact]
    public void AWorkflowWithNoConcurrencyBlock_IsReported() =>
        Assert.Equal(NoConcurrency, Report(WithConcurrency("")));

    [Fact]
    public void AConcurrencyBlockThatDoesNotCancel_IsReported() =>
        Assert.Equal(
            NoCancel,
            Report(WithConcurrency("""
                concurrency:
                  group: ${{ github.workflow }}-${{ github.ref }}

                """)));

    [Theory]
    [InlineData("ci")]
    [InlineData("${{ github.workflow }}")]
    [InlineData("${{ github.ref }}")]
    [InlineData("${{ github.workflow }}-${{ github.run_id }}")]
    [InlineData("${{ github.workflow }}_${{ github.ref }}")]
    public void AConcurrencyGroupTheGateCannotRead_IsReported(string group) =>
        Assert.Equal(
            UnreadableGroup,
            Report(WithConcurrency("concurrency:\n  group: " + group
                + "\n  cancel-in-progress: true\n\n")));

    /// <summary>
    /// A block scalar keeps the newline that ends it. In a .NET regex <c>$</c>
    /// also matches immediately before a trailing newline, so the group is
    /// anchored with <c>\z</c> and this text is one the gate does not read.
    /// </summary>
    [Fact]
    public void AConcurrencyGroupWithATrailingNewline_IsReported() =>
        Assert.Equal(
            UnreadableGroup,
            Report(WithConcurrency(
                "concurrency:\n  group: |\n    ${{ github.workflow }}-${{ github.ref }}\n"
                + "  cancel-in-progress: true\n\n")));

    /// <summary>
    /// The shape allows the whitespace GitHub allows inside an expression, and
    /// nothing else. It is a shape, not a scan for two substrings.
    /// </summary>
    [Fact]
    public void AConcurrencyGroupWithExtraWhitespace_IsAccepted() =>
        Assert.Empty(Report(WithConcurrency(
            "concurrency:\n  group: ${{github.workflow}}-${{  github.ref  }}\n"
            + "  cancel-in-progress: true\n\n")));

    /// <summary>
    /// The shorthand sets the group only, and the cancel switch stays off. A
    /// group with no cancel changes nothing about what runs.
    /// </summary>
    [Fact]
    public void TheShorthandConcurrencyScalar_IsReportedForTheCancelSwitch() =>
        Assert.Equal(
            NoCancel,
            Report(WithConcurrency(
                "concurrency: ${{ github.workflow }}-${{ github.ref }}\n\n")));

    /// <summary>
    /// Off is a choice the file makes, and the gate can say what it costs.
    /// </summary>
    [Fact]
    public void ACancelInProgressOfFalse_IsReportedAsAChoice() =>
        Assert.Equal(CancelOff, Report(WithCancel("false")));

    /// <summary>
    /// An expression decides at run time, and the gate reads the file. It
    /// cannot say the superseded head runs to completion — for this one it may
    /// not — so it says what it can: it cannot evaluate this.
    /// </summary>
    [Theory]
    [InlineData("${{ github.event_name == 'pull_request' }}")]
    [InlineData("${{ true }}")]
    [InlineData("yes")]
    public void ACancelInProgressExpression_IsNotVouchedFor(string value) =>
        Assert.Equal(CancelSetTo(value), Report(WithCancel(value)));

    /// <summary>
    /// A present key in a shape that is not text at all. Absent, off,
    /// unreadable and unevaluable are four answers and each gets its own line.
    /// </summary>
    [Fact]
    public void ACancelInProgressTheGateCannotReadAsText_IsReported() =>
        Assert.Equal(CancelUnreadable, Report(WithCancel("\n    - a")));

    private static string WithCancel(string value) =>
        WithConcurrency("concurrency:\n  group: ${{ github.workflow }}-${{ github.ref }}\n"
            + "  cancel-in-progress: " + value + "\n\n");

    // ---- pull_request_target picks the other group ---------------------------

    /// <summary>
    /// <c>pull_request_target</c> runs against the base branch, so
    /// <c>github.ref</c> is <c>refs/heads/main</c> for every pull request onto
    /// main. The per-ref group would hold them all, and cancelling in progress
    /// would then cancel unrelated pull requests.
    /// </summary>
    [Fact]
    public void PullRequestTarget_WithThePerRefGroup_IsReported() =>
        Assert.Equal(UnreadableGroupOnTarget, Report(AlsoOnPullRequestTarget(CompleteWorkflow)));

    /// <summary>
    /// This repo declares no <c>pull_request_target</c>. The gate must already
    /// require the group it needs, or the first one committed walks past.
    /// </summary>
    [Fact]
    public void PullRequestTarget_IsGatedTheSameWay() =>
        Assert.Empty(Report(AlsoOnPullRequestTarget(WithConcurrency(PerPullRequestConcurrency))));

    /// <summary>
    /// The whitespace GitHub allows inside an expression, on the group the
    /// <c>pull_request_target</c> arm requires.
    /// </summary>
    [Fact]
    public void ThePerPullRequestGroupWithExtraWhitespace_IsAccepted() =>
        Assert.Empty(Report(AlsoOnPullRequestTarget(WithConcurrency(
            "concurrency:\n  group: ${{github.workflow}}-${{ github.event.pull_request.number"
            + "||github.ref }}\n  cancel-in-progress: true\n\n"))));

    /// <summary>
    /// The other arm. On a <c>pull_request</c> event <c>github.ref</c> is
    /// <c>refs/pull/&lt;n&gt;/merge</c>, so the per-ref group is already one
    /// group per pull request, and that is the shape the gate asks for.
    /// </summary>
    [Fact]
    public void APullRequestWorkflow_WithThePullRequestNumberGroup_IsReported() =>
        Assert.Equal(UnreadableGroup, Report(WithConcurrency(PerPullRequestConcurrency)));

    // ---- No report ever carries the sentinel --------------------------------

    /// <summary>
    /// No report line carries a character its reader cannot see.
    /// </summary>
    /// <remarks>
    /// Two sources, and the property covers both. The unknown marker is a
    /// control character this reader puts in a value it could not read, and a
    /// workflow can also just write one: <c>"\x02"</c> is a valid YAML scalar,
    /// and it arrives as the same character through a `types` list or the
    /// cancel switch. A report that interpolates either prints something the
    /// reader cannot see, which is a gate whose message says nothing at the
    /// moment it matters most.
    /// </remarks>
    [Fact]
    public void NoReportCarriesTheUnreadableSentinel()
    {
        string[] yamls =
        [
            WithTypes("{ opened: true }"),
            WithTypes("ready_for_review"),
            CompleteWorkflow.Replace(
                "    if: github.event.pull_request.draft == false\n",
                "    if:\n      - a\n",
                StringComparison.Ordinal),
            WithConcurrency("concurrency:\n  group:\n    a: b\n  cancel-in-progress: true\n\n"),
            WithCancel("\n    - a"),

            // A workflow's own text, not the reader's marker.
            WithTypes("[\"\\x02\", synchronize]"),
            WithCancel("\"\\x02\""),
            CompleteWorkflow.Replace(
                "    if: github.event.pull_request.draft == false\n",
                "    if: \"\\x02\"\n",
                StringComparison.Ordinal),
        ];

        foreach (var yaml in yamls)
        {
            var report = Report(yaml);

            Assert.NotEmpty(report);
            foreach (var line in report.Split('\n'))
            {
                Assert.DoesNotMatch(@"\p{Cc}", line);
            }
        }
    }

    [Fact]
    public void AConditionTheGateCannotReadAsText_IsDescribedInWords() =>
        Assert.Equal(
            "ci.yml job 'suites' carries a condition the gate cannot vouch for: `a value the "
                + "gate cannot read as text`. The gate reads only "
                + "`github.event.pull_request.draft == false`, with or without `${{ }}`",
            Report(CompleteWorkflow.Replace(
                "    if: github.event.pull_request.draft == false\n",
                "    if:\n      - github.event.pull_request.draft == false\n",
                StringComparison.Ordinal)));

    // ---- The report ---------------------------------------------------------

    [Fact]
    public void EveryFault_IsNamedOnItsOwnLine()
    {
        var report = Report(WithConcurrency("").Replace(
            "    if: github.event.pull_request.draft == false\n", "", StringComparison.Ordinal));

        Assert.Equal([NoConcurrency, NoGuard], report.Split('\n'));
    }

    /// <summary>
    /// One fault is one line, whatever the file put in the value the fault
    /// quotes. A block scalar carries a newline into a job key, an activity
    /// type and a condition, and a report split on newlines has to keep naming
    /// the file on every line it produces.
    /// </summary>
    /// <remarks>
    /// This is stated over the report rather than over the messages, because a
    /// message written next year is inside the property and outside any list of
    /// the values the gate quotes today.
    /// </remarks>
    [Fact]
    public void EveryLineOfAReport_IsOneFaultAboutOneWorkflow()
    {
        (string Workflow, string Yaml)[] corpus =
        [
            ("w0.yml", CompleteWorkflow.Replace(
                "  suites:\n", "  ? |\n    suites\n  :\n", StringComparison.Ordinal)),
            ("w1.yml", WithTypes("[\"opened\\n\", synchronize]")),
            ("w2.yml", CompleteWorkflow.Replace(
                "    if: github.event.pull_request.draft == false\n",
                "    if: |\n      github.event.pull_request.draft == false\n",
                StringComparison.Ordinal)),
            ("w3.yml", "on:\n  pull_request:\n jobs:\n\t- broken\n"),
            ("w4.yml", WithConcurrency("")),
        ];

        var report = WorkflowDraftGuards.UnguardedJobReport(corpus, []);

        Assert.NotEmpty(report);
        foreach (var line in report.Split('\n'))
        {
            Assert.Matches(@"^w\d+\.yml \S", line);
            Assert.DoesNotContain("  ", line, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void AWorkflowThatIsNotValidYaml_IsReportedByName()
    {
        var report = Report("on:\n  pull_request:\n jobs:\n\t- broken\n");

        Assert.StartsWith("ci.yml cannot be read as YAML: ", report, StringComparison.Ordinal);
        Assert.Single(report.Split('\n'));
    }
}
