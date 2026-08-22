using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// Fails when a pull-request workflow can spend runner minutes it does not owe:
/// a job that runs on a draft, a trigger that never fires when the draft is
/// marked ready, or a superseded head left to run to completion.
/// The gate derives the workflow set from the directory. A new pull-request
/// workflow crosses it with no edit here.
/// </summary>
/// <remarks>
/// The draft guard and the activity types are one mitigation, and
/// <see cref="WorkflowDraftGuards"/> states the whole rule the workflow files
/// cite. The guard alone is the failure this class exists to prevent:
/// <c>ready_for_review</c> is not a default type, so a guarded job whose
/// workflow kept the default types is a job nothing ever starts, and the pull
/// request reaches review with no CI at all. Both halves are asserted on every
/// file, so neither can be added without the other.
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
        "ci.yml does not set `concurrency.cancel-in-progress: true`, so the superseded head "
        + "runs to completion while the head that replaced it waits behind it";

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

    private const string DefaultTypes =
        "ci.yml declares `on: pull_request` with no `types`, so it keeps GitHub's defaults "
        + "(opened, synchronize, reopened) and never fires when a draft is marked ready or "
        + "converted back to draft. Add `types: [opened, synchronize, reopened, "
        + "ready_for_review, converted_to_draft]`";

    private static string MissingTypes(string trigger, string listed, string missing) =>
        "ci.yml lists `on: " + trigger + "` types [" + listed + "], which leave out ["
        + missing + "]. Listing `types` replaces GitHub's defaults, so every type that must "
        + "start a run has to be named. Write `types: [opened, synchronize, reopened, "
        + "ready_for_review, converted_to_draft]`";

    private static string UnvouchedCondition(string condition) =>
        "ci.yml job 'suites' carries a condition the gate cannot vouch for: `" + condition
        + "`. The gate reads only `github.event.pull_request.draft == false`, with or "
        + "without `${{ }}`";

    private static string Report(string yaml) =>
        WorkflowDraftGuards.UnguardedJobReport([("ci.yml", yaml)]);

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
        ["Concurrency.CancelInProgress"] =
            ["AConcurrencyBlockThatDoesNotCancel_IsReported", "ACancelInProgressExpression_IsRefused"],
        ["Concurrency.Group"] =
            ["AConcurrencyGroupTheGateCannotRead_IsReported", "TheShorthandConcurrencyScalar_IsReportedForTheCancelSwitch"],
        ["Job.If"] =
            ["AJobWithNoDraftGuard_IsReported", "AConditionTheGateCannotVouchFor_IsReported"],
        ["Job.IsMapping"] =
            ["AJobThatIsNotAMapping_IsReported", "CompleteWorkflow_IsNotReported"],
        ["Job.Name"] =
            ["AJobWithNoDraftGuard_IsReported", "AQuotedJobKeyIsStillAJob"],
        ["Trigger.Keys"] =
            ["EveryKeyOnAPullRequestTrigger_IsReadOrDismissed", "CommittedWorkflow_ParsesEveryJobItDeclares"],
        ["Trigger.Name"] =
            ["PullRequestTarget_IsGatedTheSameWay", "DefaultActivityTypes_AreReported"],
        ["Trigger.Types"] =
            ["DefaultActivityTypes_AreReported", "ActivityTypesWithoutReadyForReview_AreReported"],
        ["Trigger.Unreadable"] =
            ["ATriggerInAShapeTheGateCannotRead_IsReported", "AnEmptyTriggerValue_TakesTheDefaultTypes"],
        ["Workflow.Concurrency"] =
            ["AWorkflowWithNoConcurrencyBlock_IsReported", "CompleteWorkflow_IsNotReported"],
        ["Workflow.Jobs"] =
            ["CommittedWorkflow_ParsesEveryJobItDeclares", "AWorkflowWhoseJobsAreNotAMapping_IsReported"],
        ["Workflow.Triggers"] =
            ["AWorkflowThatDoesNotRunOnPullRequests_IsNotThisGatesSubject", "PullRequestTarget_IsGatedTheSameWay"],
        ["Workflow.Unreadable"] =
            ["AWorkflowThatIsNotValidYaml_IsReportedByName", "CompleteWorkflow_IsNotReported"],
        ["Describe"] =
            ["AConditionTheGateCannotReadAsText_IsDescribedInWords", "NoReportCarriesTheUnreadableSentinel"],
        ["EventNameShape"] =
            ["AnOnValueThatNamesNoEvent_IsReported", "AnOnBlockNamingOnlyOtherEvents_IsNotThisGatesSubject"],
        ["NamesAnEvent"] =
            ["AnOnValueThatNamesNoEvent_IsReported", "AnOnSequenceEntryTheGateCannotRead_IsReported"],
        ["Trigger.TypesUnreadable"] =
            ["ActivityTypesWrittenAsAScalar_AreReported", "ActivityTypesWithAnEntryTheGateCannotRead_AreReported"],
        ["UnreadableEventEntry"] =
            ["AnOnSequenceEntryTheGateCannotRead_IsReported", "AnOnMappingKeyTheGateCannotRead_IsReported"],
        ["Workflow.Fault"] =
            ["AnOnBlockThatIsAbsent_IsReported", "ADocumentWhoseRootIsNotAMapping_IsReported"],
        ["YamlWordsThatNameNoEvent"] =
            ["AnOnValueThatNamesNoEvent_IsReported", "AnOnBlockNamingOnlyOtherEvents_IsNotThisGatesSubject"],
        ["ConcurrencyFaults"] =
            ["AWorkflowWithNoConcurrencyBlock_IsReported", "AConcurrencyBlockThatDoesNotCancel_IsReported",
             "PullRequestTarget_WithThePerRefGroup_IsReported"],
        ["PerRefGroup"] =
            ["AConcurrencyGroupTheGateCannotRead_IsReported", "APullRequestWorkflow_WithThePullRequestNumberGroup_IsReported"],
        ["PerRefGroupShape"] =
            ["AConcurrencyGroupTheGateCannotRead_IsReported", "AConcurrencyGroupWithExtraWhitespace_IsAccepted"],
        ["PerPullRequestGroup"] =
            ["PullRequestTarget_WithThePerRefGroup_IsReported", "PullRequestTarget_IsGatedTheSameWay"],
        ["PerPullRequestGroupShape"] =
            ["PullRequestTarget_IsGatedTheSameWay", "ThePerPullRequestGroupWithExtraWhitespace_IsAccepted"],
        ["DraftGuards"] =
            ["TheGuardInsideAnExpressionBlock_IsAccepted", "AConditionTheGateCannotVouchFor_IsReported"],
        ["Entries"] =
            ["AQuotedJobKeyIsStillAJob", "EveryKeyOnAPullRequestTrigger_IsReadOrDismissed",
             "AJobKeyTheGateCannotRead_IsReported", "ATriggerKeyTheGateCannotRead_IsReported"],
        ["Faults"] =
            ["CompleteWorkflow_IsNotReported", "EveryFault_IsNamedOnItsOwnLine"],
        ["GuardedJobs"] =
            ["CommittedWorkflows_GiveTheGateAtLeastOneJobToCheck", "EveryPullRequestWorkflow_ContributesAGuardedJob"],
        ["IsTrue"] =
            ["AConcurrencyBlockThatDoesNotCancel_IsReported", "ACancelInProgressExpression_IsRefused"],
        ["JobFaults"] =
            ["AJobWithNoDraftGuard_IsReported", "AJobThatIsNotAMapping_IsReported",
             "AJobKeyTheGateCannotRead_IsReported"],
        ["JobNames"] =
            ["CommittedWorkflow_ParsesEveryJobItDeclares", "AQuotedJobKeyIsStillAJob"],
        ["KeysOnPullRequestTriggers"] =
            ["EveryKeyOnAPullRequestTrigger_IsReadOrDismissed", "CommittedWorkflows_GiveTheGateAtLeastOneJobToCheck"],
        ["OneLine"] =
            ["AMultiLineConditionIsReportedOnOneLine", "AWorkflowThatIsNotValidYaml_IsReportedByName"],
        ["Parse"] =
            ["CommittedWorkflow_ParsesEveryJobItDeclares", "AWorkflowThatIsNotValidYaml_IsReportedByName",
             "AnEmptyDocument_IsReported", "AStreamOfSeveralDocuments_IsReported"],
        ["PullRequestTarget"] =
            ["PullRequestTarget_WithThePerRefGroup_IsReported", "PullRequestTarget_IsGatedTheSameWay"],
        ["PullRequestTriggers"] =
            ["PullRequestTarget_IsGatedTheSameWay", "AWorkflowThatDoesNotRunOnPullRequests_IsNotThisGatesSubject"],
        ["ReadConcurrency"] =
            ["TheShorthandConcurrencyScalar_IsReportedForTheCancelSwitch", "AWorkflowWithNoConcurrencyBlock_IsReported"],
        ["ReadJobs"] =
            ["AWorkflowWhoseJobsAreNotAMapping_IsReported", "AJobThatIsNotAMapping_IsReported"],
        ["ReadTrigger"] =
            ["AnEmptyTriggerValue_TakesTheDefaultTypes", "ATriggerInAShapeTheGateCannotRead_IsReported",
             "ATriggerKeyTheGateCannotRead_IsReported"],
        ["ReadTriggers"] =
            ["TheOnKeyIsReadAsAString_NotAsYamlTrue", "AnOnSequence_TakesTheDefaultTypes",
             "AWorkflowThatDoesNotRunOnPullRequests_IsNotThisGatesSubject", "AnOnBlockThatIsAbsent_IsReported"],
        ["ReadTypes"] =
            ["ActivityTypesWithoutReadyForReview_AreReported", "ActivityTypesInAShapeTheGateCannotRead_AreReported"],
        ["RequiredActivityTypes"] =
            ["ActivityTypesWithoutReadyForReview_AreReported", "ActivityTypesThatReplaceTheDefaults_AreReported"],
        ["RequiredTypesList"] =
            ["DefaultActivityTypes_AreReported", "ActivityTypesWrittenAsAScalar_AreReported"],
        ["RunsOnPullRequests"] =
            ["EveryPullRequestWorkflow_ContributesAGuardedJob", "AWorkflowThatDoesNotRunOnPullRequests_IsNotThisGatesSubject"],
        ["Scalar"] =
            ["ACancelInProgressExpression_IsRefused", "AConditionTheGateCannotReadAsText_IsDescribedInWords"],
        ["TriggerFaults"] =
            ["DefaultActivityTypes_AreReported", "ATriggerInAShapeTheGateCannotRead_IsReported"],
        ["UnguardedJobReport"] =
            ["CompleteWorkflow_IsNotReported", "EveryFault_IsNamedOnItsOwnLine"],
        ["UnknownMarker"] =
            ["ActivityTypesInAShapeTheGateCannotRead_AreReported", "AConditionTheGateCannotReadAsText_IsDescribedInWords"],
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
    public void CommittedWorkflows_EveryPullRequestJobIsGuardedAndResumable()
    {
        var workflows = WorkflowCrashDumps.ReadWorkflows(GoldenFile.RepoRoot());

        var report = WorkflowDraftGuards.UnguardedJobReport(workflows);

        Assert.True(
            report.Length == 0,
            "A pull-request workflow can spend runner minutes it does not owe. Each line "
                + "below names the file and what it misses. The draft guard and the "
                + "ready_for_review activity type must be added together — the guard alone "
                + "stops CI running at all.\n" + report);
    }

    [Fact]
    public void CommittedWorkflows_GiveTheGateAtLeastOneJobToCheck()
    {
        var guarded = WorkflowDraftGuards.GuardedJobs(
            WorkflowCrashDumps.ReadWorkflows(GoldenFile.RepoRoot()));

        Assert.True(
            guarded.Count > 0,
            "No workflow runs on a pull request, so the gate above asserts nothing. Restore "
                + "the pull_request trigger, or delete both tests.");
    }

    /// <summary>
    /// A whole-corpus guard goes coarse as workflows are added: one file alone
    /// keeps it green. This one asks the question of each file.
    /// </summary>
    [Fact]
    public void EveryPullRequestWorkflow_ContributesAGuardedJob()
    {
        var workflows = WorkflowCrashDumps.ReadWorkflows(GoldenFile.RepoRoot());
        var onPullRequests = workflows
            .Where(entry => WorkflowDraftGuards.RunsOnPullRequests(entry.Yaml))
            .ToList();

        Assert.NotEmpty(onPullRequests);

        foreach (var entry in onPullRequests)
        {
            Assert.True(
                WorkflowDraftGuards.GuardedJobs([entry]).Count > 0,
                entry.Workflow + " runs on pull requests, but the gate reads no job in it. "
                    + "The gate stopped checking that file.");
        }
    }

    /// <summary>
    /// Pins the parse, not the rule. A job the reader silently drops leaves the
    /// rule green, so the reader must name every job the file declares.
    /// </summary>
    [Fact]
    public void CommittedWorkflow_ParsesEveryJobItDeclares()
    {
        string[] expected =
            ["suites", "timezone", "verification", "test", "benchmark-smoke", "no-solver-probe"];

        var actual = WorkflowDraftGuards.JobNames(File.ReadAllText(
            Path.Combine(GoldenFile.RepoRoot(), ".github", "workflows", "dotnet-tests.yml")));

        Assert.True(
            expected.SequenceEqual(actual, StringComparer.Ordinal),
            "dotnet-tests.yml no longer declares the job list this test pins. Add or remove "
                + "the job name here when you add or remove a job.\n"
                + "pinned: " + string.Join(", ", expected) + "\n"
                + "parsed: " + string.Join(", ", actual));
    }

    /// <summary>
    /// The workflows that must stay outside the gate. A trigger the gate does
    /// not read cannot start a run on a draft, so gating it would demand a
    /// guard that never evaluates.
    /// </summary>
    [Theory]
    [InlineData("release.yml")]
    [InlineData("publish.yml")]
    [InlineData("mutation.yml")]
    public void AWorkflowThatDoesNotRunOnPullRequests_IsNotThisGatesSubject(string file)
    {
        var yaml = File.ReadAllText(
            Path.Combine(GoldenFile.RepoRoot(), ".github", "workflows", file));

        Assert.False(WorkflowDraftGuards.RunsOnPullRequests(yaml));
        Assert.Empty(WorkflowDraftGuards.UnguardedJobReport([(file, yaml)]));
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
    /// A row that names a test which does not exist pins nothing.
    /// </summary>
    [Fact]
    public void EveryPinnedRowNamesTestsThatExist()
    {
        var declared = typeof(WorkflowDraftGuardTests)
            .GetMethods()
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
        var declared = WorkflowDraftGuards.KeysOnPullRequestTriggers(
            WorkflowCrashDumps.ReadWorkflows(GoldenFile.RepoRoot()));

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

    // ---- Rule 1: every job carries the draft guard ---------------------------

    [Fact]
    public void CompleteWorkflow_IsNotReported() => Assert.Empty(Report(CompleteWorkflow));

    [Fact]
    public void AJobWithNoDraftGuard_IsReported() =>
        Assert.Equal(NoGuard, Report(WithCondition("")));

    [Fact]
    public void TheGuardInsideAnExpressionBlock_IsAccepted() =>
        Assert.Empty(Report(WithCondition("${{ github.event.pull_request.draft == false }}")));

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
    /// The same key on a pull-request trigger. Filtering it away would leave
    /// the trigger looking complete to both the rule and the key table.
    /// </summary>
    [Fact]
    public void ATriggerKeyTheGateCannotRead_IsReported()
    {
        var yaml = CompleteWorkflow.Replace(
            "  pull_request:\n    branches: [main]\n"
                + "    types: [opened, synchronize, reopened, ready_for_review, "
                + "converted_to_draft]\n",
            "  pull_request:\n    ? [a, b]\n    : c\n",
            StringComparison.Ordinal);

        Assert.Equal(
            "ci.yml declares `on: pull_request` as a mapping with a key the gate cannot read "
                + "as a name, so the gate cannot read its activity types",
            Report(yaml));
    }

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
                "pull_request",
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
                "pull_request",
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
                + "as a list: [opened, synchronize, reopened, ready_for_review, "
                + "converted_to_draft]",
            Report(WithTypes("{ opened: true }")));

    [Fact]
    public void AnEmptyTriggerValue_TakesTheDefaultTypes()
    {
        var yaml = CompleteWorkflow.Replace(
            "  pull_request:\n    branches: [main]\n"
                + "    types: [opened, synchronize, reopened, ready_for_review, "
                + "converted_to_draft]\n",
            "  pull_request:\n",
            StringComparison.Ordinal);

        Assert.Equal(DefaultTypes, Report(yaml));
    }

    [Fact]
    public void ATriggerInAShapeTheGateCannotRead_IsReported()
    {
        var yaml = CompleteWorkflow.Replace(
            "  pull_request:\n    branches: [main]\n"
                + "    types: [opened, synchronize, reopened, ready_for_review, "
                + "converted_to_draft]\n",
            "  pull_request: [main]\n",
            StringComparison.Ordinal);

        Assert.Equal(
            "ci.yml declares `on: pull_request` as a sequence, so the gate cannot read its "
                + "activity types",
            Report(yaml));
    }

    /// <summary>
    /// A sequence <c>on:</c> names triggers and configures nothing, so the
    /// activity types are the defaults. That is a fault, not a refusal.
    /// </summary>
    [Fact]
    public void AnOnSequence_TakesTheDefaultTypes()
    {
        var yaml = """
            on: [push, pull_request]

            concurrency:
              group: ${{ github.workflow }}-${{ github.ref }}
              cancel-in-progress: true

            jobs:
              suites:
                if: github.event.pull_request.draft == false
                runs-on: ubuntu-latest
            """;

        Assert.Equal(DefaultTypes, Report(yaml));
    }

    /// <summary>
    /// <c>pull_request_target</c> starts runs on pull requests too, and this
    /// repo declares none. The gate must already know it, or the first one
    /// committed walks past.
    /// </summary>
    [Fact]
    public void PullRequestTarget_IsGatedTheSameWay()
    {
        var yaml = WithConcurrency(PerPullRequestConcurrency).Replace(
            "  pull_request:", "  pull_request_target:", StringComparison.Ordinal);

        Assert.True(WorkflowDraftGuards.RunsOnPullRequests(yaml));
        Assert.Empty(Report(yaml));
        Assert.Equal(
            MissingTypes(
                "pull_request_target",
                "opened, synchronize, reopened",
                "ready_for_review, converted_to_draft"),
            Report(yaml.Replace(
                ", ready_for_review, converted_to_draft]", "]", StringComparison.Ordinal)));
    }

    /// <summary>
    /// <c>pull_request_target</c> runs against the base branch, so
    /// <c>github.ref</c> is <c>refs/heads/main</c> for every pull request onto
    /// main. The per-ref group would hold them all, and cancelling in progress
    /// would then cancel unrelated pull requests.
    /// </summary>
    [Fact]
    public void PullRequestTarget_WithThePerRefGroup_IsReported() =>
        Assert.Equal(
            UnreadableGroupOnTarget,
            Report(CompleteWorkflow.Replace(
                "  pull_request:", "  pull_request_target:", StringComparison.Ordinal)));

    /// <summary>
    /// The whitespace GitHub allows inside an expression, on the group the
    /// <c>pull_request_target</c> arm requires.
    /// </summary>
    [Fact]
    public void ThePerPullRequestGroupWithExtraWhitespace_IsAccepted() =>
        Assert.Empty(Report(WithConcurrency(
            "concurrency:\n  group: ${{github.workflow}}-${{ github.event.pull_request.number"
            + "||github.ref }}\n  cancel-in-progress: true\n\n")
            .Replace("  pull_request:", "  pull_request_target:", StringComparison.Ordinal)));

    /// <summary>
    /// The other arm. On a <c>pull_request</c> event <c>github.ref</c> is
    /// <c>refs/pull/&lt;n&gt;/merge</c>, so the per-ref group is already one
    /// group per pull request, and that is the shape the gate asks for.
    /// </summary>
    [Fact]
    public void APullRequestWorkflow_WithThePullRequestNumberGroup_IsReported() =>
        Assert.Equal(UnreadableGroup, Report(WithConcurrency(PerPullRequestConcurrency)));

    /// <summary>
    /// YAML 1.1 resolves a bare <c>on</c> to a boolean. A reader that let that
    /// happen would find no trigger in any committed file, and would pass every
    /// workflow vacuously while reporting nothing.
    /// </summary>
    [Fact]
    public void TheOnKeyIsReadAsAString_NotAsYamlTrue()
    {
        Assert.True(WorkflowDraftGuards.RunsOnPullRequests(CompleteWorkflow));

        var quoted = CompleteWorkflow.Replace("on:", "\"on\":", StringComparison.Ordinal);
        Assert.True(WorkflowDraftGuards.RunsOnPullRequests(quoted));
    }

    // ---- The detector refuses rather than skips ------------------------------

    /// <summary>
    /// The detector must never answer "not my subject" for a shape it cannot
    /// classify. A workflow the gate drops is a workflow with no gate, and it
    /// drops silently — there is no line in the report to notice.
    /// </summary>
    /// <remarks>
    /// Each case below reaches the reader as a document that parses cleanly, so
    /// none of them is caught by the YAML error path. Each must produce a fault
    /// of its own instead, because the alternative — no triggers and no report
    /// — is exactly what a correctly classified non-pull-request workflow
    /// produces, and the gate would then be silent about a file it never read.
    /// That collision is the cause #815's root-cause analysis named: a value
    /// the reader cannot classify returning what a value that classified clean
    /// returns.
    /// </remarks>
    [Fact]
    public void AnOnBlockThatIsAbsent_IsReported() =>
        Assert.Equal(
            "ci.yml declares no `on:` block, so the gate cannot tell whether it runs on "
                + "pull requests",
            Report("jobs:\n  suites:\n    runs-on: ubuntu-latest\n"));

    [Fact]
    public void AnEmptyOnBlock_IsReported() =>
        Assert.Equal(
            "ci.yml declares an `on:` block with no value, so the gate cannot tell whether "
                + "it runs on pull requests",
            Report("on:\n\njobs:\n  suites:\n    runs-on: ubuntu-latest\n"));

    /// <summary>
    /// <c>on: 42</c> is valid YAML. It names no event, so the reader cannot
    /// decide the question it exists to answer.
    /// </summary>
    /// <remarks>
    /// The test is a shape: the plain scalars YAML resolves to a number, a
    /// boolean or null are the ones that cannot be an event name. That is
    /// checked against the value rather than against a list of the events
    /// GitHub defines, because keeping such a list is the trap #846 describes.
    /// </remarks>
    [Theory]
    [InlineData("42")]
    [InlineData("4.5")]
    [InlineData("true")]
    [InlineData("null")]
    [InlineData("-7")]
    public void AnOnValueThatNamesNoEvent_IsReported(string value) =>
        Assert.Equal(
            "ci.yml declares `on: " + value + "`, which names no event, so the gate cannot "
                + "tell whether it runs on pull requests",
            Report("on: " + value + "\n\njobs:\n  suites:\n    runs-on: ubuntu-latest\n"));

    [Fact]
    public void AnOnSequenceEntryTheGateCannotRead_IsReported() =>
        Assert.Equal(
            "ci.yml lists an `on:` entry the gate cannot read as an event name, so it cannot "
                + "tell whether it runs on pull requests",
            Report("on:\n  - push\n  - { a: b }\n\njobs:\n  suites:\n    runs-on: ubuntu-latest\n"));

    [Fact]
    public void AnOnMappingKeyTheGateCannotRead_IsReported() =>
        Assert.Equal(
            "ci.yml lists an `on:` entry the gate cannot read as an event name, so it cannot "
                + "tell whether it runs on pull requests",
            Report("on:\n  ? [a, b]\n  : c\n\njobs:\n  suites:\n    runs-on: ubuntu-latest\n"));

    /// <summary>
    /// The accepted side of the same rule. A sequence or scalar naming real
    /// events, none of them a pull-request trigger, is classified rather than
    /// refused: membership in a known set is decidable for a name, so refusing
    /// it would fire on valid files and buy nothing.
    /// </summary>
    [Theory]
    [InlineData("on: push\n")]
    [InlineData("on: [push, workflow_dispatch]\n")]
    [InlineData("on:\n  push:\n    branches: [main]\n")]
    public void AnOnBlockNamingOnlyOtherEvents_IsNotThisGatesSubject(string on)
    {
        var yaml = on + "\njobs:\n  suites:\n    runs-on: ubuntu-latest\n";

        Assert.False(WorkflowDraftGuards.RunsOnPullRequests(yaml));
        Assert.Empty(Report(yaml));
    }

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
                + "as a list: [opened, synchronize, reopened, ready_for_review, "
                + "converted_to_draft]",
            Report(WithTypes("ready_for_review")));

    [Fact]
    public void ActivityTypesWithAnEntryTheGateCannotRead_AreReported() =>
        Assert.Equal(
            "ci.yml declares `on: pull_request` with a `types` value the gate cannot read "
                + "(an entry that is not a name), so it cannot tell which activity types "
                + "start a run. Write it as a list: [opened, synchronize, reopened, "
                + "ready_for_review, converted_to_draft]",
            Report(WithTypes("[opened, { a: b }]")));

    // ---- No report ever carries the sentinel --------------------------------

    /// <summary>
    /// The unknown marker is a control character. A report that interpolates it
    /// carries something the reader cannot see, which is a gate whose message
    /// says nothing at the moment it matters.
    /// </summary>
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
        ];

        foreach (var yaml in yamls)
        {
            var report = Report(yaml);

            Assert.NotEmpty(report);
            Assert.DoesNotContain('\u0002', report);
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
    /// An expression decides at run time, and the gate reads the file. Only the
    /// literal <c>true</c> is a promise the file makes.
    /// </summary>
    [Theory]
    [InlineData("${{ github.event_name == 'pull_request' }}")]
    [InlineData("false")]
    public void ACancelInProgressExpression_IsRefused(string value) =>
        Assert.Equal(
            NoCancel,
            Report(WithConcurrency("concurrency:\n  group: ${{ github.workflow }}-${{ github.ref }}\n"
                + "  cancel-in-progress: " + value + "\n\n")));

    // ---- The report ---------------------------------------------------------

    [Fact]
    public void EveryFault_IsNamedOnItsOwnLine()
    {
        var report = Report(WithConcurrency("").Replace(
            "    if: github.event.pull_request.draft == false\n", "", StringComparison.Ordinal));

        Assert.Equal([NoConcurrency, NoGuard], report.Split('\n'));
    }

    [Fact]
    public void AWorkflowThatIsNotValidYaml_IsReportedByName()
    {
        var report = Report("on:\n  pull_request:\n jobs:\n\t- broken\n");

        Assert.StartsWith("ci.yml cannot be read as YAML: ", report, StringComparison.Ordinal);
        Assert.DoesNotContain("\n", report, StringComparison.Ordinal);
    }
}
