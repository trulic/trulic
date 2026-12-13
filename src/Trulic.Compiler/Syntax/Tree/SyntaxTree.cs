using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;

namespace Trulic.Compiler.Syntax.Tree;

/// <summary>The lossless concrete syntax tree of one source text. Every character of <see cref="Text"/>
/// belongs to exactly one token or one piece of trivia, so <c>Root.ToFullString() == Text</c> for any
/// input, including one the parser recovered from.</summary>
public sealed class SyntaxTree
{
    private readonly int[] _lineStarts;
    private SyntaxNode? _root;
    private AstSyntaxMap? _astMap;

    internal SyntaxTree(string text, GreenNode green, IReadOnlyList<Diagnostic> diagnostics)
    {
        Text = text;
        Green = green;
        Diagnostics = diagnostics;
        _lineStarts = LineStarts(text);
    }

    public string Text { get; }

    /// <summary>The <see cref="SyntaxKind.SourceFile"/> node.</summary>
    public SyntaxNode Root => _root ??= new SyntaxNode(this, Green, parent: null, position: 0);

    /// <summary>The lexer's and the parser's diagnostics for <see cref="Text"/>.</summary>
    public IReadOnlyList<Diagnostic> Diagnostics { get; }

    internal GreenNode Green { get; }

    /// <summary>The module the same parse built, when it found no error.</summary>
    internal ModuleDecl? Module { get; init; }

    /// <summary>The link between <see cref="Module"/> and this tree, built on first use; null without a
    /// module.</summary>
    internal AstSyntaxMap? AstMap =>
        Module is { } module ? LazyInitializer.EnsureInitialized(ref _astMap, () => AstSyntaxMap.Build(module, this)) : null;

    public static SyntaxTree Parse(string text) => TrulicParser.ParseSyntaxTree(text);

    /// <summary>The line and column of <paramref name="offset"/>, counted as the lexer counts them: from 1,
    /// one column per UTF-16 character, with <c>\r\n</c>, <c>\r</c>, and <c>\n</c> each ending a line.</summary>
    public SourceLocation GetLocation(int offset)
    {
        var line = Array.BinarySearch(_lineStarts, offset);
        if (line < 0)
            line = ~line - 1;
        return new SourceLocation(line + 1, offset - _lineStarts[line] + 1);
    }

    private static int[] LineStarts(string text)
    {
        var starts = new List<int> { 0 };
        for (var i = 0; i < text.Length; i++)
        {
            if (text[i] == '\r')
            {
                if (i + 1 < text.Length && text[i + 1] == '\n')
                    i++;
                starts.Add(i + 1);
            }
            else if (text[i] == '\n')
            {
                starts.Add(i + 1);
            }
        }
        return starts.ToArray();
    }
}
