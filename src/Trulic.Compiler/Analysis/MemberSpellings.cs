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
        new(DiagnosticCodes.MemberSpelling,
            $"`{old}` is now spelled `{CurrentOf(old)}`, a value written without parentheses. "
            + "`trulic compile fix` renames it.",
            DiagnosticSeverity.Error,
            at)
        {
            Length = old.Length,
            Found = old,
        };

    /// <summary>The report of a value member written as a call at
    /// <paramref name="at"/>, as <see cref="OldSpelling"/> places it.</summary>
    internal static Diagnostic CallSpelling(string member, SourceLocation at) =>
        new(DiagnosticCodes.MemberSpelling,
            $"`{member}` is a value, not a call: write `.{member}` without parentheses. "
            + "`trulic compile fix` drops them.",
            DiagnosticSeverity.Error,
            at)
        {
            Length = member.Length,
            Found = member,
        };

    /// <summary>Where the name of a member access starts: after the dot that
    /// follows its receiver, when both are on one line.</summary>
    internal static SourceLocation NameLocation(MemberAccessExpr member) =>
        member.Object.End is { } end && end.Line == member.Location.Line
            ? new SourceLocation(end.Line, end.Column + 1)
            : member.Location;

    /// <summary>Where segment <paramref name="index"/> of a dotted name
    /// starts.</summary>
    internal static SourceLocation NameLocation(QualifiedIdentifierExpr path, int index) =>
        new(path.Location.Line,
            path.Location.Column + path.Parts.Take(index).Sum(part => part.Length + 1));
}
