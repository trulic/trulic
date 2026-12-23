using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax.Tree;
using Trulic.Compiler.Syntax.Views;

namespace Trulic.Compiler.Syntax;

public static class TrulicParser
{
    public static ParsedModule Parse(string source)
    {
        var (module, diagnostics) = TryParse(source);
        if (module is not null)
            return module;

        var error = diagnostics.FirstOrDefault(d => d.Severity == DiagnosticSeverity.Error);
        if (error is not null)
            throw new ParseException(error.Message, error.Location.Line, error.Location.Column);

        throw new ParseException("Parse error.");
    }

    public static ParsedModule ParseModule(string source) => Parse(source);

    public static (ParsedModule? Module, IReadOnlyList<Diagnostic> Diagnostics) TryParse(string source)
    {
        var (module, diagnostics, _) = TryParseWithLex(source);
        return (module, diagnostics);
    }

    /// <summary>The module of <paramref name="source"/>, as <see cref="TryParse"/>, without the rules the parser
    /// applies to how code is written (such as a rounded division by 1): only a lexer or grammar error fails it. The
    /// text of a mutation variant parses this way, since no author wrote it.</summary>
    internal static (ParsedModule? Module, IReadOnlyList<Diagnostic> Diagnostics) TryParseByGrammar(string source)
    {
        var lexResult = Lexer.Tokenize(source);
        if (lexResult.Diagnostics.Count > 0)
            return (null, lexResult.Diagnostics);
        var (diagnostics, green) = Parsing.Parser.ParseModuleByGrammarWithTree(lexResult.Tokens, source);
        var tree = new SyntaxTree(source, green, diagnostics);
        var parsed = BuildModule(tree, diagnostics);
        tree.Module = parsed;
        return (parsed, diagnostics);
    }

    /// <summary>Re-parses only <paramref name="declaration"/> when <paramref name="changes"/> lie strictly inside its
    /// token span and splices the resulting green node into <paramref name="originalTree"/>, returning null if a
    /// full-module parse is needed.</summary>
    internal static ParsedModule? TryReplaceDeclarationByGrammar(
        SyntaxTree originalTree,
        SyntaxNode declaration,
        string fullEditedText,
        IReadOnlyList<TextChange> changes)
    {
        var declSpan = declaration.Span;
        var fullSpan = declaration.FullSpan;
        var delta = 0;
        for (var i = 0; i < changes.Count; i++)
        {
            var span = changes[i].Span;
            if (span.Start < declSpan.Start || span.End > declSpan.End)
                return null;
            delta += changes[i].NewText.Length - span.Length;
        }
        var editedSpanLength = declSpan.Length + delta;
        var editedFullLength = fullSpan.Length + delta;
        if (editedSpanLength <= 0 || declSpan.Start + editedSpanLength > fullEditedText.Length)
            return null;

        var origFirst = FirstGreenToken(declaration.Green);
        var origLast = LastGreenToken(declaration.Green);
        if (origFirst is null || origLast is null
            || origFirst.LeadingWidth != declSpan.Start - fullSpan.Start
            || origLast.TrailingWidth != fullSpan.End - declSpan.End)
            return null;

        var declText = fullEditedText.Substring(declSpan.Start, editedSpanLength);
        var lexResult = Lexer.Tokenize(declText);
        if (lexResult.Diagnostics.Count > 0)
            return null;

        var (diagnostics, sliceRoot) = Parsing.Parser.ParseDeclarationsByGrammarWithTree(lexResult.Tokens, declText);
        if (diagnostics.Count > 0 || sliceRoot.Children.Length != 2)
            return null;
        if (sliceRoot.Children[0] is not GreenNode { Kind: SyntaxKind.Module, Children.Length: 1 } sliceModule
            || sliceModule.Children[0] is not GreenNode parsedDecl
            || parsedDecl.Kind != declaration.Kind
            || parsedDecl.FullWidth != editedSpanLength)
            return null;

        var newDecl = parsedDecl;
        if (origFirst.Leading.Length > 0)
            newDecl = (GreenNode)PrependLeadingTrivia(newDecl, origFirst.Leading);
        if (origLast.Trailing.Length > 0)
            newDecl = (GreenNode)AppendTrailingTrivia(newDecl, origLast.Trailing);
        if (newDecl.FullWidth != editedFullLength)
            return null;

        var origRootChildren = originalTree.Green.Children;
        var newRootChildren = new GreenElement[origRootChildren.Length];
        var replaced = false;
        for (var i = 0; i < origRootChildren.Length; i++)
        {
            if (!replaced && origRootChildren[i] is GreenNode { Kind: SyntaxKind.Module } origModule)
            {
                var origDecls = origModule.Children;
                var newDecls = new GreenElement[origDecls.Length];
                for (var j = 0; j < origDecls.Length; j++)
                {
                    if (!replaced && ReferenceEquals(origDecls[j], declaration.Green))
                    {
                        newDecls[j] = newDecl;
                        replaced = true;
                    }
                    else
                    {
                        newDecls[j] = origDecls[j];
                    }
                }
                newRootChildren[i] = new GreenNode(origModule.Kind, newDecls);
            }
            else
            {
                newRootChildren[i] = origRootChildren[i];
            }
        }
        if (!replaced)
            return null;

        var newRoot = new GreenNode(originalTree.Green.Kind, newRootChildren);
        if (newRoot.FullWidth != fullEditedText.Length)
            return null;
        var tree = new SyntaxTree(fullEditedText, newRoot, Array.Empty<Diagnostic>());
        var parsed = BuildModule(tree, Array.Empty<Diagnostic>());
        tree.Module = parsed;
        return parsed;
    }

