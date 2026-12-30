using System.Text;
using Trulic.Compiler.Docs;
using Trulic.Compiler.Syntax;
using Trulic.Compiler.Syntax.Tree;
using Trulic.Runtime.Internal;

namespace Trulic.Compiler.Formatting;

/// <summary>Builds the <see cref="Doc"/> of a module from its lossless tree. A comment comes from the trivia
/// of the token that holds it: an own-line comment goes before the next member that the builder visits after
/// it, and a comment after code goes at the end of the first member that asks for its line. A comment that
/// no member takes is not emitted, and <see cref="Formatter"/> refuses the file.</summary>
internal sealed partial class TreeDocBuilder
{
    private readonly SyntaxTree _tree;
    private readonly ISet<SyntaxNode>? _redacted;
    private readonly List<SyntaxToken> _tokens;
    private readonly Dictionary<int, int> _tokenIndex = new();
    private readonly Dictionary<int, List<SyntaxTrivia>> _trailingByLine = new();
    private readonly HashSet<int> _emitted = new();
    // Each run of comments that one line gave, with its comments, and whether a line comment ends it.
    private readonly List<(Doc Run, List<Doc> Comments, bool EndsTheLine)> _runs = new();

    // The next token whose leading trivia no member has taken.
    private int _leadingCursor;

    // When set, the span outside of which no trailing comment is taken.
    private SourceSpan? _within;

    // Where the member that the builder builds now starts; null outside a member.
    private int? _memberStart;

    public TreeDocBuilder(SyntaxTree tree) : this(tree, tree.Root, redacted: null) { }

    public TreeDocBuilder(SyntaxTree tree, SyntaxNode scope, ISet<SyntaxNode>? redacted = null)
    {
        _tree = tree;
        _redacted = redacted;
        _tokens = scope.DescendantTokens().ToList();
        for (var i = 0; i < _tokens.Count; i++)
        {
            _tokenIndex[_tokens[i].Span.Start] = i;
            foreach (var piece in _tokens[i].TrailingTrivia)
            {
                if (!piece.IsComment)
                    continue;
                var line = LineOf(piece.Position);
                if (!_trailingByLine.TryGetValue(line, out var onLine))
                    _trailingByLine[line] = onLine = new List<SyntaxTrivia>();
                onLine.Add(piece);
            }
        }
    }

    private bool IsRedacted(SyntaxNode node) => _redacted is not null && _redacted.Contains(node);

    /// <summary>The comments and the doc comments of the tree (or of <paramref name="within"/>) that the built doc
    /// does not hold, in source order.</summary>
    public IEnumerable<(string Text, int Position)> MissingComments(SourceSpan? within = null) =>
        _tokens.SelectMany(CommentsAt)
            .Where(comment => !_emitted.Contains(comment.Position)
                && (within is not { } span || span.Contains(comment.Position)));

    // A `//` or `/* */` comment is trivia of a token; a `///` comment is a token.
    private static IEnumerable<(string Text, int Position)> CommentsAt(SyntaxToken token)
    {
        foreach (var piece in token.LeadingTrivia.Where(piece => piece.IsComment))
            yield return (piece.Text, piece.Position);
        if (token.Kind == TokenKind.DocComment)
            yield return (token.Text, token.Span.Start);
        foreach (var piece in token.TrailingTrivia.Where(piece => piece.IsComment))
            yield return (piece.Text, piece.Position);
    }

    /// <summary>The doc of the verify block <paramref name="block"/> from its <c>verify</c> keyword on, one level
    /// in. It takes the comments between the keyword and the last token of the block, and no comment outside
    /// them.</summary>
    public Doc BuildVerifyBlockAlone(SyntaxNode block)
    {
        _includeDecisions = true;
        var keyword = block.ChildToken(TokenKind.Verify)!;
        _within = VerifyBlockSpan(block);
        _leadingCursor = IndexOf(keyword) + 1;
        return Doc.Indent(BuildVerifyBlockBody(block));
    }

