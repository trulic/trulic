using System;
using Microsoft.Z3;

namespace Trulic.Verification.Smt;

/// <summary>
/// Trulic → SMT sort mapping per #268.
///
/// <list type="bullet">
///   <item><c>Integer</c> → Z3 <see cref="IntSort"/></item>
///   <item><c>Boolean</c> → Z3 <see cref="BoolSort"/></item>
///   <item><c>Decimal</c> → Z3 <see cref="RealSort"/></item>
///   <item><c>Money</c> → Z3 <see cref="RealSort"/> for the <c>Amount</c>
///   component. The currency tag rides on the Trulic type system (a
///   <c>MoneyValue</c> shape's <c>Currency</c> field is <c>String</c>, and
///   the existing semantic checks reject cross-currency operations) so the
///   day-one encoder can leave currency out of the SMT theory. A future
///   widening to a proper opaque <c>Currency</c> uninterpreted sort
///   (parametrising every Money value) is the natural extension when
///   adopters start writing proofs that reason about currency directly.</item>
///   <item><c>List</c> → a Z3 sequence sort over one opaque element (#729,
///   ADR-0028), so <c>length</c>, <c>take</c> and <c>drop</c> discharge. A
///   wider sort is NOT a wider equality: a sequence has a structural <c>=</c>
///   in Z3, and the policy beside this mapping still answers
///   <c>Inexpressible</c> at a sequence, so two lists are never related. See
///   <see cref="SequenceSort"/> for why the element is opaque.</item>
///   <item>Anything else (Strings, traits, shapes, entities, maps) is encoded
///   as a per-name uninterpreted sort. Properties of such values appear as
///   uninterpreted function applications. The sort's own <c>=</c> is NOT the
///   value's declared equality: an <c>==</c> between two such values is
///   expanded by <see cref="SmtExprEncoder.Equate"/> into the §3.7.5 declared
///   equality — field-wise for a shape, the identity projection for an entity
///   (#367) — and refuses where no expansion exists.</item>
/// </list>
///
/// The mapping is intentionally narrow. Widening it (constrained alias check
/// predicates assumed as preconditions, datatype encodings for unions, a
/// sequence carrying its real element type) is a follow-up enabled by this
/// contract.
/// </summary>
internal static class SmtTypeMapping
{
    private const string OpaqueSortPrefix = "__trulic_sort_";
    /// <summary>
    /// Which sort family a type name gets is dogfooded policy
    /// (<c>SmtEncodingPolicy.SortFamily</c>); this adapter only constructs
    /// the Z3 sort for the family. Decimal-backed aliases (e.g.
    /// <c>type Rate: Decimal</c>) are resolved to their base before this
    /// call; an unresolved name lands on the uninterpreted family, and
    /// type-checking flags mis-uses elsewhere.
    /// </summary>
    public static Sort SortFor(Context ctx, string typeName) =>
        SmtEncodingPolicy.SmtEncodingPolicyFunctions.SortFamily(typeName) switch
        {
            SmtEncodingPolicy.SmtSort.Variants.IntSort => ctx.IntSort,
            SmtEncodingPolicy.SmtSort.Variants.BoolSort => ctx.BoolSort,
            SmtEncodingPolicy.SmtSort.Variants.RealSort => ctx.RealSort,
            SmtEncodingPolicy.SmtSort.Variants.SeqSort => SequenceSort(ctx),
            _ => ctx.MkUninterpretedSort(EncodedSortName(typeName)),
        };

    /// <summary>
    /// The sequence sort a <c>List</c> encodes under (#729, ADR-0028), over ONE
    /// opaque element sort.
    /// <para>
    /// The element is deliberately not the Trulic element type. This adapter is
    /// handed a type NAME, and a name has already lost its type arguments, so
    /// there is nothing here to build <c>Seq&lt;Int&gt;</c> from. That costs
    /// nothing for the claims this sort exists to discharge — <c>take</c> and
    /// <c>drop</c> reason about LENGTH and slicing, never about an element —
    /// and it cannot leak into an answer, because equality at a sequence is
    /// <c>Inexpressible</c> in the policy beside the sort family. Two lists are
    /// never related, so a shared element sort never relates them either.
    /// </para>
    /// <para>
    /// Reading an element WOULD need the real element sort. That is the change
    /// to make first if this widens.
    /// </para>
    /// </summary>
    private static SeqSort SequenceSort(Context ctx) =>
        ctx.MkSeqSort(ctx.MkUninterpretedSort(EncodedSortName("ListElement")));

