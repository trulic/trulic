using System;
using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;

namespace Trulic.Compiler.Analysis;

/// <summary>
/// How a built-in member is spelled (#1249). A member that takes no argument
/// is a VALUE, spelled PascalCase and written without parentheses, as a field
/// is: <c>s.Length</c>, <c>xs.Head</c>, <c>m.Keys</c>, <c>d.StartOfMonth</c>.
/// So <c>s.Length</c> and the field pattern <c>String { Length: 0 }</c> are
/// one spelling. A member that takes an argument is a call and stays
/// camelCase: <c>xs.map(f)</c>, <c>d.daysUntil(e)</c>.
/// <para>
/// The single owner of the migration: the old spelling of each renamed
/// member, and the one diagnostic (<see cref="DiagnosticCodes.MemberSpelling"/>)
/// that reports an old spelling or a value member written as a call. The
/// rules that refuse an unknown member ask here first, so a mistake earns one
/// report, and <see cref="MemberSpellingRewriter"/> fixes exactly what it
/// reports.
/// </para>
/// </summary>
public static class MemberSpellings
{
    private static readonly Dictionary<string, string> Renamed = new(StringComparer.Ordinal)
    {
        ["length"] = "Length",
        ["text"] = "Text",
        ["head"] = "Head",
        ["firstOrNone"] = "FirstOrNone",
        ["last"] = "Last",
        ["keys"] = "Keys",
        ["values"] = "Values",
        ["reverse"] = "Reverse",
        ["distinct"] = "Distinct",
        ["flatten"] = "Flatten",
        ["startOfMonth"] = "StartOfMonth",
        ["endOfMonth"] = "EndOfMonth",
        ["daysInMonth"] = "DaysInMonth",
        ["startOfDay"] = "StartOfDay",
    };

    /// <summary>Every renamed member, old spelling to new, so a test crosses
    /// each one rather than trusting the table.</summary>
    public static IReadOnlyDictionary<string, string> All => Renamed;

    /// <summary>The spelling <paramref name="old"/> was renamed to, or null
    /// when it names no renamed member.</summary>
    public static string? CurrentOf(string? old) =>
        old is not null && Renamed.TryGetValue(old, out var current) ? current : null;

    /// <summary>The report of an old spelling at <paramref name="at"/>, the
    /// first character of the member's name where the syntax tree knows it.
    /// <see cref="Diagnostic.Found"/> carries the name, so a fix finds it
    /// after a parenthesised or a multi-line receiver too.</summary>
    internal static Diagnostic OldSpelling(string old, SourceLocation at) =>
        new Diagnostic(DiagnosticCodes.MemberSpelling,
            $"`{old}` is now spelled `{CurrentOf(old)}`, a value written without parentheses. "
            + "`trulic compile fix` renames it.",
            DiagnosticSeverity.Error,
            at)
        {
            Length = old.Length,
            Found = old,
        };

    /// <summary>The report of a value member written as a call at
    /// <paramref name="at"/>, as <see cref="OldSpelling"/> places it. When a
    /// function of the same name is visible the author may have meant it, and
    /// dropping the parentheses would read the built-in member instead, so
    /// the report names the call that reaches the function and carries no
    /// fix. A call that passes an argument carries none either: what the
    /// argument was for is the author's to say.</summary>
    internal static Diagnostic CallSpelling(
        string member, SourceLocation at, bool function = false, bool arguments = false)
    {
        var fixable = !function && !arguments;
        return new Diagnostic(DiagnosticCodes.MemberSpelling,
            $"`{member}` is a value, not a call: write `.{member}` without parentheses. "
            + (function
                ? $"A function `{member}` is called with its receiver as the first argument: `{member}(x)`."
                : arguments
                    ? "It takes no argument."
                    : "`trulic compile fix` drops them."),
            DiagnosticSeverity.Error,
            at)
        {
            Length = member.Length,
            Found = fixable ? member : null,
        };
    }

    /// <summary>Whether <paramref name="node"/> reads a member off a
    /// receiver the spelling rule reports: a call of a value member
    /// (<c>xs.Last(1)</c>) or an old spelling (<c>xs.head()</c>). What follows
    /// such a receiver is no second mistake. A dotted call reads a member
    /// only where <paramref name="readsAValue"/> says it does: an imported
    /// function or a case named like a value member is not reported, so what
    /// follows it keeps its own report.</summary>
    internal static bool ReadsAfterASpellingReport(AstNode node, Func<QualifiedIdentifierExpr, bool> readsAValue)
    {
        for (var current = node; ;)
        {
            switch (current)
            {
                case MemberAccessExpr member:
                    current = member.Object;
                    break;
                case CallExpr { Target: MemberAccessExpr target }:
                    if (Reported(target.MemberName)) return true;
                    current = target.Object;
                    break;
                case CallExpr { Target: QualifiedIdentifierExpr { Parts.Count: >= 2 } path }:
                    return (Reported(path.Parts[^1]) && readsAValue(path)) || path.Parts.Take(path.Parts.Count - 1).Skip(1).Any(part => CurrentOf(part) is not null);
                case QualifiedIdentifierExpr path:
                    return path.Parts.Take(path.Parts.Count - 1).Skip(1).Any(part => CurrentOf(part) is not null);
                default:
                    return false;
            }
        }

        static bool Reported(string member) =>
            CurrentOf(member) is not null
            || IntrinsicMemberCalls.ZeroArgument(member)
            || TemporalMembers.All.Any(row => row.Arity == 0 && row.Rejects is null && row.Name == member);
    }

    /// <summary>Where the name of a member access starts: the access ends
    /// with the name, one token, so the name starts its length before that
    /// end. Read from the end, not the receiver, because a receiver in
    /// parentheses ends before its <c>)</c> and a name may sit on a later
    /// line than its receiver.</summary>
    internal static SourceLocation NameLocation(MemberAccessExpr member) =>
        member.MemberSpan is { } span ? span.Start
        : member.End is { } end && end.Column > member.MemberName.Length
            ? new SourceLocation(end.Line, end.Column - member.MemberName.Length)
            : member.Location;

    /// <summary>Where segment <paramref name="index"/> of a dotted name
    /// starts.</summary>
    internal static SourceLocation NameLocation(QualifiedIdentifierExpr path, int index) =>
        path.PartSpans is { } spans && index < spans.Count
            ? spans[index].Start
            : new(path.Location.Line,
                path.Location.Column + path.Parts.Take(index).Sum(part => part.Length + 1));
}