    /// <summary>The span of <paramref name="block"/> from its <c>verify</c> keyword to its last token.</summary>
    public static SourceSpan VerifyBlockSpan(SyntaxNode block)
    {
        var start = block.ChildToken(TokenKind.Verify)!.Span.Start;
        return new SourceSpan(start, block.Span.End - start);
    }

    private static Doc T(string s) => Doc.Text(s);

    private static bool IsBlankEntry(Doc d) => ReferenceEquals(d, Doc.Nil);

    private int LineOf(int offset) => _tree.GetLocation(offset).Line;

    private static int LineOf(SyntaxElement element) => element.Location.Line;

    private int IndexOf(SyntaxToken token) => _tokenIndex[token.Span.Start];

    private static SyntaxToken First(SyntaxNode node) => node.FirstToken()!;

    public Doc BuildModule()
    {
        _includeDecisions = true;
        var module = _tree.Root.ChildNode(SyntaxKind.Module)!;
        var header = module.ChildNode(SyntaxKind.ModuleHeader)!;
        var entries = new List<Doc> { BuildMember(Member(header, () => WithDecisions(header, BuildModuleHeader(header)))) };

        var imports = new List<(string Path, Doc Content, List<int> Comments)>();
        foreach (var import in module.ChildNodes(SyntaxKind.Import))
        {
            var mark = _taken.Count;
            var (path, text) = BuildImport(import);
            var content = BuildMember(Member(import, () => T(text)));
            imports.Add((path, content, _taken.GetRange(mark, _taken.Count - mark)));
        }
        if (imports.Count > 0)
        {
            var sorted = imports.OrderBy(i => i.Path, StringComparer.Ordinal).ToList();
            RecordOrder(sorted.Select(i => i.Comments).ToList());
            entries.Add(Doc.Nil); // exactly one blank between header and imports
            entries.AddRange(sorted.Select(i => i.Content));
        }

        var isFirst = true;
        foreach (var item in module.ChildNodes())
        {
            if (item.Kind is SyntaxKind.ModuleHeader or SyntaxKind.Import)
                continue;
            AppendTopLevelLeading(entries, isFirst ? BelowImports(First(item)) : TakeLeading(First(item)));
            isFirst = false;
            entries.Add(BuildMember(Member(item, () =>
                item.Kind == SyntaxKind.Rationale ? BuildRationale(item) : BuildDeclaration(item))));
        }

        var end = _tokens[_tokens.Count - 1];
        AppendModuleTail(entries, isFirst ? BelowImports(end) : TakeLeading(end));

        return Doc.Join(Doc.Hardline, entries);
    }

    // An own-line comment above the header or an import goes below the imports, before what follows them.
    private List<Doc> BelowImports(SyntaxToken next)
    {
        var mark = _taken.Count;
        var leading = TakeLeading(next);
        foreach (var position in _taken.Skip(mark))
            _reordered[position] = (next.Span.Start, 0);
        return leading;
    }

    private static Doc BuildModuleHeader(SyntaxNode header)
    {
        var sb = new StringBuilder();
        if (header.ChildToken(TokenKind.Extern) is not null)
            sb.Append("extern ");
        sb.Append("module ").Append(QualifiedName(header.ChildNode(SyntaxKind.QualifiedName)!));
        if (header.ChildNode(SyntaxKind.ImplClause) is { } impl)
        {
            sb.Append(" impl ");
            sb.Append(string.Join(", ", impl.ChildTokens(TokenKind.StringLiteral).Select(p => Quote(p.Value))));
        }
        return T(sb.ToString());
    }

    private static (string Path, string Text) BuildImport(SyntaxNode import)
    {
        var path = QualifiedName(import.ChildNode(SyntaxKind.QualifiedName)!);
        var sb = new StringBuilder("import ").Append(path);
        if (import.ChildToken(TokenKind.As) is not null)
            sb.Append(" as ").Append(import.ChildToken(TokenKind.TypeIdentifier)!.Value);
        if (import.ChildNode(SyntaxKind.ImportList) is { } list)
        {
            var types = list.ChildTokens(TokenKind.TypeIdentifier).Select(t => t.Value).OrderBy(t => t, StringComparer.Ordinal);
            sb.Append(" { ").Append(string.Join(", ", types)).Append(" }");
        }
        return (path, sb.ToString());
    }

