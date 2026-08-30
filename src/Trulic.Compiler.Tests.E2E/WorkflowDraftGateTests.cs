using YamlDotNet.RepresentationModel;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// What the one job a draft pull request runs selects, and what keeps a draft
/// pull request from merging on greens it earned by running nothing.
///
/// <para>Both are claims about <c>dotnet-tests.yml</c> that only that job can
/// hold. Every other job in every pull-request workflow skips drafts, so a
/// change made ON a draft pull request meets exactly one real check; a claim
/// held anywhere else is asserted after the edit it was supposed to refuse has
/// already had its effect.</para>
///
/// <para><b>What it does not hold.</b> Three facts belong to GitHub and to a
/// ruleset on <c>main</c>, and no offline test can take any of them. Each is
/// paired with the half of it this class does take, from the committed
/// workflows and the assembly:
/// <list type="bullet">
/// <item>That a job skipped by an <c>if:</c> reports a conclusion which
/// SATISFIES a required status check. What is taken: which jobs carry such a
/// guard, and that the trigger list keeps the event that ends the draft
/// (<see cref="TheDraftMitigation_KeepsTheEventThatEndsIt"/>).</item>
/// <item>That a check which never reports BLOCKS instead. What is taken: that
/// removing a trigger removes the run, which is why one event is named rather
/// than the list pinned.</item>
/// <item>That <c>workflow-gates</c> is in <c>main</c>'s required set IN ITS OWN
/// RIGHT, alongside <c>test</c>. Nothing in this tree commits branch protection,
/// and this class's whole consequence rests on it: drop <c>workflow-gates</c>
/// from that set — a GitHub-side edit invisible to every file here — and all
/// four tests below still pass while holding nothing. It cannot be carried by
/// <c>test</c>'s <c>needs</c>, because on a draft head <c>test</c> is itself
/// skipped-and-satisfying and its dependency step never evaluates. What is
/// taken: that <c>workflow-gates</c> carries no draft guard and no skipping
/// <c>needs</c>, and that every other job does
/// (<see cref="ThisGate_IsSelectedByTheJobThatRunsOnADraft"/>).</item>
/// </list>
/// <c>WorkflowMutationHonestyTests</c> states its GitHub-owned facts the same
/// way.</para>
/// </summary>
public class WorkflowDraftGateTests
{
    [Fact]
    public void ThisGate_IsSelectedByTheJobThatRunsOnADraft() =>
        DraftProofJob.AssertSelects(typeof(WorkflowDraftGateTests));

    /// <summary>
    /// The anchoring property, over the whole assembly rather than over the
    /// classes somebody remembered.
    ///
    /// <para>A filter term that matches only past a class's dot selects ONE
    /// method and leaves its siblings behind — and takes that claim back out of
    /// the job the day the method is renamed, with every suite still green. That
    /// is a member leaving a population without failing, which is what
    /// <c>docs/testing/unfalsifiable-surface-taxonomy.md</c> is about. The
    /// committed term carries the namespace, so it can only land where the
    /// namespace ends and no method name can match it; this re-takes that
    /// against the assembly rather than trusting the spelling.</para>
    ///
    /// <para>The population is every method carrying an attribute xUnit
    /// dispatches on, so a <c>[Theory]</c> and any derived fact are in it.</para>
    /// </summary>
    [Fact]
    public void NoTest_EntersTheDraftProofJobByItsMethodName()
    {
        var entrants = DraftProofJob.EntrantsByMethodName(
            typeof(WorkflowDraftGateTests).Assembly, out var inspected);

        Assert.True(
            inspected > 0,
            "This assembly declares no test methods this reader can see, so the property below is "
            + "asserted over nothing.");

        Assert.True(
            entrants.Count == 0,
            "These tests are selected by the job a draft pull request runs through their own METHOD "
            + "names, without their siblings:\n"
            + string.Join('\n', entrants.Select(name => "  " + name))
            + "\nRenaming one takes its claim out of that job with every suite still green. Move the "
            + "claim into a class the filter selects, or anchor the filter.");
    }

