using System;
using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Hir;
using Trulic.Compiler.Syntax.Views;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Analysis;

public static class IntrinsicReceivers
{
    public const string Bytes = "Bytes";

    private static readonly string[] SequenceMembers =
    [
        "map", "filter", "sort",
        "fold", "reduce",
        "any", "all",
        "sum", "count", "min", "max",
        "FirstOrNone",
        "take", "drop", "Reverse",
        "contains",
    ];

    private static readonly string[] UntypedOnAString =
        ["FirstOrNone", "filter", "sort", "map", "min", "max"];

    private static readonly string[] UntypedOnAMap = ["FirstOrNone", "Reverse", "contains"];

    private static readonly Dictionary<(string Kind, string Member), string> Migrations = new()
    {
        [("Map", "contains")] =
            "A map takes no 'contains'. Use 'Entries.contains' for an entry or test a key with "
            + "'containsKey'.",
    };

    internal static string? MigrationFor(string kind, string member) =>
        Migrations.TryGetValue((kind, member), out var note) ? note : null;

    internal static IReadOnlyDictionary<string, IReadOnlyList<string>> UntypedSequenceMembers { get; } =
        new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal)
        {
            ["String"] = UntypedOnAString,
            ["Map"] = UntypedOnAMap,
        };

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
            "Trim", "replace", "equalsIgnoringCase", "indexOf",
            "IsAsciiDigit", "IsAsciiLetter", "IsAsciiLetterOrDigit", "IsAsciiHexDigit",
            .. SequenceMembers.Except(UntypedOnAString)]),
        ("List", ["add", "get", "set", "Length", "LastOrNone", "Distinct", "Flatten", "join",
            "indexOf", "concat", "zip", "groupBy", .. SequenceMembers]),
        ("Set", ["contains", "add", "remove", "union", "intersect", "except", "isSubsetOf", "Length", "Values"]),
        ("Map", ["containsKey", "get", "Keys", "Length", "set", "Values", "Entries", "remove",
            .. SequenceMembers.Except(UntypedOnAMap)]),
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

    public readonly record struct Completion(int Arity, string Arguments);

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
            ["Entries"] = [new(0, "()")],
            ["indexOf"] = [new(1, "(1)"), new(1, "(\"a\")")],
            ["union"] = [new(1, "(Set<Integer> { 1 })")],
            ["intersect"] = [new(1, "(Set<Integer> { 1 })")],
            ["except"] = [new(1, "(Set<Integer> { 1 })")],
            ["isSubsetOf"] = [new(1, "(Set<Integer> { 1 })")],
            ["concat"] = [new(1, "([1])")],
            ["groupBy"] = [new(1, "(e => 1)")],
            ["zip"] = [new(2, "([1], (a, b) => a)")],
            ["IsAsciiDigit"] = [new(0, "()")],
            ["IsAsciiLetter"] = [new(0, "()")],
            ["IsAsciiLetterOrDigit"] = [new(0, "()")],
            ["IsAsciiHexDigit"] = [new(0, "()")],
            ["startsWith"] = [new(1, "(\"a\")")],
            ["endsWith"] = [new(1, "(\"a\")")],
            ["slice"] = [new(2, "(0, 1)")],
            ["Trim"] = [new(0, "()")],
            ["replace"] = [new(2, "(\"a\", \"b\")")],
            ["join"] = [new(1, "(\",\")")],
            ["equalsIgnoringCase"] = [new(1, "(\"a\")")],
            ["LastOrNone"] = [new(0, "()")],
            ["Distinct"] = [new(0, "()")],
            ["Flatten"] = [new(0, "()")],
            ["remove"] = [new(1, "(\"a\")")],
            ["get"] = [new(1, "(0)"), new(1, "(\"a\")")],
            ["set"] = [new(2, "(0, 1)"), new(2, "(\"a\", 1)")],
            ["map"] = [new(1, "(e => e)")],
            ["filter"] = [new(1, "(e => true)")],
            ["sort"] = [new(1, "(e => 1)")],
            ["fold"] = [new(2, "(0, (acc, e) => acc)")],
            ["reduce"] = [new(1, "((acc, e) => acc)")],
            ["any"] = [new(1, "(e => true)")],
            ["all"] = [new(1, "(e => true)")],
            ["sum"] = [new(1, "(e => 1)")],
            ["count"] = [new(1, "(e => true)")],
            ["min"] = [new(1, "(e => 1)")],
            ["max"] = [new(1, "(e => 1)")],
            ["take"] = [new(1, "(1)")],
            ["drop"] = [new(1, "(1)")],
            ["split"] = [new(1, "(\",\")")],
            ["toLower"] = [new(1, "(Locale.Invariant)")],
            ["toUpper"] = [new(1, "(Locale.Invariant)")],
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

    public static IReadOnlyList<Completion> CompletionsFor(string member) =>
        Completions.TryGetValue(member, out var ways) ? ways : [];

    private static readonly string[] CarriesNothing =
    [
        "Boolean", "CalendarDuration", "DayOfWeek",
        "Locale", "Option", "Result", "Uuid",
        "Zone",
        // A map's entry (#1103) is read through its fields, `Key` and `Value`.
        MapEntry.TypeName,
    ];

    public static IReadOnlyList<string> KindsCarryingNothing { get; } = [.. CarriesNothing];

    private static readonly Dictionary<string, string> NotJudged =
        new(StringComparer.Ordinal)
        {
            ["ExternFault"] = "an error name, nameable only in a `rejects` clause",
            ["DaylightSavingFault"] = "an error name, nameable only in a `rejects` clause",
            ["CalendarShiftFault"] = "an error name, nameable only in a `rejects` clause",
            ["Collation"] = "a capability, not a value receiver",
            [Bytes] = "TRULIC2118 owns every member on a byte string",
        };

    public static string? NotJudgedBecause(string name) =>
        NotJudged.TryGetValue(name, out var reason) ? reason : null;

    public static bool Carries(string receiver, string member) =>
        IntrinsicMemberCalls.IsReserved(member)
        && (IntrinsicMemberCalls.UniversalProjection(member)
            || (OwnedByReceiver.TryGetValue(receiver, out var owned) && owned.Contains(member))
            || (string.Equals(receiver, Bytes, StringComparison.Ordinal)
                && BytesMembers.Of(member) is not null)
            || TemporalMembers.Of(receiver, member) is not null);

    public static IReadOnlyList<string> MembersOf(string receiver) =>
    [
        .. AdmittedIntrinsicsOf(receiver)
            .Concat(TemporalMembers.All
                .Where(m => string.Equals(m.Receiver, receiver, StringComparison.Ordinal))
                .Select(m => m.Name))
            .Distinct(StringComparer.Ordinal)
            .OrderBy(name => name, StringComparer.Ordinal),
    ];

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

    public static IReadOnlyList<string> CarriersOf(string member) =>
        IntrinsicMemberCalls.UniversalProjection(member)
            ? [UniversalCarrier]
            : [.. Kinds.Where(kind => Carries(kind, member))
                .OrderBy(kind => kind, StringComparer.Ordinal)];

    public const string UniversalCarrier = "Any value";

    public static IReadOnlyList<string> Kinds { get; } =
    [
        .. OwnedByReceiver.Keys
            .Concat([Bytes])
            .Concat(TemporalMembers.ReceiverTypes)
            .Distinct(StringComparer.Ordinal)
            .OrderBy(kind => kind, StringComparer.Ordinal),
    ];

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

    public static IReadOnlyCollection<string> AdmittedMembers { get; } =
    [
        .. Kinds.SelectMany(AdmittedIntrinsicsOf)
            .Concat(IntrinsicMemberCalls.UniversalProjectionNames)
            .Distinct(StringComparer.Ordinal)
            .OrderBy(name => name, StringComparer.Ordinal),
    ];

    internal readonly record struct Refusal(string Member, string Receiver, string Declared);

    internal static IReadOnlyDictionary<BytesMembers.Site, Refusal> Collect(
        ParsedModule module, ModuleAnalysis analysis)
    {
        var sites = new Dictionary<BytesMembers.Site, Refusal>();
        var callTargets = new HashSet<BytesMembers.Site>();
        foreach (var root in ExpressionRootEnumerator.EnumerateFor(module, analysis))
        {
            foreach (var site in HirReader.After.Collect(root, analysis, IsCandidate))
            {
                if (site.Node is CallExpressionSyntax { Target: (MemberAccessExpressionSyntax or QualifiedNameExpressionSyntax) and var callTarget })
                    callTargets.Add(new BytesMembers.Site(callTarget.Location, callTarget.End));
                Record(site.Node, site.Scope, site.Types, site.BoundTypes, analysis, sites);
            }
        }
        foreach (var target in callTargets) sites.Remove(target);
        return sites;
    }

    private static bool IsCandidate(SyntaxView node) =>
        node is MemberAccessExpressionSyntax
            or QualifiedNameExpressionSyntax { Parts.Count: >= 2 }
            or CallExpressionSyntax { Target: MemberAccessExpressionSyntax or QualifiedNameExpressionSyntax { Parts.Count: >= 2 } };

    internal static bool WouldRefuse(
        SyntaxView node,
        IReadOnlyDictionary<string, string> scope,
        IReadOnlyDictionary<string, WrittenType> types,
        IReadOnlyDictionary<string, BoundType>? boundTypes,
        ModuleAnalysis analysis)
    {
        if (!IsCandidate(node)) return false;
        var sites = new Dictionary<BytesMembers.Site, Refusal>();
        Record(node, scope, types, boundTypes, analysis, sites);
        return sites.Count > 0;
    }

    private static void Record(
        SyntaxView node,
        IReadOnlyDictionary<string, string> scope,
        IReadOnlyDictionary<string, WrittenType> types,
        IReadOnlyDictionary<string, BoundType>? boundTypes,
        ModuleAnalysis analysis,
        Dictionary<BytesMembers.Site, Refusal> sites)
    {
        var called = node is CallExpressionSyntax;
        var target = node is CallExpressionSyntax call ? call.Target : node;
        if (target is null) return;
        if (target is QualifiedNameExpressionSyntax { Parts.Count: > 2 } longer)
        {
            var members = PathMembers(longer).ToList();
            var parenless = called ? members.Count - 1 : members.Count;
            for (var i = 0; i < parenless; i++)
            {
                RecordMember(node, members[i], called: false, scope, types, boundTypes, analysis, sites);
                if (sites.ContainsKey(new BytesMembers.Site(node.Location, node.End))) return;
            }
            if (!called) return;
        }
        var spelled = BytesMembers.AsMemberPath(target, scope)
            ?? (target is QualifiedNameExpressionSyntax { Parts.Count: > 2 } path ? PathMembers(path).LastOrDefault() : null);
        var receiver = DottedReceiverOf(target, analysis);
        // A constant is no name of the scope, and the typing reads its value as the receiver.
        if (spelled is null && receiver is not null && target is QualifiedNameExpressionSyntax { Parts.Count: 2 } constant)
            spelled = BytesMembers.Segment(constant, 1);
        if (spelled is null) return;
        RecordMember(node, spelled, called, scope, types, boundTypes, analysis, sites, receiver);
    }

    /// <summary>The value the receiver of the dotted name <paramref name="target"/> holds as the typing reads it, such
    /// as the <c>String</c> an option holds where a presence test guards <c>N.Length</c>; null for another target.</summary>
    internal static BoundType? DottedReceiverOf(SyntaxView target, ModuleAnalysis analysis) =>
        target is QualifiedNameExpressionSyntax dotted && !analysis.IsTyping
        && analysis.Facts.SymbolOf(dotted) is Symbol.Member { Owner: { } read }
            ? read
            : null;

    private static IEnumerable<MemberAccessExpressionSyntax> PathMembers(QualifiedNameExpressionSyntax path)
    {
        var builtIn = SymbolTable.IsBuiltInTypeName(path.Parts[0]);
        var rendered = false;
        for (var i = 2; i < path.Parts.Count; i++)
        {
            rendered |= IntrinsicMemberCalls.UniversalProjection(path.Parts[i - 1]);
            if (builtIn && !rendered) continue;
            yield return BytesMembers.Segment(path, i);
        }
    }

    private static void RecordMember(
        SyntaxView node,
        MemberAccessExpressionSyntax spelled,
        bool called,
        IReadOnlyDictionary<string, string> scope,
        IReadOnlyDictionary<string, WrittenType> types,
        IReadOnlyDictionary<string, BoundType>? boundTypes,
        ModuleAnalysis analysis,
        Dictionary<BytesMembers.Site, Refusal> sites,
        BoundType? owner = null)
    {
        if (spelled.MemberName is not { } memberName || spelled.Object is not { } obj) return;
        if (!IntrinsicMemberCalls.IsReserved(memberName)) return;
        if (IntrinsicMemberCalls.UniversalProjection(memberName)) return;
        if (called && TemporalMembers.CallNames.Contains(memberName)) return;

        if (obj is QualifiedNameExpressionSyntax { Parts.Count: >= 1 } path
            && !scope.ContainsKey(path.Parts[0])
            && SymbolTable.IsBuiltInTypeName(path.Parts[0])
            && !path.Parts.Skip(1).Any(IntrinsicMemberCalls.UniversalProjection))
        {
            return;
        }

        if (ReceiverKind(obj, scope, types, boundTypes, analysis, owner) is not { } receiver) return;
        if (Carries(receiver.Kind, memberName)) return;

        sites[new BytesMembers.Site(node.Location, node.End)] =
            new Refusal(memberName, receiver.Kind, receiver.Declared);
    }

    internal readonly record struct Receiver(string Kind, string Declared);

    private static Receiver? ReceiverKind(
        SyntaxView receiver,
        IReadOnlyDictionary<string, string> scope,
        IReadOnlyDictionary<string, WrittenType> types,
        IReadOnlyDictionary<string, BoundType>? boundTypes,
        ModuleAnalysis analysis,
        BoundType? owner = null)
    {
        var bound = owner ?? HirReader.After.Read(receiver, scope, types, boundTypes, analysis);
        if (bound is not null
            && HirReader.ScopeName(bound).Length == 0
            && bound.Identity is BoundTypeIdentity.BuiltIn { Name: var unnamed }
            && Judged.Contains(unnamed))
        {
            return new Receiver(unnamed, MapEntry.SpellAggregate(bound));
        }
        var declared = (owner is null ? HirReader.After.TypeNameOf(receiver, scope, analysis) : null)
            ?? (bound is null ? null : HirReader.NameHere(bound, receiver, analysis));
        if (declared is null) return null;
        var name = BaseName(declared, analysis);
        return name is not null
               && Judged.Contains(name)
               && !analysis.RebindsBuiltInName(name)
            ? new Receiver(name, Bare(declared))
            : null;
    }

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
