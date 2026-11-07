using System;
using System.Collections.Generic;
using System.Linq;
using Trulic.Verification.Smt;
using Xunit;

namespace Trulic.Verification.Tests.Smt;

/// <summary>
/// The sampler seam is TOTAL: no exception a sample raises leaves the run
/// (#979). A defect is a counter-example, so the row is <c>Failed</c> with the
/// defect named; every other exception is an interpreter limit, so the row is
/// <c>Unverified</c> carrying the exception's message.
/// <para>
/// The old seam was a DENYLIST of three exception types, and its verdict for a
/// fourth was exit 255 with no table at all. A denylist cannot be total, so the
/// grid here is derived from the defect set the runtime itself enumerates —
/// <c>DefectKind</c>, ADR-0009's closed category — rather than from a list
/// beside the one under test. The subject side is hand-written host exceptions,
/// so the two sides do not share a source: a kind the map stops answering for
/// leaves <see cref="EveryUnambiguousHostDefect_IsReachedByTheBackstop"/>
/// red instead of shrinking both sides together.
/// </para>
/// <para>
/// <c>AuditVerdictPinTests</c> holds the end-to-end half: it runs the fixture
/// the audit reported through <c>VerifyRunner</c>, so this grid measures the
/// seam and that pin measures the wiring.
/// </para>
/// <para>
/// The rows below name a LABEL rather than a kind because <c>DefectKind</c> is
/// internal to the discharge tier and a test signature cannot carry it. The
/// label is what a reader of a <c>Failed</c> row sees, and
/// <see cref="EveryDefectKind_CarriesItsOwnLabel"/> keeps the two one-to-one.
/// </para>
/// </summary>
public class ConjectureSamplerTotalityTests
{
    /// <summary>
    /// One host exception per defect a SAMPLE can reach, written out rather
    /// than derived. These are the exceptions the interpreted program throws:
    /// <c>checked</c> arithmetic overflows with an
    /// <see cref="OverflowException"/>, and an integer divisor of zero with a
    /// <see cref="DivideByZeroException"/>.
    /// <para>Out-of-bounds indexing is deliberately absent, and
    /// <see cref="AKindNoSampleCanRaise_IsNotReadOffAHostExceptionType"/> says
    /// why: the sampler's interpreter has no indexing intrinsic, so nothing an
    /// author writes can raise it here.</para>
    /// </summary>
    public static TheoryData<Exception, string> HostDefects() => new()
    {
        { new OverflowException("value is outside the Decimal range"), "arithmetic overflow" },
        { new DivideByZeroException("divisor is zero"), "division by zero" },
    };

    [Theory]
    [MemberData(nameof(HostDefects))]
    public void AHostDefect_IsAFailedRow_NamingTheDefect(Exception raised, string label)
    {
        var result = ConjectureSampler.EscapedSample(
            raised, seed: 0x2A, casesRun: 7, counted: false, "at case 7", "; a = 3");

        Assert.Equal(ConjectureSampler.Outcome.Failed, result.Outcome);
        Assert.Contains(label, result.Detail, StringComparison.Ordinal);
        Assert.Contains(raised.Message, result.Detail, StringComparison.Ordinal);
        Assert.Contains("a = 3", result.Detail, StringComparison.Ordinal);
        // The counter-example case counts, exactly as the `!holds` path counts.
        Assert.Equal(8, result.CasesRun);
        Assert.Equal(0x2AUL, result.Seed);
    }

    /// <summary>
    /// The derived side, over the kinds a sample can actually reach. Every
    /// defect the interpreter raises for itself must ALSO be reachable from the
    /// host exception the same operation throws, or the seam would answer for
    /// the defects the sampler raises and miss the same defect arriving from
    /// the host — which is exactly how the <c>Decimal</c> overflow escaped.
    /// <para>The two sides still do not share a source: the subject side is
    /// hand-written host exceptions, and the expectation is read off the
    /// interpreter's own signal for each kind. A kind the map stops answering
    /// for reddens this rather than shrinking both sides together.</para>
    /// </summary>
    [Fact]
    public void EveryUnambiguousHostDefect_IsReachedByTheBackstop()
    {
        var reached = HostDefects()
            .Select(row => ConjectureSampler.EscapedSample(
                (Exception)row[0], seed: 0, casesRun: 0, counted: true, "at case 0"))
            .Select(r => r.Detail)
            .ToList();

        var raisable = BackstopKinds.Select(k => k.Label()).ToList();
        Assert.All(raisable, label =>
            Assert.Contains(reached, detail => detail.Contains(label, StringComparison.Ordinal)));
        Assert.Equal(raisable.Count, reached.Select(LabelIn).Distinct().Count());
    }

