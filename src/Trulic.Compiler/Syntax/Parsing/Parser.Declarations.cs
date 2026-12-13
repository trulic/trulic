using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Hir;
using Trulic.Compiler.Syntax.Tree;

namespace Trulic.Compiler.Syntax.Parsing;

public sealed partial class Parser
{

    private ModuleDecl ParseModuleRoot()
    {
        SkipNewlines();
        using var node = Node(SyntaxKind.Module);
        var loc = Loc;

        var (name, isExtern, implPaths) = ParseModuleHeader();
        SkipNewlines();

        var imports = new List<ImportDecl>();
        while (true)
        {
            if (TryRejectNamespaceClause())
                continue;
            if (Kind != TokenKind.Import)
                break;
            imports.Add(ParseImportDecl());
            SkipNewlines();
        }

        RationaleBlock? rationale = null;
        {
            var saved = Mark();
            SkipNonCode();
            if (Kind == TokenKind.Rationale)
            {
                rationale = ParseRationaleBlock();
                SkipNewlines();
            }
            else
            {
                Reset(saved);
            }
        }

        var declarations = ParseDeclarations();

        return Spanned(new ModuleDecl(name, imports, declarations, rationale, loc, isExtern)
        {
            ImplPaths = implPaths,
        });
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

    private (string Name, bool IsExtern, IReadOnlyList<string> ImplPaths) ParseModuleHeader()
    {
        using var node = Node(SyntaxKind.ModuleHeader);
        var isExtern = Match(TokenKind.Extern);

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

        var name = string.Join(".", ParseQualifiedNameParts(
            "to name the module",
            help: "a module is named with a dotted path: `module Orders.Billing`"));

        // ADR-0005: extern modules bind their host C# implementation file(s).
        var implPaths = new List<string>();
        if (Kind == TokenKind.ImplKeyword)
        {
            using var implClause = Node(SyntaxKind.ImplClause);
            Advance();
            implPaths.Add(ExpectImplPath());
            while (Match(TokenKind.Comma))
                implPaths.Add(ExpectImplPath());
        }

        return (name, isExtern, implPaths);

        string ExpectImplPath() => Expect(
            TokenKind.StringLiteral,
            "after `impl` for the host implementation file",
            help: "impl clauses take quoted paths: `impl \"Security.impl.cs\"`").Value;
    }

    private ImportDecl ParseImportDecl()
    {
        using var node = Node(SyntaxKind.Import);
        var loc = Loc;
        Advance(); // import

        var path = string.Join(".", ParseQualifiedNameParts(
            "after `import` for the module path",
            help: "imports name a module path: `import Examples.Shared`"));

        string? alias = null;
        if (Kind == TokenKind.As)
        {
            Advance();
            alias = Expect(TokenKind.TypeIdentifier, "after `as` for the import alias").Value;
        }

        IReadOnlyList<string> typeList = Array.Empty<string>();
        if (Kind == TokenKind.LBrace)
        {
            using var list = Node(SyntaxKind.ImportList);
            Advance();
            SkipNewlines();
            var types = new List<string>
            {
                Expect(TokenKind.TypeIdentifier,
                    "inside the import list",
                    help: "import lists name at least one type: `import Examples.Shared { Money, Quantity }`").Value,
            };
            while (TryConsumeListComma())
            {
                types.Add(Expect(TokenKind.TypeIdentifier, "after `,` in the import list").Value);
            }
            SkipNewlines();
            Expect(TokenKind.RBrace, "to close the import list");
            typeList = types;
        }

        return Spanned(new ImportDecl(path, alias, typeList, loc));
    }

    private RationaleBlock ParseRationaleBlock()
    {
        using var node = Node(SyntaxKind.Rationale);
        var loc = Loc;
        Advance(); // rationale
        Expect(TokenKind.LBrace, "to open the rationale block");
        var content = Expect(TokenKind.RationaleText, "inside the rationale block").Value;
        Expect(TokenKind.RBrace, "to close the rationale block");
        return Spanned(new RationaleBlock(NormalizeRationale(content), loc));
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

    private List<AstNode> ParseDeclarations()
    {
        var declarations = new List<AstNode>();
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
                if (ParseDeclaration() is { } declaration)
                    declarations.Add(declaration);
            }
            catch (ParseFailureException)
            {
                Recover(depth, before, SyncToDeclaration);
            }
            SkipNewlines();
        }
        return declarations;
    }

    private AstNode? ParseDeclaration()
    {
        var start = Checkpoint();
        var doc = ParseDocComments();

        var tags = new List<TagApplication>();
        while (Kind == TokenKind.At)
        {
            tags.Add(ParseTagApplication());
            SkipNewlines();
        }

        if (Kind == TokenKind.Private)
        {
            var privateToken = Advance();
            var declaration = ParseDeclarationAfterModifiers(doc, tags, privateToken);
            _cst?.AbsorbLeading(start);
            return MakePrivate(declaration!, new SourceLocation(privateToken.Line, privateToken.Column));
        }
        var result = ParseDeclarationAfterModifiers(doc, tags, privateToken: null);
        _cst?.AbsorbLeading(start);
        return result;
    }

