using System;
using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Docs;
using Trulic.Lsp.Verification;
using Trulic.Verification.Mutation;
using Xunit;
using Policy = Trulic.Lsp.MutationFeedbackPolicy;

namespace Trulic.Lsp.Tests.Verification;

/// <summary>
/// Exhaustive state-mapping and rendering pins for the dogfooded
/// <c>MutationFeedbackPolicy.trulic</c> rules and <see cref="MutationStatus.Describe"/>
/// (#1463 criteria 4 and 5).
/// </summary>
public sealed class LiveMutationPolicyTests
{
    private static readonly Policy.LiveEvidenceState[] AllLiveStates =
    [
        Policy.LiveEvidenceState.Unmeasured,
        Policy.LiveEvidenceState.InputsChanged,
        Policy.LiveEvidenceState.Pending,
        Policy.LiveEvidenceState.Checking,
        Policy.LiveEvidenceState.Current,
        Policy.LiveEvidenceState.UnavailableNoRoot,
        Policy.LiveEvidenceState.UnavailableFolderModuleNames,
        Policy.LiveEvidenceState.UnavailableClosureErrors,
        Policy.LiveEvidenceState.UnavailableOwnRowsFailed,
        Policy.LiveEvidenceState.UnavailableCheckFailed,
    ];

    [Fact]
    public void ResolveFeedback_FullMappingAndExactCounts()
    {
        var counts = new Dictionary<Type, int>();
        var total = 0;

        foreach (var hasBuildCurrent in new[] { false, true })
        foreach (var buildMeasuringNow in new[] { false, true })
        foreach (var hasBuildStale in new[] { false, true })
        foreach (var liveState in AllLiveStates)
        {
            total++;
            var actual = Policy.MutationFeedbackPolicyFunctions.ResolveFeedback(
                hasBuildCurrent, buildMeasuringNow, hasBuildStale, liveState);

            Policy.FeedbackDisplay expected =
                hasBuildCurrent ? Policy.FeedbackDisplay.BuildCurrent :
                buildMeasuringNow ? Policy.FeedbackDisplay.BuildMeasuring :
                liveState switch
                {
                    Policy.LiveEvidenceState.Variants.Current => Policy.FeedbackDisplay.LiveCurrent,
                    Policy.LiveEvidenceState.Variants.Checking => Policy.FeedbackDisplay.Checking,
                    Policy.LiveEvidenceState.Variants.Pending => Policy.FeedbackDisplay.Pending,
                    Policy.LiveEvidenceState.Variants.UnavailableNoRoot => Policy.FeedbackDisplay.UnavailableNoRoot,
                    Policy.LiveEvidenceState.Variants.UnavailableFolderModuleNames => Policy.FeedbackDisplay.UnavailableFolderModuleNames,
                    Policy.LiveEvidenceState.Variants.UnavailableClosureErrors => Policy.FeedbackDisplay.UnavailableClosureErrors,
                    Policy.LiveEvidenceState.Variants.UnavailableOwnRowsFailed => Policy.FeedbackDisplay.UnavailableOwnRowsFailed,
                    Policy.LiveEvidenceState.Variants.UnavailableCheckFailed => Policy.FeedbackDisplay.UnavailableCheckFailed,
                    Policy.LiveEvidenceState.Variants.InputsChanged => Policy.FeedbackDisplay.InputsChanged,
                    Policy.LiveEvidenceState.Variants.Unmeasured => hasBuildStale ? Policy.FeedbackDisplay.InputsChanged : Policy.FeedbackDisplay.Absent,
                    _ => throw new InvalidOperationException(),
                };

            Assert.Equal(expected, actual);
            counts[actual.GetType()] = counts.GetValueOrDefault(actual.GetType()) + 1;
        }

        Assert.Equal(80, total);
        Assert.Equal(12, counts.Count);
        Assert.Equal(40, counts[typeof(Policy.FeedbackDisplay.Variants.BuildCurrent)]);
        Assert.Equal(20, counts[typeof(Policy.FeedbackDisplay.Variants.BuildMeasuring)]);
        Assert.Equal(2, counts[typeof(Policy.FeedbackDisplay.Variants.LiveCurrent)]);
        Assert.Equal(2, counts[typeof(Policy.FeedbackDisplay.Variants.Checking)]);
        Assert.Equal(2, counts[typeof(Policy.FeedbackDisplay.Variants.Pending)]);
        Assert.Equal(3, counts[typeof(Policy.FeedbackDisplay.Variants.InputsChanged)]);
        Assert.Equal(1, counts[typeof(Policy.FeedbackDisplay.Variants.Absent)]);
        Assert.Equal(2, counts[typeof(Policy.FeedbackDisplay.Variants.UnavailableNoRoot)]);
        Assert.Equal(2, counts[typeof(Policy.FeedbackDisplay.Variants.UnavailableFolderModuleNames)]);
        Assert.Equal(2, counts[typeof(Policy.FeedbackDisplay.Variants.UnavailableClosureErrors)]);
        Assert.Equal(2, counts[typeof(Policy.FeedbackDisplay.Variants.UnavailableOwnRowsFailed)]);
        Assert.Equal(2, counts[typeof(Policy.FeedbackDisplay.Variants.UnavailableCheckFailed)]);
    }

