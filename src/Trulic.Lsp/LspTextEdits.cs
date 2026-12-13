using OmniSharp.Extensions.LanguageServer.Protocol.Models;
using Trulic.Compiler.Syntax.Tree;
using LspRange = OmniSharp.Extensions.LanguageServer.Protocol.Models.Range;

namespace Trulic.Lsp;

/// <summary>The protocol form of a <see cref="TextChange"/>: the one place where an offset becomes an LSP
/// line and character.</summary>
internal static class LspTextEdits
{
    public static TextEdit From(LineMap lines, TextChange change) => new()
    {
        Range = RangeOf(lines, change.Span),
        NewText = change.NewText,
    };

    public static LspRange RangeOf(LineMap lines, SourceSpan span)
    {
        var start = lines.GetLocation(span.Start);
        var end = lines.GetLocation(span.End);
        return new LspRange(start.Line - 1, start.Column - 1, end.Line - 1, end.Column - 1);
    }
}
