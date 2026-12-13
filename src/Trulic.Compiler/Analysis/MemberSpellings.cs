using System;
using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Analysis;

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

    public static IReadOnlyDictionary<string, string> All => Renamed;

    public static string? CurrentOf(string? old) =>
        old is not null && Renamed.TryGetValue(old, out var current) ? current : null;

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

    internal static SourceLocation NameLocation(MemberAccessExpr member) =>
        member.MemberSpan is { } span ? span.Start
        : member.End is { } end && end.Column > member.MemberName.Length
            ? new SourceLocation(end.Line, end.Column - member.MemberName.Length)
            : member.Location;

    internal static SourceLocation NameLocation(QualifiedIdentifierExpr path, int index) =>
        path.PartSpans is { } spans && index < spans.Count
            ? spans[index].Start
            : new(path.Location.Line,
                path.Location.Column + path.Parts.Take(index).Sum(part => part.Length + 1));
}
