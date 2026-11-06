using System;

namespace Trulic.Verification;

/// <summary>
/// The closed defect category ([ADR-0009](docs/adr/0009-defects-throw-verified-means-defect-free.md)):
/// a partial operation the runtime <em>throws</em> on. The list does not grow
/// without a superseding ADR.
/// </summary>
public enum DefectKind
{
    /// <summary>An arithmetic result outside the runtime range of its type — an
    /// integer width, or the <c>Decimal</c> value bound (language reference
    /// §3.1.4).</summary>
    ArithmeticOverflow,

    DivisionByZero,
    OutOfBoundsIndex,
    NonRepresentableConversion,
}

/// <summary>
/// The one place a host exception becomes an ADR-0009 defect, and the one place
/// a defect gets the name a verdict prints. It lives in the execution core
/// rather than in the solver tier because the defect set is a property of the
/// LANGUAGE, and every tier that observes a raised exception asks the same
/// question of it.
/// <para>
/// Two tiers read it today. The sampler's interpreter raises its own
/// signal at each site it owns and asks <see cref="KindOf"/> only for what it
/// did not raise; the proof tier asks no exception at all and takes the NAME its
/// refusal prints from <see cref="Label"/>, so one rename reaches both.
/// A <c>verify</c> ROW does not, and cannot from here — the emitted
/// delegate catches first and hands the executor a STRING, so the exception the
/// classification needs is gone before this project sees it. A row therefore
/// reports <c>unverified</c> carrying the host message where a sampled claim
/// reports <c>failed</c> naming the defect. That divergence is pinned in
/// <c>DecimalContractPinTests</c> and belongs to #941, which owns one answer
/// for a defect inside a row across all three surfaces; closing it moves the
/// catch in <c>ManifestEmitter</c>, not this map.
/// </para>
/// <para>
/// It lives here rather than in the solver tier so that the move is a rewiring
/// and not a relocation: this project is the one both the emitted manifest's
/// executor and the solver tier already depend on.
/// </para>
/// </summary>
public static class RuntimeDefects
{
    /// <summary>
    /// The defect an exception denotes, or <c>null</c> where it denotes none.
    /// <para>
    /// The type per kind is the one the RUNTIME raises for that defect, so the
    /// map states a fact about the program a caller is running: <c>checked</c>
    /// arithmetic overflows with an <see cref="OverflowException"/>, and an
    /// integer divisor of zero raises <see cref="DivideByZeroException"/>.
    /// </para>
    /// <para>
    /// A BASE type answers <c>null</c>. An <see cref="ArithmeticException"/> is
    /// the base of both arms here and is still not a defect: naming one would
    /// pick a kind the raise site never chose.
    /// </para>
    /// <para>
    /// <see cref="DefectKind.OutOfBoundsIndex"/> has NO arm, and the absence is
    /// the point. An arm is only sound where the exception type identifies the
    /// defect, and this one does not: the sampler's interpreter — the only
    /// caller that classifies a raised exception — has no indexing site, so
    /// nothing an author writes can reach one here, while the BCL raises
    /// <see cref="ArgumentOutOfRangeException"/> for a great many things that
    /// are not an index. An arm for it could therefore only ever fire on the
    /// caller's OWN plumbing, and would report a counter-example no sample
    /// found. The totality rule already answers that case: unmeasured, carrying
    /// the message. The kind keeps its place in ADR-0009's closed set and its
    /// label; what it does not get is a guess from an exception type. Restoring
    /// the arm belongs with the indexing site that would justify it.
    /// </para>
    /// <para>
    /// This is a BACKSTOP and not the classification. Each caller's own defect
    /// sites raise a typed signal that carries the kind the site knows, and a
    /// caller reaches this map only for an exception no site claimed — so a
    /// caller must not use it where nothing of the author's program ran.
    /// </para>
    /// </summary>
    public static DefectKind? KindOf(Exception raised) => raised switch
    {
        OverflowException => DefectKind.ArithmeticOverflow,
        DivideByZeroException => DefectKind.DivisionByZero,
        _ => null,
    };

    /// <summary>The name a verdict prints for a defect. The DECISION lives in
    /// <c>VerificationPolicy.trulic</c>, where its verify rows run in CI, its
    /// rendered documentation ships, and its rows join the module's mutation
    /// oracle; this is the vocabulary bridge the toolchain's own dogfooding
    /// pattern asks for (AGENTS.md, <c>VerificationStatePolicy</c>).</summary>
    public static string Label(this DefectKind kind) =>
        VerificationPolicy.VerificationPolicyFunctions.DefectLabel(ToPolicy(kind));

    private static VerificationPolicy.DefectKind ToPolicy(DefectKind kind) => kind switch
    {
        DefectKind.ArithmeticOverflow => VerificationPolicy.DefectKind.ArithmeticOverflow,
        DefectKind.DivisionByZero => VerificationPolicy.DefectKind.DivisionByZero,
        DefectKind.OutOfBoundsIndex => VerificationPolicy.DefectKind.OutOfBoundsIndex,
        DefectKind.NonRepresentableConversion => VerificationPolicy.DefectKind.NonRepresentableConversion,
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "unlabelled defect kind"),
    };
}
