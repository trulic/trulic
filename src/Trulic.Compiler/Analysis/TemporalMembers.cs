using System;
using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Hir;
using Trulic.Compiler.Syntax;
using Trulic.Compiler.Syntax.Views;
using ModuleDecl = Trulic.Compiler.Ast.ModuleDecl;

namespace Trulic.Compiler.Analysis;

public static class TemporalMembers
{
    public readonly record struct Member(
        string Receiver, string Name, string Result, int Arity, string Shape,
        string? Argument = null, string? Rejects = null);

    private static readonly Member[] Table =
    [
        // The one projection that takes a zone.
        new("Instant", "in", "LocalDateTime", 1, "{1}.Project({0})", "Zone"),

        // A Date is a calendar label already, so none of these takes a zone.
        new("Date", "Year", "Integer", 0, "(long)({0}).Year"),
        new("Date", "Month", "Integer", 0, "(long)({0}).Month"),
        new("Date", "Day", "Integer", 0, "(long)({0}).Day"),
        new("Date", "DayOfYear", "Integer", 0, "(long)({0}).DayOfYear"),
        new("Date", "DayOfWeek", "DayOfWeek", 0,
            Naming.EmittedTypeNames.TrulicCivil + ".DayOfWeekOf((int)({0}).DayOfWeek)"),
        new("Date", "StartOfMonth", "Date", 0,
            $"({{0}} switch {{{{ {Naming.EmittedFrameworkTypeNames.DateOnly} __d => new {Naming.EmittedFrameworkTypeNames.DateOnly}(__d.Year, __d.Month, 1) }}}})"),
        new("Date", "EndOfMonth", "Date", 0,
            $"({{0}} switch {{{{ {Naming.EmittedFrameworkTypeNames.DateOnly} __d => new {Naming.EmittedFrameworkTypeNames.DateOnly}("
            + $"__d.Year, __d.Month, {Naming.EmittedFrameworkTypeNames.DateTime}.DaysInMonth(__d.Year, __d.Month)) }}}})"),
        new("Date", "DaysInMonth", "Integer", 0,
            $"({{0}} switch {{{{ {Naming.EmittedFrameworkTypeNames.DateOnly} __d => (long){Naming.EmittedFrameworkTypeNames.DateTime}.DaysInMonth(__d.Year, __d.Month) }}}})"),
        new("Date", "daysUntil", "Integer", 1,
            "((long)({1}).DayNumber - (long)({0}).DayNumber)", "Date"),

        new("Date", "plus", "Date", 1,
            Naming.EmittedTypeNames.TrulicCalendar + $".Plus(({{0}}).ToDateTime({Naming.EmittedFrameworkTypeNames.TimeOnly}.MinValue), {{1}})"
            + $".Map<{Naming.EmittedFrameworkTypeNames.DateOnly}>({Naming.EmittedFrameworkTypeNames.DateOnly}.FromDateTime)",
            "CalendarDuration", "CalendarShiftFault"),
        new("Date", "plusClamping", "Date", 1,
            Naming.EmittedFrameworkTypeNames.DateOnly + ".FromDateTime("
            + Naming.EmittedTypeNames.TrulicCalendar + $".Clamp(({{0}}).ToDateTime({Naming.EmittedFrameworkTypeNames.TimeOnly}.MinValue), {{1}}))",
            "CalendarDuration"),
        new("Date", "calendarDurationUntil", "CalendarDuration", 1,
            Naming.EmittedTypeNames.TrulicCalendar + ".Between("
            + $"({{0}}).ToDateTime({Naming.EmittedFrameworkTypeNames.TimeOnly}.MinValue), ({{1}}).ToDateTime({Naming.EmittedFrameworkTypeNames.TimeOnly}.MinValue))",
            "Date"),

        new("Time", "Hour", "Integer", 0, "(long)({0}).Hour"),
        new("Time", "Minute", "Integer", 0, "(long)({0}).Minute"),
        new("Time", "Second", "Integer", 0, "(long)({0}).Second"),

        new("LocalDateTime", "Date", "Date", 0, Naming.EmittedFrameworkTypeNames.DateOnly + ".FromDateTime({0})"),
        new("LocalDateTime", "Time", "Time", 0, Naming.EmittedFrameworkTypeNames.TimeOnly + ".FromDateTime({0})"),
        new("LocalDateTime", "StartOfDay", "LocalDateTime", 0, "({0}).Date"),

        new("LocalDateTime", "at", "Instant", 1, "{1}.At({0})", "Zone", "DaylightSavingFault"),
        // The two TOTAL alternatives, for an author who states a policy.
        new("LocalDateTime", "atEarlier", "Instant", 1, "{1}.AtEarlier({0})", "Zone"),
        new("LocalDateTime", "atLater", "Instant", 1, "{1}.AtLater({0})", "Zone"),

        new("LocalDateTime", "plus", "LocalDateTime", 1,
            Naming.EmittedTypeNames.TrulicCalendar + ".Plus({0}, {1})", "CalendarDuration", "CalendarShiftFault"),
        new("LocalDateTime", "plusClamping", "LocalDateTime", 1,
            Naming.EmittedTypeNames.TrulicCalendar + ".Clamp({0}, {1})", "CalendarDuration"),
        new("LocalDateTime", "calendarDurationUntil", "CalendarDuration", 1,
            Naming.EmittedTypeNames.TrulicCalendar + ".Between({0}, {1})", "LocalDateTime"),
    ];

    private static readonly Dictionary<(string Receiver, string Name), Member> ByKey =
        Table.ToDictionary(m => (m.Receiver, m.Name));

    public static IReadOnlyList<Member> All { get; } = Table;

