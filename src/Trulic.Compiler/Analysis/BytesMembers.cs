using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Ast;

namespace Trulic.Compiler.Analysis;

/// <summary>
/// The members a <c>Bytes</c> receiver carries, and the C# each one lowers to.
/// The single owner of that table.
///
/// <para>A byte string is a small binary VALUE, not a collection of elements a
/// rule maps over. It answers its length, a byte at an index, membership, and
/// the three bounded truncations — each of which gives a <c>Bytes</c> back.
/// Every other intrinsic is refused, and the refusal is DERIVED: the reserved
/// vocabulary minus this table minus the projections the language gives every
/// value. A name added to the vocabulary is therefore refused on a byte string
/// with no edit here.</para>
///
/// <para>Every consumer reads this one table — the rule that reports a
/// refusal, the rule that states what an argument must be, the binder that
/// types a member's result, and the emitter that lowers it. Three of them read
/// one SPELLING rule as well: <see cref="AsMemberPath"/> answers what a node
/// spells, so a receiver rooted in a value and one that IS a bare name are the
/// same member path to the refusal rule, the binder and the emitter's site
/// map. The typing pass reads <see cref="Member.Parameter"/> as the argument's
/// slot whatever spells the receiver, a bare-name root in a <c>check</c>
/// clause included (<c>probes/961-check-clause-argument-narrowing</c>).
/// <c>BytesReceiverGridTests</c> crosses the whole vocabulary against an
/// emitted, compiled, executed program rather than restating the table.</para>
/// </summary>
public static class BytesMembers
{
    /// <summary>
    /// One member: its name, the Trulic type it gives back, how many arguments
    /// it takes, and the C# CALL it lowers to — <c>{1}</c> the one argument.
    /// The receiver is not part of it; <see cref="Collect"/> composes the
    /// receiver in front, because how the receiver is spelled depends on how
    /// many alias hops the site's declared type stands on.
    /// <para>
    /// <see cref="Static"/> says how many alias hops the GENERAL lowering
    /// survives. <c>Length</c> lowers to <c>TrulicString.Length</c>, a static
    /// call, and C# applies ONE user-defined conversion to an argument — so it
    /// needs no shape over a raw byte string or a one-hop alias, and does need
    /// one over a chain, which no single conversion reaches. Every other member
    /// is an INSTANCE call, and C# applies no conversion at all to an
    /// invocation's receiver, so each needs its shape from the first hop.
    /// </para>
    /// </summary>
    public readonly record struct Member(
        string Name, string Result, int Arity, string Call, bool Static = false)
    {
        /// <summary>The Trulic type of the one argument an arity-1 member
        /// takes, or null for a member that takes none. Every member here
        /// counts bytes, so the slot is an <c>Integer</c>; the narrowing rule
        /// reads it and states what a wider number does to it.</summary>
        public string? Parameter => Arity == 1 ? "Integer" : null;
    }

    /// <summary>Where a member is spelled: the node's span. The emitter reads
    /// no names, so it asks by position. A member written as a segment of a
    /// longer dotted name has no node of its own, so it is the path's span and
    /// the index of its segment (#1036); every other site is segment 0.</summary>
    public readonly record struct Site(SourceLocation Location, SourceLocation? End, int Segment = 0);

    private static readonly Member[] Table =
    [
        new("Length", "Integer", 0, ".Length", Static: true),
        new("get", "Option<Integer>", 1, ".Get({1})"),
        new("contains", "Boolean", 1, ".Contains({1})"),
        // The bounded truncations. Each gives a `Bytes` back, so none may take
        // the collection lowering, which materialises a `TrulicList<byte>`
        // that no `Bytes` slot accepts (CS0029 on a program analysis
        // passed).
        new("take", "Bytes", 1, ".Take({1})"),
        new("drop", "Bytes", 1, ".Drop({1})"),
        new("Reverse", "Bytes", 0, ".Reverse()"),
    ];

