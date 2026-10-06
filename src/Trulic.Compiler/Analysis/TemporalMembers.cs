using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Ast;

namespace Trulic.Compiler.Analysis;

/// <summary>
/// The members a time value carries, and the C# each one lowers to (#795,
/// ADR-0029). The single owner of that table.
/// <para>
/// One projection carries the zone. <c>Instant.in(Zone)</c> gives a
/// <c>DateTime</c>, and it is total. Every component then hangs off the
/// ZONELESS types, because a <c>Date</c> and a <c>Time</c> carry no zone and
/// need none. So a rule names its zone one time, not one time for each
/// component.
/// </para>
/// <para>
/// Two consumers read this one table. <see cref="ExpressionTypes"/> types a
/// member from it, and <c>ExpressionEmitter</c> lowers one from it. The type a
/// consumer reads and the C# an author gets can never disagree, and
/// <c>TemporalMemberTableTests</c> runs the emitter over every row rather than
/// restating it.
/// </para>
/// <para>
/// A declaration retained after TRULIC2003 still owns downstream analysis. A
/// rejected <c>shape Date</c> can therefore carry its own <c>Year</c>, so the
/// declaration index is asked first.
/// </para>
/// <para>
/// Three members REJECT, and each one has a total sibling beside it.
/// <c>DateTime.at(Zone)</c> converts a civil label upward to the timeline, and
/// a label inside a daylight-saving gap or overlap names no single instant
/// (#797). <c>.plus(CalendarDuration)</c> shifts a calendar label on either
/// zoneless receiver, and a month shorter than the day the label names has no
/// such date (#798). A
/// <see cref="Member.Rejects"/> names the channel, and the consumers of that
/// fact — the rejection call graph, the contract obligations, and the
/// emitter's propagation — all read it here rather than each knowing which
/// member it is.
/// </para>
/// </summary>
public static class TemporalMembers
{
    /// <summary>
    /// One member: the receiver it hangs off, its name, the type it denotes,
    /// how many arguments it takes, and the C# shape it lowers to.
    /// <para>
    /// <c>{0}</c> is the receiver and <c>{1}</c> is the one argument. A brace
    /// the C# needs is doubled, because the shape is a format string. A shape
    /// that needs its receiver two times binds it with a <c>switch</c> pattern
    /// rather than writing it two times: the receiver may be a call, and a
    /// <c>contextual</c> call that <c>emit</c>s must run one time.
    /// </para>
    /// <para>
    /// <paramref name="Rejects"/> names the error union a rejecting member's
    /// shape produces. The shape then lowers to a
    /// <c>Result&lt;T, Rejects&gt;</c>, and <paramref name="Result"/> stays the
    /// SUCCESS type — the same reading a call to a rejecting function gets, so
    /// a binding takes the unwrapped value either way. <c>null</c> means the
    /// member is total.
    /// </para>
    /// </summary>
    public readonly record struct Member(
        string Receiver, string Name, string Result, int Arity, string Shape,
        string? Argument = null, string? Rejects = null);

