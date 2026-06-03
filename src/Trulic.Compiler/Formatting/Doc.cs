using System.Collections.Generic;

namespace Trulic.Compiler.Formatting;

/// <summary>
/// Prettier-style document IR — the algebraic layout core every per-node
/// formatting rule targets (#215). A <see cref="Doc"/> describes intent
/// ("these items are a group; break them all or none"); <see cref="DocPrinter"/>
/// turns intent into text against a <see cref="FormattingOptions.LineWidth"/>.
///
/// Prettier-style was chosen over Wadler/Leijen because Trulic's grammar has
/// "break all or break none" constructs (verify blocks, match arms, multi-field
/// shapes) and conditional-break needs (<see cref="IfBreak"/>) that are awkward
/// in pure Wadler.
/// </summary>
public abstract record Doc
{
    private protected Doc() { }

    /// <summary>The empty document. Emits nothing.</summary>
    public static readonly Doc Nil = new TextDoc(string.Empty);

    /// <summary>Literal text. Must not contain newlines — use the line docs.</summary>
    public static Doc Text(string value) => value.Length == 0 ? Nil : new TextDoc(value);

    /// <summary>A space when the enclosing group fits, else a newline + indent.</summary>
    public static readonly Doc Line = new LineDoc(LineKind.Normal);

    /// <summary>Nothing when the enclosing group fits, else a newline + indent.</summary>
    public static readonly Doc Softline = new LineDoc(LineKind.Soft);

    /// <summary>Always a newline + indent. Forces the enclosing group to break.</summary>
    public static readonly Doc Hardline = new LineDoc(LineKind.Hard);

    /// <summary>
    /// Try to lay the content on one line; if it exceeds the line width (or
    /// contains a <see cref="Hardline"/>), break every <see cref="Line"/> inside.
    /// </summary>
    public static Doc Group(Doc content) => new GroupDoc(content);

    /// <summary>Increase the indent level of <paramref name="content"/> by one.</summary>
    public static Doc Indent(Doc content) => new IndentDoc(content);

    /// <summary>
    /// Emit <paramref name="whenBroken"/> if the enclosing group broke, else
    /// <paramref name="whenFlat"/>. The classic use is a trailing comma that
    /// appears only in the multi-line layout.
    /// </summary>
    public static Doc IfBreak(Doc whenBroken, Doc whenFlat) => new IfBreakDoc(whenBroken, whenFlat);

    /// <summary>
    /// Greedy fill: pack as many parts onto a line as fit, breaking between
    /// only where necessary. Parts alternate content / separator / content …
    /// </summary>
    public static Doc Fill(IReadOnlyList<Doc> parts) => new FillDoc(parts);

    /// <summary>Sequence several documents with no separator.</summary>
    public static Doc Concat(params Doc[] parts) => new ConcatDoc(parts);

    /// <summary>Sequence several documents with no separator.</summary>
    public static Doc Concat(IReadOnlyList<Doc> parts) => new ConcatDoc(parts);

    /// <summary>Join <paramref name="parts"/> with <paramref name="separator"/> between each.</summary>
    public static Doc Join(Doc separator, IReadOnlyList<Doc> parts)
    {
        if (parts.Count == 0)
            return Nil;
        var items = new List<Doc>(parts.Count * 2 - 1);
        for (var i = 0; i < parts.Count; i++)
        {
            if (i > 0)
                items.Add(separator);
            items.Add(parts[i]);
        }
        return new ConcatDoc(items);
    }
}

internal enum LineKind { Normal, Soft, Hard }

internal sealed record TextDoc(string Value) : Doc;

internal sealed record LineDoc(LineKind Kind) : Doc;

internal sealed record GroupDoc(Doc Content) : Doc;

internal sealed record IndentDoc(Doc Content) : Doc;

internal sealed record IfBreakDoc(Doc WhenBroken, Doc WhenFlat) : Doc;

internal sealed record FillDoc(IReadOnlyList<Doc> Parts) : Doc;

internal sealed record ConcatDoc(IReadOnlyList<Doc> Parts) : Doc;
