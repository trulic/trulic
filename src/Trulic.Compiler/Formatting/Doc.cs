using System.Collections.Generic;

namespace Trulic.Compiler.Formatting;

public abstract record Doc
{
    private protected Doc() { }

    public static readonly Doc Nil = new TextDoc(string.Empty);

    public static Doc Text(string value) => value.Length == 0 ? Nil : new TextDoc(value);

    public static readonly Doc Line = new LineDoc(LineKind.Normal);

    public static readonly Doc Softline = new LineDoc(LineKind.Soft);

    public static readonly Doc Hardline = new LineDoc(LineKind.Hard);

    public static Doc Group(Doc content) => new GroupDoc(content);

    public static Doc Indent(Doc content) => new IndentDoc(content);

    public static Doc IfBreak(Doc whenBroken, Doc whenFlat) => new IfBreakDoc(whenBroken, whenFlat);

    public static Doc Fill(IReadOnlyList<Doc> parts) => new FillDoc(parts);

    public static Doc Concat(params Doc[] parts) => new ConcatDoc(parts);

    public static Doc Concat(IReadOnlyList<Doc> parts) => new ConcatDoc(parts);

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