    private static string QualifiedName(SyntaxNode name) =>
        string.Join(".", name.ChildTokens().Where(t => t.Kind != TokenKind.Dot).Select(t => t.Value));

    private Doc BuildRationale(SyntaxNode rationale)
    {
        var text = NormalizeRationale(rationale.ChildToken(TokenKind.RationaleText)!.Value);
        var lines = text.Split('\n');
        var body = new List<Doc>(lines.Length);
        foreach (var line in lines)
            body.Add(line.Length == 0 ? Doc.Nil : T(line));
        // The lexer reads the body as text up to the first `}`, so a comment never goes inside it: a comment
        // between the keyword and the body goes on a line of its own before the keyword.
        var parts = rationale.ChildToken(TokenKind.Rationale)!.TrailingTrivia
            .Concat(rationale.ChildToken(TokenKind.LBrace)?.LeadingTrivia ?? Array.Empty<SyntaxTrivia>())
            .Where(piece => piece.IsComment && !_emitted.Contains(piece.Position))
            .Select(Comment)
            .ToList();
        parts.Add(Doc.Concat(
            T("rationale {"),
            Doc.Indent(Doc.Concat(Doc.Hardline, Doc.Join(Doc.Hardline, body))),
            Doc.Hardline,
            T("}")));
        return Doc.Join(Doc.Hardline, parts);
    }

    // The rationale text without its common indent and outer blank space, as the parser keeps it.
    private static string NormalizeRationale(string text)
    {
        var lines = text.Replace("\r\n", "\n").Replace("\r", "\n").Split('\n');

        int? commonIndent = null;
        foreach (var line in lines)
        {
            if (string.IsNullOrWhiteSpace(line)) continue;
            var indent = 0;
            while (indent < line.Length && (line[indent] == ' ' || line[indent] == '\t'))
                indent++;
            commonIndent = commonIndent.HasValue ? Math.Min(commonIndent.Value, indent) : indent;
        }

        var strip = commonIndent ?? 0;
        return string.Join("\n", lines.Select(l => l.Length >= strip ? l.Substring(strip) : l)).Trim();
    }

    private static void AppendTopLevelLeading(List<Doc> entries, List<Doc> leading)
    {
        var start = leading.Count > 0 && IsBlankEntry(leading[0]) ? 1 : 0;
        entries.Add(Doc.Nil);
        for (var i = start; i < leading.Count; i++)
            entries.Add(leading[i]);
    }

    private static void AppendModuleTail(List<Doc> entries, List<Doc> tail)
    {
        if (tail.All(IsBlankEntry))
            return;

        entries.Add(Doc.Nil);
        var started = false;
        foreach (var line in tail)
        {
            if (!started && IsBlankEntry(line))
                continue;
            started = true;
            entries.Add(line);
        }
    }

    /// <summary>The comment lines and blank lines that lead the tokens up to <paramref name="upTo"/> and that
    /// no member took before, one entry each, with a run of blank lines as one <see cref="Doc.Nil"/>. As the
    /// formatter has always done, an own-line comment goes before the next member that takes it, also when
    /// it stood inside the previous member or before the module header.</summary>
    private List<Doc> TakeLeading(SyntaxToken upTo)
    {
        var last = IndexOf(upTo);
        var lines = new List<Doc>();
        for (; _leadingCursor <= last; _leadingCursor++)
        {
            var lineHasComment = false;
            foreach (var piece in _tokens[_leadingCursor].LeadingTrivia)
            {
                if (piece.IsComment)
                {
                    lineHasComment = true;
                    if (!_emitted.Contains(piece.Position))
                        lines.Add(Comment(piece));
                }
                else if (piece.Kind == SyntaxTriviaKind.EndOfLine)
                {
                    if (!lineHasComment && (lines.Count == 0 || !IsBlankEntry(lines[lines.Count - 1])))
                        lines.Add(Doc.Nil);
                    lineHasComment = false;
                }
            }
        }
        return lines;
    }

