using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Ast;

namespace Trulic.Compiler.Analysis;

/// <summary>
/// Which receiver TYPE carries which intrinsic member (#810). The receiver axis
/// of the intrinsic vocabulary, and the single place that answers "does this
/// value have this member".
///
/// <para><see cref="IntrinsicMemberCalls"/> answers a narrower question — does
/// the emitter special-case this NAME for some receiver. Answering that where
/// the receiver's own question was asked is the defect this table closes:
/// <c>xs.at</c> over a list and <c>m.add(1)</c> over a map both pass a
/// name-only check and reach the host, which is the first thing to object.</para>
///
/// <para>The question it answers is about the RECEIVER. The argument types of
/// a carried member are the policy's (<see cref="IntrinsicCallSignatures.ArgumentsOf"/>,
/// TRULIC2132). A member whose only argument shape that binds in the host has
/// no Trulic type is not carried: a map's <c>contains</c> binds for an entry
/// and not for a key, so a <c>Map</c> does not carry it.</para>
///
/// <para>The table is composed from three owners and restates none of them.
/// The collection and string rows are this file's; the <c>Bytes</c> rows are
/// <see cref="BytesMembers"/>'s; the call-spelled time rows are
/// <see cref="TemporalMembers"/>'s. So a member added to any owner reaches the
/// reference table and the convergence gate with no edit here.</para>
///
/// <para>The MEMBER axis is gated by set-equality:
/// <c>IntrinsicVocabularyConvergenceTests</c> crosses every name this table
/// admits for some receiver against <c>ExpressionEmitter.LoweredMethodNames</c>,
/// so a name cannot be added to one side alone. That gate says nothing about
/// which receiver gets which member: it compares names rather than receiver
/// dispatch, so set-equality holds whatever the rows say.</para>
///
/// <para>The RECEIVER axis is gated by
/// <c>IntrinsicReceiverGridTests.EveryCrossedKind_HasEveryMemberInOneHalf</c>
/// and emit → Roslyn, and that is the load-bearing gate here: the sum test
/// forces every row into a hand-written cell, and each carried cell must then
/// emit host C# the compiler accepts. A row added to <see cref="Owned"/> keeps
/// the member set equal and fails there.</para>
/// </summary>
public static class IntrinsicReceivers
{
    /// <summary>The receiver kind of a byte string. Named because two rules
    /// subtract it: <see cref="BytesMembers"/> owns its rows and
    /// <c>TRULIC2118</c> owns its refusals.</summary>
    public const string Bytes = "Bytes";

    /// <summary>
    /// The members that walk a sequence. A <c>List</c> is what the language
    /// documents them on, and a <c>String</c> and a <c>Map</c> carry them too:
    /// a string walks as one-code-point strings and a map as its entries
    /// (<see cref="MapEntry"/>, #1103), except
    /// <see cref="UntypedSequenceMembers"/>.
    /// <para>
    /// Named once and shared by the three rows, because a member is on this
    /// list for one reason and admitting it on one receiver and not another
    /// would be three lists to keep in step.
    /// </para>
    /// </summary>
    private static readonly string[] SequenceMembers =
    [
        "map", "filter", "sort",
        "fold", "reduce",
        "any", "exists", "some", "all", "forall", "every",
        "sum", "count", "min", "max",
        "Head", "FirstOrNone",
        "take", "drop", "Reverse",
        // The element-membership test. A map's element is an entry, which no
        // expression builds, so a `Map` does not carry it (#1099).
        "contains",
    ];

    /// <summary>
    /// The sequence members a <c>String</c> does not carry (Decision #1098).
    /// TRULIC2122 refuses them.
    /// </summary>
    private static readonly string[] UntypedOnAString =
        ["Head", "FirstOrNone", "filter", "sort", "map", "min", "max"];

    /// <summary>
    /// The sequence members a <c>Map</c> does not carry (Decision #1098), and
    /// <c>contains</c>, whose argument is an entry, which no expression builds
    /// (Decision #1099). TRULIC2122 refuses them.
    /// </summary>
    private static readonly string[] UntypedOnAMap = ["Head", "FirstOrNone", "Reverse", "contains"];