    [Fact]
    public void DecideAdmission_FullMappingAndExactCounts()
    {
        var counts = new Dictionary<Type, int>();
        var total = 0;

        foreach (var hasRoot in new[] { false, true })
        foreach (var folderModuleNames in new[] { false, true })
        foreach (var hasClosureErrors in new[] { false, true })
        foreach (var ownRowsFailed in new[] { false, true })
        {
            total++;
            var actual = Policy.MutationFeedbackPolicyFunctions.DecideAdmission(
                hasRoot, folderModuleNames, hasClosureErrors, ownRowsFailed);

            Policy.AdmissionKind expected =
                !hasRoot ? Policy.AdmissionKind.UnavailableNoRoot :
                folderModuleNames ? Policy.AdmissionKind.UnavailableFolderModuleNames :
                hasClosureErrors ? Policy.AdmissionKind.UnavailableClosureErrors :
                ownRowsFailed ? Policy.AdmissionKind.UnavailableOwnRowsFailed :
                Policy.AdmissionKind.Admit;

            Assert.Equal(expected, actual);
            counts[actual.GetType()] = counts.GetValueOrDefault(actual.GetType()) + 1;
        }

        Assert.Equal(16, total);
        Assert.Equal(5, counts.Count);
        Assert.Equal(8, counts[typeof(Policy.AdmissionKind.Variants.UnavailableNoRoot)]);
        Assert.Equal(4, counts[typeof(Policy.AdmissionKind.Variants.UnavailableFolderModuleNames)]);
        Assert.Equal(2, counts[typeof(Policy.AdmissionKind.Variants.UnavailableClosureErrors)]);
        Assert.Equal(1, counts[typeof(Policy.AdmissionKind.Variants.UnavailableOwnRowsFailed)]);
        Assert.Equal(1, counts[typeof(Policy.AdmissionKind.Variants.Admit)]);
    }

    [Fact]
    public void SchedulingLane_And_IsFreshPublish_FullMappingsAndCounts()
    {
        Assert.Equal(Policy.SchedulePriority.EditedPure,
            Policy.MutationFeedbackPolicyFunctions.SchedulingLane(true, false));
        Assert.Equal(Policy.SchedulePriority.AffectedPure,
            Policy.MutationFeedbackPolicyFunctions.SchedulingLane(false, false));
        Assert.Equal(Policy.SchedulePriority.EditedHost,
            Policy.MutationFeedbackPolicyFunctions.SchedulingLane(true, true));
        Assert.Equal(Policy.SchedulePriority.AffectedHost,
            Policy.MutationFeedbackPolicyFunctions.SchedulingLane(false, true));

        var freshCount = 0;
        var staleCount = 0;
        foreach (var sameSnapshot in new[] { false, true })
        foreach (var sameLogic in new[] { false, true })
        foreach (var sameRows in new[] { false, true })
        foreach (var sameHost in new[] { false, true })
        {
            var fresh = Policy.MutationFeedbackPolicyFunctions.IsFreshPublish(
                sameSnapshot, sameLogic, sameRows, sameHost);
            Assert.Equal(sameSnapshot && sameLogic && sameRows && sameHost, fresh);
            if (fresh) freshCount++;
            else staleCount++;
        }

        Assert.Equal(1, freshCount);
        Assert.Equal(15, staleCount);
    }