    /// <summary>The comments after code on <paramref name="line"/> that no member took before, joined by a
    /// space; null when there is none. The first member that asks for a line takes all of its comments.</summary>
    private Doc? TakeTrailing(int line)
    {
        if (!_trailingByLine.TryGetValue(line, out var onLine))
            return null;
        List<Doc>? found = null;
        SyntaxTrivia? last = null;
        foreach (var piece in onLine)
        {
            if (_emitted.Contains(piece.Position) || _within is { } within && !within.Contains(piece.Position))
                continue;
            (found ??= new List<Doc>()).Add(Comment(piece));
            last = piece;
        }
        if (found is null)
            return null;
        var joined = Doc.Join(T(" "), found);
        _runs.Add((joined, found, last?.Kind == SyntaxTriviaKind.LineComment || last?.Text.IndexOfAny(['\n', '\r']) >= 0));
        return joined;
    }

    /// <summary>Whether a comment of the current member on a line above <paramref name="line"/> waits for the
    /// member's end. A list that took its own comments then would put them before that comment.</summary>
    private bool CommentWaitsAbove(int line)
    {
        if (_memberStart is not { } start)
            return false;
        for (var above = LineOf(start); above < line; above++)
        {
            if (_trailingByLine.TryGetValue(above, out var onLine)
                && onLine.Exists(piece => piece.Position >= start && !_emitted.Contains(piece.Position)))
                return true;
        }
        return false;
    }

    /// <summary>Whether an own-line comment of the member that the builder builds now stands before
    /// <paramref name="token"/>, and no member took it.</summary>
    private bool OwnLineCommentWaitsBefore(SyntaxToken token)
    {
        if (_memberStart is not { } start)
            return false;
        var last = IndexOf(token);
        for (var i = _leadingCursor; i <= last; i++)
        {
            if (_tokens[i].LeadingTrivia.Any(piece => piece.IsComment && piece.Position >= start && !_emitted.Contains(piece.Position)))
                return true;
        }
        return false;
    }

    private Doc Comment(SyntaxTrivia piece)
    {
        _emitted.Add(piece.Position);
        _taken.Add(piece.Position);
        // A line comment ends its line, where the printer drops the trailing spaces; they must not count for width.
        return T(piece.Text.StartsWith("//", System.StringComparison.Ordinal) ? piece.Text.TrimEnd(' ', '\t') : piece.Text);
    }

    // The position of each comment the builder took, in the order it took them.
    private readonly List<int> _taken = new();

    // For a comment that moves with a member the builder writes out of source order: where the group of members
    // starts and the place its member takes in the output.
    private readonly Dictionary<int, (int Anchor, int Rank)> _reordered = new();

    /// <summary>Records that the output holds these groups of comments in this order.</summary>
    private void RecordOrder(List<List<int>> groups)
    {
        if (groups.SelectMany(group => group).DefaultIfEmpty(-1).Min() is not (var anchor and >= 0))
            return;
        for (var rank = 0; rank < groups.Count; rank++)
            foreach (var position in groups[rank])
                _reordered[position] = (anchor, rank);
    }

    /// <summary>The order in which the output holds the comments of the tree: source order, except that the comments
    /// of a member the builder writes out of source order move with it.</summary>
    public IEnumerable<SyntaxTrivia> CommentsInOutputOrder(IEnumerable<SyntaxTrivia> comments) =>
        comments
            .Select(comment => (Comment: comment, Key: _reordered.TryGetValue(comment.Position, out var moved)
                ? (moved.Anchor, moved.Rank, comment.Position)
                : (comment.Position, 0, comment.Position)))
            .OrderBy(entry => entry.Key)
            .Select(entry => entry.Comment);

