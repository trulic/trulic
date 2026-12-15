using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax.Tree;
using Trulic.Compiler.Syntax.Views;

namespace Trulic.Compiler.Syntax;

public static class TrulicParser
{
    public static ModuleDecl Parse(string source)
    {
        var (module, diagnostics) = TryParse(source);
        if (module is not null)
            return module;

        var error = diagnostics.FirstOrDefault(d => d.Severity == DiagnosticSeverity.Error);
        if (error is not null)
            throw new ParseException(error.Message, error.Location.Line, error.Location.Column);

        throw new ParseException("Parse error.");
    }

    public static ModuleDecl ParseModule(string source) => Parse(source);

    public static (ModuleDecl? Module, IReadOnlyList<Diagnostic> Diagnostics) TryParse(string source)
    {
        var (module, diagnostics, _) = TryParseWithLex(source);
        return (module, diagnostics);
    }

    /// <summary>The module of <paramref name="source"/>, as <see cref="TryParse"/>, without the rules the parser
    /// applies to how code is written (such as a rounded division by 1): only a lexer or grammar error fails it. The
    /// text of a mutation variant parses this way, since no author wrote it.</summary>
    internal static (ModuleDecl? Module, IReadOnlyList<Diagnostic> Diagnostics) TryParseByGrammar(string source)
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

    public static (ModuleDecl? Module, IReadOnlyList<Diagnostic> Diagnostics, LexResult Lex) TryParseWithLex(string source)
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
    public static (ModuleDecl? Module, IReadOnlyList<Diagnostic> Diagnostics, SyntaxTree Tree) TryParseWithTree(string source) =>
        ParseWithTree(source, keepModule: true);

    private static (ModuleDecl? Module, IReadOnlyList<Diagnostic> Diagnostics, SyntaxTree Tree) ParseWithTree(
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

    private static ModuleDecl? BuildModule(SyntaxTree tree, IReadOnlyList<Diagnostic> diagnostics)
    {
        if (HasErrors(diagnostics) || ModuleSyntax.Of(tree) is not { } syntax)
            return null;
        return new ModuleDecl(syntax.Name ?? "", tree, syntax.Location, syntax.IsExtern)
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
