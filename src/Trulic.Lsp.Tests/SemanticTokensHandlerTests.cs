using System;
using System.Linq;
using Trulic.Compiler.Syntax.Parsing;
using Trulic.Lsp.Handlers;

namespace Trulic.Lsp.Tests;

public class SemanticTokensHandlerTests
{
    private static IReadOnlyList<Token> Tokenize(string source) =>
        Lexer.Tokenize(source).Tokens;

    [Fact]
    public void PrivateAndPublicModifiers_HaveExactSemanticTokenEncoding()
    {
        Assert.Equal("modifier", TrulicSemanticTokenTypes.Legend[11]);
        Assert.Equal(new[] { 0, 0, 7, 11, 0 },
            SemanticTokensEncoder.Encode(Tokenize("private")));
        Assert.Equal(new[] { 0, 0, 6, 11, 0 },
            SemanticTokensEncoder.Encode(Tokenize("public")));
    }

    [Fact]
    public void LexicalTokens_LeftToTextMateGrammar_ReturnNullFromMapTokenKind()
    {
        // Keywords, literals, comments, operators, and rationale text are scoped by
        // trulic.tmLanguage.json; emitting flat semantic tokens would clobber escapes,
        // fine-grained keyword scopes, and rationale styling.
        TokenKind[] lexical =
        [
            TokenKind.Module, TokenKind.Shape, TokenKind.Union, TokenKind.Enum,
            TokenKind.Pure, TokenKind.Import, TokenKind.Trait, TokenKind.If,
            TokenKind.Else, TokenKind.Return, TokenKind.Let, TokenKind.Match,
            TokenKind.Check, TokenKind.Verify, TokenKind.True, TokenKind.False,
            TokenKind.Some, TokenKind.None, TokenKind.By, TokenKind.Where,
            TokenKind.ImplKeyword, TokenKind.It, TokenKind.Pipe, TokenKind.RationaleText,
            TokenKind.Ceiling, TokenKind.Floor, TokenKind.HalfUp, TokenKind.Truncate,
            TokenKind.StringLiteral, TokenKind.IntegerLiteral, TokenKind.DecimalLiteral,
            TokenKind.HexLiteral, TokenKind.DocComment, TokenKind.Plus,
            TokenKind.EqualEqual, TokenKind.Arrow,
        ];

        foreach (var kind in lexical)
            Assert.Null(SemanticTokensEncoder.MapTokenKind(kind));
    }

    [Fact]
    public void SemanticIdentifiersAndGenericTypes_MappedToExpectedTypes()
    {
        Assert.Equal(TrulicSemanticTokenTypes.Type, SemanticTokensEncoder.MapTokenKind(TokenKind.TypeIdentifier));
        Assert.Equal(TrulicSemanticTokenTypes.Type, SemanticTokensEncoder.MapTokenKind(TokenKind.List));
        Assert.Equal(TrulicSemanticTokenTypes.Type, SemanticTokensEncoder.MapTokenKind(TokenKind.Map));
        Assert.Equal(TrulicSemanticTokenTypes.Type, SemanticTokensEncoder.MapTokenKind(TokenKind.Option));
        Assert.Equal(TrulicSemanticTokenTypes.Type, SemanticTokensEncoder.MapTokenKind(TokenKind.Result));
        Assert.Equal(TrulicSemanticTokenTypes.Variable, SemanticTokensEncoder.MapTokenKind(TokenKind.Identifier));
    }

    [Fact]
    public void Handle_EmptyDocument_ReturnsEmptyTokens()
    {
        var encoded = SemanticTokensEncoder.Encode([]);
        Assert.Empty(encoded);
    }