    private static GreenToken? FirstGreenToken(GreenElement element)
    {
        if (element is GreenToken token) return token;
        var children = ((GreenNode)element).Children;
        for (var i = 0; i < children.Length; i++)
            if (children[i].HasToken)
                return FirstGreenToken(children[i]);
        return null;
    }

    private static GreenToken? LastGreenToken(GreenElement element)
    {
        if (element is GreenToken token) return token;
        var children = ((GreenNode)element).Children;
        for (var i = children.Length - 1; i >= 0; i--)
            if (children[i].HasToken)
                return LastGreenToken(children[i]);
        return null;
    }

    private static GreenElement PrependLeadingTrivia(GreenElement element, GreenTrivia[] trivia)
    {
        if (element is GreenToken token)
            return new GreenToken(token.Kind, token.Text, token.Value, [.. trivia, .. token.Leading], token.Trailing);
        var node = (GreenNode)element;
        var children = (GreenElement[])node.Children.Clone();
        for (var i = 0; i < children.Length; i++)
        {
            if (children[i].HasToken)
            {
                children[i] = PrependLeadingTrivia(children[i], trivia);
                break;
            }
        }
        return new GreenNode(node.Kind, children);
    }

    private static GreenElement AppendTrailingTrivia(GreenElement element, GreenTrivia[] trivia)
    {
        if (element is GreenToken token)
            return new GreenToken(token.Kind, token.Text, token.Value, token.Leading, [.. token.Trailing, .. trivia]);
        var node = (GreenNode)element;
        var children = (GreenElement[])node.Children.Clone();
        for (var i = children.Length - 1; i >= 0; i--)
        {
            if (children[i].HasToken)
            {
                children[i] = AppendTrailingTrivia(children[i], trivia);
                break;
            }
        }
        return new GreenNode(node.Kind, children);
    }

    public static (ParsedModule? Module, IReadOnlyList<Diagnostic> Diagnostics, LexResult Lex) TryParseWithLex(string source)
    {
        var lexResult = Lexer.Tokenize(source);
        if (lexResult.Diagnostics.Count > 0)
            return (null, lexResult.Diagnostics, lexResult);

        var (diagnostics, green) = Parsing.Parser.ParseModuleWithTree(lexResult.Tokens, source);
        var tree = new SyntaxTree(source, green, diagnostics);
        var parsed = BuildModule(tree, diagnostics);
        tree.Module = parsed;

        return (parsed, diagnostics, lexResult);
    }

    /// <summary>The lossless tree of <paramref name="source"/>, which exists for every input. The tokens
    /// that recovery skips after a parse error go into an <see cref="SyntaxKind.Error"/> node. A recovery
    /// that skips no token leaves no node. Its parse diagnostic is in <see cref="SyntaxTree.Diagnostics"/>
    /// only when the source has no lexer error, because lexer errors replace parse diagnostics.</summary>
    public static SyntaxTree ParseSyntaxTree(string source) => ParseWithTree(source, keepModule: false).Tree;

    /// <summary>The module of <paramref name="source"/>, as <see cref="TryParse"/>, and the lossless tree of
    /// the same parse.</summary>
    public static (ParsedModule? Module, IReadOnlyList<Diagnostic> Diagnostics, SyntaxTree Tree) TryParseWithTree(string source) =>
        ParseWithTree(source, keepModule: true);

