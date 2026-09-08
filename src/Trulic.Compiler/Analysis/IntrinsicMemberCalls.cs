using System.Collections.ObjectModel;
using System.Linq;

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
    private static readonly string[] CollectionAndStringNames =
    [
        "add", "contains", "containsKey", "get", "set", "remove",
        "map", "filter", "sort", "distinct", "flatten", "split", "slice", "startsWith", "endsWith",
        "fold", "reduce", "any", "exists", "some", "all", "forall", "every",
        "head", "firstOrNone", "last", "length", "text",
        "take", "drop", "reverse",
        "keys", "values",
        "toLower", "toUpper",
    ];

    // The call-spelled time members (ADR-0029) are READ from the table that
    // owns them, rather than written down again. A row added there is reserved
    // here with no edit. This set judges no receiver —
    // `TemporalMemberAnalyzer` refuses every receiver the table has no row for.
    private static readonly HashSet<string> Names =
        new(CollectionAndStringNames.Concat(TemporalMembers.CallNames), StringComparer.Ordinal);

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
        "contains", "containsKey", "startsWith", "endsWith",
        "any", "exists", "some", "all", "forall", "every",
    };

    /// <summary>
    /// The intrinsics that take no argument, so a receiver alone names the
    /// whole projection and the parentheses are optional: <c>xs.head</c> means
    /// <c>xs.head()</c>.
    /// <para>
    /// Owned here, beside the name list, for the reason the Boolean set is: the
    /// emitter must answer "does this parenless member access lower as an
    /// intrinsic", and that is this question. Every other intrinsic needs an
    /// argument — a predicate, a key selector, a seed, a count — so a parenless
    /// spelling of one names no complete operation and stays an ordinary member
    /// access.
    /// </para>
    /// <para>
    /// Membership is not free-form: <c>ZeroArityAreAllReserved</c> pins every
    /// name here as an intrinsic, and the receiver grid crosses the parenless
    /// spelling of each against every receiver shape.
    /// </para>
    /// </summary>
    private static readonly HashSet<string> ZeroArity = new(StringComparer.Ordinal)
    {
        "head", "firstOrNone", "last", "flatten", "length", "text", "reverse",
        "keys", "values",
    };

    /// <summary>
    /// The projections the LANGUAGE gives every value, whatever its type.
    /// <para>
    /// This is a different question from "is this name an intrinsic".
    /// <see cref="Names"/> answers "does the emitter special-case this name for
    /// SOME receiver". A consumer that cannot type its receiver has no right
    /// to that answer. Asking the wider question gives it one anyway.
    /// <c>Zone.Utc.length</c> then lowers to <c>TrulicString.Length</c> over a
    /// zone, and <c>Zone.Utc.in</c> lowers to a C# keyword.
    /// </para>
    /// <para>
    /// <c>text</c> is the whole set today, and it earns the place: it lowers to
    /// <c>TrulicText.Of(object)</c>, which reads no receiver type. Every other
    /// intrinsic lowers against a collection, a string or an instant. A name
    /// added here must lower the same way for every receiver.
    /// <c>ZoneSurfaceRefusalTests.EveryIntrinsicOnAZone_IsSilentOrRefused</c>
    /// crosses the whole vocabulary against emitted C# that Roslyn compiles.
    /// </para>
    /// </summary>
    private static readonly HashSet<string> Universal = new(StringComparer.Ordinal)
    {
        "text",
    };

    // Read-only VIEWS over the sets, initialized after them (static field
    // initializers run in textual order). Exposing the backing HashSet as
    // IReadOnlyCollection lets any caller cast it back and mutate the
    // vocabulary that decides emit behaviour, process-wide — the interface is
    // a statement about the caller's intent, not a guarantee.
    // ReadOnlyCollection has no mutators to cast back TO.
    private static readonly ReadOnlyCollection<string> NamesView =
        new(Names.ToList());

    private static readonly ReadOnlyCollection<string> BooleanResultsView =
        new(BooleanResults.ToList());

    private static readonly ReadOnlyCollection<string> ZeroArityView =
        new(ZeroArity.ToList());

    private static readonly ReadOnlyCollection<string> UniversalView =
        new(Universal.ToList());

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
    public static IReadOnlyCollection<string> BooleanResultNames => BooleanResultsView;

    /// <summary>
    /// Returns true if <paramref name="name"/> names an intrinsic that takes no
    /// argument, so a parenless member access spells the whole projection.
    /// </summary>
    public static bool ZeroArgument(string? name) => name is not null && ZeroArity.Contains(name);

    /// <summary>
    /// The zero-argument intrinsic names, so a test can cross the parenless
    /// spelling of every one of them rather than trusting the set.
    /// </summary>
    public static IReadOnlyCollection<string> ZeroArgumentNames => ZeroArityView;

    /// <summary>
    /// Returns true if <paramref name="name"/> names a projection the language
    /// gives EVERY value, so it lowers without reading the receiver's type.
    /// </summary>
    public static bool UniversalProjection(string? name) =>
        name is not null && Universal.Contains(name);

    /// <summary>
    /// The universal projection names, so a test can cross the whole intrinsic
    /// vocabulary against them rather than trusting the set.
    /// </summary>
    public static IReadOnlyCollection<string> UniversalProjectionNames => UniversalView;

    /// <summary>
    /// All intrinsic member-call names, exposed as "did you mean?" candidates
    /// for the unknown-member-call diagnostic (#391).
    /// </summary>
    public static IReadOnlyCollection<string> All => NamesView;

    internal static bool TakesElementLambda(string name) =>
        IntrinsicCallPolicy.IntrinsicCallPolicyFunctions.BindsElementLambda(name);
}