    [Fact]
    public void Handle_MultipleTokensSameLine_CorrectDeltaColumns()
    {
        // "type Email: String" — semantic tokens emitted for Email and String on line 0
        var tokens = Tokenize("type Email: String");
        var encoded = SemanticTokensEncoder.Encode(tokens);

        var rows = Decode(encoded);
        Assert.Equal(2, rows.Count);
        Assert.Equal((0, 5, 5, TrulicSemanticTokenTypes.Type), rows[0]);
        Assert.Equal((0, 12, 6, TrulicSemanticTokenTypes.Type), rows[1]);
    }

    [Fact]
    public void Handle_MultiLineSource_CorrectDeltaLines()
    {
        var tokens = Tokenize("type A: String\ntype B: Integer");
        var encoded = SemanticTokensEncoder.Encode(tokens);

        var foundLineJump = false;
        for (var i = 5; i < encoded.Count; i += 5)
        {
            if (encoded[i] > 0)
            {
                foundLineJump = true;
                break;
            }
        }
        Assert.True(foundLineJump, "Should have a delta line jump for multi-line source");
    }

    [Fact]
    public void Handle_EncodedCount_AlwaysMultipleOfFive()
    {
        var sources = new[]
        {
            "module Test",
            "module Test\ntype A: String\ntype B: Integer",
            "pure Foo(x: Integer): Integer { return x; }",
            "module Test\nshape Order { Id: String }",
            "module Test\nunion Status { Draft Paid }",
            "module Test\nenum Channel { Web Store }",
            "",
        };

        foreach (var source in sources)
        {
            var tokens = Tokenize(source);
            var encodedPlain = SemanticTokensEncoder.Encode(tokens);
            Assert.Equal(0, encodedPlain.Count % 5);

            var workspace = new TrulicWorkspace();
            workspace.OpenDocument("file:///inv.trulic", source);
            var encodedRich = SemanticTokensEncoder.Encode(
                workspace.GetTokens("file:///inv.trulic"),
                workspace.GetSymbolTable("file:///inv.trulic"),
                workspace.GetDocumentSource("file:///inv.trulic")?.Tree);
            Assert.Equal(0, encodedRich.Count % 5);
        }
    }

    [Fact]
    public void Handle_StringsNumbersCommentsAndOperators_DoNotEmitCoarseSemanticTokens()
    {
        var source = """
            /// doc comment
            module Test.Lexical

            pure Sample(): String {
                let n = 1_000_000 + 2;
                return "hi\n";
            }
            """;
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument("file:///lex.trulic", source);
        var encoded = SemanticTokensEncoder.Encode(
            workspace.GetTokens("file:///lex.trulic"),
            workspace.GetSymbolTable("file:///lex.trulic"),
            workspace.GetDocumentSource("file:///lex.trulic")?.Tree);

        var types = ExtractTokenTypes(encoded);
        Assert.DoesNotContain(TrulicSemanticTokenTypes.Keyword, types);
        Assert.DoesNotContain(TrulicSemanticTokenTypes.String, types);
        Assert.DoesNotContain(TrulicSemanticTokenTypes.Number, types);
        Assert.DoesNotContain(TrulicSemanticTokenTypes.Comment, types);
        Assert.DoesNotContain(TrulicSemanticTokenTypes.Operator, types);
    }

    [Fact]
    public void Handle_FunctionName_ClassifiedAsFunction_WithSymbolTable()
    {
        var source = """
            module Test.Tokens

            pure Greet(name: String): String {
                return name;
            }
            """;
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument("file:///test.trulic", source);
        var module = workspace.GetDocumentSource("file:///test.trulic")?.Tree;
        var symbolTable = workspace.GetSymbolTable("file:///test.trulic");

        Assert.NotNull(module);
        Assert.NotNull(symbolTable);

        var tokens = workspace.GetTokens("file:///test.trulic");
        var encoded = SemanticTokensEncoder.Encode(tokens, symbolTable, module);

        var tokenTypes = ExtractTokenTypes(encoded);
        Assert.Contains(TrulicSemanticTokenTypes.Function, tokenTypes);
    }

