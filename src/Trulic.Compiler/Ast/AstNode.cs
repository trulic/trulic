namespace Trulic.Compiler.Ast;

/// <summary>Source location for diagnostics.</summary>
public record SourceLocation(int Line, int Column);

/// <summary>Where one name is written: its first character and one past its
/// last, as the source spells it. A name reads in NFC, so its length is not its
/// width in the source; a position or an edit reads the span.</summary>
public readonly record struct NameSpan(SourceLocation Start, SourceLocation End);

/// <summary>Base for all AST nodes.</summary>
public abstract record AstNode(SourceLocation Location)
{
    /// <summary>The start of the complete written form when grouping makes it
    /// earlier than <see cref="Location"/>.</summary>
    internal SourceLocation? WrittenLocation { get; init; }

    /// <summary>
    /// The node's end position (1-based, end-exclusive — one column past the
    /// last source character), spanning from <see cref="Location"/> to here.
    /// The parser populates it at every construction site from the end of the
    /// last token consumed for the node, so tooling can compute a tight text
    /// span (minimal refactor edits, accurate diagnostic underlines) instead of
    /// reconstructing it. Null only for nodes with no backing source text —
    /// synthesized placeholders (e.g. the <c>_</c> in a leading-operator
    /// comparison pattern) and nodes built outside the parser by later passes.
    /// </summary>
    public SourceLocation? End { get; init; }
}

/// <summary>Documentation comment attached to a declaration.</summary>
public record DocComment(string Text, SourceLocation Location) : AstNode(Location);