    private static string EncodedSortName(string typeName) => OpaqueSortPrefix + typeName;

    internal static string TypeNameForOpaqueSort(Sort sort)
    {
        var name = sort.Name.ToString();
        return name.StartsWith(OpaqueSortPrefix, StringComparison.Ordinal)
            ? name[OpaqueSortPrefix.Length..]
            : name;
    }

    /// <summary>
    /// The coefficient bound a <c>Decimal</c> promises: <c>2⁹⁶ − 1</c>, written
    /// out (#910). A <c>Decimal</c> is <c>±c × 10⁻ˢ</c> with <c>c &lt; 2⁹⁶</c>
    /// and <c>0 ≤ s ≤ 28</c>, so no value it holds passes this magnitude, and
    /// an operation whose exact result passes it throws (language reference
    /// §3.1.4).
    /// <para>
    /// The number is TRULIC's, derived from the model, and not a reading of a
    /// host constant. That is the whole point of writing it out: #910 asks for
    /// a guarantee "Trulic would keep on a host whose native type differed", and
    /// a bound taken from <see cref="decimal.MaxValue"/> cannot be broken by a
    /// host whose range moves — it would move with it, in silence.
    /// <c>DecimalDomainTests</c> asserts the host AGREES with this constant,
    /// which is the direction that can go red.
    /// </para>
    /// </summary>
    public const decimal DecimalCoefficientBound = 79228162514264337593543950335m;

    /// <summary>
    /// The closed range a value of a <c>Real</c>-encoded name occupies (#910),
    /// or null for a name that encodes as anything but a
    /// <see cref="RealSort"/>.
    /// <para>
    /// The name test is the sort family the policy beside this mapping gives,
    /// not a list, so <c>Money</c> and every alias the caller has already
    /// collapsed take the row the encoder actually gave them.
    /// </para>
    /// <para>
    /// This is a VALUE bound, and the distinction is the day-one limit #910
    /// records: the Real sort carries no scale, so the range says which
    /// magnitudes a run can reach and nothing about the 28-digit granularity
    /// between them, where a <c>Decimal</c> ROUNDS rather than throwing.
    /// <c>ProofRefusalPredicate</c> keeps <c>/</c> and <c>rounded</c> away from
    /// the solver (§4.8.8), and it does not reach a <c>*</c> that adds scale,
    /// so a discharged claim is exact only where the operands' scales leave
    /// room. §3.1.4 states that limit.
    /// </para>
    /// </summary>
    public static (decimal Min, decimal Max)? DecimalDomain(string typeName) =>
        SmtEncodingPolicy.SmtEncodingPolicyFunctions.SortFamily(typeName) switch
        {
            SmtEncodingPolicy.SmtSort.Variants.RealSort =>
                ((decimal Min, decimal Max)?)(-DecimalCoefficientBound, DecimalCoefficientBound),
            _ => null,
        };

    /// <summary>The name the <see cref="DecimalDomain"/> refusal hint prints.
    /// Every <c>Real</c>-encoded name shares one range, and the reader is owed
    /// the type whose contract states it (§3.1.4).</summary>
    public const string RealRangeName = "Decimal";

