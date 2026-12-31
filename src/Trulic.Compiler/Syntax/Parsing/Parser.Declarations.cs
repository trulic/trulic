using System.Globalization;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Hir;
using Trulic.Compiler.Syntax.Tree;
using Trulic.Compiler.Syntax.Views;

namespace Trulic.Compiler.Syntax.Parsing;

public sealed partial class Parser
{

    private void ParseModuleRoot()
    {
        SkipNewlines();
        using var node = Node(SyntaxKind.Module);

        ParseModuleHeader();
        SkipNewlines();

        while (true)
        {
            if (TryRejectNamespaceClause())
                continue;
            if (Kind != TokenKind.Import)
                break;
            ParseImportDecl();
            SkipNewlines();
        }

        {
            var saved = Mark();
            SkipNonCode();
            if (Kind == TokenKind.Rationale || IsContextual("rationale"))
            {
                ParseRationaleBlock();
                SkipNewlines();
            }
            else
            {
                Reset(saved);
            }
        }

        ParseDeclarations();
    }

    private bool TryRejectNamespaceClause()
    {
        if (Kind != TokenKind.Identifier || Current.Value != "namespace")
            return false;

        using var node = Node(SyntaxKind.RemovedNamespaceClause);
        var clauseLoc = Loc;
        var endColumn = Current.EndColumn;
        Advance();
        if (IsAnyName(Kind))
        {
            endColumn = Current.EndColumn;
            Advance();
            while (Kind == TokenKind.Dot)
            {
                endColumn = Current.EndColumn;
                Advance();
                if (IsAnyName(Kind))
                {
                    endColumn = Current.EndColumn;
                    Advance();
                }
            }
        }
        SkipNewlines();

        _diagnostics.Add(new Diagnostic(
            DiagnosticCodes.NamespaceClauseRemoved,
            "the `namespace` clause has been removed from the language; the emit namespace is " +
            "configured only in trulic.json (`namespace_prefix`)",
            DiagnosticSeverity.Error,
            clauseLoc)
        {
            Label = "removed `namespace` clause",
            Help = "delete the clause, or move its value to `namespace_prefix` in trulic.json",
            Length = endColumn - clauseLoc.Column,
        });
        return true;
    }

    private void ParseModuleHeader()
    {
        using var node = Node(SyntaxKind.ModuleHeader);
        Match(TokenKind.Extern);

        if (Kind != TokenKind.Module)
        {
            var help = Kind switch
            {
                _ when IsAnyName(Kind) && Current.Value == "namespace" =>
                    "the `namespace` clause was removed (ADR-0014); set the emit namespace in " +
                    "trulic.json (`namespace_prefix`), and start the file with `module <Name>`",
                _ when IsAnyName(Kind) && Suggestions.DamerauLevenshtein(Current.Value, "module") <= 2 =>
                    "did you mean `module`?",
                _ => "every Trulic file starts with a module header: `module <Name>`",
            };

            throw Error(
                $"expected `module` at the top of the file, found {DescribeActual(Current)}",
                Current,
                label: "expected `module <Name>` here",
                help: help,
                expected: ["Module"]);
        }
        Advance();

        ParseQualifiedNameParts(
            "to name the module",
            help: "a module is named with a dotted path: `module Orders.Billing`");

        // ADR-0005: extern modules bind their host C# implementation file(s).
        if (IsContextual("impl"))
        {
            using var implClause = Node(SyntaxKind.ImplClause);
            AdvanceContextual(TokenKind.ImplKeyword);
            ExpectImplPath();
            while (Match(TokenKind.Comma))
                ExpectImplPath();
        }

        ParseDecisions();

        void ExpectImplPath() => Expect(
            TokenKind.StringLiteral,
            "after `impl` for the host implementation file",
            help: "impl clauses take quoted paths: `impl \"Security.impl.cs\"`");
    }

    private void ParseImportDecl()
    {
        using var node = Node(SyntaxKind.Import);
        Advance(); // import

        ParseQualifiedNameParts(
            "after `import` for the module path",
            help: "imports name a module path: `import Examples.Shared`");

        if (IsContextual("as"))
        {
            AdvanceContextual(TokenKind.As);
            Expect(TokenKind.TypeIdentifier, "after `as` for the import alias");
        }

        if (Kind == TokenKind.LBrace)
        {
            using var list = Node(SyntaxKind.ImportList);
            Advance();
            SkipNewlines();
            Expect(TokenKind.TypeIdentifier,
                "inside the import list",
                help: "import lists name at least one type: `import Examples.Shared { Money, Quantity }`");
            while (TryConsumeListComma())
            {
                Expect(TokenKind.TypeIdentifier, "after `,` in the import list");
            }
            SkipNewlines();
            Expect(TokenKind.RBrace, "to close the import list");
        }
    }

    private void ParseRationaleBlock()
    {
        using var node = Node(SyntaxKind.Rationale);
        AdvanceContextual(TokenKind.Rationale); // rationale
        Expect(TokenKind.LBrace, "to open the rationale block");
        Expect(TokenKind.RationaleText, "inside the rationale block");
        Expect(TokenKind.RBrace, "to close the rationale block");
    }