    /// <summary>
    /// The migration a refusal names when a member a receiver once carried is
    /// gone, keyed by kind and member. TRULIC2122 appends it.
    /// </summary>
    private static readonly Dictionary<(string Kind, string Member), string> Migrations = new()
    {
        [("Map", "contains")] =
            "A map's element is an entry, which no expression builds, so a map takes no 'contains'; test a key with "
            + "'containsKey'.",
    };

    /// <summary>The migration note for a refused member, or null.</summary>
    internal static string? MigrationFor(string kind, string member) =>
        Migrations.TryGetValue((kind, member), out var note) ? note : null;

    /// <summary>The sequence members each receiver kind does not carry
    /// (Decision #1098). Published so a grid derives its refusal cells from
    /// this table.</summary>
    internal static IReadOnlyDictionary<string, IReadOnlyList<string>> UntypedSequenceMembers { get; } =
        new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal)
        {
            ["String"] = UntypedOnAString,
            ["Map"] = UntypedOnAMap,
        };

    /// <summary>
    /// The rows this file owns. Each is what the emitter's lowering produces
    /// host C# for over that receiver, measured with emit → Roslyn rather than
    /// reasoned about: a <c>Map</c> carries no <c>add</c> because
    /// <c>TrulicMap</c> has no <c>Add</c> and a map's insert is <c>set</c>, and
    /// a <c>String</c> and a <c>Map</c> carry the sequence members because the
    /// host binds them, except <see cref="UntypedSequenceMembers"/>.
    /// <para>
    /// The standard is ADMIT WHAT THE HOST ACCEPTS, except
    /// <see cref="UntypedSequenceMembers"/>: a pair Roslyn compiles is
    /// not refused here, and
    /// <c>IntrinsicReceiverGridTests.ARefusedCell_IsAProgramTheHostRefusesToo</c>
    /// holds that line over every refused cell. §3.12 records what such a
    /// result is on a <c>String</c> or a <c>Map</c>: a one-code-point
    /// <c>String</c>, an entry, or a <c>List</c> of entries.
    /// </para>
    /// </summary>
    private static readonly string[] NumericCalls = IntrinsicMemberCalls.All
        .SelectMany(IntrinsicCallSignatures.Named)
        .Where(signature => signature.ReceiverKind == IntrinsicReceiverKind.Numeric)
        .Select(signature => signature.Name).Distinct(StringComparer.Ordinal).ToArray();

    private static string[] ExactCallsFor(string receiver) => IntrinsicMemberCalls.All
        .SelectMany(IntrinsicCallSignatures.Named)
        .Where(signature => signature.ReceiverKind == IntrinsicReceiverKind.Exact
                            && string.Equals(signature.ReceiverType, receiver, StringComparison.Ordinal))
        .Select(signature => signature.Name).Distinct(StringComparer.Ordinal).ToArray();

    private static readonly (string Receiver, string[] Members)[] Owned =
    [
        ("String", ["Length", "split", "startsWith", "endsWith", "slice", "toLower", "toUpper",
            "Trim", "replace", "equalsIgnoringCase",
            .. SequenceMembers.Except(UntypedOnAString)]),
        // `join` is a `List` member whatever the element, so a `List<Integer>`
        // receiver meets the policy's `List<String>` contract (TRULIC2120),
        // whose message names the rendering, rather than TRULIC2122.
        ("List", ["add", "get", "set", "Length", "Last", "Distinct", "Flatten", "join", .. SequenceMembers]),
        ("Map", ["containsKey", "get", "Keys", "Length", "set", "Values", "remove",
            .. SequenceMembers.Except(UntypedOnAMap)]),
        // A time value shifted by a `Duration`. The lowering reaches the host's
        // own `Add(TimeSpan)`, so each of these four compiles and runs and the
        // table admits it. A `Date` is absent because a calendar day has no such
        // member — `plus` and `plusClamping` shift one, by a `CalendarDuration`.
        ("Instant", ["add"]),
        ("LocalDateTime", ["add"]),
        ("Time", ["add"]),
        ("Duration", ["add"]),
        .. SymbolTable.BuiltInTypeNames.Where(ConversionLattice.IsNumeric)
            .OrderBy(name => name, StringComparer.Ordinal)
            .Select(name => (name, (string[])[.. NumericCalls, .. ExactCallsFor(name)])),
    ];

    private static readonly Dictionary<string, HashSet<string>> OwnedByReceiver =
        Owned.ToDictionary(
            row => row.Receiver,
            row => new HashSet<string>(row.Members, StringComparer.Ordinal),
            StringComparer.Ordinal);

    /// <summary>
    /// One way to write a member: how many arguments it takes, and the Trulic
    /// argument list that passes them. Arity is DATA rather than counted back
    /// off the text — splitting the list on commas counts the one inside
    /// <c>split</c>'s <c>","</c> separator.
    /// </summary>
    public readonly record struct Completion(int Arity, string Arguments);

    /// <summary>
    /// Every way to COMPLETE each member: the argument lists that make a call
    /// of it well-formed on some receiver that carries it.
    /// <para>
    /// This is here rather than in a test because a refusal cannot be checked
    /// without it, and it is a LIST because one name can be two operations. A
    /// refused cell is asserted to be a program the host refuses; with one
    /// argument shape that assertion is satisfied by the ARGUMENT rather than
    /// by the member's absence, and the check then says nothing about this
    /// table. Requiring EVERY shape to fail is what makes it say something:
    /// <c>r.add(dur)</c> over an <c>Instant</c> compiles, so an <c>Instant</c>
    /// carries <c>add</c> and the table must admit it.
    /// </para>
    /// <para>
    /// Every entry must TYPE on some receiver that carries the member.
    /// <c>IntrinsicReceiverGridTests.EveryTemplate_TypesOnAReceiverThatCarriesTheMember</c>
    /// asks that of each one separately: a shape that types nowhere still
    /// produces a host error, and reading that error as the member's absence is
    /// how a refusal gets certified for the wrong reason.
    /// </para>
    /// <para>
    /// The names available to a list are the probe's own: <c>other</c>, a
    /// second value of the receiver's type, and <c>dur</c>, a <c>Duration</c>.
    /// </para>
    /// </summary>
    private static readonly Dictionary<string, Completion[]> Completions =
        new(StringComparer.Ordinal)
        {
            ["toDecimalExact"] = [new(0, "()")],
            ["toIntegerExact"] = [new(0, "()")],
            ["mod"] = [new(1, "(1)")],
            ["rem"] = [new(1, "(1)")],
            ["add"] = [new(1, "(1)"), new(1, "(dur)")],
            ["contains"] = [new(1, "(1)"), new(1, "(\"a\")")],
            ["containsKey"] = [new(1, "(\"a\")")],
            ["startsWith"] = [new(1, "(\"a\")")],
            ["endsWith"] = [new(1, "(\"a\")")],
            ["slice"] = [new(2, "(0, 1)")],
            ["Trim"] = [new(0, "()")],
            ["replace"] = [new(2, "(\"a\", \"b\")")],
            ["join"] = [new(1, "(\",\")")],
            ["equalsIgnoringCase"] = [new(1, "(\"a\")")],
            ["Last"] = [new(0, "()")],
            ["Distinct"] = [new(0, "()")],
            ["Flatten"] = [new(0, "()")],
            ["remove"] = [new(1, "(\"a\")")],
            ["get"] = [new(1, "(0)"), new(1, "(\"a\")")],
            ["set"] = [new(2, "(0, 1)"), new(2, "(\"a\", 1)")],
            ["map"] = [new(1, "(e => e)")],
            ["filter"] = [new(1, "(e => true)")],
            ["sort"] = [new(1, "(e => 1)")],
            ["fold"] = [new(2, "(0, acc => e => acc)")],
            ["reduce"] = [new(1, "(acc => e => acc)")],
            ["any"] = [new(1, "(e => true)")],
            ["exists"] = [new(1, "(e => true)")],
            ["some"] = [new(1, "(e => true)")],
            ["all"] = [new(1, "(e => true)")],
            ["forall"] = [new(1, "(e => true)")],
            ["every"] = [new(1, "(e => true)")],
            ["sum"] = [new(1, "(e => 1)")],
            ["count"] = [new(1, "(e => true)")],
            ["min"] = [new(1, "(e => 1)")],
            ["max"] = [new(1, "(e => 1)")],
            ["take"] = [new(1, "(1)")],
            ["drop"] = [new(1, "(1)")],
            ["split"] = [new(1, "(\",\")")],
            ["toLower"] = [new(1, "(Locale.Invariant)")],
            ["toUpper"] = [new(1, "(Locale.Invariant)")],
            ["Head"] = [new(0, "()")],
            ["FirstOrNone"] = [new(0, "()")],
            ["Length"] = [new(0, "()")],
            ["Text"] = [new(0, "()")],
            ["Reverse"] = [new(0, "()")],
            ["Keys"] = [new(0, "()")],
            ["Values"] = [new(0, "()")],
            ["in"] = [new(1, "(Zone.Of(\"UTC\"))")],
            ["at"] = [new(1, "(Zone.Of(\"UTC\"))")],
            ["atEarlier"] = [new(1, "(Zone.Of(\"UTC\"))")],
            ["atLater"] = [new(1, "(Zone.Of(\"UTC\"))")],
            ["plus"] = [new(1, "(CalendarDuration.Months(1))")],
            ["plusClamping"] = [new(1, "(CalendarDuration.Months(1))")],
            ["daysUntil"] = [new(1, "(other)")],
            ["calendarDurationUntil"] = [new(1, "(other)")],
        };

    /// <summary>Every way to write <paramref name="member"/>, or an empty list
    /// when the vocabulary has no template for it.</summary>
    public static IReadOnlyList<Completion> CompletionsFor(string member) =>
        Completions.TryGetValue(member, out var ways) ? ways : [];

    /// <summary>
    /// The built-in types that carry NO intrinsic member beyond the projections
    /// every value has. Rows, not a fall-through: "this type has none" is a
    /// decision, and a built-in that reached the rule by falling past every
    /// other row would be refused by nobody's decision.
    /// <para>
    /// A generic container is here for the same reason a scalar is.
    /// <c>Option</c> and <c>Result</c> are consumed by <c>match</c>, never by a
    /// member — a mapped <c>Option</c> lowers to a host member that does not
    /// exist (CS1061).
    /// </para>
    /// </summary>
    private static readonly string[] CarriesNothing =
    [
        "Boolean", "CalendarDuration", "DayOfWeek",
        "Locale", "Option", "Result", "Uuid",
        "Zone",
        // A map's entry (#1103) is read through its fields, `Key` and `Value`.
        MapEntry.TypeName,
    ];

    /// <summary>
    /// The kinds this table answers "no intrinsic member" for. Exposed so the
    /// grid can cross it against the rows: a kind in this list AND in a row
    /// makes two answers out of one question, and only the row is read.
    /// <c>IntrinsicReceiverGridTests.NoKind_IsBothARowAndABlank</c> is the
    /// crossing.
    /// </summary>
    public static IReadOnlyList<string> KindsCarryingNothing { get; } = [.. CarriesNothing];

    /// <summary>
    /// The built-in names this table states NOTHING about, each with the reason
    /// it cannot. A receiver of one draws no refusal — declining is what
    /// "determine positively, or decline" requires, and the alternative is a
    /// hard error over a type whose members nobody can name.
    /// <para>
    /// The three error names are not value receivers: each is nameable only in
    /// a <c>rejects</c> clause, so no expression has one. <c>Collation</c> is
    /// the same kind of absence: it is a capability
    /// (<see cref="Capabilities.IsCapabilityOnlyType"/>), not domain data.
    /// </para>
    /// </summary>
    private static readonly Dictionary<string, string> NotJudged =
        new(StringComparer.Ordinal)
        {
            ["ExternFault"] = "an error name, nameable only in a `rejects` clause",
            ["DaylightSavingFault"] = "an error name, nameable only in a `rejects` clause",
            ["CalendarShiftFault"] = "an error name, nameable only in a `rejects` clause",
            ["Collation"] = "a capability, not a value receiver",
            [Bytes] = "TRULIC2118 owns every member on a byte string",
        };

    /// <summary>Why <paramref name="name"/> is stated about by nobody, or null
    /// when this table does judge it. Published so the completeness gate reads
    /// the reasons rather than a bare set.</summary>
    public static string? NotJudgedBecause(string name) =>
        NotJudged.TryGetValue(name, out var reason) ? reason : null;

    /// <summary>
    /// Whether <paramref name="receiver"/> carries <paramref name="member"/>.
    /// Composed across the three owners, plus the projections the language
    /// gives every value.
    /// </summary>
    public static bool Carries(string receiver, string member) =>
        IntrinsicMemberCalls.IsReserved(member)
        && (IntrinsicMemberCalls.UniversalProjection(member)
            || (OwnedByReceiver.TryGetValue(receiver, out var owned) && owned.Contains(member))
            || (string.Equals(receiver, Bytes, StringComparison.Ordinal)
                && BytesMembers.Of(member) is not null)
            || TemporalMembers.Of(receiver, member) is not null);

    /// <summary>
    /// Every member <paramref name="receiver"/> carries, in name order — the
    /// sentence the refusal writes, so it is a claim about the LANGUAGE and not
    /// about this rule's vocabulary.
    /// <para>
    /// The time types are why the two differ. A <c>Time</c> carries
    /// <c>Hour</c>, <c>Minute</c> and <c>Second</c>, and none of the three is a
    /// reserved intrinsic name — only the argument-taking time members are
    /// (<see cref="TemporalMembers.CallNames"/> is <c>Arity &gt; 0</c> by
    /// construction). Filtering this list to the reserved names told a
    /// <c>Time</c> it carried nothing while <c>r.Hour</c> analysed clean.
    /// </para>
    /// <para>
    /// The universal projections are LEFT OUT: an author who wrote a member
    /// this receiver has no answer for is helped by the operations it does
    /// have, and <c>Text</c> is on every receiver, so naming it in every list
    /// says nothing about this one. The message states it where the list is
    /// empty, which is the one place it is the whole answer.
    /// </para>
    /// </summary>
    public static IReadOnlyList<string> MembersOf(string receiver) =>
    [
        .. AdmittedIntrinsicsOf(receiver)
            .Concat(TemporalMembers.All
                .Where(m => string.Equals(m.Receiver, receiver, StringComparison.Ordinal))
                .Select(m => m.Name))
            .Distinct(StringComparer.Ordinal)
            .OrderBy(name => name, StringComparer.Ordinal),
    ];

    /// <summary>
    /// The RESERVED intrinsic names <paramref name="receiver"/> carries — the
    /// narrower of the two lists, and the one every gate reads. §3.12's table is
    /// the intrinsic member vocabulary, so its Receiver column and the
    /// convergence gate must not see a time component that no gate reserves.
    /// </summary>
    public static IReadOnlyList<string> AdmittedIntrinsicsOf(string receiver) =>
    [
        .. (OwnedByReceiver.TryGetValue(receiver, out var owned)
                ? owned
                : Enumerable.Empty<string>())
            .Concat(string.Equals(receiver, Bytes, StringComparison.Ordinal)
                ? BytesMembers.Names
                : [])
            .Concat(TemporalMembers.All
                .Where(m => string.Equals(m.Receiver, receiver, StringComparison.Ordinal))
                .Where(m => IntrinsicMemberCalls.IsReserved(m.Name))
                .Select(m => m.Name))
            .Distinct(StringComparer.Ordinal)
            .OrderBy(name => name, StringComparer.Ordinal),
    ];

    /// <summary>
    /// The receiver types that carry <paramref name="member"/>, in name order,
    /// or the universal marker for a projection every value has. Read by the
    /// reference table's generator, so the Receiver column of §3.12 is DERIVED
    /// from the compiler rather than written beside it — a column written by
    /// hand documented <c>Map.contains</c>, which is the bug this table closes.
    /// </summary>
    public static IReadOnlyList<string> CarriersOf(string member) =>
        IntrinsicMemberCalls.UniversalProjection(member)
            ? [UniversalCarrier]
            : [.. Kinds.Where(kind => Carries(kind, member))
                .OrderBy(kind => kind, StringComparer.Ordinal)];

    /// <summary>What the reference calls the receiver of a projection every
    /// value has.</summary>
    public const string UniversalCarrier = "Any value";

    /// <summary>
    /// Every receiver kind some intrinsic hangs off. Derived from the three
    /// owners, so a kind gaining its first member joins the reference table and
    /// the grid with no edit here.
    /// </summary>
    public static IReadOnlyList<string> Kinds { get; } =
    [
        .. OwnedByReceiver.Keys
            .Concat([Bytes])
            .Concat(TemporalMembers.ReceiverTypes)
            .Distinct(StringComparer.Ordinal)
            .OrderBy(kind => kind, StringComparer.Ordinal),
    ];

    /// <summary>
    /// Every receiver kind this table JUDGES. Wider than <see cref="Kinds"/>,
    /// which holds only the kinds that carry something: a scalar carrying no
    /// intrinsic at all is an answer, not a decline.
    /// <para>
    /// <c>EveryBuiltInName_IsJudgedOrDeclinedWithAReason</c> crosses this
    /// against <see cref="SymbolTable.AllBuiltInTypeNames"/>, so a built-in
    /// added later lands in a row or in <see cref="NotJudgedBecause"/> with a
    /// reason, rather than falling through into silence.
    /// </para>
    /// </summary>
    public static IReadOnlyList<string> JudgedKinds { get; } =
    [
        .. OwnedByReceiver.Keys
            .Concat(CarriesNothing)
            .Concat(TemporalMembers.ReceiverTypes)
            .Distinct(StringComparer.Ordinal)
            .OrderBy(name => name, StringComparer.Ordinal),
    ];

    private static readonly HashSet<string> Judged =
        new(JudgedKinds, StringComparer.Ordinal);

    /// <summary>
    /// Every member name this table admits for SOME receiver, so the
    /// convergence gate can cross it against what the emitter lowers.
    /// </summary>
    public static IReadOnlyCollection<string> AdmittedMembers { get; } =
    [
        .. Kinds.SelectMany(AdmittedIntrinsicsOf)
            .Concat(IntrinsicMemberCalls.UniversalProjectionNames)
            .Distinct(StringComparer.Ordinal)
            .OrderBy(name => name, StringComparer.Ordinal),
    ];

    /// <summary>One refused site: the member it names, the receiver kind that
    /// answers for it, and the type name the author wrote.</summary>
    internal readonly record struct Refusal(string Member, string Receiver, string Declared);

    /// <summary>
    /// Every intrinsic member spelling in <paramref name="module"/> whose
    /// receiver is DETERMINED to be a built-in type that does not carry it,
    /// keyed by the span of the whole spelling.
    /// <para>
    /// Determined, or absent. The receiver's type comes from the binder; a
    /// receiver nothing types yields no entry, because a false refusal is a
    /// legal program turned away and that is the expensive failure for a hard
    /// error. A type declaration retained after TRULIC2003 is not judged
    /// either: it still owns downstream analysis (#908).
    /// </para>
    /// <para>
    /// Two neighbouring owners are subtracted so one mistake earns one report.
    /// A call-spelled time member is <c>TemporalMemberAnalyzer</c>'s on every
    /// receiver, and it names the types the member DOES live on. A
    /// <c>Bytes</c> receiver is <c>BytesReceiverAnalyzer</c>'s, and it says why
    /// a binary value is not a sequence.
    /// </para>
    /// </summary>
    internal static IReadOnlyDictionary<BytesMembers.Site, Refusal> Collect(
        ModuleDecl module, ModuleAnalysis analysis)
    {
        var sites = new Dictionary<BytesMembers.Site, Refusal>();
        // A call's own target is visited too; without this `m.Head()` is two
        // sites at one position — the call, and the parenless spelling inside
        // it — and one mistake earns two reports.
        var callTargets = new HashSet<BytesMembers.Site>();
        foreach (var root in ExpressionRootEnumerator.Enumerate(module, analysis.BuiltOver))
        {
            foreach (var site in BoundSites.Collect(root, analysis, IsCandidate))
            {
                if (site.Node is CallExpr { Target: MemberAccessExpr or QualifiedIdentifierExpr } call)
                    callTargets.Add(new BytesMembers.Site(call.Target.Location, call.Target.End));
                Record(site.Node, site.Scope, site.Types, analysis, sites);
            }
        }
        foreach (var target in callTargets) sites.Remove(target);
        return sites;
    }

    private static bool IsCandidate(AstNode node) =>
        node is MemberAccessExpr
            or QualifiedIdentifierExpr { Parts.Count: >= 2 }
            or CallExpr { Target: MemberAccessExpr or QualifiedIdentifierExpr { Parts.Count: >= 2 } };

    /// <summary>
    /// Whether <see cref="Collect"/> would refuse this site. The call-contract
    /// analyzer subtracts those sites so one mistake earns one report. A
    /// receiver that analyzer types and this table cannot — a longer qualified
    /// path — stays the call-contract's.
    /// </summary>
    internal static bool WouldRefuse(
        AstNode node,
        IReadOnlyDictionary<string, string> scope,
        IReadOnlyDictionary<string, TypeRef> types,
        ModuleAnalysis analysis)
    {
        if (!IsCandidate(node)) return false;
        var sites = new Dictionary<BytesMembers.Site, Refusal>();
        Record(node, scope, types, analysis, sites);
        return sites.Count > 0;
    }

    private static void Record(
        AstNode node,
        IReadOnlyDictionary<string, string> scope,
        IReadOnlyDictionary<string, TypeRef> types,
        ModuleAnalysis analysis,
        Dictionary<BytesMembers.Site, Refusal> sites)
    {
        var called = node is CallExpr;
        var target = node is CallExpr call ? call.Target : node;
        if (target is QualifiedIdentifierExpr { Parts.Count: > 2 } longer)
        {
            // Every segment of a longer path is a member access. The first one
            // the receiver does not carry is the refusal (#823, #809). A
            // called path's segments before the called one are judged the same
            // way (#1036), and the called one below, as a call.
            var members = PathMembers(longer).ToList();
            var parenless = called ? members.Count - 1 : members.Count;
            for (var i = 0; i < parenless; i++)
            {
                RecordMember(node, members[i], called: false, scope, types, analysis, sites);
                if (sites.ContainsKey(new BytesMembers.Site(node.Location, node.End))) return;
            }
            if (!called) return;
        }
        var spelled = BytesMembers.AsMemberPath(target, scope)
            ?? (target is QualifiedIdentifierExpr { Parts.Count: > 2 } path ? PathMembers(path).LastOrDefault() : null);
        if (spelled is null) return;
        RecordMember(node, spelled, called, scope, types, analysis, sites);
    }

    /// <summary>
    /// The member accesses a qualified path spells after its head, one for each
    /// segment from the second on, each over the path before it. A path that
    /// starts at a built-in type name is TRULIC2110's until a rendering
    /// (<c>.Text</c>) turns it into a <c>String</c>, so only the segments after
    /// that rendering are given.
    /// </summary>
    private static IEnumerable<MemberAccessExpr> PathMembers(QualifiedIdentifierExpr path)
    {
        var builtIn = SymbolTable.IsBuiltInTypeName(path.Parts[0]);
        var rendered = false;
        for (var i = 2; i < path.Parts.Count; i++)
        {
            rendered |= IntrinsicMemberCalls.UniversalProjection(path.Parts[i - 1]);
            if (builtIn && !rendered) continue;
            var receiver = path.Prefix(i);
            yield return new MemberAccessExpr(receiver, path.Parts[i], path.Location)
            {
                End = path.End, MemberSpan = path.PartSpan(i),
            };
        }
    }

    private static void RecordMember(
        AstNode node,
        MemberAccessExpr spelled,
        bool called,
        IReadOnlyDictionary<string, string> scope,
        IReadOnlyDictionary<string, TypeRef> types,
        ModuleAnalysis analysis,
        Dictionary<BytesMembers.Site, Refusal> sites)
    {
        if (!IntrinsicMemberCalls.IsReserved(spelled.MemberName)) return;
        if (IntrinsicMemberCalls.UniversalProjection(spelled.MemberName)) return;
        // The time neighbour is subtracted by SPELLING, not by name.
        // `TemporalMemberAnalyzer` takes calls only, so a parenless `xs.at` had
        // no owner at all: it passed check and named a host member that does not
        // exist. Only the call spelling is that rule's.
        if (called && TemporalMembers.CallNames.Contains(spelled.MemberName)) return;

        // A built-in written as a PATH — `Zone.Utc.in`, not a value of one — is
        // TRULIC2110's, and §3.12 states that split. Its head names a type
        // rather than a binding, which is what tells the two apart.
        if (spelled.Object is QualifiedIdentifierExpr { Parts.Count: >= 1 } path
            && !scope.ContainsKey(path.Parts[0])
            && SymbolTable.IsBuiltInTypeName(path.Parts[0])
            && !path.Parts.Skip(1).Any(IntrinsicMemberCalls.UniversalProjection))
        {
            return;
        }

        if (ReceiverKind(spelled.Object, scope, types, analysis) is not { } receiver) return;
        if (Carries(receiver.Kind, spelled.MemberName)) return;

        sites[new BytesMembers.Site(node.Location, node.End)] =
            new Refusal(spelled.MemberName, receiver.Kind, receiver.Declared);
    }

    /// <summary>The receiver's kind and the type name the AUTHOR wrote. They
    /// differ over an alias, and the message needs both: the rule answers for
    /// the base and the author is reading their own vocabulary.</summary>
    internal readonly record struct Receiver(string Kind, string Declared);

    /// <summary>
    /// The built-in receiver kind <paramref name="receiver"/> denotes, or null
    /// where the binder cannot say it is one. An alias resolves through to what
    /// it refines, and a generic's arguments are dropped:
    /// <c>List&lt;Order&gt;</c> and <c>List&lt;Integer&gt;</c> carry the same
    /// members.
    /// <para>Code generation reads the bound receiver from
    /// <see cref="ExpressionTypes.ForEmission"/> to unwrap the same alias chain.</para>
    /// </summary>
    private static Receiver? ReceiverKind(
        AstNode receiver,
        IReadOnlyDictionary<string, string> scope,
        IReadOnlyDictionary<string, TypeRef> types,
        ModuleAnalysis analysis)
    {
        // A map's entry has no name in a name-keyed scope, so only its bound
        // type says that it is one (#1103).
        var bound = ExpressionTypes.Read(receiver, scope, types, null, analysis);
        if (bound is not null
            && ExpressionTypes.ScopeName(bound).Length == 0
            && bound.Identity is BoundTypeIdentity.BuiltIn { Name: var unnamed }
            && Judged.Contains(unnamed))
        {
            // The author wrote no name for it, so the message describes the
            // whole type (#1126).
            return new Receiver(unnamed, MapEntry.SpellAggregate(bound));
        }
        // A receiver the declared reading cannot type is typed by its bound
        // type: an intrinsic result (`xs.Head`, #1036), an entry's field
        // (`kv.Value`, #1133), an `Option`'s `Value` or a conditional.
        var declared = ExpressionTypes.TypeNameOf(receiver, scope, analysis)
            ?? (bound is null ? null : ExpressionTypes.NameHere(bound, receiver, analysis));
        if (declared is null) return null;
        var name = BaseName(declared, analysis);
        return name is not null
               && Judged.Contains(name)
               && !analysis.RebindsBuiltInName(name)
            ? new Receiver(name, Bare(declared))
            : null;
    }

    /// <summary>
    /// The type name at the bottom of <paramref name="declared"/>'s alias
    /// chain, with any type arguments dropped, or null when the chain has no
    /// bottom.
    /// <para>
    /// The walk records the names it reaches rather than taking a depth cap. A
    /// cap would give null a second meaning — <em>the walk stopped</em> — and a
    /// built-in below it would then be judged by nothing. A chain that returns
    /// to a name it already holds is a malformed <c>type A: B; type B: A</c>,
    /// which no rule refuses, so it has no bottom and this declines.
    /// </para>
    /// </summary>
    private static string? BaseName(string declared, ModuleAnalysis analysis)
    {
        var current = Bare(declared);
        var seen = new HashSet<string>(StringComparer.Ordinal) { current };
        while (true)
        {
            var next = Bare(analysis.BaseTypeName(current, maxDepth: 1));
            if (string.Equals(next, current, StringComparison.Ordinal)) return current;
            if (!seen.Add(next)) return null;
            current = next;
        }
    }

    private static string Bare(string typeName)
    {
        var open = typeName.IndexOf('<');
        return open < 0 ? typeName : typeName[..open];
    }
}
