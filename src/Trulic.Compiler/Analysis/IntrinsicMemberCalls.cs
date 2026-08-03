namespace Trulic.Compiler.Analysis;

/// <summary>
/// Canonical list of member-call names handled as intrinsics by codegen.
/// Owned by Analysis so the rewriter can consult it without taking a
/// dependency on CodeGen, and re-exported through CodeGen's emitter for
/// its own intrinsic dispatch logic.
///
/// Anything added here must also have a corresponding case in
/// <c>ExpressionEmitter.EmitCall</c>; otherwise the UFCS rewriter will
/// refuse to lower a user-defined function with the same name and the
/// codegen path will emit raw member-access C# that fails to compile.
/// </summary>
public static class IntrinsicMemberCalls
{
    private static readonly HashSet<string> Names = new(StringComparer.Ordinal)
    {
        "add", "contains", "containsKey", "get", "set",
        "map", "filter", "sort", "split",
        "fold", "reduce", "any", "exists", "some", "all", "forall", "every",
        "head", "firstOrNone",
    };

    /// <summary>
    /// The intrinsics whose result is <c>Boolean</c>, regardless of the
    /// receiver's element type — the membership tests and the quantifiers.
    /// Owned here, beside the name list, because "is this call Boolean" is the
    /// same question as "is this name an intrinsic" asked one step further, and
    /// the two answers must not be maintained in different files.
    /// <para>
    /// Every name here lowers to a <see cref="bool"/>-typed C# expression:
    /// <c>contains</c>/<c>containsKey</c> to the runtime collections' own
    /// predicates, the quantifiers to LINQ <c>Any</c>/<c>All</c>. The
    /// collection-, scalar- and Option-returning intrinsics are deliberately
    /// ABSENT: their result type follows the receiver's element type or a
    /// lambda's body, neither of which this set can answer, and declining is
    /// what "determine positively, or decline" requires.
    /// </para>
    /// </summary>
    private static readonly HashSet<string> BooleanResults = new(StringComparer.Ordinal)
    {
        "contains", "containsKey",
        "any", "exists", "some", "all", "forall", "every",
    };

    /// <summary>Returns true if <paramref name="name"/> is a reserved intrinsic member-call name.</summary>
    public static bool IsReserved(string name) => Names.Contains(name);

    /// <summary>
    /// Returns true if <paramref name="name"/> names an intrinsic member call
    /// whose result is <c>Boolean</c>. A <see langword="null"/> name (the call
    /// target is not a member call at all) is not one.
    /// </summary>
    public static bool BooleanResult(string? name) => name is not null && BooleanResults.Contains(name);

    /// <summary>
    /// The Boolean-returning intrinsic member-call names, so a test can cross
    /// every one of them against the emitted C# rather than trusting the set.
    /// </summary>
    public static IReadOnlyCollection<string> BooleanResultNames => BooleanResults;

    /// <summary>
    /// All intrinsic member-call names, exposed as "did you mean?" candidates
    /// for the unknown-member-call diagnostic (#391).
    /// </summary>
    public static IReadOnlyCollection<string> All => Names;
}
