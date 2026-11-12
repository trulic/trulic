namespace Trulic.Compiler.CodeGen;

/// <summary>
/// Shared key scheme that lets the doc model look up the result of a
/// <c>verify</c> block, with or without <c>forall</c>, without the doc layer
/// (in <c>Trulic.Compiler</c>) taking a dependency on the verification
/// runtime (#407). The CLI runs verification, builds a typed
/// <c>key → result</c> map with <see cref="KeyFor"/>
/// (<c>Trulic.Compiler.Docs.DocClaimRun</c>), and the model builder computes
/// the same key from the AST claim.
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
    /// the arrow under <c>Module.Host.Transition</c>. The run lists the
    /// arrows whose row the solver refused, which the coverage matrix marks
    /// uncertified.
    /// </summary>
    public const string Arrow = "arrow";

    // Control-char delimiter so a function or kind containing a printable
    // separator can never forge a collision.
    private const char Sep = '\u0001';

    /// <summary>
    /// The lookup key for a claim. <paramref name="targetFunction"/> is the
    /// module-qualified function name (<c>"Module.Function"</c>),
    /// <paramref name="claimKind"/> one of <see cref="Verify"/> /
    /// <see cref="Forall"/> / <see cref="Arrow"/>, and the line/column are
    /// the claim block's source location.
    /// </summary>
    public static string KeyFor(string targetFunction, string claimKind, int line, int column) =>
        targetFunction + Sep + claimKind + Sep + line + ":" + column;
}