    [Fact]
    public void Describe_PinsExactTextForEveryDisplayState()
    {
        var buildCounts = new DocMutationCounts(1, 0, 0, 0, 0, 0, 0, 1, 0, 0);
        var buildCurrent = new MutationStatus.Measured(
            new MutationResults.Declaration("aaaaaaaaaaaaaaaa", "bbbbbbbbbbbbbbbb", 1, 0, 0, [], buildCounts),
            Current: true);
        var buildStale = buildCurrent with { Current = false };
        var liveCounts = new DocMutationCounts(3, 1, 0, 1, 0, 0, 0, 1, 0, 0);
        var zeroCounts = new DocMutationCounts(0, 0, 0, 0, 0, 0, 0, 0, 0, 0);

        Assert.Null(MutationStatus.Describe(null, measuringNow: false, live: null));
        Assert.Equal(
            "mutation 1 variants · 1 survivors",
            MutationStatus.Describe(buildCurrent, measuringNow: false, new LiveMutationSnapshot(Policy.LiveEvidenceState.Current, liveCounts)));
        Assert.Equal(
            "mutation measuring now",
            MutationStatus.Describe(buildStale, measuringNow: true, new LiveMutationSnapshot(Policy.LiveEvidenceState.Checking)));
        Assert.Equal(
            "mutation current (rows only): 3 variants · 1 by rows · 1 by analysis · 1 not told apart by rows",
            MutationStatus.Describe(buildStale, measuringNow: false, new LiveMutationSnapshot(Policy.LiveEvidenceState.Current, liveCounts)));
        Assert.Equal(
            "mutation current (rows only): no variants",
            MutationStatus.Describe(null, measuringNow: false, new LiveMutationSnapshot(Policy.LiveEvidenceState.Current, zeroCounts)));
        Assert.Equal(
            "mutation pending",
            MutationStatus.Describe(null, measuringNow: false, new LiveMutationSnapshot(Policy.LiveEvidenceState.Pending)));
        Assert.Equal(
            "mutation checking (rows only)",
            MutationStatus.Describe(null, measuringNow: false, new LiveMutationSnapshot(Policy.LiveEvidenceState.Checking)));
        Assert.Equal(
            "mutation unavailable (no workspace root)",
            MutationStatus.Describe(null, measuringNow: false, new LiveMutationSnapshot(Policy.LiveEvidenceState.UnavailableNoRoot)));
        Assert.Equal(
            "mutation unavailable (folder-derived module names)",
            MutationStatus.Describe(null, measuringNow: false, new LiveMutationSnapshot(Policy.LiveEvidenceState.UnavailableFolderModuleNames)));
        Assert.Equal(
            "mutation unavailable (errors in import closure)",
            MutationStatus.Describe(null, measuringNow: false, new LiveMutationSnapshot(Policy.LiveEvidenceState.UnavailableClosureErrors)));
        Assert.Equal(
            "mutation unavailable (own verify rows do not pass)",
            MutationStatus.Describe(null, measuringNow: false, new LiveMutationSnapshot(Policy.LiveEvidenceState.UnavailableOwnRowsFailed)));
        Assert.Equal(
            "mutation unavailable (live check failed)",
            MutationStatus.Describe(buildStale, measuringNow: false, new LiveMutationSnapshot(Policy.LiveEvidenceState.UnavailableCheckFailed)));
    }
}
