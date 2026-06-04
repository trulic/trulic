using System.Collections.Generic;
using System.Text;

namespace Trulic.Compiler.Formatting;

/// <summary>
/// Renders a <see cref="Doc"/> to text against a <see cref="FormattingOptions"/>
/// using the standard Prettier print algorithm: a work stack of
/// (indent, mode, doc) commands, where each <see cref="GroupDoc"/> first probes
/// whether its flattened form fits the remaining line width and prints in
/// <see cref="PrintMode.Flat"/> or <see cref="PrintMode.Break"/> accordingly.
///
/// The printer is the one piece that never changes once it passes the
/// round-trip tests — it is deterministic: the same input <see cref="Doc"/> and
/// options always produce the same string, byte-for-byte.
/// </summary>
public static class DocPrinter
{
    private enum PrintMode { Flat, Break }

    private readonly struct Cmd
    {
        public readonly int Indent;
        public readonly PrintMode Mode;
        public readonly Doc Doc;

        public Cmd(int indent, PrintMode mode, Doc doc)
        {
            Indent = indent;
            Mode = mode;
            Doc = doc;
        }
    }

    /// <summary>Prints <paramref name="doc"/> to a string under <paramref name="options"/>.</summary>
    public static string Print(Doc doc, FormattingOptions options)
    {
        if (doc == null) throw new System.ArgumentNullException(nameof(doc));
        if (options == null) throw new System.ArgumentNullException(nameof(options));
        var width = options.LineWidth;
        var indentUnit = options.IndentUnit;
        var sb = new StringBuilder();
        var pos = 0;

        var cmds = new Stack<Cmd>();
        cmds.Push(new Cmd(0, PrintMode.Break, doc));

        while (cmds.Count > 0)
        {
            var cmd = cmds.Pop();
            switch (cmd.Doc)
            {
                case TextDoc t:
                    sb.Append(t.Value);
                    pos += t.Value.Length;
                    break;

                case ConcatDoc c:
                    for (var i = c.Parts.Count - 1; i >= 0; i--)
                        cmds.Push(new Cmd(cmd.Indent, cmd.Mode, c.Parts[i]));
                    break;

                case IndentDoc ind:
                    cmds.Push(new Cmd(cmd.Indent + 1, cmd.Mode, ind.Content));
                    break;

                case GroupDoc g:
                    var flat = new Cmd(cmd.Indent, PrintMode.Flat, g.Content);
                    var mode = Fits(width - pos, flat, cmds, indentUnit)
                        ? PrintMode.Flat
                        : PrintMode.Break;
                    cmds.Push(new Cmd(cmd.Indent, mode, g.Content));
                    break;

                case IfBreakDoc ib:
                    var chosen = cmd.Mode == PrintMode.Break ? ib.WhenBroken : ib.WhenFlat;
                    cmds.Push(new Cmd(cmd.Indent, cmd.Mode, chosen));
                    break;

                case LineDoc line:
                    if (cmd.Mode == PrintMode.Flat && line.Kind != LineKind.Hard)
                    {
                        if (line.Kind == LineKind.Normal)
                        {
                            sb.Append(' ');
                            pos += 1;
                        }
                        // Soft in flat mode: emit nothing.
                    }
                    else
                    {
                        TrimTrailingSpaces(sb);
                        sb.Append('\n');
                        AppendIndent(sb, indentUnit, cmd.Indent);
                        pos = indentUnit.Length * cmd.Indent;
                    }
                    break;

                case FillDoc fill:
                    PrintFill(fill, cmd, cmds, width, pos, indentUnit);
                    break;
            }
        }

        return sb.ToString();
    }