    [Fact]
    public void Handle_ParameterName_ClassifiedAsParameter_WithModule()
    {
        var source = """
            module Test.Tokens

            pure Greet(name: String): String {
                return name;
            }
            """;
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument("file:///test.trulic", source);
        var module = workspace.GetDocumentSource("file:///test.trulic")?.Tree;
        var symbolTable = workspace.GetSymbolTable("file:///test.trulic");

        Assert.NotNull(module);
        Assert.NotNull(symbolTable);

        var tokens = workspace.GetTokens("file:///test.trulic");
        var encoded = SemanticTokensEncoder.Encode(tokens, symbolTable, module);

        var tokenTypes = ExtractTokenTypes(encoded);
        Assert.Contains(TrulicSemanticTokenTypes.Parameter, tokenTypes);
    }

    [Fact]
    public void Handle_EnumAndEnumMember_ClassifiedSemantically()
    {
        var source = """
            module Test.Enums

            enum Channel {
                Web
                Store = 5
            }

            pure Pick(): Channel {
                return Channel.Web;
            }
            """;
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument("file:///enums.trulic", source);
        var tokens = workspace.GetTokens("file:///enums.trulic");
        var encoded = SemanticTokensEncoder.Encode(
            tokens,
            workspace.GetSymbolTable("file:///enums.trulic"),
            workspace.GetDocumentSource("file:///enums.trulic")?.Tree);
        var rows = Decode(encoded);

        var channelTokens = tokens.Where(t => t.Value == "Channel").ToList();
        Assert.Equal(3, channelTokens.Count);
        foreach (var tok in channelTokens)
        {
            var row = rows.Single(r => r.Line == tok.Line - 1 && r.Char == tok.Column - 1);
            Assert.Equal(TrulicSemanticTokenTypes.Enum, row.Type);
        }

        var webTokens = tokens.Where(t => t.Value == "Web").ToList();
        Assert.Equal(2, webTokens.Count);
        foreach (var tok in webTokens)
        {
            var row = rows.Single(r => r.Line == tok.Line - 1 && r.Char == tok.Column - 1);
            Assert.Equal(TrulicSemanticTokenTypes.EnumMember, row.Type);
        }
    }

    [Fact]
    public void Handle_DotMemberSharingBuiltInTypeName_NotClassifiedAsType()
    {
        var source = """
            module Test.Members

            shape Wrapper {
                Date: Date
            }

            pure ReadDate(w: Wrapper): Date {
                return w.Date;
            }
            """;
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument("file:///members.trulic", source);
        var tokens = workspace.GetTokens("file:///members.trulic");
        var encoded = SemanticTokensEncoder.Encode(
            tokens,
            workspace.GetSymbolTable("file:///members.trulic"),
            workspace.GetDocumentSource("file:///members.trulic")?.Tree);
        var rows = Decode(encoded);

        var memberAccessToken = tokens.Last(t => t.Value == "Date");
        var memberRow = rows.Single(r => r.Line == memberAccessToken.Line - 1 && r.Char == memberAccessToken.Column - 1);
        Assert.Equal(TrulicSemanticTokenTypes.Variable, memberRow.Type);
    }

    [Fact]
    public void Handle_EncodeWithoutSymbolTable_BackwardCompatible()
    {
        var source = """
            module Test.Tokens

            pure Greet(name: String): String {
                return name;
            }
            """;
        var tokens = Tokenize(source);

        var encoded = SemanticTokensEncoder.Encode(tokens);
        Assert.True(encoded.Count > 0);
        Assert.Equal(0, encoded.Count % 5);

        var tokenTypes = ExtractTokenTypes(encoded);
        Assert.DoesNotContain(TrulicSemanticTokenTypes.Function, tokenTypes);
        Assert.DoesNotContain(TrulicSemanticTokenTypes.Parameter, tokenTypes);
    }

