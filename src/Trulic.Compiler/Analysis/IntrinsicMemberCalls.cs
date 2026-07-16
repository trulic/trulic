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

    /// <summary>Returns true if <paramref name="name"/> is a reserved intrinsic member-call name.</summary>
    public static bool IsReserved(string name) => Names.Contains(name);

    /// <summary>
    /// All intrinsic member-call names, exposed as "did you mean?" candidates
    /// for the unknown-member-call diagnostic (#391).
    /// </summary>
    public static IReadOnlyCollection<string> All => Names;
}