    /// <summary>
    /// The scalar a member gives back, or null where no ONE built-in name
    /// answers. <c>get</c> gives an <c>Option&lt;Integer&gt;</c>, which is a
    /// composition rather than a name, so it declines: a consumer that cannot
    /// be told the truth is told nothing.
    /// </summary>
    public static string? ScalarResultOf(string name) =>
        Of(name) is { } member && member.Result.IndexOf('<') < 0 ? member.Result : null;

    /// <summary>
    /// The type a member gives back, bound: the scalar, or the
    /// <c>Option&lt;Integer&gt;</c> that <c>get</c> gives. Null for a name this
    /// table does not hold.
    /// </summary>
    internal static BoundType? ResultTypeOf(string name, SourceLocation location, ModuleAnalysis analysis) =>
        Of(name) is not { } member ? null
        : ScalarResultOf(name) is { } scalar ? analysis.BuiltInType(scalar, location)
        : member.Result == "Option<Integer>"
            ? analysis.BuiltInType("Option", [analysis.BuiltInType("Integer", location)], location)
            : null;

    private static readonly Dictionary<string, Member> ByName =
        Table.ToDictionary(m => m.Name, StringComparer.Ordinal);

    /// <summary>The member <paramref name="name"/> names on a byte string, or
    /// null when the language gives a byte string no such member.</summary>
    public static Member? Of(string name) =>
        ByName.TryGetValue(name, out var member) ? member : null;

    /// <summary>The member names a byte string carries, so a test can cross
    /// every one of them rather than trust the table.</summary>
    public static IReadOnlyCollection<string> Names { get; } =
        [.. Table.Select(m => m.Name)];

    /// <summary>
    /// The reserved intrinsic names a byte string does NOT carry, derived from
    /// the vocabulary rather than listed: everything reserved, minus this
    /// table, minus the projections the language gives every value, minus the
    /// call-spelled time members.
    /// <para>
    /// The time members have an owner already. <c>TemporalMemberAnalyzer</c>
    /// refuses every one of them on a receiver its table has no row for, and it
    /// says where the member DOES live, which this rule cannot. Two rules over
    /// one mistake report one fault twice, so this one subtracts them.
    /// </para>
    /// </summary>
    public static IReadOnlyCollection<string> RefusedNames { get; } =
    [
        .. IntrinsicMemberCalls.All
            .Where(name => !ByName.ContainsKey(name))
            .Where(name => !IntrinsicMemberCalls.UniversalProjection(name))
            .Where(name => !TemporalMembers.CallNames.Contains(name))
            .OrderBy(name => name, StringComparer.Ordinal),
    ];

    /// <summary>
    /// Every (member, spelling) a byte string refuses, which is wider than
    /// <see cref="RefusedNames"/> crossed with both spellings: a time member is
    /// subtracted in the CALL spelling only, so its parenless spelling is
    /// refused here. Read by the grid, so a spelling this rule takes cannot go
    /// uncrossed.
    /// </summary>
    public static IReadOnlyCollection<(string Member, string Spelling)> RefusedSpellings { get; } =
    [
        .. RefusedNames.SelectMany(name =>
            new[] { (name, "call"), (name, "parenless") }),
        .. IntrinsicMemberCalls.All
            .Where(name => !ByName.ContainsKey(name))
            .Where(name => TemporalMembers.CallNames.Contains(name))
            .OrderBy(name => name, StringComparer.Ordinal)
            .Select(name => (name, "parenless")),
    ];

    /// <summary>The time members this table subtracts from its refusals in the
    /// CALL spelling: <c>TemporalMemberAnalyzer</c> owns that spelling.
    /// Published so the grid can account for the whole vocabulary in one
    /// sum.</summary>
    public static IReadOnlyCollection<string> DeferredToTimeMembers { get; } =
        [.. TemporalMembers.CallNames.Where(name => !ByName.ContainsKey(name))];

    /// <summary>
    /// Every member call and parenless member access in
    /// <paramref name="module"/> whose receiver is DETERMINED to be a byte
    /// string, with the member each one names.
    /// <para>
    /// Determined, or absent: the receiver's type comes from the binder, so a
    /// name whose type nothing resolves yields no entry and neither consumer
    /// says anything about it. An alias over <c>Bytes</c> resolves to
    /// <c>Bytes</c>, which is what makes a domain digest carry the same
    /// members as the raw value.
    /// </para>
    /// </summary>
    internal static IReadOnlyDictionary<Site, Found> Collect(
        ModuleDecl module, ModuleAnalysis analysis)
    {
        var sites = new Dictionary<Site, Found>();
        foreach (var root in ExpressionRootEnumerator.Enumerate(module, analysis.BuiltOver))
            Record(root, analysis, sites);
        return sites;
    }