    [Fact]
    public void Encode_EveryTokenLength_IsPositiveAndSingleLine()
    {
        var source = """
            module M

            rationale {
              first line
              second line
            }

            type T: Integer
            """;
        var tokens = Tokenize(source);
        var lines = source.Replace("\r\n", "\n").Split('\n');

        foreach (var (line, ch, length, _) in Decode(SemanticTokensEncoder.Encode(tokens)))
        {
            Assert.True(length > 0, "token length must be positive");
            Assert.True(
                ch + length <= lines[line].Length,
                $"token at line {line} col {ch} length {length} overruns the {lines[line].Length}-char line");
        }
    }

    [Fact]
    public void EveryKeywordAMemberPositionAccepts_ColoursAsAMember()
    {
        var lexemes = Parser.KeywordMemberNames
            .Select(LexemeOf)
            .OrderBy(n => n, StringComparer.Ordinal)
            .ToArray();

        Assert.NotEmpty(lexemes);

        foreach (var lexeme in lexemes)
        {
            var source = "module T.M\npure F(): Boolean { return x." + lexeme + "(y); }";
            var tokens = Tokenize(source);
            var member = Single(tokens, lexeme);

            Assert.Equal(TrulicSemanticTokenTypes.Function, member.Type);
        }
    }

    [Fact]
    public void ContextualKeywords_HighlightAsKeywordInKeywordPosition_AndIdentifierElsewhere()
    {
        const string source = """
            module T.M

            shape Lease {
              Floor: Integer
              Ceiling: Integer
            }

            enum Side {
              Home
              Away
            }

            pure Transfer(to: Decimal, by: Decimal): Decimal
              verify "p" forall (a, b) where a > 0 { (a, b) == ((a + b) / 2 rounded Floor to 2) }
            {
              return (to + by) / 2 rounded Floor to 2;
            }
            """;
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument("file:///ctx.trulic", source);
        var encoded = SemanticTokensEncoder.Encode(
            workspace.GetTokens("file:///ctx.trulic"),
            workspace.GetSymbolTable("file:///ctx.trulic"),
            workspace.GetSyntaxTree("file:///ctx.trulic"));
        var rows = Decode(encoded);
        var lines = source.Replace("\r\n", "\n").Split('\n');

        int TypeAt(int lineIndex, string word, int occurrence = 0)
        {
            var col = -1;
            for (var i = 0; i <= occurrence; i++)
                col = lines[lineIndex].IndexOf(word, col + 1, StringComparison.Ordinal);
            Assert.True(col >= 0, $"could not find '{word}' on line {lineIndex}");
            var row = Assert.Single(rows, r => r.Line == lineIndex && r.Char == col && r.Length == word.Length);
            return row.Type;
        }

        // Non-keyword positions: shape field, enum member, parameters in signature and body.
        Assert.NotEqual(TrulicSemanticTokenTypes.Keyword, TypeAt(3, "Floor"));
        Assert.NotEqual(TrulicSemanticTokenTypes.Keyword, TypeAt(4, "Ceiling"));
        Assert.Equal(TrulicSemanticTokenTypes.EnumMember, TypeAt(9, "Away"));
        Assert.NotEqual(TrulicSemanticTokenTypes.Keyword, TypeAt(12, "to"));
        Assert.NotEqual(TrulicSemanticTokenTypes.Keyword, TypeAt(12, "by"));
        Assert.Equal(TrulicSemanticTokenTypes.Parameter, TypeAt(15, "to", occurrence: 0));
        Assert.Equal(TrulicSemanticTokenTypes.Parameter, TypeAt(15, "by"));

        // Keyword positions: verify, forall, where, rounded, Floor, to.
        Assert.Equal(TrulicSemanticTokenTypes.Keyword, TypeAt(13, "verify"));
        Assert.Equal(TrulicSemanticTokenTypes.Keyword, TypeAt(13, "forall"));
        Assert.Equal(TrulicSemanticTokenTypes.Keyword, TypeAt(13, "where"));
        Assert.Equal(TrulicSemanticTokenTypes.Keyword, TypeAt(15, "rounded"));
        Assert.Equal(TrulicSemanticTokenTypes.Keyword, TypeAt(15, "Floor"));
        Assert.Equal(TrulicSemanticTokenTypes.Keyword, TypeAt(15, "to", occurrence: 1));
    }