    public static IReadOnlyCollection<string> CallNames { get; } =
        new HashSet<string>(
            Table.Where(m => m.Arity > 0).Select(m => m.Name), System.StringComparer.Ordinal);

    public static int? ArityOf(string name)
    {
        var arities = Table.Where(m => m.Name == name).Select(m => m.Arity).Distinct().ToList();
        return arities.Count == 1 ? arities[0] : null;
    }

    public static string? ArgumentOf(string name)
    {
        var types = Table.Where(m => m.Name == name && m.Argument is not null)
            .Select(m => m.Argument!).Distinct().ToList();
        return types.Count == 1 ? types[0] : null;
    }

    public static string Spelling(Member member) =>
        member.Arity == 0 ? $".{member.Name}" : $".{member.Name}({member.Argument})";

    public static IReadOnlyList<string> TotalSiblingsOf(Member member) =>
        Table.Where(m =>
                m.Rejects is null
                && m.Receiver == member.Receiver
                && m.Result == member.Result
                && m.Argument == member.Argument
                && m.Name != member.Name)
            .Select(Spelling)
            .ToList();

    public static IReadOnlyList<string> ReceiversCarrying(string name) =>
        Table.Where(m => m.Name == name).Select(m => m.Receiver).Distinct().ToList();

    public static IReadOnlyList<string> RejectionKindsOf(string? receiverBase, string? name) =>
        Of(receiverBase, name)?.Rejects is { } union
            ? VariantDomains.BuiltInErrorVariantNames(union)
            : [];

    public static IReadOnlyCollection<string> ReceiverTypes { get; } =
        new HashSet<string>(Table.Select(m => m.Receiver), System.StringComparer.Ordinal);

    public static Member? Of(string? receiverBase, string? name) =>
        receiverBase is not null && name is not null
        && ByKey.TryGetValue((receiverBase, name), out var member)
            ? member
            : null;

    public readonly record struct Site(SourceLocation Start, SourceLocation? End, int Segment);

    internal static IReadOnlyDictionary<Site, Member> Collect(
        ModuleDecl module, ModuleAnalysis analysis)
    {
        var shapes = new Dictionary<Site, Member>();
        foreach (var root in ExpressionRootEnumerator.Enumerate(module, analysis.BuiltOver))
            Record(root, analysis, shapes);
        return shapes;
    }

    internal static IReadOnlyDictionary<Site, Member> Collect(
        ExpressionRoot root, ModuleAnalysis analysis)
    {
        var shapes = new Dictionary<Site, Member>();
        Record(root, analysis, shapes);
        return shapes;
    }

    private static void Record(
        ExpressionRoot root,
        ModuleAnalysis analysis,
        Dictionary<Site, Member> shapes)
    {
        foreach (var site in HirReader.After.Collect(root, analysis, IsCandidate))
            Record(site, analysis, shapes);
    }

    private static bool IsCandidate(SyntaxView node) =>
        node is MemberAccessExpressionSyntax or QualifiedNameExpressionSyntax
            or CallExpressionSyntax { Target: MemberAccessExpressionSyntax or QualifiedNameExpressionSyntax { Parts.Count: >= 2 } };

    internal static MemberAccessExpressionSyntax? CalledMember(
        CallExpressionSyntax call, IReadOnlyDictionary<string, string> scope, ModuleAnalysis analysis) =>
        call.Target switch
        {
            MemberAccessExpressionSyntax member => member,
            QualifiedNameExpressionSyntax { Parts.Count: >= 2 } path => HirReader.After.ResolveMemberPath(
                path, scope,
                scope is TypedScope typed ? typed.Types : new Dictionary<string, WrittenType>(StringComparer.Ordinal),
                (scope as TypedScope)?.BoundTypes,
                analysis),
            _ => null,
        };

    private static void Record(
        BoundSite site,
        ModuleAnalysis analysis,
        Dictionary<Site, Member> shapes)
    {
        var scope = site.Scope;
        switch (site.Node)
        {
            case CallExpressionSyntax call when CalledMember(call, scope, analysis) is { Object: { } obj, MemberName: { } memberName }:
            {
                var receiver = HirReader.After.BaseTypeOf(obj, scope, analysis);
                if (Of(receiver, memberName) is not { } member) return;
                if (member.Arity != call.Arguments.Count) return;
                if (Declares(receiver, memberName, analysis)) return;
                shapes[new Site(call.Location, call.End, 0)] = member;
                return;
            }
            case MemberAccessExpressionSyntax { Object: { } obj, MemberName: { } memberName } access:
            {
                var receiver = HirReader.After.BaseTypeOf(obj, scope, analysis);
                if (Of(receiver, memberName) is not { Arity: 0 } member) return;
                if (Declares(receiver, memberName, analysis)) return;
                shapes[new Site(access.Location, access.End, 0)] = member;
                return;
            }
            case QualifiedNameExpressionSyntax path when path.Parts.Count >= 2:
            {
                for (var i = 1; i < path.Parts.Count; i++)
                {
                    var receiver = BytesMembers.Prefix(path, i);
                    var type = HirReader.After.Read(
                        receiver, site.Scope, site.Types, site.BoundTypes, analysis, site.Binders);
                    if (type is null) continue;
                    var resolved = analysis.ResolveBaseType(type);
                    if (resolved?.Base.Identity is BoundTypeIdentity.BuiltIn { Name: var kind }
                        && Of(kind, path.Parts[i]) is { Arity: 0 } member)
                        shapes[new Site(path.Location, path.End, i)] = member;
                }
                return;
            }
        }
    }

    private static bool Declares(string? receiver, string member, ModuleAnalysis analysis) =>
        receiver is not null && analysis.MemberDeclaredTypeName(receiver, member) is not null;
}
