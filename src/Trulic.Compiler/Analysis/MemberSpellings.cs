using System;
using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;
using Trulic.Compiler.Syntax.Views;

namespace Trulic.Compiler.Analysis;

public static class MemberSpellings
{
    private static readonly Dictionary<string, string> Renamed = new(StringComparer.Ordinal)
    {
        ["length"] = "Length",
        ["text"] = "Text",
        ["firstOrNone"] = "FirstOrNone",
        ["lastOrNone"] = "LastOrNone",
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

    internal static string? CollectionReplacement(string name) => name switch
    {
        "Head" or "head" => "FirstOrNone",
        "Last" or "last" => "LastOrNone",
        "some" or "exists" => "any",
        "every" or "forall" => "all",
        _ => null,
    };

    internal static Diagnostic OldSpelling(string old, SourceLocation at)
    {
        var current = CollectionReplacement(old) ?? CurrentOf(old);
        var form = current is "any" or "all" ? "a call with a predicate" : "a value written without parentheses";
        return new Diagnostic(DiagnosticCodes.MemberSpelling,
            $"`{old}` is now spelled `{current}`, {form}. "
            + "`trulic compile fix` renames it.",
            DiagnosticSeverity.Error,
            at)
        {
            Length = old.Length,
            Found = old,
        };
    }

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

    internal static bool ReadsAfterASpellingReport(SyntaxView node, Func<QualifiedNameExpressionSyntax, bool> readsAValue)
    {
        for (SyntaxView? current = node; current is not null;)
        {
            switch (current)
            {
                case MemberAccessExpressionSyntax member:
                    current = member.Object;
                    break;
                case CallExpressionSyntax { Target: MemberAccessExpressionSyntax target }:
                    if (target.MemberName is { } memberName && Reported(memberName)) return true;
                    current = target.Object;
                    break;
                case CallExpressionSyntax { Target: QualifiedNameExpressionSyntax { Parts.Count: >= 2 } path }:
                    return (Reported(path.Parts[^1]) && readsAValue(path)) || path.Parts.Take(path.Parts.Count - 1).Skip(1).Any(part => CurrentOf(part) is not null);
                case QualifiedNameExpressionSyntax path:
                    return path.Parts.Take(path.Parts.Count - 1).Skip(1).Any(part => CurrentOf(part) is not null);
                default:
                    return false;
            }
        }
        return false;

        static bool Reported(string member) =>
            CurrentOf(member) is not null
            || IntrinsicMemberCalls.ZeroArgument(member)
            || TemporalMembers.All.Any(row => row.Arity == 0 && row.Rejects is null && row.Name == member);
    }

    internal static SourceLocation NameLocation(MemberAccessExpressionSyntax member) =>
        member.MemberSpan is { } span ? span.Start
        : member.MemberName is { Length: > 0 } name && member.End.Column > name.Length
            ? new SourceLocation(member.End.Line, member.End.Column - name.Length)
            : member.Location;

    internal static SourceLocation NameLocation(QualifiedNameExpressionSyntax path, int index) =>
        path.PartSpans is { } spans && index < spans.Count
            ? spans[index].Start
            : new(path.Location.Line,
                path.Location.Column + path.Parts.Take(index).Sum(part => part.Length + 1));
}