    /// <summary>Only exception types that uniquely identify a defect belong to the backstop.
    /// Exact conversion sites raise their own typed signal because InvalidOperationException
    /// and OverflowException do not uniquely identify a conversion failure.</summary>
    private static readonly DefectKind[] BackstopKinds =
        [DefectKind.ArithmeticOverflow, DefectKind.DivisionByZero];

    /// <summary>
    /// A defect no sample can RAISE is not read off a host exception type.
    /// <c>Trulic.Runtime.TrulicList</c> indexes out of range with an
    /// <see cref="ArgumentOutOfRangeException"/>, but the emitted program is not
    /// what a conjecture runs: the sampler interprets the body, and its
    /// interpreter has no indexing site. So the only thing that ever reaches
    /// the classifier with that type is the BCL raising it from the sampler's
    /// own plumbing — an argument out of range, a slice past an array — and
    /// answering <c>Failed</c> there reports a counter-example no sample found,
    /// which is the false blessing this seam exists to remove. The totality
    /// rule already covers it: unmeasured, carrying the message.
    /// <para>The kind itself stays in ADR-0009's closed set and keeps its label;
    /// what goes is the guess that an exception TYPE identifies it.</para>
    /// </summary>
    [Theory]
    [MemberData(nameof(IndexShapedExceptions))]
    public void AKindNoSampleCanRaise_IsNotReadOffAHostExceptionType(Exception raised)
    {
        var result = ConjectureSampler.EscapedSample(
            raised, seed: 3, casesRun: 5, counted: true, "at case 5", "; a = 3");

        Assert.Equal(ConjectureSampler.Outcome.Unverified, result.Outcome);
        Assert.Contains(raised.Message, result.Detail, StringComparison.Ordinal);
        Assert.DoesNotContain("defect", result.Detail, StringComparison.Ordinal);
        Assert.DoesNotContain(
            DefectKind.OutOfBoundsIndex.Label(), result.Detail, StringComparison.Ordinal);
        // Unmeasured, so the count does not move.
        Assert.Equal(5, result.CasesRun);
    }

    [System.Diagnostics.CodeAnalysis.SuppressMessage("Usage", "CA2201:Do not raise reserved exception types",
        Justification = "Handed to the classifier as data, never raised; the row measures what the seam answers for the type.")]
    public static TheoryData<Exception> IndexShapedExceptions() => new()
    {
        new IndexOutOfRangeException("index 3 of 2"),
        new ArgumentOutOfRangeException("index", "index 3 of 2"),
    };

    /// <summary>
    /// The seam's own defect signal answers by its kind, so a site that already
    /// knows which defect it reached is not re-derived from an exception type.
    /// </summary>
    [Fact]
    public void ASamplerDefect_IsAFailedRow_NamingItsOwnKind()
    {
        foreach (var kind in Enum.GetValues<DefectKind>())
        {
            var result = ConjectureSampler.EscapedSample(
                new DefectException(kind, "detail"),
                seed: 1, casesRun: 2, counted: true, "at case 2");

            Assert.Equal(ConjectureSampler.Outcome.Failed, result.Outcome);
            Assert.Contains(kind.Label(), result.Detail, StringComparison.Ordinal);
            // Already counted, so the count does not move.
            Assert.Equal(2, result.CasesRun);
        }
    }

    /// <summary>
    /// The other half of totality, and the half a denylist cannot have: an
    /// exception that names NO defect is still a row. It is <c>Unverified</c> —
    /// the claim is unmeasured, never disproven — and it carries the
    /// exception's message so the reader learns what stopped it.
    /// </summary>
    [Theory]
    [MemberData(nameof(ForeignExceptions))]
    public void AForeignException_IsAnUnverifiedRow_CarryingItsMessage(Exception raised)
    {
        var result = ConjectureSampler.EscapedSample(
            raised, seed: 3, casesRun: 5, counted: true, "at case 5", "; a = 3");

        Assert.Equal(ConjectureSampler.Outcome.Unverified, result.Outcome);
        Assert.Contains(raised.Message, result.Detail, StringComparison.Ordinal);
        Assert.DoesNotContain("defect", result.Detail, StringComparison.Ordinal);
        // An unmeasured sample is not a case that ran.
        Assert.Equal(5, result.CasesRun);
    }

    public static TheoryData<Exception> ForeignExceptions() => new()
    {
        new InvalidOperationException("no generator for Uuid"),
        new KeyNotFoundException("the given key was not present"),
        new FormatException("input string was not in a correct format"),
        new NotSupportedException("specified method is not supported"),
        // The BASE of two defect exceptions, and not a defect itself: the map
        // names the exception the runtime raises, so a wider type is unmeasured
        // rather than a counter-example.
        new ArithmeticException("arithmetic went wrong somehow"),
    };