    private static void PrintFill(
        FillDoc fill, Cmd cmd, Stack<Cmd> cmds, int width, int pos, string indentUnit)
    {
        var parts = fill.Parts;
        if (parts.Count == 0)
            return;

        var content = parts[0];
        var contentFlat = new Cmd(cmd.Indent, PrintMode.Flat, content);
        var contentBreak = new Cmd(cmd.Indent, PrintMode.Break, content);
        var contentFits = Fits(width - pos, contentFlat, EmptyStack, indentUnit);

        if (parts.Count == 1)
        {
            cmds.Push(contentFits ? contentFlat : contentBreak);
            return;
        }

        var separator = parts[1];
        var separatorFlat = new Cmd(cmd.Indent, PrintMode.Flat, separator);
        var separatorBreak = new Cmd(cmd.Indent, PrintMode.Break, separator);

        if (parts.Count == 2)
        {
            if (contentFits)
            {
                cmds.Push(separatorFlat);
                cmds.Push(contentFlat);
            }
            else
            {
                cmds.Push(separatorBreak);
                cmds.Push(contentBreak);
            }
            return;
        }

        var remaining = new List<Doc>(parts.Count - 2);
        for (var i = 2; i < parts.Count; i++)
            remaining.Add(parts[i]);
        var remainder = new Cmd(cmd.Indent, cmd.Mode, new FillDoc(remaining));

        var pair = Doc.Concat(content, separator, parts[2]);
        var pairFits = Fits(width - pos, new Cmd(cmd.Indent, PrintMode.Flat, pair), EmptyStack, indentUnit);

        cmds.Push(remainder);
        if (pairFits)
        {
            cmds.Push(separatorFlat);
            cmds.Push(contentFlat);
        }
        else if (contentFits)
        {
            cmds.Push(separatorBreak);
            cmds.Push(contentFlat);
        }
        else
        {
            cmds.Push(separatorBreak);
            cmds.Push(contentBreak);
        }
    }

    private static readonly Stack<Cmd> EmptyStack = new();

    /// <summary>
    /// Whether the content starting with <paramref name="next"/> (and continuing
    /// into the already-queued <paramref name="rest"/> commands) fits in
    /// <paramref name="remaining"/> columns without a forced break. A hardline
    /// reached in flat mode never fits; a newline reached in break mode ends the
    /// line and therefore fits.
    /// </summary>
    private static bool Fits(int remaining, Cmd next, Stack<Cmd> rest, string indentUnit)
    {
        if (remaining < 0)
            return false;

        var local = new Stack<Cmd>();
        local.Push(next);

        // Walk the already-queued commands without copying: Stack<T>'s enumerator
        // yields top-first (LIFO), the same order a ToArray() snapshot would,
        // but allocates nothing on this hot path.
        using var restEnum = rest.GetEnumerator();

        while (true)
        {
            if (local.Count == 0)
            {
                if (!restEnum.MoveNext())
                    return true;
                local.Push(restEnum.Current);
                continue;
            }

            var cmd = local.Pop();
            switch (cmd.Doc)
            {
                case TextDoc t:
                    remaining -= t.Value.Length;
                    if (remaining < 0)
                        return false;
                    break;

                case ConcatDoc c:
                    for (var i = c.Parts.Count - 1; i >= 0; i--)
                        local.Push(new Cmd(cmd.Indent, cmd.Mode, c.Parts[i]));
                    break;

                case IndentDoc ind:
                    local.Push(new Cmd(cmd.Indent + 1, cmd.Mode, ind.Content));
                    break;

                case GroupDoc g:
                    local.Push(new Cmd(cmd.Indent, cmd.Mode, g.Content));
                    break;

                case IfBreakDoc ib:
                    var chosen = cmd.Mode == PrintMode.Break ? ib.WhenBroken : ib.WhenFlat;
                    local.Push(new Cmd(cmd.Indent, cmd.Mode, chosen));
                    break;

                case FillDoc fill:
                    for (var i = fill.Parts.Count - 1; i >= 0; i--)
                        local.Push(new Cmd(cmd.Indent, cmd.Mode, fill.Parts[i]));
                    break;

                case LineDoc line:
                    if (cmd.Mode == PrintMode.Flat && line.Kind != LineKind.Hard)
                    {
                        if (line.Kind == LineKind.Normal)
                        {
                            remaining -= 1;
                            if (remaining < 0)
                                return false;
                        }
                    }
                    else if (line.Kind == LineKind.Hard && cmd.Mode == PrintMode.Flat)
                    {
                        return false;
                    }
                    else
                    {
                        // A break-mode newline ends the line: everything so far fit.
                        return true;
                    }
                    break;
            }
        }
    }

    private static void AppendIndent(StringBuilder sb, string unit, int level)
    {
        for (var i = 0; i < level; i++)
            sb.Append(unit);
    }

    private static void TrimTrailingSpaces(StringBuilder sb)
    {
        var end = sb.Length;
        while (end > 0 && (sb[end - 1] == ' ' || sb[end - 1] == '\t'))
            end--;
        sb.Length = end;
    }
}