    private static readonly Member[] Table =
    [
        // The one projection that takes a zone.
        new("Instant", "in", "DateTime", 1, "{1}.Project({0})", "Zone"),

        // A Date is a calendar label already, so none of these takes a zone.
        new("Date", "Year", "Integer", 0, "(long)({0}).Year"),
        new("Date", "Month", "Integer", 0, "(long)({0}).Month"),
        new("Date", "Day", "Integer", 0, "(long)({0}).Day"),
        new("Date", "DayOfYear", "Integer", 0, "(long)({0}).DayOfYear"),
        new("Date", "DayOfWeek", "DayOfWeek", 0,
            CodeGen.EmittedTypeNames.TrulicCivil + ".DayOfWeekOf((int)({0}).DayOfWeek)"),
        new("Date", "startOfMonth", "Date", 0,
            $"({{0}} switch {{{{ var d => new {CodeGen.EmittedFrameworkTypeNames.DateOnly}(d.Year, d.Month, 1) }}}})"),
        // #783 measured `nextMonth.AddMonths(1).AddDays(-1)` as the workaround
        // adopters write. Neither of the next two needs a `CalendarDuration`.
        new("Date", "endOfMonth", "Date", 0,
            $"({{0}} switch {{{{ var d => new {CodeGen.EmittedFrameworkTypeNames.DateOnly}("
            + $"d.Year, d.Month, {CodeGen.EmittedFrameworkTypeNames.DateTime}.DaysInMonth(d.Year, d.Month)) }}}})"),
        new("Date", "daysInMonth", "Integer", 0,
            $"({{0}} switch {{{{ var d => (long){CodeGen.EmittedFrameworkTypeNames.DateTime}.DaysInMonth(d.Year, d.Month) }}}})"),
        // Total and exact. A day number runs from year 1 to year 9999. So the
        // difference of two of them cannot overflow, and the proof tier
        // discharges it (#796).
        new("Date", "daysUntil", "Integer", 1,
            "((long)({1}).DayNumber - (long)({0}).DayNumber)", "Date"),

        // Shifting a calendar label by months and days (#798). The month shift
        // is the one that can name no date, so it is the one that splits: the
        // first member REJECTS and the second clamps. `TrulicCalendar` owns
        // the policy and the order the two counts apply in; the runtime cannot
        // name a `DateOnly` (netstandard2.0), so a `Date` converts at the call.
        new("Date", "plus", "Date", 1,
            CodeGen.EmittedTypeNames.TrulicCalendar + $".Plus(({{0}}).ToDateTime({CodeGen.EmittedFrameworkTypeNames.TimeOnly}.MinValue), {{1}})"
            + $".Map({CodeGen.EmittedFrameworkTypeNames.DateOnly}.FromDateTime)",
            "CalendarDuration", "CalendarShiftFault"),
        new("Date", "plusClamping", "Date", 1,
            CodeGen.EmittedFrameworkTypeNames.DateOnly + ".FromDateTime("
            + CodeGen.EmittedTypeNames.TrulicCalendar + $".Clamp(({{0}}).ToDateTime({CodeGen.EmittedFrameworkTypeNames.TimeOnly}.MinValue), {{1}}))",
            "CalendarDuration"),
        new("Date", "calendarDurationUntil", "CalendarDuration", 1,
            CodeGen.EmittedTypeNames.TrulicCalendar + ".Between("
            + $"({{0}}).ToDateTime({CodeGen.EmittedFrameworkTypeNames.TimeOnly}.MinValue), ({{1}}).ToDateTime({CodeGen.EmittedFrameworkTypeNames.TimeOnly}.MinValue))",
            "Date"),

        new("Time", "Hour", "Integer", 0, "(long)({0}).Hour"),
        new("Time", "Minute", "Integer", 0, "(long)({0}).Minute"),
        new("Time", "Second", "Integer", 0, "(long)({0}).Second"),

        new("DateTime", "Date", "Date", 0, CodeGen.EmittedFrameworkTypeNames.DateOnly + ".FromDateTime({0})"),
        new("DateTime", "Time", "Time", 0, CodeGen.EmittedFrameworkTypeNames.TimeOnly + ".FromDateTime({0})"),
        new("DateTime", "startOfDay", "DateTime", 0, "({0}).Date"),

        // The conversion UP, and the one member that rejects (#797). A label
        // and a zone do not always name one instant, and neither answer the
        // host gives — a throw for the gap, standard time for the overlap — is
        // one the caller stated.
        new("DateTime", "at", "Instant", 1, "{1}.At({0})", "Zone", "DaylightSavingFault"),
        // The two TOTAL alternatives, for an author who states a policy.
        new("DateTime", "atEarlier", "Instant", 1, "{1}.AtEarlier({0})", "Zone"),
        new("DateTime", "atLater", "Instant", 1, "{1}.AtLater({0})", "Zone"),

        // The same calendar shift on the compound label (#798). A span carries
        // no time of day, so the time rides along untouched and the two
        // receivers share one policy.
        new("DateTime", "plus", "DateTime", 1,
            CodeGen.EmittedTypeNames.TrulicCalendar + ".Plus({0}, {1})", "CalendarDuration", "CalendarShiftFault"),
        new("DateTime", "plusClamping", "DateTime", 1,
            CodeGen.EmittedTypeNames.TrulicCalendar + ".Clamp({0}, {1})", "CalendarDuration"),
        new("DateTime", "calendarDurationUntil", "CalendarDuration", 1,
            CodeGen.EmittedTypeNames.TrulicCalendar + ".Between({0}, {1})", "DateTime"),
    ];

    private static readonly Dictionary<(string Receiver, string Name), Member> ByKey =
        Table.ToDictionary(m => (m.Receiver, m.Name));

    /// <summary>Every row, so a gate crosses the table rather than a copy of
    /// it.</summary>
    public static IReadOnlyList<Member> All { get; } = Table;

    /// <summary>
    /// The member names spelled as a CALL. A consumer reserves them from the
    /// table instead of writing them down again. A zero-argument component is
    /// absent. It is an ordinary member access, and reserving it would take the
    /// name from a user function.
    /// </summary>
    public static IReadOnlyCollection<string> CallNames { get; } =
        new HashSet<string>(
            Table.Where(m => m.Arity > 0).Select(m => m.Name), System.StringComparer.Ordinal);