    [Fact]
    public void SymbolFinderAndCompletion_IgnoreContextualKeywordsAndHandleTernary()
    {
        const string source = """
            module T.CtxLsp

            shape Floor {
              Level: Integer
            }

            pure Calc(flag: Boolean, a: Rational): Rational
              verify "calc" {
                (true, 5.00) == 2.50
                (false, 5.00) == 0.00
              }
            {
              return flag ? (a / 2 rounded Floor to 2) : 0.00;
            }
            """;
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument("file:///ctx-lsp.trulic", source);

        // `Floor` on line 3 is the `shape Floor` declaration; `Floor` on line 13 after `rounded` is a keyword.
        var shapeLine = source.Replace("\r\n", "\n").Split('\n');
        var declCol = shapeLine[2].IndexOf("Floor", StringComparison.Ordinal) + 1;
        var kwCol = shapeLine[12].IndexOf("Floor", StringComparison.Ordinal) + 1;
        Assert.NotNull(SymbolFinder.FindSymbolAtPosition(workspace, "file:///ctx-lsp.trulic", 3, declCol));
        Assert.Null(SymbolFinder.FindSymbolAtPosition(workspace, "file:///ctx-lsp.trulic", 13, kwCol));

        // Hover on `impl` in an extern module header must not report module hover.
        const string externMod = "extern module T.Host impl \"Host.impl.cs\"\npublic extern Ping(): Integer";
        var extWorkspace = new TrulicWorkspace();
        extWorkspace.OpenDocument("file:///ext.trulic", externMod);
        var implCol = externMod.IndexOf("impl", StringComparison.Ordinal) + 1;
        Assert.Null(HoverProvider.GetHover(extWorkspace, "file:///ext.trulic", 1, implCol));

        // Completion after `?` and `:` in a ternary expression offers body completions (not top-level or type-only).
        const string incompleteQ = "module T.Q\npure F(flag: Boolean): Integer {\n  return flag ? ";
        var qWorkspace = new TrulicWorkspace();
        qWorkspace.OpenDocument("file:///q.trulic", incompleteQ);
        var qItems = CompletionProvider.GetCompletions(qWorkspace, "file:///q.trulic", 3, 17);
        Assert.Contains(qItems, item => item.Label == "match");
        Assert.DoesNotContain(qItems, item => item.Label == "module");

        const string incompleteColon = "module T.C\npure F(flag: Boolean): Integer {\n  return flag ? 1 : ";
        var cWorkspace = new TrulicWorkspace();
        cWorkspace.OpenDocument("file:///c.trulic", incompleteColon);
        var cItems = CompletionProvider.GetCompletions(cWorkspace, "file:///c.trulic", 3, 21);
        Assert.Contains(cItems, item => item.Label == "match");
        Assert.DoesNotContain(cItems, item => item.Label == "module");

        // Multiline true branch inside ternary before `:` still offers expression completions.
        const string multilineColon = """
            module T.MC
            pure F(flag: Boolean, a: Boolean): Integer {
              return flag ? if (a) {
                1
              } else {
                2
              } : 
            }
            """;
        var mcWorkspace = new TrulicWorkspace();
        mcWorkspace.OpenDocument("file:///mc.trulic", multilineColon);
        var mcItems = CompletionProvider.GetCompletions(mcWorkspace, "file:///mc.trulic", 7, 7);
        Assert.Contains(mcItems, item => item.Label == "match");
        Assert.Contains(mcItems, item => item.Label == "true");
        Assert.DoesNotContain(mcItems, item => item.Label == "module");

        // Ternary `?` and `:` inside a transition target offer expression completions, not transition keywords.
        const string transTernary = """
            module T.TT
            union Lot {
              Empty
              Parked(Slot: Integer)
              transitions {
                init Empty
                Park(flag: Boolean): Empty => (flag ? Parked(1) : Parked(9))
              }
            }
            """;
        var ttWorkspace = new TrulicWorkspace();
        ttWorkspace.OpenDocument("file:///tt.trulic", transTernary);
        var qTransCol = transTernary.Split('\n')[6].IndexOf('?', StringComparison.Ordinal) + 2;
        var ttQItems = CompletionProvider.GetCompletions(ttWorkspace, "file:///tt.trulic", 7, qTransCol);
        Assert.Contains(ttQItems, item => item.Label == "match");
        Assert.DoesNotContain(ttQItems, item => item.Label == "init");
        Assert.DoesNotContain(ttQItems, item => item.Label == "never");

        var colonTransCol = transTernary.Split('\n')[6].LastIndexOf(':') + 2;
        var ttColonItems = CompletionProvider.GetCompletions(ttWorkspace, "file:///tt.trulic", 7, colonTransCol);
        Assert.Contains(ttColonItems, item => item.Label == "match");
        Assert.DoesNotContain(ttColonItems, item => item.Label == "init");
        Assert.DoesNotContain(ttColonItems, item => item.Label == "never");
    }

