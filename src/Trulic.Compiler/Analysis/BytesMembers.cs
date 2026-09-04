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
/// <para>Two consumers read this one table. <see cref="BytesReceiverAnalyzer"/>
/// reports the refusals, and <c>ExpressionEmitter</c> lowers the members from
/// it, so the diagnostic a rule meets and the C# it gets cannot disagree.
/// <c>BytesReceiverGridTests</c> crosses the whole vocabulary against an
/// emitted, compiled, executed program rather than restating the table.</para>
/// </summary>
public static class BytesMembers
{
    /// <summary>
    /// One member: its name, the Trulic type it gives back, how many arguments
    /// it takes, and the C# shape it lowers to — <c>{0}</c> the receiver and
    /// <c>{1}</c> the one argument.
    /// <para>
    /// A <see langword="null"/> shape means the general lowering already
    /// answers for a byte string, through an overload C# resolves from the
    /// receiver: <c>length</c> reaches <c>TrulicString.Length</c>, and
    /// <c>get</c> and <c>contains</c> reach the value's own methods. A shape is
    /// written only where the general path would produce something else — the
    /// three truncations, which the collection lowering wraps in
    /// <c>TrulicList.From</c> and so hands back a list.
    /// </para>
    /// </summary>
    public readonly record struct Member(
        string Name, string Result, int Arity, string? Shape);

    /// <summary>Where a member is spelled: the node's span. The emitter reads
    /// no names, so it asks by position.</summary>
    public readonly record struct Site(SourceLocation Location, SourceLocation? End);

    private static readonly Member[] Table =
    [
        new("length", "Integer", 0, null),
        new("get", "Option<Byte>", 1, null),
        new("contains", "Boolean", 1, null),
        // The bounded truncations. Each gives a `Bytes` back, so none may take
        // the collection lowering, which materialises a `TrulicList<byte>`
        // that no `Bytes` slot accepts (CS0029 on a program `compile check`
        // passed).
        new("take", "Bytes", 1, "({0}).Take({1})"),
        new("drop", "Bytes", 1, "({0}).Drop({1})"),
        new("reverse", "Bytes", 0, "({0}).Reverse()"),
    ];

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
    /// table, minus the projections the language gives every value.
    /// </summary>
    public static IReadOnlyCollection<string> RefusedNames { get; } =
    [
        .. IntrinsicMemberCalls.All
            .Where(name => !ByName.ContainsKey(name))
            .Where(name => !IntrinsicMemberCalls.UniversalProjection(name))
            .OrderBy(name => name, StringComparer.Ordinal),
    ];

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
    internal static IReadOnlyDictionary<Site, (string Name, Member? Member, int Arguments)> Collect(
        ModuleDecl module, ModuleAnalysis analysis)
    {
        var sites = new Dictionary<Site, (string, Member?, int)>();
        // A call's own target is visited too. `d.head()` would otherwise be
        // two sites at one position — the call, and the parenless spelling
        // inside it — and each consumer would answer twice.
        var callTargets = new HashSet<Site>();
        foreach (var root in ExpressionRootEnumerator.Enumerate(module))
        {
            foreach (var site in BoundSites.Collect(root, analysis, IsCandidate))
            {
                if (site.Node is CallExpr { Target: MemberAccessExpr target })
                    callTargets.Add(new Site(target.Location, target.End));
                Record(site.Node, site.Scope, analysis, sites);
            }
        }
        foreach (var target in callTargets) sites.Remove(target);
        return sites;
    }

    private static bool IsCandidate(AstNode node) =>
        node is MemberAccessExpr or CallExpr { Target: MemberAccessExpr };

    private static void Record(
        AstNode node,
        IReadOnlyDictionary<string, string> scope,
        ModuleAnalysis analysis,
        Dictionary<Site, (string, Member?, int)> sites)
    {
        switch (node)
        {
            case CallExpr { Target: MemberAccessExpr target } call:
                Add(call, target, call.Arguments.Count, scope, analysis, sites);
                return;
            case MemberAccessExpr access
                when IntrinsicMemberCalls.ZeroArgument(access.MemberName):
                // A parenless spelling names a complete operation only for a
                // zero-argument member. Any other one is an incomplete
                // spelling, which every receiver meets the same way.
                Add(access, access, 0, scope, analysis, sites);
                return;
        }
    }

    private static void Add(
        AstNode site,
        MemberAccessExpr access,
        int arguments,
        IReadOnlyDictionary<string, string> scope,
        ModuleAnalysis analysis,
        Dictionary<Site, (string, Member?, int)> sites)
    {
        if (!IntrinsicMemberCalls.IsReserved(access.MemberName)) return;
        if (IntrinsicMemberCalls.UniversalProjection(access.MemberName)) return;
        if (!string.Equals(
                ExpressionTypes.BaseTypeOf(access.Object, scope, analysis),
                "Bytes",
                StringComparison.Ordinal))
        {
            return;
        }
        sites[new Site(site.Location, site.End)] =
            (access.MemberName, Of(access.MemberName), arguments);
    }
}