    /// <summary>
    /// The argument count a call-spelled member takes, whatever its receiver,
    /// or null when the table gives that name two counts. An argument count is
    /// then syntactic, so it is known where the receiver's type is not.
    /// </summary>
    public static int? ArityOf(string name)
    {
        var arities = Table.Where(m => m.Name == name).Select(m => m.Arity).Distinct().ToList();
        return arities.Count == 1 ? arities[0] : null;
    }

    /// <summary>The argument type a call-spelled member takes, or null when the
    /// table gives that name two argument types.</summary>
    public static string? ArgumentOf(string name)
    {
        var types = Table.Where(m => m.Name == name && m.Argument is not null)
            .Select(m => m.Argument!).Distinct().ToList();
        return types.Count == 1 ? types[0] : null;
    }

    /// <summary>
    /// How a member is WRITTEN, argument type and all — <c>.plus(CalendarDuration)</c>,
    /// <c>.at(Zone)</c>. Read off the row rather than composed at each site, so
    /// a diagnostic cannot invent a spelling: the argument's own name is a type
    /// the language has, and lower-casing it produced <c>calendarduration</c>,
    /// which it does not.
    /// </summary>
    public static string Spelling(Member member) =>
        member.Arity == 0 ? $".{member.Name}" : $".{member.Name}({member.Argument})";

    /// <summary>
    /// The TOTAL members an author reaches for instead of declaring the
    /// channel: same receiver, same argument, same result, no rejection. So
    /// <c>.plus(CalendarDuration)</c> offers <c>.plusClamping(CalendarDuration)</c>
    /// and <c>.at(Zone)</c> offers <c>.atEarlier(Zone)</c> and
    /// <c>.atLater(Zone)</c>.
    /// <para>
    /// DERIVED, so a total member added beside a rejecting one is offered with
    /// no edit at the diagnostic. A rejecting member with no such sibling
    /// yields an empty list and the diagnostic says nothing rather than naming
    /// a member that does not exist.
    /// </para>
    /// </summary>
    public static IReadOnlyList<string> TotalSiblingsOf(Member member) =>
        Table.Where(m =>
                m.Rejects is null
                && m.Receiver == member.Receiver
                && m.Result == member.Result
                && m.Argument == member.Argument
                && m.Name != member.Name)
            .Select(Spelling)
            .ToList();

    /// <summary>The receiver type names that carry <paramref name="name"/>, in
    /// declared order.</summary>
    public static IReadOnlyList<string> ReceiversCarrying(string name) =>
        Table.Where(m => m.Name == name).Select(m => m.Receiver).Distinct().ToList();

    /// <summary>
    /// The rejection kinds a member can produce — the variants of the union it
    /// rejects with, read from the runtime type that declares them. Empty for a
    /// total member.
    /// <para>
    /// This is what the contract obligations count. A kind a rule can produce
    /// and has no <c>verify</c> row for is an undemonstrated contract, and the
    /// kinds come from the DECLARATION rather than from a list beside it.
    /// </para>
    /// </summary>
    public static IReadOnlyList<string> RejectionKindsOf(string? receiverBase, string? name) =>
        Of(receiverBase, name)?.Rejects is { } union
            ? VariantDomains.BuiltInErrorVariantNames(union)
            : [];

    /// <summary>The receiver type names this table answers for.</summary>
    public static IReadOnlyCollection<string> ReceiverTypes { get; } =
        new HashSet<string>(Table.Select(m => m.Receiver), System.StringComparer.Ordinal);

    /// <summary>The member <paramref name="name"/> of a
    /// <paramref name="receiverBase"/>, or null when the type carries no such
    /// member.</summary>
    public static Member? Of(string? receiverBase, string? name) =>
        receiverBase is not null && name is not null
        && ByKey.TryGetValue((receiverBase, name), out var member)
            ? member
            : null;

    /// <summary>
    /// One member SITE in a module's text: which node, and — for a dotted name
    /// the parser folded into one node — which segment of it.
    /// <para>
    /// The start alone does not identify a node. A member access carries its
    /// RECEIVER's start, so every link of <c>at.in(z).Date</c> shares one
    /// start and they are told apart by where each ends.
    /// </para>
    /// </summary>
    public readonly record struct Site(SourceLocation Start, SourceLocation? End, int Segment);