    internal static string NormalizeRationale(string text)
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
        var joined = string.Join(
            "\n",
            lines.Select(l => l.Length >= strip ? l.Substring(strip) : l));
        return joined.Trim();
    }

    private void ParseDeclarations()
    {
        SkipNewlines();
        while (Kind != TokenKind.Eof)
        {
            if (TryRejectNamespaceClause())
                continue;

            if (Kind is TokenKind.RBrace or TokenKind.Semicolon
                or TokenKind.RParen or TokenKind.RBracket or TokenKind.Comma)
            {
                if (_lastErrorPos < 0)
                    _ = ExpectedDeclarationError();
                AdvanceAs(SyntaxKind.Error);
                SkipNewlines();
                continue;
            }

            var before = _pos;
            var depth = TreeDepth;
            try
            {
                ParseDeclaration();
            }
            catch (ParseFailureException)
            {
                Recover(depth, before, SyncToDeclaration);
            }
            SkipNewlines();
        }
    }

    private void ParseDeclaration()
    {
        var start = Checkpoint();
        var hasDoc = ParseDocComments();

        var tagStart = _pos;
        var hasTags = false;
        while (Kind == TokenKind.At)
        {
            ParseTagApplication();
            hasTags = true;
            SkipNewlines();
        }

        if (StartsDecisions(_pos))
        {
            if (hasDoc || (hasTags && NextNonNewlineIndex(tagStart + 2) != _pos))
                throw Error("Only one marker tag can precede a decision definition.", Current);
            ParseDecisionDefinition();
            _cst.AbsorbLeading(start);
            return;
        }

        var isPrivate = Kind == TokenKind.Private;
        if (isPrivate)
            Advance();

        ParseDeclarationAfterModifiers(hasDoc, hasTags, isPrivate);
        _cst.AbsorbLeading(start);
    }

    private void ParseDeclarationAfterModifiers(bool hasDoc, bool hasTags, bool isPrivate)
    {
        if (isPrivate && (Kind is TokenKind.Extern or TokenKind.Public or TokenKind.Private
            || IsContextual("tag") || IsContextual("projection")))
        {
            throw Error(
                Kind == TokenKind.Private
                    ? "duplicate `private` modifier"
                    : $"`private` cannot modify {DescribeActual(Current)}",
                Current,
                help: Kind switch
                {
                    TokenKind.Private => "write `private` once",
                    TokenKind.Extern or TokenKind.Public =>
                        "an extern's visibility is `extern` (library-internal) or `public extern` (ADR-0005)",
                    _ => "`private` modifies a `pure` or `contextual` function, a `const`, or a `type`, `shape`, `entity`, `union`, `enum`, `error` or `trait`",
                });
        }

        if (IsContextual("tag"))
        {
            RequireNoTags(hasTags, "tag");
            ParseTagDecl();
            return;
        }

        if (IsContextual("projection"))
        {
            RequireNoDoc(hasDoc, "projection");
            RequireNoTags(hasTags, "projection");
            ParseProjectionDecl();
            return;
        }

        if (IsContextual("const"))
        {
            ParseConstDecl();
            return;
        }

        switch (Kind)
        {
            case TokenKind.Type:
                RequireNoTags(hasTags, "type alias");
                ParseTypeAliasDecl();
                break;
            case TokenKind.Trait:
                RequireNoTags(hasTags, "trait");
                ParseTraitDecl();
                break;
            case TokenKind.Union:
                RequireNoTags(hasTags, "union");
                ParseUnionDecl();
                break;
            case TokenKind.Enum:
                RequireNoTags(hasTags, "enum");
                ParseEnumDecl();
                break;
            case TokenKind.Error:
                RequireNoTags(hasTags, "error");
                ParseErrorDecl();
                break;
            case TokenKind.Shape:
                ParseShapeDecl();
                break;
            case TokenKind.Entity:
                ParseEntityDecl();
                break;
            case TokenKind.Pure:
            case TokenKind.Contextual:
                ParseBodyFunction();
                break;
            case TokenKind.Extern:
            case TokenKind.Public:
                RequireNoTags(hasTags, "function");
                ParseExternFunction();
                break;
            default:
                if (!isPrivate && TryRejectNamespaceClause())
                    return;
                throw ExpectedDeclarationError();
        }
    }

    private ParseFailureException ExpectedDeclarationError()
    {
        var help = Kind switch
        {
            TokenKind.Identifier when Current.Value == "rejects" =>
                "extern functions cannot declare `rejects` — failure paths are expressed in the Result return type",
            TokenKind.Identifier when Current.Value == "implement" =>
                "`implement` blocks live inside the shape or entity that implements the trait",
            _ when IsAnyName(Kind) =>
                Suggestions.ClosestKeyword(Current.Value, Suggestions.DeclarationKeywords) is { } keyword
                    ? $"did you mean `{keyword}`?"
                    : null,
            TokenKind.LBrace =>
                "a stray block here usually means the preceding declaration cannot have a body (extern functions are host-implemented)",
            TokenKind.Module =>
                "a file contains exactly one `module` header, on its first line",
            _ => null,
        };

        if (IsContextual("verify") && Peek().Kind == TokenKind.StringLiteral)
            return MisplacedVerification("outside a declaration");

        return Error(
            $"expected a declaration, found {DescribeActual(Current)}",
            Current,
            label: "expected a module-level declaration here (shape, entity, union, enum, error, trait, type, function, or tag)",
            help: help,
            code: DiagnosticCodes.ExpectedDeclaration);
    }

    private void RequireNoTags(bool hasTags, string declarationKind)
    {
        if (!hasTags)
            return;

        throw Error(
            $"tags cannot be applied to a {declarationKind} declaration",
            Current,
            help: "`@Tag` annotations are only valid on shapes, entities, constants, fields, and functions with bodies");
    }

    private void RequireNoDoc(bool hasDoc, string declarationKind)
    {
        if (!hasDoc)
            return;

        throw Error(
            $"a doc comment cannot be attached to a `{declarationKind}` declaration",
            Current,
            help: "remove the `///` comment or convert it to a regular `//` comment");
    }

    private bool ParseDocComments()
    {
        if (Kind != TokenKind.DocComment)
            return false;

        using var node = Node(SyntaxKind.DocComment);
        while (Kind == TokenKind.DocComment)
        {
            Advance();
            SkipNewlines();
        }
        return true;
    }

    private void ParseTagApplication()
    {
        using var node = Node(SyntaxKind.TagApplication);
        Advance(); // @
        Expect(TokenKind.TypeIdentifier, "after `@` to name the tag");

        if (Kind == TokenKind.LParen)
        {
            using var list = Node(SyntaxKind.TagArgumentList);
            Advance();
            _ = ParseCommaSep(() => _ = ParseFieldAssignmentInternal(), TokenKind.RParen);
            Expect(TokenKind.RParen, "to close the tag arguments");
        }
    }

    internal void ParseQualifiedNameParts(
        string context = "for the qualified name", string? help = null)
    {
        using var node = Node(SyntaxKind.QualifiedName);

        if (!IsAnyName(Kind))
        {
            throw Error(
                $"expected a name {context}, found {DescribeActual(Current)}",
                Current,
                label: "expected a dotted name here",
                help: help,
                expected: ["Identifier"]);
        }
        Advance();

        while (Kind == TokenKind.Dot)
        {
            Advance();
            if (!IsAnyName(Kind))
            {
                throw Error(
                    $"expected a name after `.`, found {DescribeActual(Current)}",
                    Current,
                    help: "remove the trailing `.` or complete the dotted name",
                    expected: ["Identifier"]);
            }
            Advance();
        }
    }

    private void ParseRejectsChannels()
    {
        ParseRejectsChannel();
        while (Kind == TokenKind.Pipe)
        {
            Advance();
            SkipNewlines();
            ParseRejectsChannel();
        }
    }

    private void ParseRejectsChannel()
    {
        var start = Checkpoint();
        var hasTypeArgs = ParseTypeRefInternal();
        if (Kind != TokenKind.Dot || hasTypeArgs)
            return;
        OpenAt(start, SyntaxKind.TypeReference);
        while (Kind == TokenKind.Dot)
        {
            Advance();
            Expect(TokenKind.TypeIdentifier, "after `.` in a `rejects` channel",
                help: "a channel names an error type or one alias rejection: `rejects MathError | Money.Negative`");
        }
        CloseNode();
    }

    internal bool ParseTypeRefInternal()
    {
        using var node = Node(SyntaxKind.TypeReference);

        if (!IsTypeNameStart(Kind)
            && !(Kind == TokenKind.Identifier && Analysis.ForeignTypeSpellings.IsForeign(Current.Value)))
        {
            throw Error(
                $"expected a type, found {DescribeActual(Current)}",
                Current,
                label: "expected a type here",
                help: Kind == TokenKind.Identifier
                    ? "type names start with an uppercase letter (e.g. `String`, `Integer`, `Money`)"
                    : "a type is required here, e.g. `String`, `Integer`, or `List<Order>`",
                expected: ["TypeIdentifier"]);
        }
        Advance();

        var hasTypeArgs = false;
        if (Kind == TokenKind.LessThan)
        {
            using var list = Node(SyntaxKind.TypeArgumentList);
            Advance();
            hasTypeArgs = ParseCommaSep(() => _ = ParseTypeRefInternal(), TokenKind.GreaterThan) > 0;
            Expect(TokenKind.GreaterThan, "to close the generic type arguments",
                help: "generic types are written `List<Item>`, `Result<Value, Error>`");
        }

        return hasTypeArgs;
    }

    private void ParseTypeParamList()
    {
        using var node = Node(SyntaxKind.TypeParameterList);
        Advance(); // <
        _ = ParseCommaSep(
            () => Expect(TokenKind.TypeIdentifier, "for the type parameter name"),
            TokenKind.GreaterThan);
        Expect(TokenKind.GreaterThan, "to close the type parameter list",
            help: "type parameters are written `shape Page<T> { ... }`");
    }

    internal void ParseFieldDeclInternal(bool hasLeadingDoc = false)
    {
        using var node = Node(SyntaxKind.FieldDeclaration);
        if (!hasLeadingDoc)
            ParseDocComments();

        while (Kind == TokenKind.At)
        {
            ParseTagApplication();
            SkipNewlines();
        }

        var name = Expect(TokenKind.TypeIdentifier, "for the field name",
            help: "fields are written `Name: Type` (field names start with an uppercase letter)");
        Expect(TokenKind.Colon, $"after the field name `{name.Value}`",
            help: "fields are written `Name: Type`");
        _ = ParseTypeRefInternal();
        ParseDecisions();
    }

    internal void ParseParamDeclInternal()
    {
        using var node = Node(SyntaxKind.Parameter);

        if (!IsAnyName(Kind))
        {
            throw Error(
                $"expected a parameter name, found {DescribeActual(Current)}",
                Current,
                help: "parameters are written `name: Type`");
        }
        var name = Advance().Value;

        Expect(TokenKind.Colon, $"after the parameter name `{name}`",
            help: "parameters are written `name: Type`");

        while (Kind == TokenKind.At)
            ParseTagApplication();

        _ = ParseTypeRefInternal();
    }

    internal void ParseParamListOrEmpty()
    {
        using var node = Node(SyntaxKind.ParameterList);
        Expect(TokenKind.LParen, "to open the parameter list");
        SkipNewlines();

        if (Kind == TokenKind.RParen)
        {
            Advance();
            return;
        }

        ParseParamDeclInternal();
        while (TryConsumeListComma())
            ParseParamDeclInternal();

        SkipNewlines();
        Expect(TokenKind.RParen, "to close the parameter list");
    }

    private void ParseUsingCapabilities()
    {
        using var node = Node(SyntaxKind.UsingClause);
        AdvanceContextual(TokenKind.Using); // using
        Expect(TokenKind.LBracket, "after `using` to list capabilities",
            help: "capabilities are listed in brackets: `using [Moment, CauseId]`");
        _ = ParseCommaSep(
            () => Expect(TokenKind.TypeIdentifier, "for the capability name"),
            TokenKind.RBracket);
        Expect(TokenKind.RBracket, "to close the capability list");
    }

    private void ParseFulfillsClause()
    {
        using var node = Node(SyntaxKind.FulfillsClause);
        AdvanceContextual(TokenKind.Fulfills); // fulfills
        Expect(TokenKind.LParen, "after `fulfills`",
            help: "fulfills clauses reference tracker IDs: `fulfills(\"JIRA-42\")`");
        Expect(TokenKind.StringLiteral, "for the tracker reference");
        while (Match(TokenKind.Comma))
            Expect(TokenKind.StringLiteral, "for the tracker reference");
        Expect(TokenKind.RParen, "to close the `fulfills` clause");
    }

    private void ParseTypeAliasDecl()
    {
        using var node = Node(SyntaxKind.TypeAliasDeclaration);
        Advance(); // type

        var name = Expect(TokenKind.TypeIdentifier, "after `type` to name the alias",
            help: "type aliases are written `type Name: BaseType`");
        Expect(TokenKind.Colon, $"after the type alias name `{name.Value}`",
            help: "type aliases are written `type Name: BaseType`");
        _ = ParseTypeRefInternal();
        ParseDecisions();

        SkipNewlines();
        while (IsContextual("check"))
        {
            ParseCheckClause();
            SkipNewlines();
        }

        while (IsContextual("verify") || Kind == TokenKind.DocComment)
        {
            var beforeDoc = Mark();
            var verifyStart = Checkpoint();
            ParseDocComments();
            if (!IsContextual("verify"))
            {
                Reset(beforeDoc);
                break;
            }
            ParseFunctionVerifyBlock(alias: true);
            _cst.AbsorbLeading(verifyStart);
            SkipNewlines();
        }
    }

    private void ParseCheckClause(bool inTransition = false)
    {
        using var node = Node(SyntaxKind.CheckClause);
        AdvanceContextual(TokenKind.Check); // check

        string? label = null;
        if (Kind == TokenKind.StringLiteral && !StringContinuesAsCondition(Peek()))
            label = Advance().Value;

        if (label is not null && IsContextual("rejects")
            && Probe(() =>
            {
                var startPos = _pos;
                _ = ParseExpr();
                var consumedOnlyRejects = _pos == startPos + 1;
                SkipNewlines();
                return consumedOnlyRejects && !IsContextual("rejects");
            }))
        {
            throw Error(
                $"expected a condition after the check label `{label}`, found {DescribeActual(Current)}",
                Current,
                help: "a labelled check is written `check \"<label>\" <condition> rejects <error>`");
        }

        _ = ParseExpr();
        SkipNewlines();

        ExpectContextual("rejects", TokenKind.Rejects, "after the check condition",
            help: "check clauses are written `check <condition> rejects <error> [because \"reason\"]`");
        _ = ParseTernary(allowWith: !inTransition);

        var saved = Mark();
        SkipNewlines();
        if (IsContextual("because"))
        {
            using var becauseClause = Node(SyntaxKind.BecauseClause);
            AdvanceContextual(TokenKind.Because);
            Expect(TokenKind.StringLiteral, "after `because` to state the reason",
                help: "the reason is a quoted string: `because \"total must be positive\"`");
        }
        else
        {
            Reset(saved);
        }
        ParseDecisions();
    }

    internal static bool StringContinuesAsCondition(Token afterString) =>
        afterString.Kind is TokenKind.Dot or TokenKind.LBracket or TokenKind.Minus
        || (SpellsItself(afterString) && HirReader.StringTakesOperator(afterString.Value));

    private static bool SpellsItself(Token token)
    {
        var lexed = Lexer.Tokenize(token.Value);
        return lexed.Diagnostics.Count == 0
            && lexed.Tokens.Count > 0
            && lexed.Tokens[0].Kind == token.Kind;
    }

    private void ParseTraitDecl()
    {
        using var node = Node(SyntaxKind.TraitDeclaration);
        Advance(); // trait

        var name = Expect(TokenKind.TypeIdentifier, "after `trait` to name it");
        ParseDecisions(beforeBrace: true);
        Expect(TokenKind.LBrace, $"to open the body of trait `{name.Value}`");
        SkipNewlines();

        while (CanStartFieldDecl())
        {
            ParseFieldDeclInternal();
            if (!ConsumeMemberSep())
                break;
        }

        SkipNewlines();
        ExpectTerminator(TokenKind.RBrace, $"to close trait `{name.Value}`");
    }

    private bool CanStartFieldDecl() =>
        Kind is TokenKind.DocComment or TokenKind.At or TokenKind.TypeIdentifier;

    private void ParseUnionDecl()
    {
        using var node = Node(SyntaxKind.UnionDeclaration);
        Advance(); // union

        var name = Expect(TokenKind.TypeIdentifier, "after `union` to name it");

        if (Kind == TokenKind.LessThan)
            ParseTypeParamList();

        if (Kind == TokenKind.LParen)
        {
            using (Node(SyntaxKind.UnionTypeCases))
            {
                Advance();
                SkipNewlines();
                if (Kind == TokenKind.RParen)
                {
                    throw Error(
                        $"union `{name.Value}` lists no type in its cases",
                        Current,
                        help: $"list the types the union holds: `union {name.Value}(Card, Invoice)`, or drop the parentheses");
                }
                _ = ParseCommaSep(() => _ = ParseTypeRefInternal(), TokenKind.RParen);
                SkipNewlines();
                Expect(TokenKind.RParen, $"to close the type cases of union `{name.Value}`");
            }
            ParseDecisions();
            if (InlineCasesFollow())
                ParseVariantBody("union", name.Value, markedHeader: true);
            return;
        }

        ParseVariantBody("union", name.Value);
    }

    private bool InlineCasesFollow()
    {
        var i = _pos;
        while (TokenAt(i).Kind == TokenKind.Newline)
            i++;
        if (TokenAt(i).Kind != TokenKind.LBrace)
            return false;
        SkipNewlines();
        return true;
    }

    private void ParseErrorDecl()
    {
        using var node = Node(SyntaxKind.ErrorDeclaration);
        Advance(); // error

        var name = Expect(TokenKind.TypeIdentifier, "after `error` to name it");
        ParseVariantBody("error", name.Value);
    }

    private void ParseVariantBody(string kind, string name, bool markedHeader = false)
    {
        if (!markedHeader)
            ParseDecisions(beforeBrace: true);
        Expect(TokenKind.LBrace, $"to open the body of {kind} `{name}`",
            help: $"{kind} declarations list their variants in braces: `{kind} {name} {{ VariantA, VariantB }}`");
        SkipNewlines();

        if (Kind == TokenKind.RBrace)
        {
            throw Error(
                $"{kind} `{name}` must declare at least one variant",
                Current,
                help: $"add variant names inside the braces: `{kind} {name} {{ NotFound, Invalid }}`");
        }

        ParseUnionVariant();
        while (true)
        {
            if (!ConsumeMemberSep())
                break;
            if (!VariantFollows())
                break;
            ParseUnionVariant();
        }

        SkipNewlines();
        var transitionsStart = Checkpoint();
        var beforeDoc = Mark();
        ParseDocComments();
        if (kind == "union" && Kind == TokenKind.TypeIdentifier)
            throw Error($"Expected a separator before `{Current.Value}` in union `{name}`. Put each case on its own line.", Current);
        if (IsContextual("transitions") && kind == "union")
        {
            ParseTransitionsBlock(unionHost: true);
            _cst.AbsorbLeading(transitionsStart);
            SkipNonCode();
        }
        else
        {
            Reset(beforeDoc);
            SkipNonCode();
        }
        ExpectTerminator(TokenKind.RBrace, $"to close {kind} `{name}`");
    }

    private bool VariantFollows()
    {
        var i = _pos;
        while (TokenAt(i).Kind is TokenKind.DocComment or TokenKind.Newline)
            i++;
        return TokenAt(i).Kind == TokenKind.TypeIdentifier;
    }

    private void ParseUnionVariant()
    {
        using var node = Node(SyntaxKind.UnionVariant);
        ParseDocComments();
        var name = Expect(TokenKind.TypeIdentifier, "for the variant name",
            help: "variant names start with an uppercase letter");

        if (Kind == TokenKind.LParen)
        {
            using var list = Node(SyntaxKind.VariantFieldList);
            Advance();
            _ = ParseCommaSep(ParseVariantField, TokenKind.RParen);
            Expect(TokenKind.RParen, $"to close the fields of variant `{name.Value}`");
        }
        ParseDecisions();
    }

    private void ParseEnumDecl()
    {
        using var node = Node(SyntaxKind.EnumDeclaration);
        Advance(); // enum

        var name = Expect(TokenKind.TypeIdentifier, "after `enum` to name it");

        ParseDecisions(beforeBrace: true);
        Expect(TokenKind.LBrace, $"to open the body of enum `{name.Value}`",
            help: $"enum declarations list their members in braces: `enum {name.Value} {{ Active, Closed }}`");
        SkipNewlines();

        if (Kind == TokenKind.RBrace)
        {
            throw Error(
                $"enum `{name.Value}` must declare at least one member",
                Current,
                help: $"add member names inside the braces: `enum {name.Value} {{ Active, Closed }}`");
        }

        ParseEnumMember(name.Value);
        while (true)
        {
            if (!ConsumeMemberSep())
                break;
            if (!VariantFollows())
                break;
            ParseEnumMember(name.Value);
        }

        SkipNonCode();
        ExpectTerminator(TokenKind.RBrace, $"to close enum `{name.Value}`");
    }

    private void ParseEnumMember(string enumName)
    {
        using var node = Node(SyntaxKind.EnumMember);
        ParseDocComments();
        var name = Expect(TokenKind.TypeIdentifier, "for the member name",
            help: "enum member names start with an uppercase letter");

        if (Kind == TokenKind.LParen)
        {
            throw Error(
                $"enum member `{name.Value}` cannot carry fields",
                Current,
                label: "enums are closed sets of named constants",
                help: $"a case that carries data is a union variant: `union {enumName} {{ {name.Value}(...) }}`",
                code: DiagnosticCodes.EnumMemberPayload);
        }

        if (Kind == TokenKind.Equals)
        {
            using var discriminantNode = Node(SyntaxKind.EnumDiscriminant);
            Advance();
            var literal = Expect(TokenKind.IntegerLiteral, $"for the discriminant of enum member `{name.Value}`",
                help: "a discriminant is a whole number: `Active = 1`");
            if (!long.TryParse(literal.Value, NumberStyles.None, CultureInfo.InvariantCulture, out _))
            {
                throw Error(
                    $"discriminant `{literal.Value}` of enum member `{name.Value}` is out of range",
                    literal,
                    help: $"a discriminant is a whole number no larger than {EnumDeclarationSyntax.MaxDiscriminant}");
            }
        }

        if (IsContextual("as"))
        {
            using var aliasNode = Node(SyntaxKind.EnumAlias);
            AdvanceContextual(TokenKind.As);
            Expect(TokenKind.StringLiteral, $"for the alias of enum member `{name.Value}`",
                help: "an alias is a string literal: `PastDue as \"past_due\"`");
        }
        ParseDecisions();
    }

    private void ParseVariantField()
    {
        using var node = Node(SyntaxKind.FieldDeclaration);
        while (Kind == TokenKind.At)
            ParseTagApplication();

        var name = Expect(TokenKind.TypeIdentifier, "for the variant field name");
        Expect(TokenKind.Colon, $"after the variant field name `{name.Value}`",
            help: "variant fields are written `Name: Type`");
        _ = ParseTypeRefInternal();
        ParseDecisions();
    }

    private void ParseShapeDecl()
    {
        using var node = Node(SyntaxKind.ShapeDeclaration);
        Advance(); // shape

        var name = Expect(TokenKind.TypeIdentifier, "after `shape` to name it");

        if (Kind == TokenKind.LessThan)
            ParseTypeParamList();

        if (Kind == TokenKind.Colon)
            ParseTraitImplList();

        ParseShapeBody("shape", name.Value);
    }

    private void ParseEntityDecl()
    {
        using var node = Node(SyntaxKind.EntityDeclaration);
        Advance(); // entity

        var name = Expect(TokenKind.TypeIdentifier, "after `entity` to name it");

        if (Kind == TokenKind.LessThan)
            ParseTypeParamList();

        // Optional explicit identity clause: entity Order(Id, Region) { ... }
        if (Kind == TokenKind.LParen)
        {
            using var identityClause = Node(SyntaxKind.IdentityClause);
            Advance();
            Expect(TokenKind.TypeIdentifier, "for the identity field name",
                help: "identity clauses list one or more fields: `entity Order(Id) { ... }`");
            while (Match(TokenKind.Comma))
                Expect(TokenKind.TypeIdentifier, "for the identity field name");
            Expect(TokenKind.RParen, "to close the identity clause");
        }

        if (Kind == TokenKind.Colon)
            ParseTraitImplList();

        ParseShapeBody("entity", name.Value);
    }

    private void ParseTraitImplList()
    {
        using var node = Node(SyntaxKind.TraitList);
        Advance(); // colon
        _ = ParseTypeRefInternal();
        while (Match(TokenKind.Comma))
            _ = ParseTypeRefInternal();
    }

    private void ParseShapeBody(string kind, string name)
    {
        ParseDecisions(beforeBrace: true);
        Expect(TokenKind.LBrace, $"to open the body of {kind} `{name}`");
        SkipNewlines();

        while (Kind != TokenKind.RBrace && Kind != TokenKind.Eof)
        {
            var before = _pos;
            var depth = TreeDepth;
            try
            {
                ParseShapeMember();
            }
            catch (ParseFailureException)
            {
                Recover(depth, before, SyncToMember);
            }

            if (!ConsumeMemberSep())
                break;
        }

        SkipNewlines();
        ExpectTerminator(TokenKind.RBrace, $"to close {kind} `{name}`");
    }

    private void ParseShapeMember()
    {
        var start = Checkpoint();
        var hasDoc = ParseDocComments();
        if (IsContextual("transitions"))
        {
            ParseTransitionsBlock();
        }
        else if (IsContextual("example"))
        {
            ParseExampleBlock();
        }
        else if (!hasDoc && IsContextual("implement"))
        {
            ParseImplementBlock();
        }
        else if (!hasDoc && IsContextual("check"))
        {
            ParseCheckClause();
        }
        else if (hasDoc && (IsAnyName(Kind) || Kind == TokenKind.At)
            && !IsContextual("transitions") && !IsContextual("implement") && !IsContextual("check"))
        {
            ParseFieldDeclInternal(hasLeadingDoc: true);
        }
        else if (hasDoc)
        {
            throw Error(
                "a doc comment in a shape or entity must describe a field, an example, or its transitions",
                Current,
                help: "move the comment before a field, an `example` block, or the `transitions` block, or use `//` for a regular comment");
        }
        else
        {
            ParseFieldDeclInternal();
        }
        _cst.AbsorbLeading(start);
    }

    private void ParseExampleBlock()
    {
        using var node = Node(SyntaxKind.ExampleBlock);
        AdvanceContextual(TokenKind.Example); // example

        var name = Expect(TokenKind.TypeIdentifier, "after `example` to name it",
            help: "examples are named values: `example Standard { Sku: \"WIDGET-001\" }`");
        if (Kind == TokenKind.Colon)
        {
            Advance();
            _ = ParseTypeRefInternal();
        }
        ParseDecisions(beforeBrace: true);
        Expect(TokenKind.LBrace, $"to open example `{name.Value}`");
        SkipNewlines();

        while (IsAnyName(Kind))
        {
            _ = ParseFieldAssignmentInternal();
            if (!ConsumeMemberSep())
                break;
        }

        SkipNewlines();
        ExpectTerminator(TokenKind.RBrace, $"to close example `{name.Value}`");
    }

    private void ParseImplementBlock()
    {
        using var node = Node(SyntaxKind.ImplementBlock);
        AdvanceContextual(TokenKind.Implement); // implement

        var traitName = Expect(TokenKind.TypeIdentifier, "after `implement` to name the trait",
            help: "implement blocks map shape fields to trait fields: `implement Taxable { Total = OrderTotal }`");
        Expect(TokenKind.LBrace, $"to open the implement block for `{traitName.Value}`");
        SkipNewlines();

        if (Kind == TokenKind.RBrace)
        {
            throw Error(
                $"the implement block for `{traitName.Value}` must contain at least one field mapping",
                Current,
                help: "map each trait field to a shape field: `TraitField = ShapeField`");
        }

        ParseFieldAliasMapping();
        while (true)
        {
            if (!ConsumeMemberSep())
                break;
            if (Kind == TokenKind.RBrace)
                break;
            ParseFieldAliasMapping();
        }

        SkipNewlines();
        ExpectTerminator(TokenKind.RBrace, $"to close the implement block for `{traitName.Value}`");
    }

    private void ParseFieldAliasMapping()
    {
        using var node = Node(SyntaxKind.FieldAliasMapping);
        var traitField = Expect(TokenKind.TypeIdentifier, "for the trait field name");
        Expect(TokenKind.Equals, $"after the trait field `{traitField.Value}`",
            help: "mappings are written `TraitField = ShapeField.Path`");
        _ = ParseDottedNamePath();
    }

    private void ParseTagDecl()
    {
        using var node = Node(SyntaxKind.TagDeclaration);
        AdvanceContextual(TokenKind.Tag); // tag

        var name = Expect(TokenKind.TypeIdentifier, "after `tag` to name it",
            help: "tags are declared `tag Name`, `tag Name propagates`, `tag Name redacts`, or `tag Name { Field: Type }`");

        var propagates = MatchContextual("propagates", TokenKind.Propagates);
        var redacts = MatchContextual("redacts", TokenKind.Redacts);
        if (IsContextual("blocks"))
        {
            if (!propagates)
                throw Error("`blocks` requires `propagates`", Current,
                    help: "write `tag Name propagates blocks [Destination]`");
            AdvanceContextual(TokenKind.Blocks);
            Expect(TokenKind.LBracket, "after `blocks` to list destination tags",
                help: "write the destination tags in brackets, as in `blocks [Analytics]`");
            using (Newlines(NewlineMode.Whitespace))
            {
                if (Kind == TokenKind.RBracket)
                    throw Error("Expected at least one destination tag in `blocks`", Current);
                _ = ParseCommaSep(() => Expect(TokenKind.TypeIdentifier, "for the destination tag"), TokenKind.RBracket);
            }
            Expect(TokenKind.RBracket, "to close the destination tag list");
        }
        ParseDecisions();
        if (propagates || redacts) return;

        if (Kind == TokenKind.LBrace)
        {
            Advance();
            SkipNewlines();
            while (CanStartFieldDecl())
            {
                ParseFieldDeclInternal();
                if (!ConsumeMemberSep())
                    break;
            }
            SkipNewlines();
            ExpectTerminator(TokenKind.RBrace, $"to close tag `{name.Value}`");
        }
    }

    private void ParseConstDecl()
    {
        using (Newlines(NewlineMode.Whitespace))
        {
            using var node = Node(SyntaxKind.ConstDeclaration);
            AdvanceContextual(TokenKind.Const); // const

            var name = Expect(TokenKind.TypeIdentifier, "after `const` to name the constant",
                help: "constants are written `const Name: Type = value` (names start with an uppercase letter)");
            Expect(TokenKind.Colon, $"after the constant name `{name.Value}`",
                help: "constants are written `const Name: Type = value`");
            _ = ParseTypeRefInternal();
            Expect(TokenKind.Equals, $"to give the constant `{name.Value}` its value",
                help: "constants are written `const Name: Type = value`");
            SkipNewlines();
            _ = ParseExpr();
            ParseDecisions();
        }
    }

    private void ParseProjectionDecl()
    {
        using var node = Node(SyntaxKind.ProjectionDeclaration);
        AdvanceContextual(TokenKind.Projection); // projection

        var name = Expect(TokenKind.TypeIdentifier, "after `projection` to name it");
        ExpectContextual("handles", TokenKind.Handles, $"after the projection name `{name.Value}`",
            help: "projections declare the event union they fold: `projection Dashboard handles OrderEvent { ... }`");
        _ = ParseTypeRefInternal();

        if (IsContextual("rejects"))
        {
            AdvanceContextual(TokenKind.Rejects);
            _ = ParseTypeRefInternal();
        }

        ParseDecisions(beforeBrace: true);
        Expect(TokenKind.LBrace, $"to open projection `{name.Value}`");
        SkipNewlines();

        // Required init block.
        using (Node(SyntaxKind.ProjectionInit))
        {
            ExpectContextual("init", TokenKind.Init, $"to open the initial state of projection `{name.Value}`",
                help: "every projection starts with an `init { Field: value, ... }` block");
            Expect(TokenKind.LBrace, "after `init`");
            SkipNewlines();
            while (IsAnyName(Kind))
            {
                _ = ParseFieldAssignmentInternal();
                if (!ConsumeMemberSep())
                    break;
            }
            SkipNewlines();
            ExpectTerminator(TokenKind.RBrace, "to close the `init` block");
        }

        SkipNewlines();

        // When handlers.
        while (IsContextual("when"))
        {
            ParseWhenHandler();
            if (!ConsumeMemberSep())
                break;
        }

        SkipNewlines();

        // Verify blocks.
        while (IsContextual("verify") || Kind == TokenKind.DocComment)
        {
            var verifyStart = Checkpoint();
            ParseDocComments();
            if (!IsContextual("verify"))
                throw Error(
                    "a doc comment in a projection must describe a verify block",
                    Current,
                    help: "move the comment before a `verify` block, or use `//` for a regular comment");
            ParseProjectionVerifyBlock();
            _cst.AbsorbLeading(verifyStart);
            SkipNewlines();
        }

        SkipNewlines();
        ExpectTerminator(TokenKind.RBrace, $"to close projection `{name.Value}`");
    }

    private void ParseWhenHandler()
    {
        using var node = Node(SyntaxKind.WhenHandler);
        AdvanceContextual(TokenKind.When); // when

        var variant = Expect(TokenKind.TypeIdentifier, "after `when` to name the event variant",
            help: "handlers are written `when VariantName(binding) { ... }`");
        Expect(TokenKind.LParen, $"after the variant name `{variant.Value}` to bind the event");
        Expect(TokenKind.Identifier, "for the event binding name",
            help: "the binding is a lowercase name: `when OrderSubmitted(evt) { ... }`");
        Expect(TokenKind.RParen, "to close the event binding");

        ParseBlockInternal();
    }

    private void ParseBodyFunction()
    {
        using var node = Node(SyntaxKind.FunctionDeclaration);
        var kindToken = Advance(); // pure | contextual

        var name = Expect(TokenKind.TypeIdentifier, $"after `{kindToken.Value}` to name the function",
            help: "function names start with an uppercase letter: `pure CalculateTotal(...)`");
        RejectGenericFunction(name.Value);
        ParseParamListOrEmpty();
        Expect(TokenKind.Colon, $"after the parameters of `{name.Value}` for its return type",
            help: "function signatures are written `Name(params): ReturnType`");
        ParseReturnTags();
        _ = ParseTypeRefInternal();
        SkipNewlines();

        var hasRejects = false;
        var hasCapabilities = false;
        var hasFulfills = false;

        while (true)
        {
            if (IsContextual("rejects"))
            {
                if (hasRejects)
                    throw DuplicateSignatureClause("rejects");

                using var rejectsClause = Node(SyntaxKind.RejectsClause);
                hasRejects = true;
                AdvanceContextual(TokenKind.Rejects);
                ParseRejectsChannels();
            }
            else if (IsContextual("using"))
            {
                if (hasCapabilities)
                    throw DuplicateSignatureClause("using");

                hasCapabilities = true;
                ParseUsingCapabilities();
            }
            else if (IsContextual("fulfills"))
            {
                if (hasFulfills)
                    throw DuplicateSignatureClause("fulfills");

                hasFulfills = true;
                ParseFulfillsClause();
            }
            else if (IsContextual("check"))
            {
                ParseCheckClause();
            }
            else if (IsContextual("verify") || Kind == TokenKind.DocComment)
            {
                var verifyStart = Checkpoint();
                ParseDocComments();
                if (!IsContextual("verify"))
                    throw Error(
                        "a doc comment in a function signature must describe a verify block",
                        Current,
                        help: "move the comment above a `verify` block last inside the body, or use `//` for a regular comment");
                ParseFunctionVerifyOrForall();
                _cst.AbsorbLeading(verifyStart);
            }
            else if (IsRemovedClaimKeyword())
            {
                throw RemovedClaimKeyword();
            }
            else
            {
                break;
            }
            SkipNewlines();
        }

        ParseDecisions(beforeBrace: true);
        if (Kind != TokenKind.LBrace)
        {
            throw Error(
                $"expected `{{` to start the body of `{name.Value}`, found {DescribeActual(Current)}",
                Current,
                label: "expected the function body here",
                help: $"`{kindToken.Value}` functions require a body; declare the function `extern` if it is implemented by the host");
        }
        ParseFunctionBody();
    }

    /// <summary>A function body: its statements, then its verify and <c>forall</c> blocks. The blocks are children
    /// of the body's <see cref="SyntaxKind.Block"/> but are no statements, so they never run or see a local.</summary>
    private void ParseFunctionBody()
    {
        using (Newlines(NewlineMode.Whitespace))
        {
            using var node = Node(SyntaxKind.Block);
            Expect(TokenKind.LBrace, "to open the block");
            SkipNewlines();

            var verifying = false;
            while (Kind != TokenKind.RBrace && Kind != TokenKind.Eof && !AtDeclarationLine)
            {
                var before = _pos;
                var depth = TreeDepth;
                try
                {
                    if (StartsVerification())
                    {
                        verifying = true;
                        var verifyStart = Checkpoint();
                        ParseDocComments();
                        // Rows are items: a line break ends one, as it does before a body.
                        using (Newlines(NewlineMode.Separator))
                            ParseFunctionVerifyOrForall();
                        _cst.AbsorbLeading(verifyStart);
                    }
                    else if (verifying && Kind != TokenKind.DocComment)
                    {
                        _ = Error(
                            $"expected a `verify` block or `}}` after the verification, found {DescribeActual(Current)}",
                            Current,
                            label: "a statement after the verification",
                            help: "move the statement above the first `verify` block: a function's verification comes last in its body",
                            code: DiagnosticCodes.VerificationOutOfPlace);
                        // The whole statement is the one error; it stays out of the body's statements.
                        using (Node(SyntaxKind.Error))
                            ParseBlockItem();
                    }
                    else
                    {
                        ParseBlockItem();
                    }
                }
                catch (ParseFailureException)
                {
                    if (_speculationDepth > 0)
                        throw;
                    Recover(depth, before, () => SyncToStatement(before));
                }
                SkipNewlines();
            }

            ExpectTerminator(TokenKind.RBrace, "to close the block");
        }
    }

    /// <summary>Whether a <c>verify "…"</c> block starts here, after any <c>///</c> comments.</summary>
    private bool StartsVerification()
    {
        var offset = 0;
        while (Peek(offset).Kind is TokenKind.DocComment or TokenKind.Newline)
            offset++;
        return IsContextual("verify", offset) && Peek(offset + 1).Kind is TokenKind.StringLiteral or TokenKind.LBrace;
    }

    private ParseFailureException MisplacedVerification(string where) =>
        Error(
            $"a `verify` block cannot appear {where}",
            Current,
            label: "verification out of place",
            help: "put each `verify` block of a function last inside its body, after every statement",
            code: DiagnosticCodes.VerificationOutOfPlace);

    private void RejectGenericFunction(string functionName)
    {
        if (Kind != TokenKind.LessThan)
            return;

        throw Error(
            $"function `{functionName}` declares type parameters, but generic functions are not allowed",
            Current,
            label: "type parameters are not allowed on a function",
            help: "type parameters are introduced only by `shape`, `union`, or `entity` declarations "
                + "(§3.9.1, data-not-logic); a function signature may mention only concrete instantiations "
                + $"— write `{functionName}(...)` over a concrete type such as `Page<Order>`",
            code: DiagnosticCodes.GenericFunctionForbidden);
    }

    private ParseFailureException DuplicateSignatureClause(string clause) =>
        Error(
            $"duplicate `{clause}` clause in function signature",
            Current,
            help: $"keep a single `{clause}` clause on each function signature");

    private void ParseExternFunction()
    {
        using var node = Node(SyntaxKind.FunctionDeclaration);
        Match(TokenKind.Public);

        if (Kind != TokenKind.Extern)
        {
            throw Error(
                $"expected `extern` after `public`, found {DescribeActual(Current)}",
                Current,
                help: "`public` is only valid on extern functions (ADR-0005): `public extern Sha256(...): String`");
        }
        Advance();

        var name = Expect(TokenKind.TypeIdentifier, "after `extern` to name the function");
        RejectGenericFunction(name.Value);
        ParseParamListOrEmpty();
        Expect(TokenKind.Colon, $"after the parameters of `{name.Value}` for its return type",
            help: "function signatures are written `Name(params): ReturnType`");
        ParseReturnTags();
        _ = ParseTypeRefInternal();
        ParseDecisions();
        SkipNewlines();

        var hasBecause = false;
        while (true)
        {
            if (IsContextual("because"))
            {
                if (hasBecause)
                    throw DuplicateSignatureClause("because");

                using var becauseClause = Node(SyntaxKind.BecauseClause);
                hasBecause = true;
                AdvanceContextual(TokenKind.Because);
                Expect(TokenKind.StringLiteral,
                    "after `because` to state what the domain relies on in the host implementation");
            }
            else if (IsContextual("check"))
                ParseCheckClause();
            else if (IsContextual("verify") || Kind == TokenKind.DocComment)
            {
                var beforeDoc = Mark();
                var verifyStart = Checkpoint();
                ParseDocComments();
                if (!IsContextual("verify"))
                {
                    Reset(beforeDoc);
                    break;
                }
                ParseFunctionVerifyOrForall();
                _cst.AbsorbLeading(verifyStart);
            }
            else if (IsRemovedClaimKeyword())
                throw RemovedClaimKeyword();
            else
                break;
            SkipNewlines();
        }
    }

    private void ParseReturnTags()
    {
        while (Kind == TokenKind.At)
            ParseTagApplication();
    }

    private enum VerifyExpectationSet
    {
        Full,
        Command,
        Transition,
    }

    private void ParseFunctionVerifyOrForall()
    {
        if (IsForallVerify())
            ParseForallBlock();
        else
            ParseFunctionVerifyBlock();
    }

    private bool IsForallVerify()
    {
        var offset = 1;
        if (Peek(offset).Kind != TokenKind.StringLiteral)
            return false;
        offset++;
        if (IsContextual("fulfills", offset))
        {
            offset++;
            if (Peek(offset).Kind != TokenKind.LParen)
                return false;
            var depth = 0;
            do
            {
                var kind = Peek(offset).Kind;
                if (kind == TokenKind.LParen) depth++;
                else if (kind == TokenKind.RParen) depth--;
                else if (kind is TokenKind.Eof or TokenKind.LBrace) return false;
                offset++;
            }
            while (depth > 0);
        }
        while (Peek(offset).Kind == TokenKind.Newline) offset++;
        if (IsContextual("because", offset) && Peek(offset + 1).Kind == TokenKind.StringLiteral)
        {
            offset += 2;
            while (Peek(offset).Kind == TokenKind.Newline) offset++;
        }
        return IsContextual("forall", offset);
    }

    private bool IsRemovedClaimKeyword() =>
        Kind == TokenKind.Identifier
        && Current.Value is "proof" or "conjecture"
        && Peek().Kind == TokenKind.StringLiteral;

    private ParseFailureException RemovedClaimKeyword() =>
        Error(
            $"`{Current.Value}` is not a keyword; a universal claim is a `verify` block with `forall`",
            Current,
            help: $"write `verify \"{Peek().Value}\" forall (...) {{ ... }}`: Z3 proves it, or samples it when Z3 refuses");

    private void ParseFunctionVerifyBlock(bool alias = false)
    {
        using var node = Node(SyntaxKind.VerifyBlock);
        AdvanceContextual(TokenKind.Verify); // verify

        ParseVerifyHeader();
        SkipNewlines();

        InVerifyBlock(() =>
        {
            if (IsContextual("assert"))
                throw LawOutsideForall(alias);
            while (Kind == TokenKind.LParen || IsContextual("it"))
            {
                ParseFunctionVerifyAssertion();
                if (Kind != TokenKind.Newline)
                    break;
                SkipNewlines();
                if (IsContextual("assert"))
                    throw LawOutsideForall(alias);
            }
        });

        SkipNewlines();
        ExpectTerminator(TokenKind.RBrace, "to close the verify block");
    }

    private ParseFailureException LawOutsideForall(bool alias) =>
        alias
            ? Error(
                "an `assert` law is a claim about a function; an alias's verify rows check its construction",
                Current,
                help: "write a construction row: `(value) == value` or `(value) rejects Error.Member`")
            : Error(
                "an `assert` law states a claim for every input, so it belongs in a `verify … forall` block",
                Current,
                help: "write the law in a `verify \"...\" forall (...) { assert ... }` block, or state an example here: `(inputs) == expected`");

    private void ParseVerifyHeader()
    {
        ParseClaimHeader();
        if (IsContextual("forall"))
            throw Error(
                "`forall` is only allowed on a function's or a `transitions` block's `verify` block",
                Current,
                help: "state the universal claim on the function or the transition it is about, or write example rows here: `verify \"...\" { ... }`");
        ParseDecisions(beforeBrace: true);
        Expect(TokenKind.LBrace, "to open the verify block");
    }

    private void ParseClaimHeader()
    {
        ExpectVerifyName();
        if (IsContextual("fulfills"))
            ParseFulfillsClause();
        if (NextPastNewlinesIsContextual("because"))
        {
            SkipNewlines();
            using var clause = Node(SyntaxKind.BecauseClause);
            AdvanceContextual(TokenKind.Because);
            Expect(TokenKind.StringLiteral, "after `because` to state the reason");
            SkipNewlines();
        }
        else if (NextPastNewlinesIsContextual("forall"))
            SkipNewlines();
    }

    private void ExpectVerifyName() =>
        Expect(TokenKind.StringLiteral, "after `verify` to name the case",
            help: "verify blocks are named with a string: `verify \"description\" { ... }`");

    private void ParseFunctionVerifyAssertion(bool forall = false)
    {
        using var node = Node(SyntaxKind.VerifyRow);

        var explicitSubject = IsContextual("it");
        using (Node(SyntaxKind.VerifyInputList))
        {
            if (explicitSubject)
            {
                AdvanceContextual(TokenKind.It); // it
                Expect(TokenKind.LParen, "after `it` to apply the verify subject",
                    help: "start the row with its inputs: `(a, b)`; `it(…)` applies the subject inside an expectation or an `assert` law");
            }
            else
            {
                Advance(); // (
            }

            _ = ParseCommaSep(ParseVerifyInput, TokenKind.RParen);
            Expect(TokenKind.RParen, "to close the verify inputs");
        }
        SkipNewlines();
        ParseVerifyExpectation(VerifyExpectationSet.Full, forall);
        ParseDecisions();
    }

    private void ParseVerifyInput()
    {
        if (IsAnyName(Kind) && Peek().Kind == TokenKind.Colon)
        {
            using var node = Node(SyntaxKind.VerifyLabeledInput);
            Advance();
            Advance(); // colon
            _ = ParseExpr();
            return;
        }

        _ = ParseExpr();
    }

    private void ParseVerifyExpectation(VerifyExpectationSet set, bool forall = false)
    {
        if (forall && IsContextual("never"))
        {
            using var node = Node(SyntaxKind.RejectsExpectation);
            AdvanceContextual(TokenKind.Never);
            ExpectContextual("rejects", TokenKind.Rejects, "after `never` in a universal claim");
            return;
        }

        if (IsContextual("is"))
        {
            ParseIsExpectation(set);
            return;
        }

        if (IsContextual("rejects"))
        {
            using var node = Node(SyntaxKind.RejectsExpectation);
            AdvanceContextual(TokenKind.Rejects);
            var start = _pos;
            ParseExpectedPayload();
            if (forall)
                for (var i = start; i < _pos; i++)
                    if (!IsAnyName(TokenAt(i).Kind) && TokenAt(i).Kind != TokenKind.Dot)
                        throw Error("a universal rejection claim names only an error kind", TokenAt(i),
                            help: "check the payload in a concrete `verify` row");
            return;
        }

        switch (Kind)
        {
            case TokenKind.EqualEqual:
                ParseEqualityExpectation(set);
                break;

            case TokenKind.LessEqual:
            case TokenKind.GreaterEqual:
            case TokenKind.LessThan:
            case TokenKind.GreaterThan:
            case TokenKind.NotEqual:
                if (set != VerifyExpectationSet.Full)
                    throw ComparisonOnlyInFunctionVerifies();
                {
                    using var node = Node(SyntaxKind.ComparisonExpectation);
                    Advance();
                    _ = ParseExpr();
                    ParseExpectationTail(set);
                    break;
                }

            default:
                throw Error(
                    $"expected a verify expectation, found {DescribeActual(Current)}",
                    Current,
                    label: "expected `== value`, `is { ... }`, or `rejects Error` here",
                    help: "every verify case states its expected outcome, e.g. `(inputs) == expected`");
        }
    }

    private ParseFailureException ComparisonOnlyInFunctionVerifies() =>
        Error(
            "comparison expectations (`!=`, `<`, `<=`, `>`, `>=`) are only supported in function verifies",
            Current,
            help: "a transition row and a row of facts state equality (`== value`) or a structural pattern (`is { ... }`)");

    private void ParseIsExpectation(VerifyExpectationSet set)
    {
        using var node = Node(SyntaxKind.IsExpectation);
        AdvanceContextual(TokenKind.Is); // is

        if (Kind == TokenKind.LBrace)
        {
            node.Retag(SyntaxKind.IsPatternExpectation);
            Advance();
            SkipNewlines();
            InPatternContext(() => _ = ParseMemberSepTrailing(ParseVerifyPatternItem, TokenKind.RBrace));
            SkipNewlines();
            Expect(TokenKind.RBrace, "to close the `is` pattern");
            ParseExpectationTail(set);
            return;
        }

        // `is v` and `is not v` are retired spellings of `== v` and `!= v` (TRULIC2220). They still parse, so the
        // analyzer can name the replacement and `trulic compile fix` can write it.
        if (IsContextual("not"))
        {
            if (set != VerifyExpectationSet.Full)
                throw ComparisonOnlyInFunctionVerifies();
            node.Retag(SyntaxKind.IsNotExpectation);
            AdvanceContextual(TokenKind.Not); // not
            _ = ParseExpr();
            ParseExpectationTail(set);
            return;
        }

        _ = ParseExpr();
        ParseExpectationTail(set);
    }

    private void ParseVerifyPatternItem()
    {
        using var node = Node(SyntaxKind.FieldExpectation);

        if (LooksLikeFieldPath())
        {
            _ = ParseDottedNamePath();
            Expect(TokenKind.Colon, "between the field name and its expectation",
                help: "colon binds a field expectation: `Total: 42.00`, `Total: > 30.00`, or `Line: { Qty: 2 }`");
            SkipNewlines();

            // Comparison / predicate chain: the expectation rooted at the field.
            if (IsPatternComparisonOp(Kind))
            {
                ParseFieldExpectationChain();
                return;
            }

            if (Kind == TokenKind.LBrace)
            {
                ParseNestedFieldExpectation();
                return;
            }

            _ = ParseExpr();
            return;
        }

        _ = ParseExpr();
    }

    private static bool IsPatternComparisonOp(TokenKind kind) => kind is
        TokenKind.LessThan or TokenKind.GreaterThan or TokenKind.LessEqual
        or TokenKind.GreaterEqual or TokenKind.EqualEqual or TokenKind.NotEqual;

    private void ParseFieldExpectationChain()
    {
        var start = Checkpoint();
        ParseOneFieldComparison();
        while (Kind is TokenKind.AndAnd or TokenKind.OrOr)
        {
            OpenAt(start, SyntaxKind.BinaryPattern);
            Advance();
            SkipNewlines();
            if (IsPatternComparisonOp(Kind))
                ParseOneFieldComparison();
            else
                _ = ParseExpr();
            CloseNode();
        }
    }

    private void ParseOneFieldComparison()
    {
        using var node = Node(SyntaxKind.FieldComparisonExpectation);
        Advance(); // comparison operator
        _ = ParseAddSub();
    }

    private void ParseNestedFieldExpectation()
    {
        using var node = Node(SyntaxKind.NestedFieldExpectation);
        Advance(); // {
        SkipNewlines();
        var entryCount = InPatternContext(
            () => ParseMemberSepTrailing(ParseNestedEntry, TokenKind.RBrace));
        SkipNewlines();
        Expect(TokenKind.RBrace, "to close the nested field expectation");

        if (entryCount == 0)
            throw Error(
                "a nested field expectation must contain at least one entry",
                Current,
                help: "list the fields to assert: `Line: { Qty: 2, Price: > 0.00 }`");
    }

    private void ParseNestedEntry()
    {
        using var node = Node(SyntaxKind.FieldExpectation);
        _ = ParseDottedNamePath();
        Expect(TokenKind.Colon, "between the nested field name and its expectation");
        SkipNewlines();

        if (IsPatternComparisonOp(Kind))
        {
            ParseFieldExpectationChain();
            return;
        }
        if (Kind == TokenKind.LBrace)
        {
            ParseNestedFieldExpectation();
            return;
        }

        _ = ParseExpr();
    }

    private bool LooksLikeFieldPath()
    {
        var i = _pos;
        if (!IsAnyName(TokenAt(i).Kind)) return false;
        i++;
        while (TokenAt(i).Kind == TokenKind.Dot && IsAnyName(TokenAt(i + 1).Kind))
            i += 2;
        return TokenAt(i).Kind == TokenKind.Colon;
    }

    private void ParseEqualityExpectation(VerifyExpectationSet set)
    {
        using var node = Node(SyntaxKind.EqualsExpectation);
        Advance(); // ==
        _ = ParseExpr();
        ParseExpectationTail(set);
    }

    /// <summary>A retired <c>tagged [...]</c> or <c>not tagged [...]</c> claim after a success expectation. It still
    /// parses, so the analyzer reports one TRULIC2221 for it.</summary>
    private void ParseRetiredTagClause()
    {
        if (!IsContextual("tagged") && !(IsContextual("not") && IsContextual("tagged", offset: 1)))
            return;
        using var tagged = Node(SyntaxKind.TaggedClause);
        var notTagged = MatchContextual("not", TokenKind.Not);
        ExpectContextual("tagged", TokenKind.Tagged, notTagged ? "after `not`" : "after the expected value");
        Expect(TokenKind.LBracket, "after `tagged` to list the tags");
        SkipNewlines();
        _ = ParseCommaSep(ParseTagApplication, TokenKind.RBracket);
        SkipNewlines();
        Expect(TokenKind.RBracket, "to close the tag list");
    }

    /// <summary>What follows a success expectation: a retired tag claim, then <c>emits [e, …]</c>,
    /// so the row checks the result and the events together.</summary>
    private void ParseExpectationTail(VerifyExpectationSet set)
    {
        ParseRetiredTagClause();
        if (set == VerifyExpectationSet.Transition) return;
        var saved = Mark();
        SkipNewlines();
        if (!IsContextual("emits"))
        {
            Reset(saved);
            return;
        }
        using var emits = Node(SyntaxKind.EmitsClause);
        AdvanceContextual(TokenKind.Emits);
        Expect(TokenKind.LBracket, "after `emits` to list the expected events");
        SkipNewlines();
        _ = ParseCommaSepTrailing(ParseExpectedPayload, TokenKind.RBracket);
        SkipNewlines();
        Expect(TokenKind.RBracket, "to close the expected event list");
    }

    /// <summary>An expected event or rejection. Braces after the case hold its expected payload: a <c>Field: value</c>
    /// item, or any item an <c>is { … }</c> holds, scoped to the case's payload.</summary>
    private void ParseExpectedPayload()
    {
        var outer = _expectedPayloadAt;
        _expectedPayloadAt = _pos;
        try
        {
            _ = ParseExpr();
        }
        finally
        {
            _expectedPayloadAt = outer;
        }
    }

    private void ParseForallBlock() =>
        ParseForallBlock(
            static parser => parser.Kind == TokenKind.LParen || parser.IsContextual("it") || parser.IsContextual("assert"),
            static parser =>
            {
                if (parser.IsContextual("assert"))
                    parser.ParseLaw();
                else
                    parser.ParseFunctionVerifyAssertion(forall: true);
            });

    /// <summary><c>assert condition</c>: a Boolean law of a function's <c>verify … forall</c> block.</summary>
    private void ParseLaw()
    {
        using var node = Node(SyntaxKind.VerifyRow);
        using (Node(SyntaxKind.AssertExpectation))
        {
            AdvanceContextual(TokenKind.Assert); // assert
            _ = ParseExpr();
        }
        ParseDecisions();
    }

    private void ParseTransitionForallBlock()
    {
        string? entry = null;
        ParseForallBlock(
            static parser => parser.Kind == TokenKind.TypeIdentifier
                || (parser.IsContextual("assert") ? throw parser.Error(
                    "an `assert` law is a claim about a function; a transition claim calls its command",
                    parser.Current,
                    help: "write the claim as a row that calls the command: `Ship(state) == Shipped`") : false),
            parser =>
            {
                var head = parser.Current;
                entry ??= head.Value;
                if (!string.Equals(entry, head.Value, StringComparison.Ordinal))
                    throw parser.Error(
                        $"a `verify … forall` block states a claim about one transition, and this row calls `{head.Value}` after `{entry}`",
                        head,
                        help: $"move the `{head.Value}` rows to a `verify … forall` block of their own");
                parser.ParseTransitionVerifyAssertion(forall: true);
            });
    }

    private void ParseForallBlock(Func<Parser, bool> startsRow, Action<Parser> parseRow)
    {
        using var node = Node(SyntaxKind.VerifyForallBlock);
        AdvanceContextual(TokenKind.Verify); // verify
        ParseClaimHeader();
        AdvanceContextual(TokenKind.Forall); // forall
        using (Node(SyntaxKind.ForallBindingList))
        {
            Expect(TokenKind.LParen, "after `forall` to list the bindings");
            _ = ParseCommaSep(ParseForallBinding, TokenKind.RParen);
            Expect(TokenKind.RParen, "to close the `forall` bindings");
        }
        SkipNewlines();

        InVerifyBlock(() =>
        {
            if (IsContextual("where"))
            {
                using (Node(SyntaxKind.WhereClause))
                {
                    AdvanceContextual(TokenKind.Where);
                    _ = ParseExpr();
                }
                SkipNewlines();
            }

            ParseDecisions(beforeBrace: true);
            Expect(TokenKind.LBrace, "to open the `forall` block");
            SkipNewlines();

            while (startsRow(this))
            {
                parseRow(this);
                if (Kind != TokenKind.Newline)
                    break;
                SkipNewlines();
            }
        });

        SkipNewlines();
        ExpectTerminator(TokenKind.RBrace, "to close the `forall` block");
    }

    private void ParseForallBinding()
    {
        using var node = Node(SyntaxKind.ForallBinding);

        if (!IsAnyName(Kind))
        {
            throw Error(
                $"expected a binding name inside `forall (...)`, found {DescribeActual(Current)}",
                Current,
                help: "bindings name function parameters or fresh variables: `forall (n: Integer)`");
        }
        if (Current.Value == "it")
            throw ItCannotBeBinderError(Current);
        Advance();

        if (Kind == TokenKind.Colon)
        {
            Advance();
            _ = ParseTypeRefInternal();
        }
    }

    private enum TransitionsHost
    {
        Union,
        Field,
        WholeRecord,
    }

    private TransitionsHost _transitionsHost;
    private bool _inHandles;

    private void ParseTransitionsBlock(bool unionHost = false)
    {
        using var node = Node(SyntaxKind.TransitionsBlock);
        AdvanceContextual(TokenKind.Transitions); // transitions

        var hasFieldName = false;
        if (unionHost)
        {
            if (IsContextual("on"))
            {
                throw Error(
                    "a union's `transitions` block governs the whole union value, so it names no field",
                    Current,
                    help: "write `transitions { ... }` inside the union");
            }
        }
        else if (Kind != TokenKind.LBrace && !StartsDecisions(_pos))
        {
            ExpectContextual("on", TokenKind.On, "after `transitions` to name the state field",
                help: "transitions blocks are written `transitions on <FieldName> { ... }`, or `transitions { ... }` when the whole record is the state");
            Expect(TokenKind.TypeIdentifier, "for the state field name");
            hasFieldName = true;
        }
        var host = unionHost ? TransitionsHost.Union
            : !hasFieldName ? TransitionsHost.WholeRecord
            : TransitionsHost.Field;
        var outerHost = _transitionsHost;
        _transitionsHost = host;
        try
        {
            ParseTransitionsBody(host);
        }
        finally
        {
            _transitionsHost = outerHost;
        }
    }

    private void ParseTransitionsBody(TransitionsHost host)
    {
        ParseDecisions(beforeBrace: true);
        Expect(TokenKind.LBrace, "to open the `transitions` block");
        SkipNewlines();

        // Optional capability list.
        if (IsContextual("using"))
        {
            ParseUsingCapabilities();
            SkipNewlines();
        }

        var hasInit = false;

        while (true)
        {
            var memberStart = Checkpoint();
            var hasDoc = ParseDocComments();
            if (IsContextual("init") && !hasDoc)
            {
                if (hasInit)
                {
                    throw Error(
                        "a `transitions` block declares `init` once",
                        Current,
                        help: "keep one `init` line");
                }
                hasInit = true;
                if (Peek().Kind == TokenKind.LBrace)
                    ParseInitRecord(host);
                else
                    ParseInitState(host);
            }
            else if (IsContextual("handles") && Peek().Kind == TokenKind.TypeIdentifier)
            {
                throw Error(
                    "a fact group is headed by its union's name alone: `handles` is not written",
                    Current,
                    help: $"write `{Peek().Value} {{ ... }}`, and give a fact that may be refused its own `check … rejects E.Member`");
            }
            else if (Kind == TokenKind.TypeIdentifier && IsFactGroupHead())
            {
                if (hasDoc)
                    throw Error(
                        "a doc comment cannot describe a fact group",
                        Current,
                        help: "move the comment before one of its facts, or use `//` for a regular comment");
                ParseFactGroup();
            }
            else if ((IsContextual("never") || IsRetiredForbidden) && !hasDoc)
            {
                ParseNeverMember();
            }
            else if (IsContextual("verify") && IsForallVerify())
            {
                ParseTransitionForallBlock();
            }
            else if (IsContextual("verify"))
            {
                ParseTransitionVerifyBlock();
            }
            else if (Kind == TokenKind.TypeIdentifier)
            {
                ParseTransitionEntry(clausesOnlyAllowed: host == TransitionsHost.Field);
            }
            else if (hasDoc)
            {
                throw Error(
                    "a doc comment in a transitions block must describe a named transition or verify block",
                    Current,
                    help: "move the comment before a named transition or `verify` block, or use `//` for a regular comment");
            }
            else
            {
                break;
            }
            _cst.AbsorbLeading(memberStart);

            if (!ConsumeMemberSep())
                break;
        }

        SkipNewlines();
        ExpectTerminator(TokenKind.RBrace, "to close the `transitions` block");
    }

    private void ParseInitRecord(TransitionsHost host)
    {
        using var node = Node(SyntaxKind.InitRecord);
        AdvanceContextual(TokenKind.Init); // init
        if (host == TransitionsHost.Union)
        {
            throw Error(
                "a union's `transitions` block starts in a state, so its `init` names one",
                Current,
                help: "name the state the block starts in: `init Draft`");
        }
        Advance(); // {
        SkipNewlines();
        var fieldCount = ParseMemberSepTrailing(() => _ = ParseFieldAssignmentInternal(), TokenKind.RBrace);
        SkipNewlines();
        ExpectTerminator(TokenKind.RBrace, "to close the `init` record");
        if (fieldCount == 0)
            throw Error("an `init` record sets every field of the record, found none", Previous,
                help: "name each field and its first value: `init { Status: Draft, Total: 0 }`");
    }

    private void ParseInitState(TransitionsHost host)
    {
        using var node = Node(SyntaxKind.InitState);
        AdvanceContextual(TokenKind.Init); // init
        if (host == TransitionsHost.WholeRecord)
        {
            throw Error(
                "a whole-record `transitions` block starts from a record, so its `init` sets every field",
                Current,
                help: "write `init { Field: value, ... }`");
        }
        var state = Expect(TokenKind.TypeIdentifier, "for the state the block starts in",
            help: "`init` names a state: `init Draft`");
        if (Kind is TokenKind.LParen or TokenKind.LBrace)
        {
            throw Error(
                $"an `init` state names a variant without a payload, found a payload after `{state.Value}`",
                Current,
                help: $"write `init {state.Value}`",
                code: DiagnosticCodes.ReservedTransitionForm);
        }
    }

    private bool IsRetiredForbidden =>
        Kind == TokenKind.Identifier && Current.Value == RetiredTransitionSpellings.Forbidden;

    private void ParseNeverMember()
    {
        var start = Checkpoint();
        var retired = IsRetiredForbidden;
        if (retired)
            Advance();
        else
            AdvanceContextual(TokenKind.Never); // never

        if (!retired && Kind == TokenKind.Identifier && Current.Value == "ever")
            Advance();

        if (Kind == TokenKind.LBrace)
        {
            if (!retired)
            {
                throw Error(
                    "a `never` claim is one line",
                    Current,
                    help: "write each claim on its own line: `never Shipped => Draft`");
            }

            OpenAt(start, SyntaxKind.NeverBlock);
            Advance();
            SkipNewlines();

            if (Kind == TokenKind.RBrace)
            {
                throw Error(
                    "a block of claims must contain at least one transition",
                    Current,
                    help: "write each claim on its own line: `never Shipped => Draft`");
            }

            ParseNeverEntry();
            while (true)
            {
                if (!ConsumeMemberSep())
                    break;
                if (Kind == TokenKind.RBrace)
                    break;
                ParseNeverEntry();
            }

            SkipNewlines();
            ExpectTerminator(TokenKind.RBrace, "to close the block of claims");
            CloseNode();
            return;
        }

        ParseNeverEntry();
        _cst.AbsorbLeading(start);
    }

    private void ParseNeverEntry()
    {
        using var node = Node(SyntaxKind.NeverClaim);
        ParseTransitionSources(patterns: false);

        Expect(TokenKind.Arrow, "in the `never` claim",
            help: "`never` claims are written `never Source => Target [because \"reason\"]`");
        var target = Expect(TokenKind.TypeIdentifier, "for the state the claim rules out",
            help: "name the state no arrow may reach: `never Shipped => Draft`");
        if (Kind is TokenKind.LParen or TokenKind.LBrace)
        {
            throw Error(
                $"a `never` claim names states, found a payload after `{target.Value}`",
                Current,
                help: $"drop the payload: `never ... => {target.Value}`");
        }

        if (IsContextual("because"))
        {
            AdvanceContextual(TokenKind.Because);
            Expect(TokenKind.StringLiteral, "after `because` to state the reason");
        }

        if (IsContextual("when"))
        {
            throw Error(
                "a `never` claim takes no `when` condition",
                Current,
                help: "a conditional ban is a `check ... rejects` clause on the arrow");
        }
        ParseDecisions();
    }

    private void ParseTransitionSources(bool patterns = true)
    {
        void Source()
        {
            if (IsContextual("init"))
            {
                using var initNode = Node(SyntaxKind.InitState);
                AdvanceContextual(TokenKind.Init);
                return;
            }

            if (!patterns)
            {
                var name = Expect(TokenKind.TypeIdentifier, "for the source state",
                    help: "a `never` claim starts from a state name, `init`, or a bracketed list: `never Shipped => ...` or `never [Shipped, Paid] => ...`");
                if (Kind is TokenKind.LParen or TokenKind.LBrace || (Kind == TokenKind.Identifier && Current.Value != "otherwise"))
                {
                    throw Error(
                        $"a `never` claim names states, found a pattern after `{name.Value}`",
                        Current,
                        help: $"name the state alone: `never {name.Value} => ...`");
                }
                return;
            }

            if (!IsTypeNameStart(Kind))
                Expect(TokenKind.TypeIdentifier, "for the source state",
                    help: "transitions start from a state, `init`, or a bracketed list: `Draft => ...`, `Hold h => ...` or `[Draft, Confirmed] => ...`");
            _ = BindingOnlyPattern("source");
        }

        if (Kind == TokenKind.LBracket)
        {
            using var list = Node(SyntaxKind.TransitionSourceList);
            Advance();
            _ = ParseCommaSep(Source, TokenKind.RBracket);
            Expect(TokenKind.RBracket, "to close the source state list");
        }
        else
        {
            Source();
        }
    }

    private string BindingOnlyPattern(string role)
    {
        var startPos = _pos;
        var start = Current;
        var info = InBindingPattern(role, ParseExpr);
        if (info.BindingStateName is { } fastState)
            return fastState;

        var pattern = ParseSliceView(
            startPos,
            _pos,
            static p => _ = p.ParseExpr(),
            armPatternDepth: _armPatternDepth + 1,
            patternContextDepth: _patternContextDepth,
            bindingPatternRole: role);
        var state = Analysis.TransitionPatterns.StateName(pattern);
        if (state is null)
        {
            throw Error(
                $"a {role} names a case, found `{SyntaxSpelling.Spell(pattern)}`",
                start,
                help: role == "source"
                    ? "start the arrow from a state, and bind its value after it: `Hold h => ...`"
                    : "name the case, and bind its value after it: `Captured c: ...`");
        }
        if (Analysis.TransitionPatterns.FirstTest(pattern) is { } test)
        {
            if (test is FieldAssignmentSyntax { Path.Count: > 1 }
                or RecordPatternSyntax or ConstructExpressionSyntax)
            {
                throw Error(
                    $"a {role} pattern reads no nested destructure or path, and "
                    + $"`{SyntaxSpelling.Spell(test)}` is one",
                    start,
                    help: role == "source"
                        ? $"bind the whole case and read the field in a `when` guard: `{state} s => … when s.…`"
                        : $"bind the whole case and read the field in a `when` guard: `{state} s: … when s.…`",
                    code: DiagnosticCodes.ReservedTransitionForm);
            }
            throw Error(
                $"a {role} pattern binds names; `{SyntaxSpelling.Spell(test)}` tests a value, which is reserved",
                start,
                help: "bind it to a name and test it in a `when` guard: `... when name == ...`",
                code: DiagnosticCodes.ReservedTransitionForm);
        }
        return state;
    }

    private void ParseTransitionEntry(bool clausesOnlyAllowed = false)
    {
        using var node = Node(SyntaxKind.Transition);
        var name = Advance(); // TypeIdentifier (dispatched by caller)

        if (Kind == TokenKind.LParen)
            ParseParamListOrEmpty();

        var hasRationale = false;
        if (IsContextual("because"))
        {
            using var becauseClause = Node(SyntaxKind.BecauseClause);
            AdvanceContextual(TokenKind.Because); // because
            Expect(TokenKind.StringLiteral, "after `because` to state why the transition exists",
                help: "the reason is a quoted string: `Submit because \"an order is checked first\" { ... }`");
            hasRationale = true;
            if (Kind == TokenKind.Colon)
            {
                throw Error(
                    "a transition's header `because` opens a block of arrows",
                    Current,
                    help: $"write `{name.Value} because \"...\" {{ From => To }}`, or put `because` on the line after the arrow");
            }
        }

        if (Kind == TokenKind.Colon)
        {
            Advance();
            _ = ParseTransitionArrow();
            ParseDecisions();
            return;
        }

        ParseDecisions(beforeBrace: true);
        if (clausesOnlyAllowed && !hasRationale && Kind != TokenKind.LBrace
            && (NextPastNewlinesIsContextual("check") || NextPastNewlinesIsContextual("with") || NextPastNewlinesIsContextual("emits") || NextPastNewlinesIsContextual("fulfills")))
        {
            ParseTransitionClauses();
            return;
        }

        Expect(TokenKind.LBrace, $"to open the transition `{name.Value}`",
            help: !clausesOnlyAllowed
                ? $"a transition is one arrow, `{name.Value}: From => To`, or a block of arrows, `{name.Value} {{ From => To ... }}`"
                : $"a transition is one arrow, `{name.Value}: From => To`, a block of arrows, `{name.Value} {{ From => To ... }}`, "
                  + "or, when the field's union declares the graph, the clauses it adds (`check …`, `with { … }`) indented below the name");
        SkipNewlines();

        while (IsTypeNameStart(Kind) || Kind is TokenKind.LBracket or TokenKind.Underscore || IsContextual("init"))
        {
            _ = ParseTransitionArrow();
            ConsumeMemberSep();
        }

        if (IsOtherwise())
        {
            using (Node(SyntaxKind.OtherwiseClause))
            {
                Advance(); // otherwise
                ExpectContextual("rejects", TokenKind.Rejects, "after `otherwise`",
                    help: "a transition's guarded chain closes with `otherwise rejects E.Member`");
                _ = ParseExpr();
            }
            ConsumeMemberSep();
            if (IsTypeNameStart(Kind) || Kind is TokenKind.LBracket or TokenKind.Underscore || IsContextual("init") || IsOtherwise())
            {
                throw Error(
                    $"`otherwise` is the last member of the transition `{name.Value}`",
                    Current,
                    help: "move the arrow above `otherwise rejects …`: the arrows are read top down and `otherwise` takes what none of them took");
            }
        }

        SkipNewlines();
        ExpectTerminator(TokenKind.RBrace, $"to close the transition `{name.Value}`");
    }

    private bool ParseTransitionTarget()
    {
        if (Kind == TokenKind.Identifier && Current.Value == "unchanged")
        {
            AdvanceAs(SyntaxKind.UnchangedTarget);
            return true;
        }
        _ = ParsePostfixExpr();
        return false;
    }

    private bool ParseTransitionArrow(bool clausesOnly = false)
    {
        using var node = Node(SyntaxKind.TransitionArrow);
        var targetOmitted = false;
        if (clausesOnly)
        {
        }
        else if (Kind == TokenKind.Underscore)
        {
            if (!_inHandles && _transitionsHost != TransitionsHost.WholeRecord)
            {
                throw Error(
                    "a `_` source on a command is reserved",
                    Current,
                    help: "list the states the command leaves: `[Draft, Paid] => ...`",
                    code: DiagnosticCodes.ReservedTransitionForm);
            }
            Advance();
        }
        else if (_transitionsHost == TransitionsHost.WholeRecord)
        {
            throw Error(
                "a whole-record `transitions` block has one state, so each arrow starts from `_`",
                Current,
                help: "write `_ => with { ... }` or `_ => unchanged`");
        }
        else
        {
            ParseTransitionSources();
        }

        var emptyWith = false;
        void ParseWith()
        {
            using var withClause = Node(SyntaxKind.ArrowWithClause);
            AdvanceContextual(TokenKind.With); // with
            Expect(TokenKind.LBrace, "after `with` to open the field updates");
            SkipNewlines();
            var updateCount = ParseMemberSepTrailing(() => _ = ParseFieldAssignmentInternal(), TokenKind.RBrace);
            SkipNewlines();
            Expect(TokenKind.RBrace, "to close the `with` updates");
            emptyWith = updateCount == 0;
        }

        if (!clausesOnly)
        {
            Expect(TokenKind.Arrow, "in the transition",
                help: "transition arrows are written `Source => Target`");
            if (IsContextual("with"))
            {
                targetOmitted = true;
                ParseWith();
                if (emptyWith)
                    throw Error("an arrow that names no target sets fields with `with { ... }`", Previous,
                        help: "name the fields it sets, or write `=> unchanged`");
            }
            else
            {
                var targetToken = Current;
                var isUnchanged = ParseTransitionTarget();
                if (!isUnchanged && _transitionsHost == TransitionsHost.WholeRecord)
                {
                    throw Error(
                        "a whole-record `transitions` block has one state, so an arrow names no target",
                        targetToken,
                        help: "write `_ => with { ... }` or `_ => unchanged`");
                }
            }

            if (NextPastNewlinesIsContextual("when"))
            {
                SkipNewlines();
                using var guardClause = Node(SyntaxKind.GuardClause);
                AdvanceContextual(TokenKind.When); // when
                _ = ParseTernary(allowWith: false);
            }
        }

        if (!clausesOnly && NextPastNewlinesIsContextual("because"))
        {
            SkipNewlines();
            using var becauseClause = Node(SyntaxKind.BecauseClause);
            AdvanceContextual(TokenKind.Because); // because
            Expect(TokenKind.StringLiteral, "after `because` to state why the arrow is taken",
                help: "the reason is a quoted string: `because \"a reminder never changes the order\"`");
        }

        while (NextPastNewlinesIsContextual("check"))
        {
            SkipNewlines();
            ParseCheckClause(inTransition: true);
        }

        if (NextPastNewlinesIsContextual("with"))
        {
            SkipNewlines();
            if (targetOmitted)
                throw Error("Put all field updates in the `with` clause after `=>`.", Current);
            ParseWith();
        }

        while (NextPastNewlinesIsContextual("emits"))
        {
            SkipNewlines();
            using var emit = Node(SyntaxKind.EmitStatement);
            AdvanceContextual(TokenKind.Emits);
            _ = ParseExpr();
        }

        if (NextPastNewlinesIsContextual("fulfills"))
        {
            SkipNewlines();
            ParseFulfillsClause();
        }

        if (NextPastNewlinesIsContextual("because"))
        {
            SkipNewlines();
            throw Error(
                "an arrow's `because` follows the arrow, before its clauses",
                Current,
                help: "move it up to the line after the arrow; a `because` after a `check` is that check's");
        }

        return emptyWith;
    }

    private void ParseTransitionClauses()
    {
        var emptyWith = ParseTransitionArrow(clausesOnly: true);
        _cst.RetagLastClosed(SyntaxKind.TransitionClauses);
        if (emptyWith)
            throw Error("a clauses-only transition's `with { }` sets nothing", Previous,
                help: "drop the empty `with { }`, or name the fields it sets");
    }

    private bool IsFactGroupHead()
    {
        var i = _pos + 1;
        var qualified = false;
        while (TokenAt(i).Kind == TokenKind.Dot && TokenAt(i + 1).Kind == TokenKind.TypeIdentifier)
        {
            qualified = true;
            i += 2;
        }
        if (TokenAt(i) is { Kind: TokenKind.Identifier, Value: "by" })
            return true;
        if (TokenAt(i).Kind != TokenKind.LBrace)
            return false;
        if (qualified)
            return true;
        i++;
        while (TokenAt(i).Kind is TokenKind.Newline or TokenKind.DocComment)
            i++;
        return IsTypeNameStart(TokenAt(i).Kind) && MemberIsFact(i);
    }

    private bool MemberIsFact(int i)
    {
        var depth = 0;
        for (; ; i++)
        {
            switch (TokenAt(i).Kind)
            {
                case TokenKind.LParen or TokenKind.LBracket:
                    depth++;
                    break;
                case TokenKind.RParen or TokenKind.RBracket:
                    if (depth-- == 0) return false;
                    break;
                case TokenKind.Colon when depth == 0:
                    return true;
                case TokenKind.Arrow when depth == 0:
                    return false;
                case TokenKind.LBrace when depth == 0:
                {
                    // A record payload is `{ Field: …`; a block of arrows is not.
                    var j = i + 1;
                    while (TokenAt(j).Kind == TokenKind.Newline) j++;
                    if (IsAnyName(TokenAt(j).Kind) && TokenAt(j + 1).Kind == TokenKind.Colon)
                    {
                        var braces = 0;
                        for (; ; i++)
                        {
                            if (TokenAt(i).Kind == TokenKind.LBrace) braces++;
                            else if (TokenAt(i).Kind == TokenKind.RBrace && --braces == 0) break;
                            else if (TokenAt(i).Kind == TokenKind.Eof) return false;
                        }
                        break;
                    }
                    return true;
                }
                case TokenKind.Newline or TokenKind.RBrace or TokenKind.Eof when depth == 0:
                    return false;
                case TokenKind.Eof:
                    return false;
            }
        }
    }

    private void ParseFactGroup()
    {
        using var node = Node(SyntaxKind.FactGroup);
        if (Peek().Kind == TokenKind.Dot)
        {
            var head = Current;
            var parts = new List<string> { head.Value };
            for (var i = _pos + 1; TokenAt(i).Kind == TokenKind.Dot && TokenAt(i + 1).Kind == TokenKind.TypeIdentifier; i += 2)
                parts.Add(TokenAt(i + 1).Value);
            var bare = parts[parts.Count - 1];
            throw Error(
                $"a fact group is headed by its union's bare name, and `{string.Join(".", parts)}` is qualified",
                head,
                help: $"write `{bare} {{ ... }}`; where the module does not see the union by that name, import it: `import Module.Path {{ {bare} }}`");
        }
        var unionStart = _pos;
        _ = ParseTypeRefInternal();
        var unionEnd = _pos;
        if (IsContextual("by"))
        {
            AdvanceContextual(TokenKind.By);
            Expect(TokenKind.TypeIdentifier, "after `by` to name an event field");
            while (Kind == TokenKind.Comma)
            {
                Advance();
                Expect(TokenKind.TypeIdentifier, "to name the next identity field");
            }
        }
        if (Kind != TokenKind.LBrace)
            Expect(TokenKind.LBrace, $"to open the facts of `{SpellTypeRefSlice(unionStart, unionEnd)}`");
        else
            Advance();
        SkipNewlines();
        var outer = _inHandles;
        _inHandles = true;
        try
        {
            while (true)
            {
                var factStart = Checkpoint();
                var hasDoc = ParseDocComments();
                if (!IsTypeNameStart(Kind))
                {
                    if (hasDoc)
                        throw Error("a doc comment in a fact group must describe a fact", Current,
                            help: "move the comment before a variant, or use `//` for a regular comment");
                    break;
                }
                ParseFactEntry();
                _cst.AbsorbLeading(factStart);
                if (!ConsumeMemberSep())
                    break;
            }
        }
        finally
        {
            _inHandles = outer;
        }
        SkipNewlines();
        if (Kind != TokenKind.RBrace)
            ExpectTerminator(TokenKind.RBrace, $"to close the facts of `{SpellTypeRefSlice(unionStart, unionEnd)}`");
        else
            Advance();
    }

    private void ParseFactEntry()
    {
        using var node = Node(SyntaxKind.Fact);
        var name = BindingOnlyPattern("fact's head");

        if (Kind == TokenKind.Colon)
        {
            Advance();
            _ = ParseTransitionArrow();
            return;
        }

        Expect(TokenKind.LBrace, $"to open the fact `{name}`",
            help: $"a fact is one arrow, `{name}: From => To`, or a block of arrows, `{name} {{ From => To ... }}`");
        SkipNewlines();
        while (IsTypeNameStart(Kind) || Kind is TokenKind.LBracket or TokenKind.Underscore || IsContextual("init"))
        {
            _ = ParseTransitionArrow();
            ConsumeMemberSep();
        }
        SkipNewlines();
        ExpectTerminator(TokenKind.RBrace, $"to close the fact `{name}`");
    }

    private bool IsOtherwise() => Kind == TokenKind.Identifier && Current.Value == "otherwise";

    private void ParseTransitionVerifyBlock()
    {
        using var node = Node(SyntaxKind.VerifyBlock);
        AdvanceContextual(TokenKind.Verify); // verify

        ParseVerifyHeader();
        SkipNewlines();

        InVerifyBlock(() =>
        {
            if (IsContextual("then") || IsContextual("and"))
                throw Error("Start a history with a command or a list of facts.", Current);
            while (Kind is TokenKind.TypeIdentifier or TokenKind.LBracket)
            {
                // A row of facts (#744) is a sequence the block folds from its seed.
                if (Kind == TokenKind.LBracket)
                    ParseFactSequenceRow();
                else
                    ParseTransitionVerifyAssertion();
                while (true)
                {
                    var separated = Kind == TokenKind.Newline;
                    SkipNewlines();
                    if (IsContextual("then") && NextPastNewlinesIsFact())
                        ParseFactSequenceRow(continuation: true);
                    else if (IsContextual("then") || IsContextual("and"))
                        ParseTransitionVerifyAssertion(continuation: true);
                    else if (separated)
                        break;
                    else
                        return;
                }
            }
        });

        SkipNewlines();
        ExpectTerminator(TokenKind.RBrace, "to close the verify block");
    }

    private bool NextPastNewlinesIsFact()
    {
        var offset = 1;
        while (Peek(offset).Kind == TokenKind.Newline) offset++;
        return Peek(offset).Kind == TokenKind.LBracket;
    }

    private void ParseFactSequenceRow(bool continuation = false)
    {
        using var node = Node(SyntaxKind.VerifyRow);
        if (continuation)
        {
            AdvanceContextual(TokenKind.Then);
            SkipNewlines();
        }
        using (Node(SyntaxKind.VerifyFactSequence))
        {
            Advance(); // [
            SkipNewlines();
            _ = ParseCommaSepTrailing(() => _ = ParseExpr(), TokenKind.RBracket);
            SkipNewlines();
            Expect(TokenKind.RBracket, "to close the sequence of facts");
        }
        SkipNewlines();
        if (!continuation && Kind == TokenKind.Identifier && Current.Value == "from")
        {
            using (Node(SyntaxKind.VerifyFromClause))
            {
                Advance(); // from
                SkipNewlines();
                _ = ParsePostfixExpr();
            }
            SkipNewlines();
        }
        ParseStepExpectation(VerifyExpectationSet.Command);
        ParseDecisions();
    }

    private int? _stepExpressionDepth;

    private void ParseStepExpectation(VerifyExpectationSet set)
    {
        _stepExpressionDepth = TreeDepth + 1;
        try { ParseVerifyExpectation(set); }
        finally { _stepExpressionDepth = null; }
    }

    private void ParseTransitionVerifyAssertion(bool forall = false, bool continuation = false)
    {
        using var node = Node(SyntaxKind.VerifyRow);
        var query = continuation && IsContextual("and");
        if (continuation)
        {
            AdvanceContextual(query ? TokenKind.And : TokenKind.Then);
            SkipNewlines();
        }

        if (query)
        {
            Expect(TokenKind.TypeIdentifier, "after `and`");
            Inputs();
        }
        else
        {
            using var call = Node(SyntaxKind.CallExpression);
            if (Kind != TokenKind.TypeIdentifier)
                throw Error("Expected a command or a list of facts after `then`.", Current);
            AdvanceAs(SyntaxKind.NameExpression);
            Inputs();
        }

        SkipNewlines();
        if (forall)
            ParseVerifyExpectation(VerifyExpectationSet.Command, forall);
        else
            ParseStepExpectation(query ? VerifyExpectationSet.Full : VerifyExpectationSet.Command);

        if (!forall && !continuation && NextPastNewlinesIsContextual("given"))
        {
            Participants(SyntaxKind.FlowGiven, "given");
            Participants(SyntaxKind.FlowExpect, "expect");
        }

        ParseDecisions();

        void Participants(SyntaxKind kind, string keyword)
        {
            SkipNewlines();
            using var participants = Node(kind);
            if (!IsContextual(keyword))
                throw Error($"A flow history needs `{keyword} [...]`.", Current);
            AdvanceContextual(kind == SyntaxKind.FlowGiven ? TokenKind.Given : TokenKind.Expect);
            Expect(TokenKind.LBracket, $"after `{keyword}`");
            SkipNewlines();
            _ = ParseCommaSepTrailing(() => _ = ParseExpr(), TokenKind.RBracket);
            SkipNewlines();
            Expect(TokenKind.RBracket, $"to close `{keyword}`");
        }

        void Inputs()
        {
            using var list = Node(SyntaxKind.VerifyInputList);
            var bare = continuation && !query && Kind != TokenKind.LParen;
            if (!bare)
                Expect(TokenKind.LParen, "after the " + (query ? "query" : "transition") + " name",
                    help: query ? "the query receives the state first, as in `and IsOpen() == true`"
                        : "transition verify cases call the transition: `Activate(Order.Pending) == ...`");
            if (continuation)
            {
                // A zero-width argument occupies the receiver slot without adding source text.
                using var receiver = Node(SyntaxKind.HistoryState);
            }
            if (bare) return;
            _ = ParseCommaSep(ParseVerifyInput, TokenKind.RParen);
            Expect(TokenKind.RParen, "to close the " + (query ? "query" : "transition") + " call");
        }
    }

    private void ParseProjectionVerifyBlock()
    {
        using var node = Node(SyntaxKind.VerifyBlock);
        AdvanceContextual(TokenKind.Verify); // verify

        ParseVerifyHeader();
        SkipNewlines();

        InVerifyBlock(() =>
        {
            while (Kind == TokenKind.LBracket)
            {
                ParseProjectionVerifyAssertion();
                if (Kind != TokenKind.Newline)
                    break;
                SkipNewlines();
            }
        });

        SkipNewlines();
        ExpectTerminator(TokenKind.RBrace, "to close the verify block");
    }

    private void ParseProjectionVerifyAssertion()
    {
        using var node = Node(SyntaxKind.VerifyRow);
        using (Node(SyntaxKind.VerifyFactSequence))
        {
            Advance(); // [
            SkipNewlines();
            _ = ParseCommaSepTrailing(() => _ = ParseExpr(), TokenKind.RBracket);
            SkipNewlines();
            Expect(TokenKind.RBracket, "to close the event list");
        }

        SkipNewlines();
        ParseVerifyExpectation(VerifyExpectationSet.Transition);
        ParseDecisions();
    }
}