    /// <summary>
    /// Membership of the draft-proof job is deliberate, and this is what makes
    /// it so: every class the job selects must pin its own membership.
    ///
    /// <para>The filter's term is a SUBSTRING of the fully-qualified name, so a
    /// class also enters through a nested namespace carrying the term, whatever
    /// the class is called. That direction only adds and so cannot drop a claim
    /// — but a class that arrives without a pin is inside the job with nothing
    /// holding it there, and the next rename takes it out in silence. The
    /// population comes from reflection crossed with the committed filter, not
    /// from a list, so a class arriving either way is NAMED rather than
    /// blessed.</para>
    /// </summary>
    [Fact]
    public void EverySelectedClass_PinsItsOwnMembership()
    {
        var selected = DraftProofJob.SelectedTypes(typeof(WorkflowDraftGateTests).Assembly);

        Assert.True(
            selected.Count > 0,
            "The job a draft pull request runs selects no test class in this assembly at all.");

        var unpinned = selected
            .Where(type => !DraftProofJob.TestMethods(type)
                .Any(method => method.Name == nameof(ThisGate_IsSelectedByTheJobThatRunsOnADraft)))
            .Select(type => "  " + type.FullName)
            .ToList();

        Assert.True(
            unpinned.Count == 0,
            "These classes are selected by the job a draft pull request runs and hold no pin on their "
            + "own membership of it:\n" + string.Join('\n', unpinned)
            + "\nA rename then drops one out of that job in silence. Give each a `"
            + nameof(ThisGate_IsSelectedByTheJobThatRunsOnADraft) + "`, or move it out of the "
            + "selection.");
    }

    /// <summary>
    /// The bound under all three readers the draft-proof set rests on — the job
    /// guards, the <c>needs</c> closure, and the test filters.
    ///
    /// <para>Recognising a bounded vocabulary is a judgement about the workflows
    /// this repository writes today, so a shape outside it fails here instead of
    /// being read as "runs on a draft", read partially, or assumed harmless. The
    /// difference between an allowlist over a scan and a list of the shapes
    /// somebody happened to think of is which way the unknown case falls.</para>
    /// </summary>
    [Fact]
    public void EveryShapeTheDraftProofSetRestsOn_IsOneThisReaderUnderstands()
    {
        var refusals = DraftProofJob.Refusals();

        Assert.True(
            refusals.Count == 0,
            "The set of jobs a draft pull request runs, and what they select, rests on shapes this "
            + "reader cannot classify:\n" + string.Join('\n', refusals)
            + "\nTeach the reader the shape, or the set is a guess.");
    }

    /// <summary>
    /// The claim the whole file rests on, re-taken over every pull-request
    /// workflow rather than over the one this class reads by name.
    /// </summary>
    [Fact]
    public void ExactlyOneJob_RunsOnADraftPullRequest()
    {
        var running = DraftProofJob.JobsRunningOnADraft();

        Assert.True(
            running.Count == 1,
            "Exactly one job in .github/workflows/ is meant to run on a draft pull request, and "
            + running.Count + " do: " + string.Join(", ", running)
            + ". A second one reports a real result on a draft that no gate here reads; none at all "
            + "means a draft head carries only skipped-and-satisfying checks.");

        Assert.Equal("dotnet-tests.yml: workflow-gates", running[0]);
    }

    /// <summary>
    /// A job that runs on a draft and not on a ready pull request never reports
    /// a real result on the head a merge reads, so it cannot stand in for a ready
    /// run — it inverts the mitigation the rest of this file rests on.
    /// </summary>
    [Fact]
    public void NoJob_RunsOnlyOnDrafts()
    {
        var inverted = DraftProofJob.JobsSkippingReadyPullRequests();

        Assert.True(
            inverted.Count == 0,
            "These jobs run on a draft pull request and skip a ready one: "
            + string.Join(", ", inverted)
            + ". A job guarded that way is skipped on the head a merge reads, and a skipped job "
            + "satisfies a required status check, so its real result never reaches a merge.");
    }