    /// <summary>
    /// Every temporal member site in <paramref name="module"/>, with the C#
    /// shape it lowers to, over every expression
    /// <see cref="ExpressionRootEnumerator"/> enumerates — the executable roots
    /// PLUS the <c>verify</c> / <c>proof</c> / <c>conjecture</c> rows,
    /// <c>example</c> values and <c>@Tag(…)</c> arguments. The question is
    /// "what text will be lowered".
    /// </summary>
    internal static IReadOnlyDictionary<Site, Member> Collect(
        ModuleDecl module, ModuleAnalysis analysis)
    {
        var shapes = new Dictionary<Site, Member>();
        foreach (var root in ExpressionRootEnumerator.Enumerate(module))
        {
            foreach (var site in BoundSites.Collect(root, analysis, IsCandidate))
            {
                Record(site.Node, site.Scope, analysis, shapes);
            }
        }
        return shapes;
    }

    private static bool IsCandidate(AstNode node) =>
        node is MemberAccessExpr or QualifiedIdentifierExpr
            or CallExpr { Target: MemberAccessExpr or QualifiedIdentifierExpr { Parts.Count: >= 2 } };

    /// <summary>
    /// The member a call names on its receiver, in either spelling. A call
    /// written on a qualified path — <c>Holder.Sample.Day.plus(span)</c> — is
    /// the same member call over the path before its last segment; the binder
    /// types that path (#1036 U4).
    /// </summary>
    internal static MemberAccessExpr? CalledMember(
        CallExpr call, IReadOnlyDictionary<string, string> scope, ModuleAnalysis analysis) =>
        call.Target switch
        {
            MemberAccessExpr member => member,
            QualifiedIdentifierExpr { Parts.Count: >= 2 } path => ExpressionTypes.ResolveMemberPath(
                path, scope,
                scope is TypedScope typed ? typed.Types : new Dictionary<string, TypeRef>(StringComparer.Ordinal),
                analysis),
            _ => null,
        };

    private static void Record(
        AstNode node,
        IReadOnlyDictionary<string, string> scope,
        ModuleAnalysis analysis,
        Dictionary<Site, Member> shapes)
    {
        switch (node)
        {
            case CallExpr call when CalledMember(call, scope, analysis) is { } target:
            {
                var receiver = ExpressionTypes.BaseTypeOf(target.Object, scope, analysis);
                if (Of(receiver, target.MemberName) is not { } member) return;
                if (member.Arity != call.Arguments.Count) return;
                if (Declares(receiver, target.MemberName, analysis)) return;
                shapes[new Site(call.Location, call.End, 0)] = member;
                return;
            }
            case MemberAccessExpr access:
            {
                var receiver = ExpressionTypes.BaseTypeOf(access.Object, scope, analysis);
                if (Of(receiver, access.MemberName) is not { Arity: 0 } member) return;
                if (Declares(receiver, access.MemberName, analysis)) return;
                shapes[new Site(access.Location, access.End, 0)] = member;
                return;
            }
            case QualifiedIdentifierExpr path when path.Parts.Count >= 2:
            {
                // The head must be a VALUE. A dotted name is a member path
                // exactly when its head is one, and a head that names a module
                // or a union carries no receiver to project.
                if (!scope.TryGetValue(path.Parts[0], out var current)) return;
                for (var i = 1; i < path.Parts.Count; i++)
                {
                    // A DECLARED member wins, and the question is asked of the
                    // declaration index rather than of
                    // `ExpressionTypes.ResolveMember` — that one answers from
                    // this table too, so it can never report "nothing declares
                    // this" for a component and every segment would lower
                    // verbatim.
                    if (analysis.MemberDeclaredTypeName(current, path.Parts[i]) is null
                        && Of(analysis.ResolveBaseTypeName(current), path.Parts[i])
                            is { Arity: 0 } member)
                    {
                        shapes[new Site(path.Location, path.End, i)] = member;
                        current = member.Result;
                        continue;
                    }
                    // A head the scope records with no type name, a map's
                    // entry, is typed by its bound type (#1136).
                    var next = ExpressionTypes.ResolveMember(current, path.Parts[i], analysis)
                        ?? ExpressionTypes.TypeNameOf(
                            new QualifiedIdentifierExpr([.. path.Parts.Take(i + 1)], path.Location),
                            scope, analysis);
                    if (next is null) return;
                    current = next;
                }
                return;
            }
        }
    }

    /// <summary>Whether a DECLARATION owns this member, in which case the table
    /// declines and the declared field is read.</summary>
    private static bool Declares(string? receiver, string member, ModuleAnalysis analysis) =>
        receiver is not null && analysis.MemberDeclaredTypeName(receiver, member) is not null;
}