    private static (ParsedModule? Module, IReadOnlyList<Diagnostic> Diagnostics, SyntaxTree Tree) ParseWithTree(
        string source, bool keepModule)
    {
        if (source == null) throw new ArgumentNullException(nameof(source));
        var lexResult = Lexer.Tokenize(source);
        var (diagnostics, green) = Parsing.Parser.ParseModuleWithTree(lexResult.Tokens, source);
        if (lexResult.Diagnostics.Count > 0)
            return (null, lexResult.Diagnostics, new SyntaxTree(source, green, lexResult.Diagnostics));

        var tree = new SyntaxTree(source, green, diagnostics);
        var parsed = keepModule ? BuildModule(tree, diagnostics) : null;
        tree.Module = parsed;
        return (parsed, diagnostics, tree);
    }

    private static ParsedModule? BuildModule(SyntaxTree tree, IReadOnlyList<Diagnostic> diagnostics)
    {
        if (HasErrors(diagnostics) || ModuleSyntax.Of(tree) is not { } syntax)
            return null;
        return new ParsedModule(syntax.Name ?? "", tree, syntax.Location, syntax.IsExtern)
        {
            ImplPaths = syntax.ImplPaths,
        };
    }

    private static bool HasErrors(IReadOnlyList<Diagnostic> diagnostics)
    {
        for (var i = 0; i < diagnostics.Count; i++)
        {
            if (diagnostics[i].Severity == DiagnosticSeverity.Error)
                return true;
        }
        return false;
    }

    public static SyntaxView ParseExpression(string source) =>
        FirstView(ParseFragment(source, static p => p.ParseExprFragment()));

    public static SyntaxView ParseStatement(string source) =>
        FirstView(ParseFragment(source, static p => p.ParseStandaloneStatement()));

    public static SyntaxView ParsePattern(string source) =>
        FirstView(ParseFragment(source, static p => p.ParseStandalonePattern()));

    public static BlockSyntax ParseBlock(string source) =>
        (BlockSyntax)FirstView(ParseFragment(source, static p => p.ParseBlockInternal()));

    public static TypeReferenceSyntax ParseTypeRef(string source) =>
        (TypeReferenceSyntax)FirstView(ParseFragment(source, static p => _ = p.ParseTypeRefInternal()));

    public static IReadOnlyList<string> ParseQualifiedName(string source)
    {
        var tree = ParseFragment(source, static p => p.ParseQualifiedNameParts());
        var node = tree.Root.ChildNode(SyntaxKind.QualifiedName);
        if (node is null)
            return [];
        var parts = new List<string>();
        foreach (var token in node.ChildTokens())
        {
            if (token.Kind is TokenKind.Identifier or TokenKind.TypeIdentifier)
                parts.Add(token.Value);
        }
        return parts;
    }

    public static FieldDeclarationSyntax ParseFieldDecl(string source) =>
        (FieldDeclarationSyntax)FirstView(ParseFragment(source, static p => p.ParseFieldDeclInternal()));

    public static ParameterSyntax ParseParamDecl(string source) =>
        (ParameterSyntax)FirstView(ParseFragment(source, static p => p.ParseParamDeclInternal()));

    public static IReadOnlyList<ParameterSyntax> ParseParamList(string source)
    {
        var tree = ParseFragment(source, static p => p.ParseParamListOrEmpty());
        return FunctionDeclarationSyntax.Parameters(tree.Root);
    }

    public static FieldAssignmentSyntax ParseFieldAssignment(string source) =>
        (FieldAssignmentSyntax)FirstView(ParseFragment(source, static p => p.ParseFieldAssignmentFragment()));

    private static SyntaxTree ParseFragment(string source, Action<Parsing.Parser> production)
    {
        if (source == null) throw new ArgumentNullException(nameof(source));
        return Parsing.Parser.ParseFragment(Tokenize(source), source, production);
    }

    private static SyntaxView FirstView(SyntaxTree tree)
    {
        foreach (var child in tree.Root.ChildNodes())
        {
            if (SyntaxView.Of(child) is { } view)
                return view;
        }
        throw new ParseException("Parse error.");
    }

    private static IReadOnlyList<Token> Tokenize(string source)
    {
        var lexResult = Lexer.Tokenize(source);
        if (lexResult.Diagnostics.Count > 0)
        {
            var d = lexResult.Diagnostics[0];
            throw new ParseException(d.Message, d.Location.Line, d.Location.Column);
        }
        return lexResult.Tokens;
    }
}