    /// <summary>The sites of one emitter-built root, such as the path an
    /// <c>is { … }</c> expectation reads off its subject (#1353).</summary>
    internal static IReadOnlyDictionary<Site, Found> Collect(
        ExpressionRoot root, ModuleAnalysis analysis)
    {
        var sites = new Dictionary<Site, Found>();
        Record(root, analysis, sites);
        return sites;
    }

    private static void Record(ExpressionRoot root, ModuleAnalysis analysis, Dictionary<Site, Found> sites)
    {
        foreach (var site in BoundSites.CollectMemberOperations(root, analysis, IsCandidate))
            Record(site.Node, site.Scope, site.Types, analysis, sites);
    }

    /// <summary>
    /// One site: the member it names, the entry the table has for that name (or
    /// null when a byte string carries no such member), how many arguments the
    /// site passes, and the C# it lowers to.
    /// <para>
    /// <see cref="Shape"/> is null on two different sites, and the two
    /// consumers read them apart. A site the table does not carry, or carries
    /// at a different arity, is <see cref="Refused"/>. A site the table carries
    /// at the right arity whose member needs no shape is lowered by the general
    /// path.
    /// </para>
    /// </summary>
    internal readonly record struct Found(
        string Name, Member? Member, int Arguments, string? Shape)
    {
        /// <summary>Whether the language gives this receiver no such
        /// operation — an unknown member, or a known one at an arity it does
        /// not take.</summary>
        public bool Refused => Member is not { } member || member.Arity != Arguments;
    }

    /// <summary>
    /// Whether <paramref name="receiver"/> is a byte string, through any number
    /// of alias hops. The binder asks this rather than resolving the base name
    /// itself, so the depth it reads is the depth this table reads — a walk
    /// that stops sooner loses the receiver, and the member takes the
    /// collection lowering on a program analysis passed.
    /// </summary>
    internal static bool ReceiverIsAByteString(
        AstNode receiver, IReadOnlyDictionary<string, string> scope, ModuleAnalysis analysis)
    {
        var declared = ExpressionTypes.TypeNameOf(receiver, scope, analysis);
        return declared is not null && AliasHops(declared, analysis) >= 0;
    }

    // A node that MIGHT spell a member path, in either spelling, called or
    // parenless. `AsMemberPath` decides; this only bounds the walk, so the two
    // must admit the same shapes — a clause here that `Record` does not handle
    // is a branch nothing reaches.
    private static bool IsCandidate(AstNode node) =>
        node is MemberAccessExpr
            or QualifiedIdentifierExpr { Parts.Count: >= 2 }
            or CallExpr { Target: MemberAccessExpr or QualifiedIdentifierExpr { Parts.Count: >= 2 } };

    /// <summary>
    /// The member path a node spells, in either spelling, or null when it
    /// spells none. THE predicate: every rule that types, refuses or lowers a
    /// byte string's member asks this one, so a spelling one of them reads and
    /// another does not cannot exist — which is what left a chain rooted in a
    /// bare name typed for its first hop and untyped for the rest.
    /// <para>
    /// One spelling reaches the rule two ways. A receiver rooted in a value
    /// parses as a member access — <c>b.Data.fold(…)</c> — but a receiver that
    /// IS a bare name parses as a dotted name, which is what a shape's own
    /// <c>check</c> clause writes: <c>Data.fold(…)</c>.
    /// </para>
    /// <para>
    /// The head must be a VALUE, and the oracle is the site's typed scope
    /// (<c>BoundSite.Scope</c>), not the binder. Only the ACCEPT direction is
    /// read: a name that scope carries is bound, which is what keeps
    /// <c>Bytes.FromHex("…")</c> out — its head names a type, so the spelling
    /// is a constructor rather than a member of anything. A collection lambda
    /// parameter carries the receiver's element type. An unowned lambda
    /// parameter or an arm binding whose payload type does not resolve is
    /// absent, so this rule declines that root.
    /// </para>
    /// <para>
    /// A longer dotted name spells its LAST member over the path before it,
    /// whatever its head: every segment after the head is a member access
    /// (#823, #1036). <see cref="PathSegments"/> gives the others.
    /// </para>
    /// </summary>
    internal static MemberAccessExpr? AsMemberPath(
        AstNode node, IReadOnlyDictionary<string, string> scope) => node switch
    {
        MemberAccessExpr member => member,
        QualifiedIdentifierExpr { Parts.Count: 2 } qualified => MemberPath(qualified, scope),
        QualifiedIdentifierExpr { Parts.Count: > 2 } longer => Segment(longer, longer.Parts.Count - 1),
        _ => null,
    };

