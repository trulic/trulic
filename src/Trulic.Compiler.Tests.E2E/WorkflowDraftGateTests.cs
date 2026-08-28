using YamlDotNet.RepresentationModel;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// What the one job a draft pull request runs selects, and what keeps a draft
/// pull request from merging on greens it earned by running nothing.
///
/// <para>Both are claims about <c>dotnet-tests.yml</c> that only this job can
/// hold. Every other job in that file skips drafts, so a change made ON a draft
/// pull request meets exactly one real check; a claim held anywhere else is
/// asserted after the edit it was supposed to refuse has already had its
/// effect.</para>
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
    /// the required check the day the method is renamed, with every suite still
    /// green. That is a member leaving a population without failing, which is
    /// what <c>docs/testing/unfalsifiable-surface-taxonomy.md</c> is about. The
    /// committed term carries the namespace, so it can only land where the
    /// namespace ends and no method name can match it; this re-takes that
    /// against the assembly rather than trusting the spelling.</para>
    /// </summary>
    /// <remarks>
    /// <b>The bound.</b> The population is every method carrying an attribute
    /// xUnit dispatches on, so a <c>[Theory]</c> and any derived fact are in it.
    /// A theory ARGUMENT is not: the runner puts one in the name it filters on,
    /// and an argument spelling the anchor would pull one case in. That
    /// direction only ever ADDS a case, so it cannot take a claim out of the
    /// required check, which is the property here.
    /// </remarks>
    [Fact]
    public void NoTest_EntersTheRequiredCheckByItsMethodName()
    {
        var entrants = DraftProofJob.EntrantsByMethodName(
            typeof(WorkflowDraftGateTests).Assembly, out var inspected);

        Assert.True(
            inspected > 0,
            "This assembly declares no test methods this reader can see, so the property below is "
            + "asserted over nothing.");

        Assert.True(
            entrants.Count == 0,
            "These tests are selected by " + DraftProofJob.WorkflowPath + "'s draft-proof job through "
            + "their own METHOD names, without their siblings:\n"
            + string.Join('\n', entrants.Select(name => "  " + name))
            + "\nRenaming one takes its claim out of the required check with every suite still green. "
            + "Move the claim into a class the filter selects, or anchor the filter.");
    }

    /// <summary>
    /// The bound under the reader that decides which jobs run on a draft.
    /// Recognising two guard shapes is a judgement about the workflows this
    /// repository writes today, so a third shape fails here instead of being
    /// read as "runs on a draft" — the difference between an allowlist over a
    /// scan and a list of the guards somebody happened to think of.
    /// </summary>
    [Fact]
    public void EveryJobGuard_IsOneThisReaderUnderstands()
    {
        var unreadable = DraftProofJob.Jobs()
            .Select(job => (Name: ((YamlScalarNode)job.Key).Value, Guard: WorkflowYaml.Scalar(job.Value, "if")))
            .Where(job => job.Guard is not null)
            .Where(job => !DraftProofJob.SkipsDrafts(job.Guard!) && !DraftProofJob.SkipsPullRequests(job.Guard!))
            .Select(job => $"  {job.Name}: if {job.Guard}")
            .ToList();

        Assert.True(
            unreadable.Count == 0,
            "A job in " + DraftProofJob.WorkflowPath + " carries a condition this reader cannot classify, "
            + "so it counts as running on a draft without that having been checked:\n"
            + string.Join('\n', unreadable)
            + "\nTeach the reader the new guard, or the draft-proof set is a guess.");
    }

    /// <summary>
    /// The draft guard and the trigger list are one mitigation, and this holds
    /// the half that fails OPEN.
    ///
    /// <para>A guarded job is skipped on a draft, and GitHub counts a skipped
    /// job as satisfying a required status check — so a draft head carries a
    /// full set of greens over having run nothing. <c>ready_for_review</c> is
    /// the only event that produces a run once the pull request stops being a
    /// draft. Drop it and those greens stand into the merge, with no run to
    /// replace them and nothing red anywhere.</para>
    ///
    /// <para>Losing any other trigger fails the other way — no run at all, so a
    /// required check never reports and the merge is blocked — which is why
    /// this names one event rather than pinning the list. Naming
    /// <c>types</c> AT ALL replaces GitHub's defaults, and those do not carry
    /// <c>ready_for_review</c>, so an absent list is the same escape as a
    /// list missing it.</para>
    /// </summary>
    [Fact]
    public void TheDraftMitigation_KeepsTheEventThatEndsIt()
    {
        var guarded = DraftProofJob.Jobs()
            .Select(job => (Name: ((YamlScalarNode)job.Key).Value, Guard: WorkflowYaml.Scalar(job.Value, "if")))
            .Where(job => job.Guard is not null && DraftProofJob.SkipsDrafts(job.Guard!))
            .Select(job => job.Name!)
            .ToList();

        Assert.True(
            guarded.Count > 0,
            "No job in " + DraftProofJob.WorkflowPath + " skips drafts any more, so the mitigation this "
            + "asserts has no subject. Delete this gate with the guards, or say which job still needs it.");

        var triggers = WorkflowYaml.Child(WorkflowYaml.Root(DraftProofJob.WorkflowPath), "on");
        var types = WorkflowYaml.Child(WorkflowYaml.Child(triggers, "pull_request"), "types");

        Assert.True(
            types is YamlSequenceNode,
            DraftProofJob.WorkflowPath + " lists no 'on.pull_request.types', so GitHub's defaults apply "
            + "and they do not carry 'ready_for_review'. These jobs skip drafts and count as green while "
            + "doing so: " + string.Join(", ", guarded) + ". Nothing would then run when the pull request "
            + "leaves draft, and those greens are what a merge reads.");

        var listed = ((YamlSequenceNode)types!).Children
            .OfType<YamlScalarNode>()
            .Select(type => type.Value!)
            .ToList();

        Assert.True(
            listed.Contains("ready_for_review", StringComparer.Ordinal),
            DraftProofJob.WorkflowPath + " triggers on " + string.Join(", ", listed) + ", which does not "
            + "include 'ready_for_review'. These jobs skip drafts and count as green while doing so: "
            + string.Join(", ", guarded) + ". Nothing then runs when the pull request leaves draft, so a "
            + "merge reads the greens the draft earned by running nothing.");
    }
}