    private AstNode? ParseDeclarationAfterModifiers(
        DocComment? doc, List<TagApplication> tags, Token? privateToken)
    {
        if (privateToken is not null && Kind is TokenKind.Extern or TokenKind.Public or TokenKind.Tag
            or TokenKind.Projection or TokenKind.Private)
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
                    _ => "`private` modifies a `pure` or `contextual` function, or a `type`, `shape`, `entity`, `union`, `enum`, `error` or `trait`",
                });
        }

        switch (Kind)
        {
            case TokenKind.Type:
                RequireNoTags(tags, "type alias");
                return ParseTypeAliasDecl(doc);
            case TokenKind.Trait:
                RequireNoTags(tags, "trait");
                return ParseTraitDecl(doc);
            case TokenKind.Union:
                RequireNoTags(tags, "union");
                return ParseUnionDecl(doc);
            case TokenKind.Enum:
                RequireNoTags(tags, "enum");
                return ParseEnumDecl(doc);
            case TokenKind.Error:
                RequireNoTags(tags, "error");
                return ParseErrorDecl(doc);
            case TokenKind.Shape:
                return ParseShapeDecl(doc, tags);
            case TokenKind.Entity:
                return ParseEntityDecl(doc, tags);
            case TokenKind.Pure:
            case TokenKind.Contextual:
                RequireNoTags(tags, "function");
                return ParseBodyFunction(doc);
            case TokenKind.Extern:
            case TokenKind.Public:
                RequireNoTags(tags, "function");
                return ParseExternFunction(doc);
            case TokenKind.Tag:
                RequireNoDoc(doc, "tag");
                RequireNoTags(tags, "tag");
                return ParseTagDecl();
            case TokenKind.Projection:
                RequireNoDoc(doc, "projection");
                RequireNoTags(tags, "projection");
                return ParseProjectionDecl();
            default:
                if (privateToken is null && TryRejectNamespaceClause())
                    return null;
                throw ExpectedDeclarationError();
        }
    }

    private static AstNode MakePrivate(AstNode declaration, SourceLocation at) => declaration switch
    {
        FunctionDecl f => f with { Visibility = Visibility.Private, Location = at },
        TypeAliasDecl t => t with { Visibility = Visibility.Private, Location = at },
        ShapeDecl sh => sh with { Visibility = Visibility.Private, Location = at },
        EntityDecl e => e with { Visibility = Visibility.Private, Location = at },
        UnionDecl u => u with { Visibility = Visibility.Private, Location = at },
        EnumDecl en => en with { Visibility = Visibility.Private, Location = at },
        ErrorDecl er => er with { Visibility = Visibility.Private, Location = at },
        TraitDecl tr => tr with { Visibility = Visibility.Private, Location = at },
        _ => throw new InvalidOperationException($"`private` reached a {declaration.GetType().Name}"),
    };

    private ParseFailureException ExpectedDeclarationError()
    {
        var help = Kind switch
        {
            _ when IsAnyName(Kind) =>
                Suggestions.ClosestKeyword(Current.Value, Suggestions.DeclarationKeywords) is { } keyword
                    ? $"did you mean `{keyword}`?"
                    : null,
            TokenKind.LBrace =>
                "a stray block here usually means the preceding declaration cannot have a body (extern functions are host-implemented)",
            TokenKind.Rejects =>
                "extern functions cannot declare `rejects` — failure paths are expressed in the Result return type",
            TokenKind.Implement =>
                "`implement` blocks live inside the shape or entity that implements the trait",
            TokenKind.Module =>
                "a file contains exactly one `module` header, on its first line",
            _ => null,
        };

        return Error(
            $"expected a declaration, found {DescribeActual(Current)}",
            Current,
            label: "expected a module-level declaration here (shape, entity, union, enum, error, trait, type, function, or tag)",
            help: help,
            code: DiagnosticCodes.ExpectedDeclaration);
    }

    private void RequireNoTags(List<TagApplication> tags, string declarationKind)
    {
        if (tags.Count == 0)
            return;

        throw Error(
            $"tags cannot be applied to a {declarationKind} declaration",
            Current,
            help: "`@Tag` annotations are only valid on shapes, entities, and fields");
    }

    private void RequireNoDoc(DocComment? doc, string declarationKind)
    {
        if (doc is null)
            return;

        throw Error(
            $"a doc comment cannot be attached to a `{declarationKind}` declaration",
            Current,
            help: "remove the `///` comment or convert it to a regular `//` comment");
    }

    private DocComment? ParseDocComments()
    {
        if (Kind != TokenKind.DocComment)
            return null;

        using var node = Node(SyntaxKind.DocComment);
        var first = Current;
        var texts = new List<string>();
        while (Kind == TokenKind.DocComment)
        {
            texts.Add(Advance().Value);
            SkipNewlines();
        }

        return Spanned(new DocComment(
            string.Join("\n", texts),
            new SourceLocation(first.Line, first.Column)));
    }

    private TagApplication ParseTagApplication()
    {
        using var node = Node(SyntaxKind.TagApplication);
        var loc = Loc;
        Advance(); // @
        var name = Expect(TokenKind.TypeIdentifier, "after `@` to name the tag");

        IReadOnlyList<FieldAssignment> args = Array.Empty<FieldAssignment>();
        if (Kind == TokenKind.LParen)
        {
            using var list = Node(SyntaxKind.TagArgumentList);
            Advance();
            args = ParseCommaSep(ParseFieldAssignmentInternal, TokenKind.RParen);
            Expect(TokenKind.RParen, "to close the tag arguments");
        }

        return Spanned(new TagApplication(name.Value, args, loc));
    }

    internal IReadOnlyList<string> ParseQualifiedNameParts(
        string context = "for the qualified name", string? help = null)
    {
        using var node = Node(SyntaxKind.QualifiedName);
        var parts = new List<string>();

        if (!IsAnyName(Kind))
        {
            throw Error(
                $"expected a name {context}, found {DescribeActual(Current)}",
                Current,
                label: "expected a dotted name here",
                help: help,
                expected: ["Identifier"]);
        }
        parts.Add(Advance().Value);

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
            parts.Add(Advance().Value);
        }

        return parts;
    }

    private (TypeRef First, IReadOnlyList<TypeRef> More) ParseRejectsChannels()
    {
        var first = ParseRejectsChannel();
        var more = new List<TypeRef>();
        while (Kind == TokenKind.Pipe)
        {
            Advance();
            SkipNewlines();
            more.Add(ParseRejectsChannel());
        }
        return (first, more);
    }

    private TypeRef ParseRejectsChannel()
    {
        var start = Checkpoint();
        var type = ParseTypeRefInternal();
        if (Kind != TokenKind.Dot || type.TypeArgs.Count > 0)
            return type;
        OpenAt(start, SyntaxKind.TypeReference);
        var name = type.Name;
        while (Kind == TokenKind.Dot)
        {
            Advance();
            name += "." + Expect(TokenKind.TypeIdentifier, "after `.` in a `rejects` channel",
                help: "a channel names an error type or one alias rejection: `rejects MathError | Money.Negative`").Value;
        }
        CloseNode();
        return Spanned(new TypeRef(name, type.TypeArgs, type.Location));
    }

    internal TypeRef ParseTypeRefInternal()
    {
        using var node = Node(SyntaxKind.TypeReference);
        var loc = Loc;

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
        var name = Advance().Value;

        IReadOnlyList<TypeRef> typeArgs = Array.Empty<TypeRef>();
        if (Kind == TokenKind.LessThan)
        {
            using var list = Node(SyntaxKind.TypeArgumentList);
            Advance();
            typeArgs = ParseCommaSep(ParseTypeRefInternal, TokenKind.GreaterThan);
            Expect(TokenKind.GreaterThan, "to close the generic type arguments",
                help: "generic types are written `List<Item>`, `Result<Value, Error>`");
        }

        return Spanned(new TypeRef(name, typeArgs, loc));
    }

    private List<string> ParseTypeParamList()
    {
        using var node = Node(SyntaxKind.TypeParameterList);
        Advance(); // <
        var names = ParseCommaSep(
            () => Expect(TokenKind.TypeIdentifier, "for the type parameter name").Value,
            TokenKind.GreaterThan);
        Expect(TokenKind.GreaterThan, "to close the type parameter list",
            help: "type parameters are written `shape Page<T> { ... }`");
        return names;
    }

    internal FieldDecl ParseFieldDeclInternal(DocComment? leadingDoc = null)
    {
        using var node = Node(SyntaxKind.FieldDeclaration);
        var doc = leadingDoc ?? ParseDocComments();

        var tags = new List<TagApplication>();
        while (Kind == TokenKind.At)
        {
            tags.Add(ParseTagApplication());
            SkipNewlines();
        }

        var loc = Loc;
        var name = Expect(TokenKind.TypeIdentifier, "for the field name",
            help: "fields are written `Name: Type` (field names start with an uppercase letter)");
        Expect(TokenKind.Colon, $"after the field name `{name.Value}`",
            help: "fields are written `Name: Type`");
        var type = ParseTypeRefInternal();

        return Spanned(new FieldDecl(name.Value, type, tags, doc, null, loc));
    }

    internal ParamDecl ParseParamDeclInternal()
    {
        using var node = Node(SyntaxKind.Parameter);
        var loc = Loc;

        if (!IsAnyName(Kind))
        {
            throw Error(
                $"expected a parameter name, found {DescribeActual(Current)}",
                Current,
                help: "parameters are written `name: Type`");
        }
        var nameToken = Advance();
        var name = nameToken.Value;

        Expect(TokenKind.Colon, $"after the parameter name `{name}`",
            help: "parameters are written `name: Type`");

        var tags = new List<TagApplication>();
        while (Kind == TokenKind.At)
            tags.Add(ParseTagApplication());

        var type = ParseTypeRefInternal();
        return Spanned(new ParamDecl(name, type, tags, loc)
        {
            NameEnd = new SourceLocation(nameToken.EndLine, nameToken.EndColumn),
        });
    }

    internal IReadOnlyList<ParamDecl> ParseParamListOrEmpty()
    {
        using var node = Node(SyntaxKind.ParameterList);
        Expect(TokenKind.LParen, "to open the parameter list");
        SkipNewlines();

        if (Kind == TokenKind.RParen)
        {
            Advance();
            return Array.Empty<ParamDecl>();
        }

        var parameters = new List<ParamDecl> { ParseParamDeclInternal() };
        while (TryConsumeListComma())
            parameters.Add(ParseParamDeclInternal());

        SkipNewlines();
        Expect(TokenKind.RParen, "to close the parameter list");
        return parameters;
    }

    private List<string> ParseUsingCapabilities()
    {
        using var node = Node(SyntaxKind.UsingClause);
        Advance(); // using
        Expect(TokenKind.LBracket, "after `using` to list capabilities",
            help: "capabilities are listed in brackets: `using [Moment, CauseId]`");
        var capabilities = ParseCommaSep(
            () => Expect(TokenKind.TypeIdentifier, "for the capability name").Value,
            TokenKind.RBracket);
        Expect(TokenKind.RBracket, "to close the capability list");
        return capabilities;
    }

    private List<string> ParseFulfillsClause()
    {
        using var node = Node(SyntaxKind.FulfillsClause);
        Advance(); // fulfills
        Expect(TokenKind.LParen, "after `fulfills`",
            help: "fulfills clauses reference tracker IDs: `fulfills(\"JIRA-42\")`");
        var refs = new List<string>
        {
            Expect(TokenKind.StringLiteral, "for the tracker reference").Value,
        };
        while (Match(TokenKind.Comma))
            refs.Add(Expect(TokenKind.StringLiteral, "for the tracker reference").Value);
        Expect(TokenKind.RParen, "to close the `fulfills` clause");
        return refs;
    }

    private TypeAliasDecl ParseTypeAliasDecl(DocComment? doc)
    {
        using var node = Node(SyntaxKind.TypeAliasDeclaration);
        var loc = Loc;
        Advance(); // type

        var name = Expect(TokenKind.TypeIdentifier, "after `type` to name the alias",
            help: "type aliases are written `type Name: BaseType`");
        Expect(TokenKind.Colon, $"after the type alias name `{name.Value}`",
            help: "type aliases are written `type Name: BaseType`");
        var baseType = ParseTypeRefInternal();

        SkipNewlines();
        var checks = new List<CheckClause>();
        while (Kind == TokenKind.Check)
        {
            checks.Add(ParseCheckClause());
            SkipNewlines();
        }

        var verifies = new List<VerifyBlock>();
        while (Kind is TokenKind.Verify or TokenKind.DocComment)
        {
            var beforeDoc = Mark();
            var verifyStart = Checkpoint();
            var verifyDoc = ParseDocComments();
            if (Kind != TokenKind.Verify)
            {
                Reset(beforeDoc);
                break;
            }
            verifies.Add(ParseFunctionVerifyBlock(verifyDoc));
            _cst?.AbsorbLeading(verifyStart);
            SkipNewlines();
        }

        return Spanned(new TypeAliasDecl(name.Value, baseType, checks, doc, loc)
        {
            VerifyBlocks = verifies,
        });
    }

    private CheckClause ParseCheckClause()
    {
        using var node = Node(SyntaxKind.CheckClause);
        var loc = Loc;
        Advance(); // check

        string? label = null;
        if (Kind == TokenKind.StringLiteral && !StringContinuesAsCondition(Peek()))
            label = Advance().Value;

        if (label is not null && Kind == TokenKind.Rejects)
        {
            throw Error(
                $"expected a condition after the check label `{label}`, found {DescribeActual(Current)}",
                Current,
                help: "a labelled check is written `check \"<label>\" <condition> rejects <error>`");
        }

        var condition = ParseExpr();
        SkipNewlines();

        Expect(TokenKind.Rejects, "after the check condition",
            help: "check clauses are written `check <condition> rejects <error> [because \"reason\"]`");
        var error = ParseExpr();

        string? because = null;
        var saved = Mark();
        SkipNewlines();
        if (Kind == TokenKind.Because)
        {
            using var becauseClause = Node(SyntaxKind.BecauseClause);
            Advance();
            because = Expect(TokenKind.StringLiteral, "after `because` to state the reason",
                help: "the reason is a quoted string: `because \"total must be positive\"`").Value;
        }
        else
        {
            Reset(saved);
        }

        return Spanned(new CheckClause(label, condition, error, because, loc));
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

    private TraitDecl ParseTraitDecl(DocComment? doc)
    {
        using var node = Node(SyntaxKind.TraitDeclaration);
        var loc = Loc;
        Advance(); // trait

        var name = Expect(TokenKind.TypeIdentifier, "after `trait` to name it");
        Expect(TokenKind.LBrace, $"to open the body of trait `{name.Value}`");
        SkipNewlines();

        var fields = new List<FieldDecl>();
        while (CanStartFieldDecl())
        {
            fields.Add(ParseFieldDeclInternal());
            if (!ConsumeMemberSep())
                break;
        }

        SkipNewlines();
        ExpectTerminator(TokenKind.RBrace, $"to close trait `{name.Value}`");
        return Spanned(new TraitDecl(name.Value, fields, doc, loc));
    }

    private bool CanStartFieldDecl() =>
        Kind is TokenKind.DocComment or TokenKind.At or TokenKind.TypeIdentifier;

    private UnionDecl ParseUnionDecl(DocComment? doc)
    {
        using var node = Node(SyntaxKind.UnionDeclaration);
        var loc = Loc;
        Advance(); // union

        var name = Expect(TokenKind.TypeIdentifier, "after `union` to name it");

        IReadOnlyList<string> typeParams = Array.Empty<string>();
        if (Kind == TokenKind.LessThan)
            typeParams = ParseTypeParamList();

        if (Kind == TokenKind.LParen)
        {
            List<TypeRef> typeCases;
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
                typeCases = ParseCommaSep(ParseTypeRefInternal, TokenKind.RParen);
                SkipNewlines();
                Expect(TokenKind.RParen, $"to close the type cases of union `{name.Value}`");
            }
            TransitionsBlock? caseTransitions = null;
            var inline = InlineCasesFollow()
                ? ParseVariantBody("union", name.Value, out caseTransitions)
                : new List<UnionVariant>();
            return Spanned(new UnionDecl(name.Value, typeParams, inline, doc, loc)
            {
                TypeCases = typeCases,
                Transitions = caseTransitions,
            });
        }

        var variants = ParseVariantBody("union", name.Value, out var transitions);
        return Spanned(new UnionDecl(name.Value, typeParams, variants, doc, loc) { Transitions = transitions });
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

    private ErrorDecl ParseErrorDecl(DocComment? doc)
    {
        using var node = Node(SyntaxKind.ErrorDeclaration);
        var loc = Loc;
        Advance(); // error

        var name = Expect(TokenKind.TypeIdentifier, "after `error` to name it");
        var variants = ParseVariantBody("error", name.Value, out _);
        return Spanned(new ErrorDecl(name.Value, variants, doc, loc));
    }

    private List<UnionVariant> ParseVariantBody(string kind, string name, out TransitionsBlock? transitions)
    {
        transitions = null;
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

        var variants = new List<UnionVariant> { ParseUnionVariant() };
        while (true)
        {
            if (!ConsumeMemberSep())
                break;
            if (!VariantFollows())
                break;
            variants.Add(ParseUnionVariant());
        }

        SkipNonCode();
        if (Kind == TokenKind.Transitions && kind == "union")
        {
            transitions = ParseTransitionsBlock(unionHost: true);
            SkipNonCode();
        }
        ExpectTerminator(TokenKind.RBrace, $"to close {kind} `{name}`");
        return variants;
    }

    private bool VariantFollows()
    {
        var i = _pos;
        while (TokenAt(i).Kind is TokenKind.DocComment or TokenKind.Newline)
            i++;
        return TokenAt(i).Kind == TokenKind.TypeIdentifier;
    }

    private UnionVariant ParseUnionVariant()
    {
        using var node = Node(SyntaxKind.UnionVariant);
        var doc = ParseDocComments();
        var loc = Loc;
        var name = Expect(TokenKind.TypeIdentifier, "for the variant name",
            help: "variant names start with an uppercase letter");

        IReadOnlyList<FieldDecl> fields = Array.Empty<FieldDecl>();
        if (Kind == TokenKind.LParen)
        {
            using var list = Node(SyntaxKind.VariantFieldList);
            Advance();
            fields = ParseCommaSep(ParseVariantField, TokenKind.RParen);
            Expect(TokenKind.RParen, $"to close the fields of variant `{name.Value}`");
        }

        return Spanned(new UnionVariant(name.Value, fields, doc, loc));
    }

    private EnumDecl ParseEnumDecl(DocComment? doc)
    {
        using var node = Node(SyntaxKind.EnumDeclaration);
        var loc = Loc;
        Advance(); // enum

        var name = Expect(TokenKind.TypeIdentifier, "after `enum` to name it");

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

        var members = new List<EnumMember> { ParseEnumMember(name.Value) };
        while (true)
        {
            if (!ConsumeMemberSep())
                break;
            if (!VariantFollows())
                break;
            members.Add(ParseEnumMember(name.Value));
        }

        SkipNonCode();
        ExpectTerminator(TokenKind.RBrace, $"to close enum `{name.Value}`");
        return Spanned(new EnumDecl(name.Value, members, doc, loc));
    }

    private EnumMember ParseEnumMember(string enumName)
    {
        using var node = Node(SyntaxKind.EnumMember);
        var doc = ParseDocComments();
        var loc = Loc;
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

        long? discriminant = null;
        if (Kind == TokenKind.Equals)
        {
            using var discriminantNode = Node(SyntaxKind.EnumDiscriminant);
            Advance();
            var literal = Expect(TokenKind.IntegerLiteral, $"for the discriminant of enum member `{name.Value}`",
                help: "a discriminant is a whole number: `Active = 1`");
            if (!long.TryParse(literal.Value, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var parsed))
            {
                throw Error(
                    $"discriminant `{literal.Value}` of enum member `{name.Value}` is out of range",
                    literal,
                    help: $"a discriminant is a whole number no larger than {Ast.EnumDecl.MaxDiscriminant}");
            }
            discriminant = parsed;
        }

        string? alias = null;
        if (Kind == TokenKind.As)
        {
            using var aliasNode = Node(SyntaxKind.EnumAlias);
            Advance();
            alias = Expect(TokenKind.StringLiteral, $"for the alias of enum member `{name.Value}`",
                help: "an alias is a string literal: `PastDue as \"past_due\"`").Value
                .Normalize(System.Text.NormalizationForm.FormC);
        }

        return Spanned(new EnumMember(name.Value, discriminant, alias, doc, loc));
    }

    private FieldDecl ParseVariantField()
    {
        using var node = Node(SyntaxKind.FieldDeclaration);
        var tags = new List<TagApplication>();
        while (Kind == TokenKind.At)
            tags.Add(ParseTagApplication());

        var loc = Loc;
        var name = Expect(TokenKind.TypeIdentifier, "for the variant field name");
        Expect(TokenKind.Colon, $"after the variant field name `{name.Value}`",
            help: "variant fields are written `Name: Type`");
        var type = ParseTypeRefInternal();
        return Spanned(new FieldDecl(name.Value, type,
            tags.Count > 0 ? tags : Array.Empty<TagApplication>(), null, null, loc));
    }

    private ShapeDecl ParseShapeDecl(DocComment? doc, IReadOnlyList<TagApplication> tags)
    {
        using var node = Node(SyntaxKind.ShapeDeclaration);
        var loc = Loc;
        Advance(); // shape

        var name = Expect(TokenKind.TypeIdentifier, "after `shape` to name it");

        IReadOnlyList<string> typeParams = Array.Empty<string>();
        if (Kind == TokenKind.LessThan)
            typeParams = ParseTypeParamList();

        IReadOnlyList<TypeRef> traits = Kind == TokenKind.Colon
            ? ParseTraitImplList()
            : Array.Empty<TypeRef>();

        var members = ParseShapeBody("shape", name.Value);

        return Spanned(new ShapeDecl(
            name.Value,
            typeParams,
            traits,
            members.OfType<FieldDecl>().ToList(),
            members.OfType<CheckClause>().ToList(),
            members.OfType<TransitionsBlock>().FirstOrDefault(),
            members.OfType<ExampleBlock>().ToList(),
            tags,
            members.OfType<ImplementBlock>().ToList(),
            doc,
            loc));
    }

    private EntityDecl ParseEntityDecl(DocComment? doc, IReadOnlyList<TagApplication> tags)
    {
        using var node = Node(SyntaxKind.EntityDeclaration);
        var loc = Loc;
        Advance(); // entity

        var name = Expect(TokenKind.TypeIdentifier, "after `entity` to name it");

        IReadOnlyList<string> typeParams = Array.Empty<string>();
        if (Kind == TokenKind.LessThan)
            typeParams = ParseTypeParamList();

        // Optional explicit identity clause: entity Order(Id, Region) { ... }
        IReadOnlyList<string>? identity = null;
        if (Kind == TokenKind.LParen)
        {
            using var identityClause = Node(SyntaxKind.IdentityClause);
            Advance();
            var fields = new List<string>
            {
                Expect(TokenKind.TypeIdentifier, "for the identity field name",
                    help: "identity clauses list one or more fields: `entity Order(Id) { ... }`").Value,
            };
            while (Match(TokenKind.Comma))
                fields.Add(Expect(TokenKind.TypeIdentifier, "for the identity field name").Value);
            Expect(TokenKind.RParen, "to close the identity clause");
            identity = fields;
        }

        IReadOnlyList<TypeRef> traits = Kind == TokenKind.Colon
            ? ParseTraitImplList()
            : Array.Empty<TypeRef>();

        var members = ParseShapeBody("entity", name.Value);

        return Spanned(new EntityDecl(
            name.Value,
            typeParams,
            traits,
            members.OfType<FieldDecl>().ToList(),
            members.OfType<CheckClause>().ToList(),
            members.OfType<TransitionsBlock>().FirstOrDefault(),
            members.OfType<ExampleBlock>().ToList(),
            tags,
            members.OfType<ImplementBlock>().ToList(),
            identity,
            doc,
            loc));
    }

    private List<TypeRef> ParseTraitImplList()
    {
        using var node = Node(SyntaxKind.TraitList);
        Advance(); // colon
        var traits = new List<TypeRef> { ParseTypeRefInternal() };
        while (Match(TokenKind.Comma))
            traits.Add(ParseTypeRefInternal());
        return traits;
    }

    private List<AstNode> ParseShapeBody(string kind, string name)
    {
        Expect(TokenKind.LBrace, $"to open the body of {kind} `{name}`");
        SkipNewlines();

        var members = new List<AstNode>();
        while (Kind != TokenKind.RBrace && Kind != TokenKind.Eof)
        {
            var before = _pos;
            var depth = TreeDepth;
            try
            {
                members.Add(ParseShapeMember());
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
        return members;
    }

    private AstNode ParseShapeMember()
    {
        var start = Checkpoint();
        var doc = ParseDocComments();
        AstNode member = Kind switch
        {
            TokenKind.Transitions when doc is null => ParseTransitionsBlock(),
            TokenKind.Example => ParseExampleBlock(doc),
            TokenKind.Implement when doc is null => ParseImplementBlock(),
            TokenKind.Check when doc is null => ParseCheckClause(),
            _ when doc is not null && (IsAnyName(Kind) || Kind == TokenKind.At) => ParseFieldDeclInternal(doc),
            _ when doc is not null => throw Error(
                "a doc comment in a shape or entity must describe a field or example",
                Current,
                help: "move the comment before a field or an `example` block, or use `//` for a regular comment"),
            _ => ParseFieldDeclInternal(),
        };
        _cst?.AbsorbLeading(start);
        return member;
    }

    private ExampleBlock ParseExampleBlock(DocComment? doc = null)
    {
        using var node = Node(SyntaxKind.ExampleBlock);
        var loc = Loc;
        Advance(); // example

        var name = Expect(TokenKind.TypeIdentifier, "after `example` to name it",
            help: "examples are named values: `example Standard { Sku: \"WIDGET-001\" }`");
        TypeRef? type = null;
        if (Kind == TokenKind.Colon)
        {
            Advance();
            type = ParseTypeRefInternal();
        }
        Expect(TokenKind.LBrace, $"to open example `{name.Value}`");
        SkipNewlines();

        var fields = new List<FieldAssignment>();
        while (IsAnyName(Kind))
        {
            fields.Add(ParseFieldAssignmentInternal());
            if (!ConsumeMemberSep())
                break;
        }

        SkipNewlines();
        ExpectTerminator(TokenKind.RBrace, $"to close example `{name.Value}`");
        return Spanned(new ExampleBlock(name.Value, fields, loc) { Doc = doc, Type = type });
    }

    private ImplementBlock ParseImplementBlock()
    {
        using var node = Node(SyntaxKind.ImplementBlock);
        var loc = Loc;
        Advance(); // implement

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

        var mappings = new List<FieldAliasMapping> { ParseFieldAliasMapping() };
        while (true)
        {
            if (!ConsumeMemberSep())
                break;
            if (Kind == TokenKind.RBrace)
                break;
            mappings.Add(ParseFieldAliasMapping());
        }

        SkipNewlines();
        ExpectTerminator(TokenKind.RBrace, $"to close the implement block for `{traitName.Value}`");
        return Spanned(new ImplementBlock(traitName.Value, mappings, loc));
    }

    private FieldAliasMapping ParseFieldAliasMapping()
    {
        using var node = Node(SyntaxKind.FieldAliasMapping);
        var loc = Loc;
        var traitField = Expect(TokenKind.TypeIdentifier, "for the trait field name");
        Expect(TokenKind.Equals, $"after the trait field `{traitField.Value}`",
            help: "mappings are written `TraitField = ShapeField.Path`");
        var sourcePath = ParseDottedNamePath();
        return Spanned(new FieldAliasMapping(traitField.Value, sourcePath, loc));
    }

    private TagDecl ParseTagDecl()
    {
        using var node = Node(SyntaxKind.TagDeclaration);
        var loc = Loc;
        Advance(); // tag

        var name = Expect(TokenKind.TypeIdentifier, "after `tag` to name it",
            help: "tags are declared `tag Name`, `tag Name propagates`, or `tag Name { Field: Type }`");

        if (Kind == TokenKind.Propagates)
        {
            Advance();
            if (Kind == TokenKind.Blocks)
            {
                Advance();
                Expect(TokenKind.LBracket, "after `blocks` to list the blocked capabilities",
                    help: "blocked capabilities are listed in brackets: `tag PII propagates blocks [Export]`");
                var capabilities = ParseCommaSep(
                    () => Expect(TokenKind.TypeIdentifier, "for the capability name").Value,
                    TokenKind.RBracket);
                Expect(TokenKind.RBracket, "to close the capability list");
                return Spanned(new TagDecl(name.Value, true, capabilities, Array.Empty<FieldDecl>(), loc));
            }

            return Spanned(new TagDecl(
                name.Value, true, Array.Empty<string>(), Array.Empty<FieldDecl>(), loc));
        }

        if (Kind == TokenKind.LBrace)
        {
            Advance();
            SkipNewlines();
            var fields = new List<FieldDecl>();
            while (CanStartFieldDecl())
            {
                fields.Add(ParseFieldDeclInternal());
                if (!ConsumeMemberSep())
                    break;
            }
            SkipNewlines();
            ExpectTerminator(TokenKind.RBrace, $"to close tag `{name.Value}`");
            return Spanned(new TagDecl(name.Value, false, Array.Empty<string>(), fields, loc));
        }

        return Spanned(new TagDecl(
            name.Value, false, Array.Empty<string>(), Array.Empty<FieldDecl>(), loc));
    }

    private ProjectionDecl ParseProjectionDecl()
    {
        using var node = Node(SyntaxKind.ProjectionDeclaration);
        var loc = Loc;
        Advance(); // projection

        var name = Expect(TokenKind.TypeIdentifier, "after `projection` to name it");
        Expect(TokenKind.Handles, $"after the projection name `{name.Value}`",
            help: "projections declare the event union they fold: `projection Dashboard handles OrderEvent { ... }`");
        var eventType = ParseTypeRefInternal();

        TypeRef? rejects = null;
        if (Kind == TokenKind.Rejects)
        {
            Advance();
            rejects = ParseTypeRefInternal();
        }

        Expect(TokenKind.LBrace, $"to open projection `{name.Value}`");
        SkipNewlines();

        // Required init block.
        var initNode = Node(SyntaxKind.ProjectionInit);
        var initLoc = Loc;
        Expect(TokenKind.Init, $"to open the initial state of projection `{name.Value}`",
            help: "every projection starts with an `init { Field: value, ... }` block");
        Expect(TokenKind.LBrace, "after `init`");
        SkipNewlines();
        var initFields = new List<FieldAssignment>();
        while (IsAnyName(Kind))
        {
            initFields.Add(ParseFieldAssignmentInternal());
            if (!ConsumeMemberSep())
                break;
        }
        SkipNewlines();
        ExpectTerminator(TokenKind.RBrace, "to close the `init` block");
        initNode.Dispose();
        var initBlock = new Block(
            Array.Empty<AstNode>(),
            new ConstructExpr(TypeRef.Simple("_Init"), initFields, initLoc),
            initLoc)
        {
            End = PrevEnd,
        };

        SkipNewlines();

        // When handlers.
        var handlers = new List<WhenHandler>();
        while (Kind == TokenKind.When)
        {
            handlers.Add(ParseWhenHandler());
            if (!ConsumeMemberSep())
                break;
        }

        SkipNewlines();

        // Verify blocks.
        var verifies = new List<VerifyBlock>();
        while (Kind is TokenKind.Verify or TokenKind.DocComment)
        {
            var verifyStart = Checkpoint();
            var verifyDoc = ParseDocComments();
            if (Kind != TokenKind.Verify)
                throw Error(
                    "a doc comment in a projection must describe a verify block",
                    Current,
                    help: "move the comment before a `verify` block, or use `//` for a regular comment");
            verifies.Add(ParseProjectionVerifyBlock(verifyDoc));
            _cst?.AbsorbLeading(verifyStart);
            SkipNewlines();
        }

        SkipNewlines();
        ExpectTerminator(TokenKind.RBrace, $"to close projection `{name.Value}`");
        return Spanned(new ProjectionDecl(name.Value, eventType, rejects, initBlock, handlers, verifies, loc));
    }

    private WhenHandler ParseWhenHandler()
    {
        using var node = Node(SyntaxKind.WhenHandler);
        var loc = Loc;
        Advance(); // when

        var variant = Expect(TokenKind.TypeIdentifier, "after `when` to name the event variant",
            help: "handlers are written `when VariantName(binding) { ... }`");
        Expect(TokenKind.LParen, $"after the variant name `{variant.Value}` to bind the event");
        var binding = Expect(TokenKind.Identifier, "for the event binding name",
            help: "the binding is a lowercase name: `when OrderSubmitted(evt) { ... }`");
        Expect(TokenKind.RParen, "to close the event binding");

        var body = ParseBlockInternal();
        return Spanned(new WhenHandler(variant.Value, binding.Value, body, loc));
    }

    private FunctionDecl ParseBodyFunction(DocComment? doc)
    {
        using var node = Node(SyntaxKind.FunctionDeclaration);
        var loc = Loc;
        var kindToken = Advance(); // pure | contextual
        var kind = kindToken.Kind == TokenKind.Pure ? FunctionKind.Pure : FunctionKind.Contextual;

        var name = Expect(TokenKind.TypeIdentifier, $"after `{kindToken.Value}` to name the function",
            help: "function names start with an uppercase letter: `pure CalculateTotal(...)`");
        RejectGenericFunction(name.Value);
        var parameters = ParseParamListOrEmpty();
        Expect(TokenKind.Colon, $"after the parameters of `{name.Value}` for its return type",
            help: "function signatures are written `Name(params): ReturnType`");
        var returnTags = ParseReturnTags();
        var returnType = ParseTypeRefInternal();
        SkipNewlines();

        TypeRef? rejects = null;
        IReadOnlyList<TypeRef> moreRejects = Array.Empty<TypeRef>();
        IReadOnlyList<string>? capabilities = null;
        IReadOnlyList<string>? fulfills = null;
        SourceLocation? rejectsClauseLocation = null;
        SourceLocation? capabilitiesClauseLocation = null;
        SourceLocation? fulfillsClauseLocation = null;
        var checks = new List<CheckClause>();
        var verifies = new List<VerifyBlock>();
        var foralls = new List<ForallBlock>();

        while (true)
        {
            if (Kind == TokenKind.Rejects)
            {
                if (rejects is not null)
                    throw DuplicateSignatureClause("rejects");

                using var rejectsClause = Node(SyntaxKind.RejectsClause);
                rejectsClauseLocation = Loc;
                Advance();
                (rejects, moreRejects) = ParseRejectsChannels();
            }
            else if (Kind == TokenKind.Using)
            {
                if (capabilities is not null)
                    throw DuplicateSignatureClause("using");

                capabilitiesClauseLocation = Loc;
                capabilities = ParseUsingCapabilities();
            }
            else if (Kind == TokenKind.Fulfills)
            {
                if (fulfills is not null)
                    throw DuplicateSignatureClause("fulfills");

                fulfillsClauseLocation = Loc;
                fulfills = ParseFulfillsClause();
            }
            else if (Kind == TokenKind.Check)
            {
                checks.Add(ParseCheckClause());
            }
            else if (Kind is TokenKind.Verify or TokenKind.DocComment)
            {
                var verifyStart = Checkpoint();
                var verifyDoc = ParseDocComments();
                if (Kind != TokenKind.Verify)
                    throw Error(
                        "a doc comment in a function signature must describe a verify block",
                        Current,
                        help: "move the comment before a `verify` block, or use `//` for a regular comment");
                AddFunctionVerify(verifyDoc, verifies, foralls);
                _cst?.AbsorbLeading(verifyStart);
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

        if (Kind != TokenKind.LBrace)
        {
            throw Error(
                $"expected `{{` to start the body of `{name.Value}`, found {DescribeActual(Current)}",
                Current,
                label: "expected the function body here",
                help: $"`{kindToken.Value}` functions require a body; declare the function `extern` if it is implemented by the host");
        }
        var body = ParseBlockInternal();

        return Spanned(new FunctionDecl(
            kind, name.Value, parameters, returnType, rejects,
            capabilities ?? Array.Empty<string>(),
            checks, verifies, body, doc, fulfills ?? Array.Empty<string>(), loc)
        {
            ForallBlocks = foralls,
            ReturnTags = returnTags,
            MoreRejects = moreRejects,
            RejectsClauseLocation = rejectsClauseLocation,
            CapabilitiesClauseLocation = capabilitiesClauseLocation,
            FulfillsClauseLocation = fulfillsClauseLocation,
        });
    }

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

    private FunctionDecl ParseExternFunction(DocComment? doc)
    {
        using var node = Node(SyntaxKind.FunctionDeclaration);
        var loc = Loc;
        var isPublic = Match(TokenKind.Public);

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
        var parameters = ParseParamListOrEmpty();
        Expect(TokenKind.Colon, $"after the parameters of `{name.Value}` for its return type",
            help: "function signatures are written `Name(params): ReturnType`");
        var returnTags = ParseReturnTags();
        var returnType = ParseTypeRefInternal();
        SkipNewlines();

        string? because = null;
        SourceLocation? becauseLocation = null;
        var checks = new List<CheckClause>();
        var verifies = new List<VerifyBlock>();
        var foralls = new List<ForallBlock>();
        while (true)
        {
            if (Kind == TokenKind.Because)
            {
                if (because is not null)
                    throw DuplicateSignatureClause("because");

                using var becauseClause = Node(SyntaxKind.BecauseClause);
                becauseLocation = Loc;
                Advance();
                because = Expect(TokenKind.StringLiteral,
                    "after `because` to state what the domain relies on in the host implementation").Value;
            }
            else if (Kind == TokenKind.Check)
                checks.Add(ParseCheckClause());
            else if (Kind is TokenKind.Verify or TokenKind.DocComment)
            {
                var beforeDoc = Mark();
                var verifyStart = Checkpoint();
                var verifyDoc = ParseDocComments();
                if (Kind != TokenKind.Verify)
                {
                    Reset(beforeDoc);
                    break;
                }
                AddFunctionVerify(verifyDoc, verifies, foralls);
                _cst?.AbsorbLeading(verifyStart);
            }
            else if (IsRemovedClaimKeyword())
                throw RemovedClaimKeyword();
            else
                break;
            SkipNewlines();
        }

        return Spanned(new FunctionDecl(
            FunctionKind.Extern, name.Value, parameters, returnType, null,
            Array.Empty<string>(), checks, verifies,
            null, doc, Array.Empty<string>(), loc)
        {
            Visibility = isPublic ? Visibility.Public : Visibility.Internal,
            ForallBlocks = foralls,
            ReturnTags = returnTags,
            Because = because,
            BecauseClauseLocation = becauseLocation,
        });
    }

    private IReadOnlyList<TagApplication> ParseReturnTags()
    {
        if (Kind != TokenKind.At)
            return Array.Empty<TagApplication>();

        var tags = new List<TagApplication>();
        while (Kind == TokenKind.At)
            tags.Add(ParseTagApplication());
        return tags;
    }

    private enum VerifyExpectationSet
    {
        Full,

        Transition,
    }

    private void AddFunctionVerify(DocComment? doc, List<VerifyBlock> verifies, List<ForallBlock> foralls)
    {
        if (IsForallVerify())
        {
            if (doc is not null)
                throw Error(
                    "a doc comment cannot describe a `verify … forall` block",
                    Current,
                    help: "use `//` for a regular comment, or move the doc comment before a `verify` block without `forall`");
            foralls.Add(ParseForallBlock());
        }
        else
        {
            verifies.Add(ParseFunctionVerifyBlock(doc));
        }
    }

    private bool IsForallVerify()
    {
        var offset = 1;
        if (Peek(offset).Kind != TokenKind.StringLiteral)
            return false;
        offset++;
        if (Peek(offset).Kind == TokenKind.Fulfills)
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
        return Peek(offset).Kind == TokenKind.Forall;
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

    private VerifyBlock ParseFunctionVerifyBlock(DocComment? doc = null)
    {
        using var node = Node(SyntaxKind.VerifyBlock);
        var loc = Loc;
        Advance(); // verify

        var (name, fulfills) = ParseVerifyHeader();
        SkipNewlines();

        var assertions = new List<VerifyAssertion>();
        while (Kind is TokenKind.LParen or TokenKind.It)
        {
            assertions.Add(ParseFunctionVerifyAssertion());
            if (Kind != TokenKind.Newline)
                break;
            SkipNewlines();
        }

        SkipNewlines();
        ExpectTerminator(TokenKind.RBrace, "to close the verify block");
        return Spanned(new VerifyBlock(name, assertions, fulfills, loc) { Doc = doc });
    }

    private (string Name, IReadOnlyList<string> Fulfills) ParseVerifyHeader()
    {
        var name = ExpectVerifyName();
        var fulfills = Kind == TokenKind.Fulfills
            ? ParseFulfillsClause()
            : (IReadOnlyList<string>)Array.Empty<string>();
        if (Kind == TokenKind.Forall)
            throw Error(
                "`forall` is only allowed on a function's or a `transitions` block's `verify` block",
                Current,
                help: "state the universal claim on the function or the transition it is about, or write example rows here: `verify \"...\" { ... }`");
        Expect(TokenKind.LBrace, "to open the verify block");
        return (name, fulfills);
    }

    private string ExpectVerifyName() =>
        Expect(TokenKind.StringLiteral, "after `verify` to name the case",
            help: "verify blocks are named with a string: `verify \"description\" { ... }`").Value;

    private VerifyAssertion ParseFunctionVerifyAssertion(bool forall = false)
    {
        using var node = Node(SyntaxKind.VerifyRow);
        var loc = Loc;

        var explicitSubject = Kind == TokenKind.It;
        List<AstNode> inputs;
        using (Node(SyntaxKind.VerifyInputList))
        {
            if (explicitSubject)
            {
                Advance(); // it
                Expect(TokenKind.LParen, "after `it` to apply the verify subject",
                    help: "`it` is the block's subject; apply it to inputs like a call: `it(a, b)`");
            }
            else
            {
                Advance(); // (
            }

            inputs = ParseCommaSep(ParseVerifyInput, TokenKind.RParen);
            Expect(TokenKind.RParen, "to close the verify inputs");
        }
        SkipNewlines();
        if (forall && Kind == TokenKind.Rejects)
            throw Error(
                "a `rejects` row cannot sit inside a `forall` block, because a universal claim states a value, not a rejection",
                Current,
                help: "move the row to a `verify` block without `forall`: `verify \"...\" { (input) rejects Error.Kind }`");
        var expectation = ParseVerifyExpectation(VerifyExpectationSet.Full);
        return Spanned(new VerifyAssertion(inputs, expectation, loc) { SubjectExplicit = explicitSubject });
    }

    private AstNode ParseVerifyInput()
    {
        var writtenLocation = Loc;
        if (IsAnyName(Kind) && Peek().Kind == TokenKind.Colon)
        {
            using var node = Node(SyntaxKind.VerifyLabeledInput);
            var label = Advance();
            Advance(); // colon
            var value = ParseExpr();
            return Spanned(new FieldAssignment([label.Value], value, writtenLocation) { PartSpans = [SpanOf(label)] })
                with { WrittenLocation = writtenLocation };
        }

        return ParseExpr() with { WrittenLocation = writtenLocation };
    }

    private VerifyExpectation ParseVerifyExpectation(
        VerifyExpectationSet set)
    {
        var loc = Loc;
        switch (Kind)
        {
            case TokenKind.Is:
                return ParseIsExpectation(set, loc);

            case TokenKind.EqualEqual:
                return ParseEqualityExpectation(set, loc);

            case TokenKind.Rejects:
                {
                    using var node = Node(SyntaxKind.RejectsExpectation);
                    Advance();
                    var error = ParseExpr();
                    return Spanned(new VerifyExpectation(null, null, error, null, null, loc));
                }

            case TokenKind.LessEqual:
            case TokenKind.GreaterEqual:
            case TokenKind.LessThan:
            case TokenKind.GreaterThan:
            case TokenKind.NotEqual:
                if (set != VerifyExpectationSet.Full)
                    throw ComparisonOnlyInFunctionVerifies();
                {
                    using var node = Node(SyntaxKind.ComparisonExpectation);
                    var op = Advance();
                    var value = ParseExpr();
                    RejectTagClauseOnComparison(op.Value);
                    return Spanned(new VerifyExpectation(value, null, null, null, null, loc)
                    {
                        ComparisonOp = op.Value,
                    });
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
            "comparison expectations (`is not`, `!=`, `<`, `<=`, `>`, `>=`) are only supported in function verifies",
            Current,
            help: "a transition row and a row of facts state equality (`is value` / `== value`) or a structural pattern (`is { ... }`)");

    private VerifyExpectation ParseIsExpectation(VerifyExpectationSet set, SourceLocation loc)
    {
        using var node = Node(SyntaxKind.IsExpectation);
        Advance(); // is

        if (Kind == TokenKind.LBrace)
        {
            node.Retag(SyntaxKind.IsPatternExpectation);
            Advance();
            SkipNewlines();
            var trailingComma = false;
            var items = InPatternContext(
                () => ParseCommaSepTrailing(ParseVerifyPatternItem, TokenKind.RBrace, out trailingComma));
            SkipNewlines();
            Expect(TokenKind.RBrace, "to close the `is` pattern");
            return Spanned(new VerifyExpectation(null, items, null, null, null, loc) { TrailingComma = trailingComma });
        }

        if (Kind == TokenKind.Not)
        {
            if (set != VerifyExpectationSet.Full)
                throw ComparisonOnlyInFunctionVerifies();
            node.Retag(SyntaxKind.IsNotExpectation);
            Advance(); // not
            var negValue = ParseExpr();
            RejectTagClauseOnComparison("is not");
            return Spanned(new VerifyExpectation(negValue, null, null, null, null, loc) { ComparisonOp = "!=", SpelledIs = true });
        }

        var value = ParseExpr();

        if (Kind == TokenKind.Tagged || (Kind == TokenKind.Not && Peek().Kind == TokenKind.Tagged))
        {
            if (set != VerifyExpectationSet.Full)
                throw Error(
                    $"tagged-value expectations are only supported in function verifies, found {DescribeActual(Current)}",
                    Current,
                    help: "tagged-value expectations (`is value tagged [...]`) are only supported in function verifies");

            using var tagged = Node(SyntaxKind.TaggedClause);
            var notTagged = Match(TokenKind.Not);
            Expect(TokenKind.Tagged, notTagged ? "after `not`" : "after the expected value");
            Expect(TokenKind.LBracket, "after `tagged` to list the expected tags");
            SkipNewlines();
            var tags = ParseCommaSep(ParseTagApplication, TokenKind.RBracket);
            SkipNewlines();
            Expect(TokenKind.RBracket, "to close the expected tag list");
            return Spanned(new VerifyExpectation(value, null, null, null, tags, loc)
            {
                NotTagged = notTagged,
            });
        }

        return Spanned(new VerifyExpectation(value, null, null, null, null, loc) { SpelledIs = true });
    }

    private VerifyPatternItem ParseVerifyPatternItem()
    {
        using var node = Node(SyntaxKind.FieldExpectation);
        var loc = Loc;

        if (LooksLikeFieldPath())
        {
            var path = ParseDottedNamePath(out var pathSpans);
            Expect(TokenKind.Colon, "between the field name and its expectation",
                help: "colon binds a field expectation: `Total: 42.00`, `Total: > 30.00`, or `Line: { Qty: 2 }`");
            SkipNewlines();

            // Comparison / predicate chain: the expectation rooted at the field.
            if (IsPatternComparisonOp(Kind))
            {
                var predicate = ParseFieldExpectationChain(path, pathSpans);
                return Spanned(new VerifyPatternItem(null, predicate, loc)
                {
                    ColonBound = true, BoundPath = path, BoundPathSpans = pathSpans,
                });
            }

            if (Kind == TokenKind.LBrace)
            {
                var predicate = ParseNestedFieldExpectation(path, pathSpans);
                return Spanned(new VerifyPatternItem(null, predicate, loc) { ColonBound = true });
            }

            var value = ParseExpr();
            var field = Spanned(new FieldAssignment(path, value, loc) { PartSpans = pathSpans });
            return Spanned(new VerifyPatternItem(field, null, loc) { ColonBound = true });
        }

        var bare = ParseExpr();
        return Spanned(new VerifyPatternItem(null, bare, loc));
    }

    private static bool IsPatternComparisonOp(TokenKind kind) => kind is
        TokenKind.LessThan or TokenKind.GreaterThan or TokenKind.LessEqual
        or TokenKind.GreaterEqual or TokenKind.EqualEqual or TokenKind.NotEqual;

    private static AstNode FieldPathExpr(IReadOnlyList<string> path, SourceLocation loc, IReadOnlyList<NameSpan> spans) =>
        path.Count == 1
            ? new IdentifierExpr(path[0], loc)
            : new QualifiedIdentifierExpr(path, loc) { PartSpans = spans.Count == path.Count ? spans : null };

    private AstNode ParseFieldExpectationChain(IReadOnlyList<string> path, IReadOnlyList<NameSpan> spans)
    {
        var start = Checkpoint();
        AstNode result = ParseOneFieldComparison(path, spans);
        while (Kind is TokenKind.AndAnd or TokenKind.OrOr)
        {
            OpenAt(start, SyntaxKind.BinaryPattern);
            var op = Advance();
            SkipNewlines();
            AstNode right = IsPatternComparisonOp(Kind)
                ? ParseOneFieldComparison(path, spans)
                : ParseExpr();
            CloseNode();
            result = Spanned(new BinaryExpr(result, op.Value, right, result.Location));
        }
        return result;
    }

    private BinaryExpr ParseOneFieldComparison(IReadOnlyList<string> path, IReadOnlyList<NameSpan> spans)
    {
        using var node = Node(SyntaxKind.FieldComparisonExpectation);
        var loc = Loc;
        var op = Advance(); // comparison operator
        var rhs = ParseAddSub();
        return Spanned(new BinaryExpr(FieldPathExpr(path, loc, spans), op.Value, rhs, loc));
    }

    private AstNode ParseNestedFieldExpectation(IReadOnlyList<string> parent, IReadOnlyList<NameSpan> parentSpans)
    {
        using var node = Node(SyntaxKind.NestedFieldExpectation);
        var loc = Loc;
        Advance(); // {
        SkipNewlines();
        var entries = InPatternContext(
            () => ParseCommaSepTrailing(() => ParseNestedEntry(parent, parentSpans), TokenKind.RBrace, out _));
        SkipNewlines();
        Expect(TokenKind.RBrace, "to close the nested field expectation");

        if (entries.Count == 0)
            throw Error(
                "a nested field expectation must contain at least one entry",
                Current,
                help: "list the fields to assert: `Line: { Qty: 2, Price: > 0.00 }`");

        AstNode conjunction = entries[0];
        for (int i = 1; i < entries.Count; i++)
            conjunction = Spanned(new BinaryExpr(conjunction, "&&", entries[i], loc));
        return conjunction;
    }

    private AstNode ParseNestedEntry(IReadOnlyList<string> parent, IReadOnlyList<NameSpan> parentSpans)
    {
        using var node = Node(SyntaxKind.FieldExpectation);
        var loc = Loc;
        var sub = ParseDottedNamePath(out var subSpans);
        var fullPath = parent.Concat(sub).ToList();
        var fullSpans = parentSpans.Concat(subSpans).ToList();
        Expect(TokenKind.Colon, "between the nested field name and its expectation");
        SkipNewlines();

        if (IsPatternComparisonOp(Kind))
            return ParseFieldExpectationChain(fullPath, fullSpans);
        if (Kind == TokenKind.LBrace)
            return ParseNestedFieldExpectation(fullPath, fullSpans);

        var value = ParseExpr();
        return Spanned(new BinaryExpr(FieldPathExpr(fullPath, loc, fullSpans), "==", value, loc));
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

    private void RejectTagClauseOnComparison(string op)
    {
        if (Kind == TokenKind.Tagged || (Kind == TokenKind.Not && Peek().Kind == TokenKind.Tagged))
            throw Error(
                $"tag clauses are only valid on equality expectations; `{op}` is a comparison",
                Current,
                code: DiagnosticCodes.TagOnComparisonExpectation,
                help: "drop the tag clause, or assert equality with `is <value> tagged [...]`");
    }

    private VerifyExpectation ParseEqualityExpectation(VerifyExpectationSet set, SourceLocation loc)
    {
        using var node = Node(SyntaxKind.EqualsExpectation);
        Advance(); // ==
        var value = ParseExpr();

        if (set == VerifyExpectationSet.Full)
        {
            var saved = Mark();
            SkipNewlines();
            if (Kind == TokenKind.Emits)
            {
                using var emits = Node(SyntaxKind.EmitsClause);
                Advance();
                Expect(TokenKind.LBracket, "after `emits` to list the expected events");
                SkipNewlines();
                var events = ParseCommaSepTrailing(ParseExpr, TokenKind.RBracket, out var trailingComma);
                SkipNewlines();
                Expect(TokenKind.RBracket, "to close the expected event list");
                return Spanned(new VerifyExpectation(value, null, null, events, null, loc) { TrailingComma = trailingComma });
            }
            Reset(saved);
        }

        return Spanned(new VerifyExpectation(value, null, null, null, null, loc));
    }

    private ForallBlock ParseForallBlock() =>
        ParseForallBlock(
            static kind => kind is TokenKind.LParen or TokenKind.It,
            parser => parser.ParseFunctionVerifyAssertion(forall: true));

    private ForallBlock ParseTransitionForallBlock()
    {
        string? entry = null;
        return ParseForallBlock(
            static kind => kind == TokenKind.TypeIdentifier,
            parser =>
            {
                var head = parser.Current;
                entry ??= head.Value;
                if (!string.Equals(entry, head.Value, StringComparison.Ordinal))
                    throw parser.Error(
                        $"a `verify … forall` block states a claim about one transition, and this row calls `{head.Value}` after `{entry}`",
                        head,
                        help: $"move the `{head.Value}` rows to a `verify … forall` block of their own");
                return parser.ParseTransitionVerifyAssertion(forall: true);
            });
    }

    private ForallBlock ParseForallBlock(
        Func<TokenKind, bool> startsRow, Func<Parser, VerifyAssertion> parseRow)
    {
        using var node = Node(SyntaxKind.VerifyForallBlock);
        var loc = Loc;
        Advance(); // verify
        var name = ExpectVerifyName();
        var fulfills = Kind == TokenKind.Fulfills
            ? ParseFulfillsClause()
            : (IReadOnlyList<string>)Array.Empty<string>();

        Advance(); // forall
        List<ForallBinding> bindings;
        using (Node(SyntaxKind.ForallBindingList))
        {
            Expect(TokenKind.LParen, "after `forall` to list the bindings");
            bindings = ParseCommaSep(ParseForallBinding, TokenKind.RParen);
            Expect(TokenKind.RParen, "to close the `forall` bindings");
        }
        SkipNewlines();

        AstNode? where = null;
        if (Kind == TokenKind.Where)
        {
            using (Node(SyntaxKind.WhereClause))
            {
                Advance();
                where = ParseExpr();
            }
            SkipNewlines();
        }

        var openingBrace = Expect(TokenKind.LBrace, "to open the `forall` block");
        SkipNewlines();

        var assertions = new List<VerifyAssertion>();
        while (startsRow(Kind))
        {
            assertions.Add(parseRow(this));
            if (Kind != TokenKind.Newline)
                break;
            SkipNewlines();
        }

        SkipNewlines();
        ExpectTerminator(TokenKind.RBrace, "to close the `forall` block");

        return Spanned(new ForallBlock(name, bindings, where, assertions, fulfills, loc)
        {
            OpeningBraceLocation = new SourceLocation(openingBrace.Line, openingBrace.Column),
        });
    }

    private ForallBinding ParseForallBinding()
    {
        using var node = Node(SyntaxKind.ForallBinding);
        var loc = Loc;

        if (!IsAnyName(Kind))
        {
            throw Error(
                $"expected a binding name inside `forall (...)`, found {DescribeActual(Current)}",
                Current,
                help: "bindings name function parameters or fresh variables: `forall (n: Integer)`");
        }
        var nameToken = Advance();
        var name = nameToken.Value;

        TypeRef? type = null;
        if (Kind == TokenKind.Colon)
        {
            Advance();
            type = ParseTypeRefInternal();
        }

        return Spanned(new ForallBinding(name, type, loc)
        {
            NameEnd = new SourceLocation(nameToken.EndLine, nameToken.EndColumn),
        });
    }

    private enum TransitionsHost
    {
        Union,
        Field,
        WholeRecord,
    }

    private TransitionsHost _transitionsHost;
    private bool _inHandles;

    private TransitionsBlock ParseTransitionsBlock(bool unionHost = false)
    {
        using var node = Node(SyntaxKind.TransitionsBlock);
        var loc = Loc;
        Advance(); // transitions

        string? fieldName = null;
        if (unionHost)
        {
            if (Kind == TokenKind.On)
            {
                throw Error(
                    "a union's `transitions` block governs the whole union value, so it names no field",
                    Current,
                    help: "write `transitions { ... }` inside the union");
            }
        }
        else if (Kind != TokenKind.LBrace)
        {
            Expect(TokenKind.On, "after `transitions` to name the state field",
                help: "transitions blocks are written `transitions on <FieldName> { ... }`, or `transitions { ... }` when the whole record is the state");
            fieldName = Expect(TokenKind.TypeIdentifier, "for the state field name").Value;
        }
        var host = unionHost ? TransitionsHost.Union
            : fieldName is null ? TransitionsHost.WholeRecord
            : TransitionsHost.Field;
        var outerHost = _transitionsHost;
        _transitionsHost = host;
        try
        {
            return ParseTransitionsBody(loc, fieldName, host);
        }
        finally
        {
            _transitionsHost = outerHost;
        }
    }

    private TransitionsBlock ParseTransitionsBody(SourceLocation loc, string? fieldName, TransitionsHost host)
    {
        var unionHost = host == TransitionsHost.Union;
        Expect(TokenKind.LBrace, "to open the `transitions` block");
        SkipNewlines();

        // Optional capability list.
        IReadOnlyList<string> capabilities = Array.Empty<string>();
        if (Kind == TokenKind.Using)
        {
            capabilities = ParseUsingCapabilities();
            SkipNewlines();
        }

        var entries = new List<TransitionEntry>();
        var never = new List<NeverTransitionEntry>();
        var verifies = new List<VerifyBlock>();
        var foralls = new List<ForallBlock>();
        var handles = new List<HandlesGroup>();
        string? initState = null;
        IReadOnlyList<FieldAssignment>? initRecord = null;
        SourceLocation? initLocation = null;

        while (true)
        {
            var memberStart = Checkpoint();
            var doc = ParseDocComments();
            if (Kind == TokenKind.Init && doc is null)
            {
                if (initLocation is not null)
                {
                    throw Error(
                        "a `transitions` block declares `init` once",
                        Current,
                        help: "keep one `init` line");
                }
                initLocation = Loc;
                if (Peek().Kind == TokenKind.LBrace)
                    initRecord = ParseInitRecord(host);
                else
                    initState = ParseInitState(host);
            }
            else if (Kind == TokenKind.Handles && Peek().Kind == TokenKind.TypeIdentifier)
            {
                throw Error(
                    "a fact group is headed by its union's name alone: `handles` is not written",
                    Current,
                    help: $"write `{Peek().Value} {{ ... }}`, and give a fact that may be refused its own `check … rejects E.Member`");
            }
            else if (Kind == TokenKind.TypeIdentifier && IsFactGroupHead())
            {
                if (doc is not null)
                    throw Error(
                        "a doc comment cannot describe a fact group",
                        Current,
                        help: "move the comment before one of its facts, or use `//` for a regular comment");
                handles.Add(ParseFactGroup());
            }
            else if ((Kind == TokenKind.Never || IsRetiredForbidden) && doc is null)
            {
                ParseNeverMember(never);
            }
            else if (Kind == TokenKind.Verify && IsForallVerify())
            {
                if (doc is not null)
                    throw Error(
                        "a doc comment cannot describe a `verify … forall` block",
                        Current,
                        help: "use `//` for a regular comment, or move the doc comment before a `verify` block without `forall`");
                foralls.Add(ParseTransitionForallBlock());
            }
            else if (Kind == TokenKind.Verify)
            {
                verifies.Add(ParseTransitionVerifyBlock(doc));
            }
            else if (Kind == TokenKind.TypeIdentifier)
            {
                entries.Add(ParseTransitionEntry(doc, clausesOnlyAllowed: host == TransitionsHost.Field));
            }
            else if (doc is not null)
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
            _cst?.AbsorbLeading(memberStart);

            if (!ConsumeMemberSep())
                break;
        }

        SkipNewlines();
        ExpectTerminator(TokenKind.RBrace, "to close the `transitions` block");
        return Spanned(new TransitionsBlock(
            fieldName, capabilities, entries, never, verifies, loc)
        {
            InitState = initState,
            InitRecord = initRecord,
            InitLocation = initLocation,
            ForallBlocks = foralls,
            WholeRecord = host == TransitionsHost.WholeRecord,
            Handles = handles,
        });
    }

    private List<FieldAssignment> ParseInitRecord(TransitionsHost host)
    {
        using var node = Node(SyntaxKind.InitRecord);
        Advance(); // init
        if (host == TransitionsHost.Union)
        {
            throw Error(
                "a union's `transitions` block starts in a state, so its `init` names one",
                Current,
                help: "name the state the block starts in: `init Draft`");
        }
        Advance(); // {
        SkipNewlines();
        var fields = ParseCommaSepTrailing(ParseFieldAssignmentInternal, TokenKind.RBrace, out _);
        SkipNewlines();
        ExpectTerminator(TokenKind.RBrace, "to close the `init` record");
        if (fields.Count == 0)
            throw Error("an `init` record sets every field of the record, found none", Previous,
                help: "name each field and its first value: `init { Status: Draft, Total: 0 }`");
        return fields;
    }

    private string ParseInitState(TransitionsHost host)
    {
        using var node = Node(SyntaxKind.InitState);
        Advance(); // init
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
        return state.Value;
    }

    private bool IsRetiredForbidden =>
        Kind == TokenKind.Identifier && Current.Value == RetiredTransitionSpellings.Forbidden;

    private void ParseNeverMember(List<NeverTransitionEntry> never)
    {
        var start = Checkpoint();
        var keywordLoc = Loc;
        var retired = IsRetiredForbidden;
        Advance(); // never

        var ever = false;
        if (!retired && Kind == TokenKind.Identifier && Current.Value == "ever")
        {
            Advance();
            ever = true;
        }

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
            var firstEntry = never.Count;

            if (Kind == TokenKind.RBrace)
            {
                throw Error(
                    "a block of claims must contain at least one transition",
                    Current,
                    help: "write each claim on its own line: `never Shipped => Draft`");
            }

            never.Add(ParseNeverEntry());
            while (true)
            {
                if (!ConsumeMemberSep())
                    break;
                if (Kind == TokenKind.RBrace)
                    break;
                never.Add(ParseNeverEntry());
            }

            SkipNewlines();
            ExpectTerminator(TokenKind.RBrace, "to close the block of claims");
            CloseNode();
            never[^1] = never[^1] with { End = PrevEnd };
            for (var i = firstEntry; i < never.Count; i++)
                never[i] = never[i] with { HeaderLocation = keywordLoc, RetiredKeyword = true };
            return;
        }

        var entry = ParseNeverEntry(keywordLoc);
        _cst?.AbsorbLeading(start);
        never.Add(entry with
        {
            HeaderLocation = keywordLoc,
            Ever = ever,
            RetiredKeyword = retired,
        });
    }

    private NeverTransitionEntry ParseNeverEntry(SourceLocation? entryLoc = null)
    {
        using var node = Node(SyntaxKind.NeverClaim);
        var loc = entryLoc ?? Loc;
        var (sources, fromInit, _) = ParseTransitionSources(patterns: false);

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

        string? because = null;
        if (Kind == TokenKind.Because)
        {
            Advance();
            because = Expect(TokenKind.StringLiteral, "after `because` to state the reason").Value;
        }

        if (Kind == TokenKind.When)
        {
            throw Error(
                "a `never` claim takes no `when` condition",
                Current,
                help: "a conditional ban is a `check ... rejects` clause on the arrow");
        }

        return Spanned(new NeverTransitionEntry(sources, target.Value, because, loc) { FromInit = fromInit });
    }

    private (List<string> Names, bool FromInit, List<AstNode>? Patterns) ParseTransitionSources(bool patterns = true)
    {
        var fromInit = false;
        var written = new List<AstNode>();
        string? Source()
        {
            if (Kind == TokenKind.Init)
            {
                AdvanceAs(SyntaxKind.InitState);
                fromInit = true;
                return null;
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
                return name.Value;
            }

            if (!IsTypeNameStart(Kind))
                Expect(TokenKind.TypeIdentifier, "for the source state",
                    help: "transitions start from a state, `init`, or a bracketed list: `Draft => ...`, `Hold h => ...` or `[Draft, Confirmed] => ...`");
            var pattern = BindingOnlyPattern("source");
            written.Add(pattern);
            return Trulic.Compiler.Analysis.TransitionPatterns.StateName(pattern);
        }

        List<string?> names;
        if (Kind == TokenKind.LBracket)
        {
            using var list = Node(SyntaxKind.TransitionSourceList);
            Advance();
            names = ParseCommaSep(Source, TokenKind.RBracket);
            Expect(TokenKind.RBracket, "to close the source state list");
        }
        else
        {
            names = [Source()];
        }

        var binds = written.Any(p => p is not IdentifierExpr);
        return (names.Where(n => n is not null).Select(n => n!).ToList(), fromInit, binds ? written : null);
    }

    private AstNode BindingOnlyPattern(string role)
    {
        var start = Current;
        var pattern = TopBinding(InBindingPattern(role, ParseExpr));
        if (Trulic.Compiler.Analysis.TransitionPatterns.StateName(pattern) is null)
        {
            throw Error(
                $"a {role} names a case, found `{Trulic.Compiler.Syntax.TrulicExpressionFormatter.Format(pattern)}`",
                start,
                help: role == "source"
                    ? "start the arrow from a state, and bind its value after it: `Hold h => ...`"
                    : "name the case, and bind its value after it: `Captured c: ...`");
        }
        if (Trulic.Compiler.Analysis.TransitionPatterns.FirstTest(pattern) is { } test)
        {
            if (test is FieldAssignment { Path.Count: > 1 } or ConstructExpr)
            {
                var state = Trulic.Compiler.Analysis.TransitionPatterns.StateName(pattern);
                throw Error(
                    $"a {role} pattern reads no nested destructure or path, and "
                    + $"`{Trulic.Compiler.Syntax.TrulicExpressionFormatter.Format(test)}` is one",
                    start,
                    help: role == "source"
                        ? $"bind the whole case and read the field in a `when` guard: `{state} s => … when s.…`"
                        : $"bind the whole case and read the field in a `when` guard: `{state} s: … when s.…`",
                    code: DiagnosticCodes.ReservedTransitionForm);
            }
            throw Error(
                $"a {role} pattern binds names; `{Trulic.Compiler.Syntax.TrulicExpressionFormatter.Format(test)}` tests a value, which is reserved",
                start,
                help: "bind it to a name and test it in a `when` guard: `... when name == ...`",
                code: DiagnosticCodes.ReservedTransitionForm);
        }
        return pattern;
    }

    private TransitionEntry ParseTransitionEntry(DocComment? doc = null, bool clausesOnlyAllowed = false)
    {
        using var node = Node(SyntaxKind.Transition);
        var loc = Loc;
        var name = Advance(); // TypeIdentifier (dispatched by caller)

        IReadOnlyList<ParamDecl> parameters = Array.Empty<ParamDecl>();
        var emptyParens = false;
        if (Kind == TokenKind.LParen)
        {
            parameters = ParseParamListOrEmpty();
            emptyParens = parameters.Count == 0;
        }

        string? rationale = null;
        if (Kind == TokenKind.Because)
        {
            using var becauseClause = Node(SyntaxKind.BecauseClause);
            Advance(); // because
            rationale = Expect(TokenKind.StringLiteral, "after `because` to state why the transition exists",
                help: "the reason is a quoted string: `Submit because \"an order is checked first\" { ... }`").Value;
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
            var arrow = ParseTransitionArrow();
            return Spanned(new TransitionEntry(name.Value, parameters, [arrow], loc)
            {
                Doc = doc,
                EmptyParens = emptyParens,
            });
        }

        if (clausesOnlyAllowed && rationale is null && Kind != TokenKind.LBrace
            && (NextPastNewlinesIs(TokenKind.Check) || NextPastNewlinesIs(TokenKind.With) || NextPastNewlinesIs(TokenKind.Fulfills)))
        {
            var clauses = ParseTransitionClauses();
            return Spanned(new TransitionEntry(name.Value, parameters, [], loc)
            {
                Doc = doc,
                EmptyParens = emptyParens,
                Clauses = clauses,
            });
        }

        var openingBrace = Expect(TokenKind.LBrace, $"to open the transition `{name.Value}`",
            help: !clausesOnlyAllowed
                ? $"a transition is one arrow, `{name.Value}: From => To`, or a block of arrows, `{name.Value} {{ From => To ... }}`"
                : $"a transition is one arrow, `{name.Value}: From => To`, a block of arrows, `{name.Value} {{ From => To ... }}`, "
                  + "or, when the field's union declares the graph, the clauses it adds (`check …`, `with { … }`) indented below the name");
        SkipNewlines();

        var arrows = new List<TransitionArrow>();
        while (IsTypeNameStart(Kind) || Kind is TokenKind.LBracket or TokenKind.Init or TokenKind.Underscore)
        {
            arrows.Add(ParseTransitionArrow());
            ConsumeMemberSep();
        }

        AstNode? otherwise = null;
        SourceLocation? otherwiseLocation = null;
        if (IsOtherwise())
        {
            var otherwiseLoc = Loc;
            using (Node(SyntaxKind.OtherwiseClause))
            {
                Advance(); // otherwise
                Expect(TokenKind.Rejects, "after `otherwise`",
                    help: "a transition's guarded chain closes with `otherwise rejects E.Member`");
                otherwiseLocation = otherwiseLoc;
                otherwise = ParseExpr();
            }
            ConsumeMemberSep();
            if (IsTypeNameStart(Kind) || Kind is TokenKind.LBracket or TokenKind.Init or TokenKind.Underscore || IsOtherwise())
            {
                throw Error(
                    $"`otherwise` is the last member of the transition `{name.Value}`",
                    Current,
                    help: "move the arrow above `otherwise rejects …`: the arrows are read top down and `otherwise` takes what none of them took");
            }
        }

        SkipNewlines();
        ExpectTerminator(TokenKind.RBrace, $"to close the transition `{name.Value}`");
        return Spanned(new TransitionEntry(name.Value, parameters, arrows, loc)
        {
            Doc = doc,
            OpeningBraceLocation = new SourceLocation(openingBrace.Line, openingBrace.Column),
            EmptyParens = emptyParens,
            OtherwiseRejects = otherwise,
            OtherwiseLocation = otherwiseLocation,
            StatedRationale = rationale,
        });
    }

    private AstNode? ParseTransitionTarget()
    {
        if (Kind == TokenKind.Identifier && Current.Value == "unchanged")
        {
            AdvanceAs(SyntaxKind.UnchangedTarget);
            return null;
        }
        return ParsePostfixExpr();
    }

    private bool NextPastNewlinesIs(TokenKind kind)
    {
        var i = _pos;
        while (TokenAt(i).Kind == TokenKind.Newline)
            i++;
        return TokenAt(i).Kind == kind;
    }

    private TransitionArrow ParseTransitionArrow(bool clausesOnly = false)
    {
        using var node = Node(SyntaxKind.TransitionArrow);
        var loc = Loc;
        var fromAny = false;
        var targetOmitted = false;
        List<string> sources = [];
        List<AstNode>? sourcePatterns = null;
        var fromInit = false;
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
            fromAny = true;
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
            (sources, fromInit, sourcePatterns) = ParseTransitionSources();
        }
        AstNode? target = null;
        AstNode? guard = null;
        IReadOnlyList<FieldAssignment> withUpdates = Array.Empty<FieldAssignment>();
        var withTrailingComma = false;
        var emptyWith = false;
        void ParseWith()
        {
            SkipNewlines();
            using var withClause = Node(SyntaxKind.ArrowWithClause);
            Advance(); // with
            Expect(TokenKind.LBrace, "after `with` to open the field updates");
            SkipNewlines();
            withUpdates = ParseCommaSepTrailing(ParseFieldAssignmentInternal, TokenKind.RBrace, out withTrailingComma);
            SkipNewlines();
            Expect(TokenKind.RBrace, "to close the `with` updates");
            emptyWith = withUpdates.Count == 0;
        }
        if (!clausesOnly)
        {
            Expect(TokenKind.Arrow, "in the transition",
                help: "transition arrows are written `Source => Target`");
            if (Kind == TokenKind.With)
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
                target = ParseTransitionTarget();
                if (target is not null && _transitionsHost == TransitionsHost.WholeRecord)
                {
                    throw Error(
                        "a whole-record `transitions` block has one state, so an arrow names no target",
                        targetToken,
                        help: "write `_ => with { ... }` or `_ => unchanged`");
                }
            }

            if (NextPastNewlinesIs(TokenKind.When))
            {
                SkipNewlines();
                using var guardClause = Node(SyntaxKind.GuardClause);
                Advance(); // when
                guard = ParseLogicalOr();
            }
        }

        string? rationale = null;
        if (!clausesOnly && NextPastNewlinesIs(TokenKind.Because))
        {
            SkipNewlines();
            using var becauseClause = Node(SyntaxKind.BecauseClause);
            Advance(); // because
            rationale = Expect(TokenKind.StringLiteral, "after `because` to state why the arrow is taken",
                help: "the reason is a quoted string: `because \"a reminder never changes the order\"`").Value;
        }

        var checks = new List<CheckClause>();
        while (NextPastNewlinesIs(TokenKind.Check))
        {
            SkipNewlines();
            checks.Add(ParseCheckClause());
        }

        if (!targetOmitted && NextPastNewlinesIs(TokenKind.With))
            ParseWith();

        IReadOnlyList<string> fulfills = Array.Empty<string>();
        if (NextPastNewlinesIs(TokenKind.Fulfills))
        {
            SkipNewlines();
            fulfills = ParseFulfillsClause();
        }

        if (NextPastNewlinesIs(TokenKind.Because))
        {
            SkipNewlines();
            throw Error(
                "an arrow's `because` follows the arrow, before its clauses",
                Current,
                help: "move it up to the line after the arrow; a `because` after a `check` is that check's");
        }

        return Spanned(new TransitionArrow(sources, target, checks, withUpdates, fulfills, loc)
        {
            StatedRationale = rationale,
            WithTrailingComma = withTrailingComma,
            FromInit = fromInit,
            FromAny = fromAny,
            TargetOmitted = targetOmitted,
            EmptyWith = emptyWith,
            Guard = guard,
            SourcePatterns = sourcePatterns,
        });
    }

    private TransitionArrow ParseTransitionClauses()
    {
        var clauses = ParseTransitionArrow(clausesOnly: true);
        _cst?.RetagLastClosed(SyntaxKind.TransitionClauses);
        if (clauses.EmptyWith)
            throw Error("a clauses-only transition's `with { }` sets nothing", Previous,
                help: "drop the empty `with { }`, or name the fields it sets");
        return clauses;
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

    private HandlesGroup ParseFactGroup()
    {
        using var node = Node(SyntaxKind.FactGroup);
        var loc = Loc;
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
        var union = ParseTypeRefInternal();
        Expect(TokenKind.LBrace, $"to open the facts of `{union.Format()}`");
        SkipNewlines();
        var facts = new List<TransitionEntry>();
        var outer = _inHandles;
        _inHandles = true;
        try
        {
            while (true)
            {
                var factStart = Checkpoint();
                var doc = ParseDocComments();
                if (!IsTypeNameStart(Kind))
                {
                    if (doc is not null)
                        throw Error("a doc comment in a fact group must describe a fact", Current,
                            help: "move the comment before a variant, or use `//` for a regular comment");
                    break;
                }
                facts.Add(ParseFactEntry(doc));
                _cst?.AbsorbLeading(factStart);
                if (!ConsumeMemberSep())
                    break;
            }
        }
        finally
        {
            _inHandles = outer;
        }
        SkipNewlines();
        ExpectTerminator(TokenKind.RBrace, $"to close the facts of `{union.Format()}`");
        return Spanned(new HandlesGroup(union, facts, loc));
    }

    private TransitionEntry ParseFactEntry(DocComment? doc)
    {
        using var node = Node(SyntaxKind.Fact);
        var loc = Loc;
        var head = BindingOnlyPattern("fact's head");
        var name = Trulic.Compiler.Analysis.TransitionPatterns.StateName(head)!;
        var binding = head is BindingPattern whole ? whole.Name.Name : null;

        if (Kind == TokenKind.Colon)
        {
            Advance();
            var arrow = ParseTransitionArrow();
            return Spanned(new TransitionEntry(name, [], [arrow], loc) { Doc = doc, Binding = binding, HeadPattern = head });
        }

        var openingBrace = Expect(TokenKind.LBrace, $"to open the fact `{name}`",
            help: $"a fact is one arrow, `{name}: From => To`, or a block of arrows, `{name} {{ From => To ... }}`");
        SkipNewlines();
        var arrows = new List<TransitionArrow>();
        while (IsTypeNameStart(Kind) || Kind is TokenKind.LBracket or TokenKind.Init or TokenKind.Underscore)
        {
            arrows.Add(ParseTransitionArrow());
            ConsumeMemberSep();
        }
        SkipNewlines();
        ExpectTerminator(TokenKind.RBrace, $"to close the fact `{name}`");
        return Spanned(new TransitionEntry(name, [], arrows, loc)
        {
            Doc = doc,
            Binding = binding,
            HeadPattern = head,
            OpeningBraceLocation = new SourceLocation(openingBrace.Line, openingBrace.Column),
        });
    }

    private bool IsOtherwise() => Kind == TokenKind.Identifier && Current.Value == "otherwise";

    private VerifyBlock ParseTransitionVerifyBlock(DocComment? doc = null)
    {
        using var node = Node(SyntaxKind.VerifyBlock);
        var loc = Loc;
        Advance(); // verify

        var (name, fulfills) = ParseVerifyHeader();
        SkipNewlines();

        var assertions = new List<VerifyAssertion>();
        while (Kind is TokenKind.TypeIdentifier or TokenKind.LBracket)
        {
            // A row of facts (#744) is a sequence the block folds from its seed.
            assertions.Add(Kind == TokenKind.LBracket ? ParseFactSequenceRow() : ParseTransitionVerifyAssertion());
            if (Kind != TokenKind.Newline)
                break;
            SkipNewlines();
        }

        SkipNewlines();
        ExpectTerminator(TokenKind.RBrace, "to close the verify block");
        return Spanned(new VerifyBlock(name, assertions, fulfills, loc) { Doc = doc });
    }

    private VerifyAssertion ParseFactSequenceRow()
    {
        using var node = Node(SyntaxKind.VerifyRow);
        var loc = Loc;
        var sequenceNode = Node(SyntaxKind.VerifyFactSequence);
        Advance(); // [
        SkipNewlines();
        var events = ParseCommaSepTrailing(ParseExpr, TokenKind.RBracket, out var trailingComma);
        SkipNewlines();
        Expect(TokenKind.RBracket, "to close the sequence of facts");
        sequenceNode.Dispose();
        var sequence = Spanned(new ListExpr(events, loc) { TrailingComma = trailingComma });
        SkipNewlines();
        AstNode? from = null;
        if (Kind == TokenKind.Identifier && Current.Value == "from")
        {
            using (Node(SyntaxKind.VerifyFromClause))
            {
                Advance(); // from
                SkipNewlines();
                from = ParsePostfixExpr();
            }
            SkipNewlines();
        }
        var expectation = ParseVerifyExpectation(VerifyExpectationSet.Transition);
        return Spanned(new VerifyAssertion(from is null ? [sequence] : [sequence, from], expectation, loc)
        {
            StartsFromState = from is not null,
        });
    }

    private VerifyAssertion ParseTransitionVerifyAssertion(bool forall = false)
    {
        using var node = Node(SyntaxKind.VerifyRow);
        var loc = Loc;
        var callNode = Node(SyntaxKind.CallExpression);
        var name = AdvanceAs(SyntaxKind.NameExpression); // TypeIdentifier (dispatched by caller)

        List<AstNode> args;
        using (Node(SyntaxKind.VerifyInputList))
        {
            Expect(TokenKind.LParen, $"after the transition name `{name.Value}`",
                help: "transition verify cases call the transition: `Activate(Order.Pending) == ...`");
            args = ParseCommaSep(ParseVerifyInput, TokenKind.RParen);
            Expect(TokenKind.RParen, "to close the transition call");
        }
        callNode.Dispose();

        var callee = new IdentifierExpr(name.Value, loc) { End = new SourceLocation(name.EndLine, name.EndColumn) };
        var call = Spanned(new CallExpr(callee, args, loc));

        SkipNewlines();
        if (forall && Kind == TokenKind.Rejects)
            throw Error(
                "a `rejects` row cannot sit inside a `forall` block, because a universal claim states a value, not a rejection",
                Current,
                help: "move the row to a `verify` block without `forall`: `verify \"...\" { Ship(Draft) rejects NotAllowed }`");
        var expectation = ParseVerifyExpectation(VerifyExpectationSet.Transition);
        return Spanned(new VerifyAssertion([call], expectation, loc));
    }

    private VerifyBlock ParseProjectionVerifyBlock(DocComment? doc = null)
    {
        using var node = Node(SyntaxKind.VerifyBlock);
        var loc = Loc;
        Advance(); // verify

        var (name, fulfills) = ParseVerifyHeader();
        SkipNewlines();

        var assertions = new List<VerifyAssertion>();
        while (Kind == TokenKind.LBracket)
        {
            assertions.Add(ParseProjectionVerifyAssertion());
            if (Kind != TokenKind.Newline)
                break;
            SkipNewlines();
        }

        SkipNewlines();
        ExpectTerminator(TokenKind.RBrace, "to close the verify block");
        return Spanned(new VerifyBlock(name, assertions, fulfills, loc) { Doc = doc });
    }

    private VerifyAssertion ParseProjectionVerifyAssertion()
    {
        using var node = Node(SyntaxKind.VerifyRow);
        var loc = Loc;
        var listNode = Node(SyntaxKind.VerifyFactSequence);
        Advance(); // [
        SkipNewlines();
        var events = ParseCommaSepTrailing(ParseExpr, TokenKind.RBracket, out var eventsTrailingComma);
        SkipNewlines();
        Expect(TokenKind.RBracket, "to close the event list");
        listNode.Dispose();
        var eventList = Spanned(new ListExpr(events, loc) { TrailingComma = eventsTrailingComma });

        SkipNewlines();
        var expectation = ParseVerifyExpectation(VerifyExpectationSet.Transition);
        return Spanned(new VerifyAssertion([eventList], expectation, loc));
    }
}