    /// <summary>
    /// Every member segment of a dotted name longer than two parts, with its
    /// index, each over the path before it. The second segment is a member
    /// only when the head is a value in scope; otherwise the head names a
    /// declaration and the second segment names its example or variant. A
    /// longer name's prefix is no node and has no span, so a site on one of
    /// these segments is keyed by the path and the segment index
    /// (<c>probes/961-parenless-hop-in-a-check-chain</c>).
    /// </summary>
    internal static IEnumerable<(int Index, MemberAccessExpr Member)> PathSegments(
        QualifiedIdentifierExpr path, IReadOnlyDictionary<string, string> scope)
    {
        if (path.Parts.Count <= 2) yield break;
        for (var i = scope.ContainsKey(path.Parts[0]) ? 1 : 2; i < path.Parts.Count; i++)
            yield return (i, Segment(path, i));
    }

    private static MemberAccessExpr Segment(QualifiedIdentifierExpr path, int index) =>
        new(index == 1
                ? new IdentifierExpr(path.Parts[0], path.Location)
                : path.Prefix(index),
            path.Parts[index],
            path.Location) { End = path.End, MemberSpan = path.PartSpan(index) };

    private static MemberAccessExpr? MemberPath(
        QualifiedIdentifierExpr qualified, IReadOnlyDictionary<string, string> scope) =>
        scope.ContainsKey(qualified.Parts[0])
            ? new MemberAccessExpr(
                new IdentifierExpr(qualified.Parts[0], qualified.Location),
                qualified.Parts[1],
                qualified.Location)
            : null;

    private static void Record(
        AstNode node,
        IReadOnlyDictionary<string, string> scope,
        IReadOnlyDictionary<string, TypeRef> types,
        ModuleAnalysis analysis,
        Dictionary<Site, Found> sites)
    {
        switch (node)
        {
            case CallExpr call when AsMemberPath(call.Target, scope) is { } callPath:
                Add(new Site(call.Location, call.End), callPath, call.Arguments.Count, called: true,
                    scope, types, analysis, sites);
                // The segments before the called one are members too, and
                // the call target is no site of its own.
                if (call.Target is QualifiedIdentifierExpr { Parts.Count: > 2 } calledPath)
                {
                    foreach (var (index, segment) in PathSegments(calledPath, scope))
                    {
                        if (index == calledPath.Parts.Count - 1) break;
                        Add(new Site(calledPath.Location, calledPath.End, index), segment, 0,
                            called: false, scope, types, analysis, sites);
                    }
                }
                return;
            case QualifiedIdentifierExpr { Parts.Count: > 2 } longer:
                foreach (var (index, segment) in PathSegments(longer, scope))
                    Add(new Site(longer.Location, longer.End, index), segment, 0,
                        called: false, scope, types, analysis, sites);
                return;
            case QualifiedIdentifierExpr qualified when AsMemberPath(qualified, scope) is { } path:
                Add(new Site(qualified.Location, qualified.End), path, 0, called: false,
                    scope, types, analysis, sites);
                return;
            case MemberAccessExpr access:
                // Every parenless spelling is a site at zero arguments, and the
                // table answers it: a zero-argument member is complete, a name
                // taking one is short of it, and a name the table does not
                // carry is refused whether or not it is spelled as a call. The
                // receiver decides which sites exist at all — `Add` records
                // nothing above a type that is not a byte string.
                Add(new Site(access.Location, access.End), access, 0, called: false,
                    scope, types, analysis, sites);
                return;
        }
    }

