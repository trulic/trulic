namespace Trulic.Compiler.CodeGen;

/// <summary>
/// Shared key scheme that lets the documentation emitters look up the
/// verification outcome of a <c>verify</c> block, with or without
/// <c>forall</c>, without the doc layer (in <c>Trulic.Compiler</c>) taking a dependency
/// on the verification runtime (#407). The CLI runs verification, builds a
/// <c>key → status</c> map with <see cref="KeyFor"/>, and passes it to the
/// emitters; each emitter computes the same key from the AST claim and renders
/// the status when present.
///
/// <para>The key combines the module-qualified function, the claim kind, and
/// the claim's source location — the same coordinates a
/// <c>VerificationResult</c> carries (<c>TargetFunction</c> + <c>Line</c> /
/// <c>Column</c>), so the match is exact even when block names collide or a
/// label sanitises ambiguously.</para>
/// </summary>
public static class DocVerificationStatus
{
    public const string Verify = "verify";
    public const string Forall = "forall";

    /// <summary>
    /// The claim kind of a guarded arrow's reachability row (#744), keyed at
    /// the arrow under <c>Module.Host.Transition</c>. The map carries it only
    /// as <see cref="Uncertified"/>, which the coverage matrix reads.
    /// </summary>
    public const string Arrow = "arrow";

    /// <summary>
    /// The coverage-matrix mark of an arrow whose chain the solver could not
    /// state (#744): which arrow an input takes is not certified.
    /// </summary>
    public const string Uncertified = "uncertified";

    /// <summary>The badge of a forall claim that Z3 proved.</summary>
    public const string Proven = "proven";

    private const string SampledPrefix = "sampled(";

    /// <summary>The badge of a forall claim that Z3 refused and the sampler
    /// held over <paramref name="cases"/> cases: <c>sampled(N)</c>.</summary>
    public static string Sampled(int cases) =>
        SampledPrefix + cases.ToString(System.Globalization.CultureInfo.InvariantCulture) + ")";

    /// <summary>The case count of a <see cref="Sampled"/> badge, or null for
    /// any other badge.</summary>
    public static int? SampledCases(string status)
    {
        if (!status.StartsWith(SampledPrefix, System.StringComparison.Ordinal) || !status.EndsWith(")", System.StringComparison.Ordinal))
            return null;
        return int.TryParse(
            status.Substring(SampledPrefix.Length, status.Length - SampledPrefix.Length - 1),
            System.Globalization.NumberStyles.None,
            System.Globalization.CultureInfo.InvariantCulture,
            out var cases)
            ? cases
            : null;
    }

    /// <summary>
    /// The status of a <c>proof</c> or <c>conjecture</c> the run did not
    /// discharge, because a verify row of the same function failed (Q48).
    /// </summary>
    public const string Skipped = "skipped";

    // Control-char delimiter so a function or kind containing a printable
    // separator can never forge a collision.
    private const char Sep = '\u0001';

    /// <summary>
    /// The lookup key for a claim. <paramref name="targetFunction"/> is the
    /// module-qualified function name (<c>"Module.Function"</c>),
    /// <paramref name="claimKind"/> one of <see cref="Verify"/> /
    /// <see cref="Forall"/>, and the line/column are
    /// the claim block's source location.
    /// </summary>
    public static string KeyFor(string targetFunction, string claimKind, int line, int column) =>
        targetFunction + Sep + claimKind + Sep + line + ":" + column;

    public static string EvidenceKeyFor(string targetFunction, string claimKind, int line, int column) =>
        KeyFor(targetFunction, claimKind, line, column) + Sep + "evidence";
}