    /// <summary>
    /// Every kind prints a label of its own, so a <c>Failed</c> row names the
    /// defect rather than the enum's fallback, and the label the rows above
    /// name identifies one kind.
    /// </summary>
    [Fact]
    public void EveryDefectKind_CarriesItsOwnLabel()
    {
        var labels = Enum.GetValues<DefectKind>().Select(k => k.Label()).ToList();
        Assert.DoesNotContain("defect", labels);
        Assert.Equal(labels.Count, labels.Distinct(StringComparer.Ordinal).Count());
    }

    private static string LabelIn(string detail) =>
        Enum.GetValues<DefectKind>()
            .Select(k => k.Label())
            .First(label => detail.Contains(label, StringComparison.Ordinal));

    /// <summary>
    /// The whole-call backstop is NOT the per-sample seam, and the difference is
    /// a verdict. Everything it wraps outside the case loop reads declarations
    /// and evaluates nothing of the author's program, so an exception there is a
    /// fault of the sampler. A defect-typed exception must not become a
    /// <c>Failed</c> naming a counter-example no sample reached — that is the
    /// false blessing this change removes, arriving from the other side.
    /// <para>
    /// <see cref="ConjectureSampler.RunGuarded"/> is the production seam:
    /// <c>Sample</c> is one call to it. Injecting the fault here is therefore a
    /// measurement of the shipped path, at the altitude
    /// <see cref="ConjectureSampler.EscapedSample"/> is measured at.
    /// </para>
    /// </summary>
    [Theory]
    [MemberData(nameof(HostDefects))]
    public void ASetupFault_IsAnUnverifiedRow_EvenWhenItNamesADefectType(
        Exception raised, string label)
    {
        var result = ConjectureSampler.RunGuarded(seed: 9, () => throw raised);

        Assert.Equal(ConjectureSampler.Outcome.Unverified, result.Outcome);
        Assert.DoesNotContain(label, result.Detail, StringComparison.Ordinal);
        Assert.DoesNotContain("defect", result.Detail, StringComparison.Ordinal);
        // No sample was drawn, so no case ran.
        Assert.Equal(0, result.CasesRun);
        Assert.Equal(9UL, result.Seed);
        // The type is carried: an internal fault is unattributable without it.
        Assert.Contains(raised.GetType().Name, result.Detail, StringComparison.Ordinal);
    }

    [Theory]
    [MemberData(nameof(ForeignExceptions))]
    public void ASetupFault_CarriesItsTypeAndMessage(Exception raised)
    {
        var result = ConjectureSampler.RunGuarded(seed: 9, () => throw raised);

        Assert.Equal(ConjectureSampler.Outcome.Unverified, result.Outcome);
        Assert.Contains(raised.GetType().Name, result.Detail, StringComparison.Ordinal);
        Assert.Contains(raised.Message, result.Detail, StringComparison.Ordinal);
        Assert.Equal(0, result.CasesRun);
    }

    /// <summary>The backstop returns the core's own answer untouched when
    /// nothing throws, so it is a guard and not a second verdict.</summary>
    [Fact]
    public void RunGuarded_ReturnsTheCoresAnswer_WhenNothingThrows()
    {
        var expected = new ConjectureSampler.Result(
            ConjectureSampler.Outcome.Verified, "sampled 3 cases", 4, 3);

        Assert.Equal(expected, ConjectureSampler.RunGuarded(seed: 4, () => expected));
    }

    [Theory]
    [InlineData("timeout", false)]
    [InlineData("timeout", true)]
    [InlineData("allocation", false)]
    [InlineData("allocation", true)]
    [InlineData("cancellation", false)]
    [InlineData("cancellation", true)]
    [InlineData("unsupported", false)]
    [InlineData("unsupported", true)]
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Usage", "CA2201:Do not raise reserved exception types",
        Justification = "Inject resource loss without exhausting the machine.")]
    public void OperationalLoss_PreservesItsReasonForCrossChecks(string kind, bool setup)
    {
        Exception raised = kind switch
        {
            "timeout" => new TimeoutException("resource probe"),
            "allocation" => new OutOfMemoryException("resource probe"),
            "cancellation" => new OperationCanceledException("resource probe"),
            "unsupported" => new InvalidOperationException("unsupported probe"),
            _ => throw new ArgumentOutOfRangeException(nameof(kind)),
        };
        var result = setup ? ConjectureSampler.RunGuarded(9, () => throw raised)
            : ConjectureSampler.EscapedSample(raised, 9, 7, false, "resource probe");
        Assert.Equal(ConjectureSampler.Outcome.Unverified, result.Outcome);
        Assert.Equal(setup ? 0 : 7, result.CasesRun);
        Assert.Null(result.Taken);
        Assert.False(result.LandingThrew);
        Assert.Equal(kind == "unsupported" ? null : VerificationFailureReason.OperationalResourceFailure,
            result.Reason);
    }
}