    [Theory]
    [InlineData("in")]
    [InlineData("exists")]
    [InlineData("forall")]
    [InlineData("to")]
    [InlineData("by")]
    public void ReleasedMemberNames_ColourAsFunctionAfterDotAndVariableElsewhere(string name)
    {
        var memberTokens = Tokenize($"module T.M\npure F(): Boolean {{ return x.{name}(y); }}");
        var member = Single(memberTokens, name);
        Assert.Equal(TrulicSemanticTokenTypes.Function, member.Type);

        var valueTokens = Tokenize($"module T.M\npure F({name}: Integer): Integer {{ return {name}; }}");
        var rows = Decode(SemanticTokensEncoder.Encode(valueTokens));
        var occurrences = valueTokens.Where(t => t.Value == name).ToList();
        Assert.Equal(2, occurrences.Count);
        foreach (var token in occurrences)
        {
            var encoded = rows.Single(row => row.Line == token.Line - 1 && row.Char == token.Column - 1);
            Assert.Equal(TrulicSemanticTokenTypes.Variable, encoded.Type);
        }
    }

    private static List<int> ExtractTokenTypes(IReadOnlyList<int> encoded)
    {
        var types = new List<int>();
        for (var i = 3; i < encoded.Count; i += 5)
            types.Add(encoded[i]);
        return types;
    }

    private static List<(int Line, int Char, int Length, int Type)> Decode(IReadOnlyList<int> encoded)
    {
        var rows = new List<(int, int, int, int)>();
        var line = 0;
        var col = 0;
        for (var i = 0; i + 4 < encoded.Count; i += 5)
        {
            var deltaLine = encoded[i];
            var deltaChar = encoded[i + 1];
            line += deltaLine;
            col = deltaLine == 0 ? col + deltaChar : deltaChar;
            rows.Add((line, col, encoded[i + 2], encoded[i + 3]));
        }
        return rows;
    }

    private static string LexemeOf(TokenKind kind) =>
        Token.Keywords.First(pair => pair.Value == kind).Key;

    private static (int Line, int Char, int Length, int Type) Single(
        IReadOnlyList<Token> tokens, string lexeme)
    {
        var subject = tokens.Single(t => t.Value == lexeme);
        return Decode(SemanticTokensEncoder.Encode(tokens))
            .Single(row => row.Line == subject.Line - 1 && row.Char == subject.Column - 1);
    }
}