    /// <summary>
    /// The names ADR-0029 puts on the timeline. A value of one of these carries
    /// a meaning the encoder's consumers read by NAME, so two of them are
    /// interchangeable only when the names are equal.
    /// <para>
    /// This is the UNION of two tables that do not agree, and it must stay the
    /// union. <see cref="TemporalDomain"/> names three, because a `Duration`
    /// spans the whole <c>Int64</c> and needs no row.
    /// <c>ExpressionTypes.ClassifyTemporalArithmetic</c> DENOTES a value on a
    /// scale for two, `Instant` and `Duration`. It also ANSWERS for the three
    /// civil names, by refusing every operator but ordering and by ordering to
    /// a `Boolean`, and neither of those puts a term on a tick line. A rule
    /// keyed on the RANGE passed a `DateTime` into an `Instant` slot — the
    /// ranges looked equal — and the arithmetic table carries no scale row for
    /// `DateTime`, so the obligation fell back to <c>Int64</c> and an
    /// overflowing shift reported `Verified`.
    /// <c>TimelineNamesCoverBothTables</c> pins the union.
    /// </para>
    /// <para>
    /// `DateTime` is absent, and its absence is the fix for #831 rather than an
    /// oversight. <c>SmtEncodingPolicy.SortFamily</c> leaves the name on the
    /// uninterpreted family, so no `DateTime` term reaches integer arithmetic
    /// or an ordering. A name off the Int sort needs no timeline rule.
    /// </para>
    /// </summary>
    public static bool IsTimelineName(string typeName) => typeName switch
    {
        "Instant" or "Date" or "Time" or "Duration" => true,
        _ => false,
    };

    /// <summary>
    /// The closed range a timeline value occupies in its own unit (ADR-0029).
    /// Null for a name that carries no timeline domain.
    /// <para>
    /// A host time value cannot hold every <c>Int64</c>. A <c>Date</c> holds a
    /// day number between year 1 and year 9999. So a difference of two dates
    /// can never overflow. Without that fact Z3 models the input as unbounded
    /// ℤ. It then finds an overflow no run can reach, and it refuses the
    /// obligation on defect-freedom (ADR-0009). <c>TemporalDomainTests</c>
    /// recomputes every bound from the host type, so the table cannot drift.
    /// </para>
    /// <para>
    /// <c>Duration</c> is deliberately absent. A <c>TimeSpan</c> spans the
    /// whole <c>Int64</c> tick range. So its domain IS the width bound the
    /// encoder asserts already, and a row here would repeat it.
    /// </para>
    /// </summary>
    public static (long Min, long Max)? TemporalDomain(string typeName) => typeName switch
    {
        // Ticks from the epoch, at offset zero.
        //
        // `System.DateTime` spans the same tick count, but the count is not the
        // value: C# converts a `System.DateTime` to a `DateTimeOffset` by reading
        // `TimeZoneInfo.Local`, which shifts the ticks and throws at the top of
        // the range. So `DateTime` carries no row here, and `SortFamily` keeps
        // the whole name off the Int sort (#831).
        "Instant" => (
            System.DateTime.MinValue.Ticks - UnixEpochTicks,
            System.DateTime.MaxValue.Ticks - UnixEpochTicks),
        // Days from the epoch day.
        "Date" => (
            DateOnly.MinValue.DayNumber - UnixEpochDayNumber,
            DateOnly.MaxValue.DayNumber - UnixEpochDayNumber),
        // Ticks from midnight.
        "Time" => (TimeOnly.MinValue.Ticks, TimeOnly.MaxValue.Ticks),
        _ => null,
    };

    /// <summary>The epoch offset the <c>Instant</c> unit counts from. Shared
    /// with <see cref="SmtTimeLiteral"/> so the range and the value a literal
    /// denotes are measured from one origin.</summary>
    internal static readonly long UnixEpochTicks =
        new System.DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc).Ticks;

    /// <summary>The epoch day the <c>Date</c> unit counts from. Shared with
    /// <see cref="SmtTimeLiteral"/> so the range and the value a literal
    /// denotes are measured from one origin, the same way
    /// <see cref="UnixEpochTicks"/> is — a DAY number, not a tick count.</summary>
    internal static readonly int UnixEpochDayNumber = new DateOnly(1970, 1, 1).DayNumber;

    public static Expr Zero(Context ctx, Sort sort)
    {
        // Z3's Sort overloads `==` to compare by Z3 ast-id and is
        // null-safe; prefer it over `Equals` so an unexpected null
        // sort produces the InvalidOperationException below instead of
        // an NRE inside Z3's interop.
        if (sort == ctx.IntSort) return ctx.MkInt(0);
        if (sort == ctx.RealSort) return ctx.MkReal(0);
        if (sort == ctx.BoolSort) return ctx.MkFalse();
        throw new InvalidOperationException($"no canonical zero for sort {sort}");
    }
}