    private static void Add(
        Site site,
        MemberAccessExpr access,
        int arguments,
        bool called,
        IReadOnlyDictionary<string, string> scope,
        IReadOnlyDictionary<string, TypeRef> types,
        ModuleAnalysis analysis,
        Dictionary<Site, Found> sites)
    {
        if (!IntrinsicMemberCalls.IsReserved(access.MemberName)) return;
        if (IntrinsicMemberCalls.UniversalProjection(access.MemberName)) return;
        // The time neighbour is subtracted by SPELLING. `TemporalMemberAnalyzer`
        // takes a `CallExpr` only, so a parenless `d.at` reached neither rule
        // and the emitted member access did not even parse
        // (`probes/961-parenless-time-member-on-a-byte-string`).
        if (called && TemporalMembers.CallNames.Contains(access.MemberName)) return;
        var declared = ExpressionTypes.Read(access.Object, scope, types, null, analysis);
        var resolved = declared is null ? null : analysis.ResolveBaseType(declared);
        if (resolved?.Base.Identity is not BoundTypeIdentity.BuiltIn { Name: "Bytes" }) return;
        var hops = resolved.AliasHops;
        var member = Of(access.MemberName);
        sites[site] = new Found(
            access.MemberName,
            member,
            arguments,
            member is { } carried && carried.Arity == arguments && NeedsShape(carried, hops)
                ? Receiver(hops) + carried.Call
                : null);
    }

    /// <summary>
    /// Whether the site needs a shape of its own, or the general lowering
    /// already reaches the right member. A static call spends its one
    /// user-defined conversion on the argument, so it carries a raw receiver
    /// and a one-hop alias without help; an instance call spends none.
    /// </summary>
    private static bool NeedsShape(Member member, int hops) =>
        member.Static ? hops > 1 : true;

    /// <summary>
    /// The alias hops between <paramref name="declared"/> and <c>Bytes</c>, or
    /// -1 when the type is not a byte string. Zero for the raw scalar.
    /// <para>
    /// The count is what the receiver spelling needs: an alias emits a record
    /// struct wrapping its base in <c>Value</c>, and C# applies no user-defined
    /// conversion to an invocation's receiver, so each hop is peeled by hand.
    /// </para>
    /// <para>
    /// -1 carries one fact, that the type is not a byte string, so the walk
    /// takes no depth cap: a cap would give -1 the second meaning <em>the walk
    /// stopped</em>, and a byte string deeper than it would then get neither a
    /// refusal nor a shape. The alias set bounds the walk instead. Every name
    /// reached is recorded, and a chain that returns to a name it already
    /// holds has no base below it. <c>BytesReceiverGridTests</c> pins the depth
    /// a cap would have cut.
    /// </para>
    /// </summary>
    private static int AliasHops(string declared, ModuleAnalysis analysis)
    {
        var current = declared;
        var seen = new HashSet<string>(StringComparer.Ordinal) { current };
        for (var hops = 0; ; hops++)
        {
            if (string.Equals(current, "Bytes", StringComparison.Ordinal)) return hops;
            var next = analysis.BaseTypeName(current, maxDepth: 1);
            // The base is the name itself (not an alias), or one already on the
            // walk. The second is a malformed `type A: B; type B: A`, which no
            // rule refuses, so this record of the names reached is what ends the
            // walk. Neither name has a base below it, so neither is a byte
            // string.
            if (!seen.Add(next)) return -1;
            current = next;
        }
    }

    /// <summary>The receiver slot, peeled through <paramref name="hops"/> alias
    /// wrappers. Each hop parenthesises what it peels, so a receiver that is
    /// itself an expression keeps its precedence.</summary>
    private static string Receiver(int hops)
    {
        var receiver = "({0})";
        for (var i = 0; i < hops; i++) receiver = $"({receiver}.Value)";
        return receiver;
    }
}