    private Doc BracedMembers(
        Doc header,
        int headerLine,
        List<MemberItem> items,
        SyntaxToken? closing,
        bool blankBetween = false,
        bool spaceBeforeBrace = true,
        int? blankBefore = null,
        Doc? headerComment = null)
    {
        var headerTrailing = Joined(headerComment, TakeTrailing(headerLine));
        var entries = new List<Doc>();
        for (var i = 0; i < items.Count; i++)
        {
            var item = items[i];
            var leading = TakeLeading(item.First);
            if ((blankBetween || i == blankBefore) && i > 0)
            {
                while (leading.Count > 0 && IsBlankEntry(leading[0]))
                    leading.RemoveAt(0);
                entries.Add(Doc.Nil);
            }
            AppendMemberLeading(entries, leading, isFirst: entries.Count == 0);

            entries.Add(BuildMember(item));
        }

        if (closing is not null)
            AppendMemberLeading(entries, TakeLeading(closing), isFirst: entries.Count == 0);

        while (entries.Count > 0 && IsBlankEntry(entries[entries.Count - 1]))
            entries.RemoveAt(entries.Count - 1);

        if (entries.Count == 0 && (headerTrailing is null || closing is not null && LineOf(closing) == headerLine))
            return WithComment(Doc.Concat(header, T(spaceBeforeBrace ? " { }" : "{ }")), headerTrailing);

        var opening = Doc.Concat(header, T(spaceBeforeBrace ? " {" : "{"));
        if (headerTrailing is not null)
            opening = Doc.Concat(opening, Doc.Indent(Doc.Concat(T("  "), headerTrailing)));
        if (entries.Count == 0)
            return Doc.Concat(opening, Doc.Hardline, T("}"));

        var body = Doc.Indent(Doc.Concat(Doc.Hardline, Doc.Join(Doc.Hardline, entries)));
        return Doc.Concat(opening, body, Doc.Hardline, T("}"));
    }

    /// <summary>The doc of <paramref name="item"/>, then the comments after code on its own line and on its last
    /// line.</summary>
    private Doc BuildMember(MemberItem item)
    {
        var outer = _memberStart;
        _memberStart = item.First.Span.Start;
        var doc = item.Build();
        _memberStart = outer;
        return WithComment(doc, Joined(TakeTrailing(item.SelfLine), TakeTrailingAtEnd(item.Last, item.SelfLine)));
    }

    private static Doc WithComment(Doc code, Doc? comment) =>
        comment is null ? code : Doc.Concat(code, T("  "), comment);

    private static void AppendMemberLeading(List<Doc> entries, List<Doc> leading, bool isFirst)
    {
        var start = 0;
        if (isFirst)
        {
            while (start < leading.Count && IsBlankEntry(leading[start]))
                start++;
        }
        for (var i = start; i < leading.Count; i++)
            entries.Add(leading[i]);
    }

    /// <summary>The comments after code on the last line of a member that spans lines, when no code follows
    /// on that line; null when there is none. The formatter puts a comment from the first line of a member
    /// at its end: when the member wraps, the next pass finds the comment on the last line.</summary>
    private Doc? TakeTrailingAtEnd(SyntaxToken last, int selfLine)
    {
        var lastLine = LineOf(last);
        var index = IndexOf(last);
        if (lastLine == selfLine
            || index + 1 < _tokens.Count && _tokens[index + 1].Kind is not (TokenKind.Newline or TokenKind.Eof))
            return null;
        return TakeTrailing(lastLine);
    }

    /// <summary>The comments of two lines on one line. After a line comment, which would hold them, or a block comment
    /// that spans lines, each comment of the second line goes on its own line, as a comment on its own line stays.</summary>
    private Doc? Joined(Doc? first, Doc? second)
    {
        if (first is null || second is null)
            return first ?? second;
        if (!_runs.Exists(run => ReferenceEquals(run.Run, first) && run.EndsTheLine))
            return Doc.Concat(first, T(" "), second);
        var comments = _runs.Find(run => ReferenceEquals(run.Run, second)).Comments ?? [second];
        return Doc.Concat(first, Doc.Hardline, Doc.Join(Doc.Hardline, comments));
    }

    private readonly struct MemberItem
    {
        public readonly SyntaxToken First;
        public readonly SyntaxToken Last;
        public readonly int SelfLine;
        public readonly Func<Doc> Build;

        public MemberItem(SyntaxToken first, SyntaxToken last, int selfLine, Func<Doc> build)
        {
            First = first;
            Last = last;
            SelfLine = selfLine;
            Build = build;
        }
    }

    internal static string Quote(string value) => LiteralText.Quote(value);
}