    /// <summary>
    /// The draft guard and the trigger list are one mitigation, and this holds
    /// the half that fails OPEN.
    ///
    /// <para>A guarded job is skipped on a draft, and a skipped job satisfies a
    /// required status check — so a draft head carries a full set of greens over
    /// having run nothing. <c>ready_for_review</c> is the only event that
    /// produces a run once the pull request stops being a draft. Drop it and
    /// those greens stand into a merge, with no run to replace them and nothing
    /// red anywhere.</para>
    ///
    /// <para>Losing any other trigger fails the other way — no run at all, so a
    /// required check never reports — which is why this names one event rather
    /// than pinning the list. Naming <c>types</c> AT ALL replaces GitHub's
    /// defaults, and those do not carry <c>ready_for_review</c>, so an absent
    /// list is the same escape.</para>
    /// </summary>
    [Fact]
    public void TheDraftMitigation_KeepsTheEventThatEndsIt()
    {
        var guarded = Jobs()
            .Select(job => (Name: ((YamlScalarNode)job.Key).Value, Guard: WorkflowYaml.Scalar(job.Value, "if")))
            .Where(job => job.Guard is not null && job.Guard.Contains("draft", StringComparison.OrdinalIgnoreCase))
            .Select(job => job.Name!)
            .ToList();

        Assert.True(
            guarded.Count > 0,
            "No job in " + DraftProofJob.TestWorkflowPath + " skips drafts any more, so the mitigation "
            + "this asserts has no subject. Delete this gate with the guards, or say which job still "
            + "needs it.");

        var triggers = WorkflowYaml.Child(WorkflowYaml.Root(DraftProofJob.TestWorkflowPath), "on");
        var pullRequest = WorkflowYaml.Child(triggers, "pull_request");

        Assert.True(
            pullRequest is not null,
            DraftProofJob.TestWorkflowPath + " no longer triggers on 'pull_request' at all. That is the "
            + "fail-SAFE direction — no run means a required check never reports and a merge is blocked "
            + "— but it is not the mitigation this asserts, so restore the trigger before reading this.");

        Assert.True(
            WorkflowYaml.Child(pullRequest, "types") is YamlSequenceNode,
            DraftProofJob.TestWorkflowPath + " lists no 'on.pull_request.types', so GitHub's defaults "
            + "apply and they do not carry 'ready_for_review'. These jobs skip drafts and are skipped "
            + "on a draft head: " + string.Join(", ", guarded) + ". Nothing would then run when the "
            + "pull request leaves draft, and a merge reads the checks that head already carries.");

        var listed = ((YamlSequenceNode)WorkflowYaml.Child(pullRequest, "types")!).Children
            .OfType<YamlScalarNode>()
            .Select(type => type.Value!)
            .ToList();

        Assert.True(
            listed.Contains("ready_for_review", StringComparer.Ordinal),
            DraftProofJob.TestWorkflowPath + " triggers on " + string.Join(", ", listed) + ", which does "
            + "not include 'ready_for_review'. These jobs skip drafts and are skipped on a draft head: "
            + string.Join(", ", guarded) + ". Nothing then runs when the pull request leaves draft, so a "
            + "merge reads the checks that head already carries — which, on the assumption stated in "
            + "this class's 'What it does not hold', is what lets it through.");
    }

    private static IEnumerable<KeyValuePair<YamlNode, YamlNode>> Jobs()
    {
        var jobs = (YamlMappingNode)WorkflowYaml.Child(
            WorkflowYaml.Root(DraftProofJob.TestWorkflowPath), "jobs")!;

        Assert.NotEmpty(jobs.Children);
        return jobs.Children;
    }
}
