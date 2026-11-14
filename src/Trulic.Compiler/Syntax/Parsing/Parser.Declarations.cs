using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;

namespace Trulic.Compiler.Syntax.Parsing;

/// <summary>
/// Declaration productions: module header, imports, rationale,
/// type aliases, traits, unions, errors, shapes, entities, functions, tags,
/// transitions, verify blocks, and the retired <c>projection</c> (kept for TRULIC2160
/// and <c>compile fix</c>).
/// </summary>
public sealed partial class Parser
{
    // -------------------------------------------------------------------------
    // Module root
    // -------------------------------------------------------------------------

    private ModuleDecl ParseModuleRoot()
    {
        SkipNewlines();
        var loc = Loc;

        var (name, isExtern, implPaths) = ParseModuleHeader();
        SkipNewlines();

        // Import section. The `namespace` clause was removed from the language
        // (ADR-0014): the emit namespace is a host-binding concern set only in
        // trulic.json (namespace_prefix). A file still carrying one — after the
        // header, between imports, or duplicated — is reported with a migration
        // hint and the clause is skipped in place, so the rest of the file
        // still parses (and `compile fix` can strip it).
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

        // Optional rationale block. Doc comments scanned past here belong to
        // the first declaration, so restore the position when no rationale
        // actually follows.
        RationaleBlock? rationale = null;
        {
            var saved = _pos;
            SkipNonCode();
            if (Kind == TokenKind.Rationale)
            {
                rationale = ParseRationaleBlock();
                SkipNewlines();
            }
            else
            {
                _pos = saved;
            }
        }

        var declarations = ParseDeclarations();

        return Spanned(new ModuleDecl(name, imports, declarations, rationale, loc, isExtern)
        {
            ImplPaths = implPaths,
        });
    }

    /// <summary>
    /// Reports and skips a removed <c>namespace</c> clause (ADR-0014). The
    /// keyword is not in the lexer, so it lexes as a plain identifier;
    /// this method detects the clause at the module-header position, among
    /// the imports, and at declaration level. A
    /// clause before <c>module</c> is handled separately by the module-header
    /// parse via its help text. Each occurrence is emitted as TRULIC1010 with a migration
    /// hint; the dotted operand is consumed so the following
    /// imports/declarations still parse and one parse still reports every
    /// independent error. Returns whether a clause was consumed.
    /// </summary>
    private bool TryRejectNamespaceClause()
    {
        if (Kind != TokenKind.Identifier || Current.Value != "namespace")
            return false;

        // Track the clause's end column (everything consumed stays on the
        // clause's line — the operand is never picked up across a newline) so
        // the diagnostic's Length spans the whole clause: renderers underline
        // it, and `compile fix` strips exactly that span rather than the line.
        // Each end is the token's own: a name's value is NFC, so its length is
        // not its width in the source.
        var clauseLoc = Loc;
        var endColumn = Current.EndColumn;
        Advance();
        // Consume the dotted operand if present (namespace Acme.Billing), but
        // do not require one — `namespace` alone is still the removed clause.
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
            Help = "delete the clause, or move its value to `namespace_prefix` in trulic.json; " +
                "`compile fix` strips it automatically",
            Length = endColumn - clauseLoc.Column,
        });
        return true;
    }

    private (string Name, bool IsExtern, IReadOnlyList<string> ImplPaths) ParseModuleHeader()
    {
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
        var loc = Loc;
        Advance(); // rationale
        Expect(TokenKind.LBrace, "to open the rationale block");
        var content = Expect(TokenKind.RationaleText, "inside the rationale block").Value;
        Expect(TokenKind.RBrace, "to close the rationale block");
        return Spanned(new RationaleBlock(NormalizeRationale(content), loc));
    }

    /// <summary>
    /// Normalizes a raw rationale body captured verbatim by the lexer:
    /// converts CRLF to LF, strips the common leading-whitespace prefix of
    /// non-blank lines, and trims outer whitespace (#172).
    /// </summary>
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
        var joined = string.Join(
            "\n",
            lines.Select(l => l.Length >= strip ? l.Substring(strip) : l));
        return joined.Trim();
    }

    // -------------------------------------------------------------------------
    // Declarations loop (primary recovery point)
    // -------------------------------------------------------------------------

    private List<AstNode> ParseDeclarations()
    {
        var declarations = new List<AstNode>();
        SkipNewlines();
        while (Kind != TokenKind.Eof)
        {
            // A removed `namespace` clause that drifted below the rationale or
            // between declarations gets the same TRULIC1010 migration
            // diagnostic as one at the header position (#400), then the loop
            // continues so later errors still surface.
            if (TryRejectNamespaceClause())
                continue;

            // Stray closing punctuation at module level is *usually* recovery
            // debris left by a malformed inner construct — which already reported
            // its own error — not a real "expected a declaration" site. Skipping
            // debris silently avoids the misleading TRULIC1004 cascade that
            // trained users to ignore everything after the first error (#390).
            // But a closer with no preceding error is not debris: it is genuinely
            // invalid module syntax (e.g. a lone stray `}`), and swallowing it
            // would let an invalid file parse clean. So report TRULIC1004 once
            // when nothing has failed yet; any closers after that first error are
            // treated as debris and skipped. An opening `{` is never debris: a
            // stray block signals a construct that cannot have a body, so it
            // still surfaces as TRULIC1004 through the normal path below.
            if (Kind is TokenKind.RBrace or TokenKind.Semicolon
                or TokenKind.RParen or TokenKind.RBracket or TokenKind.Comma)
            {
                if (_lastErrorPos < 0)
                    _ = ExpectedDeclarationError();
                Advance();
                SkipNewlines();
                continue;
            }

            var before = _pos;
            try
            {
                if (ParseDeclaration() is { } declaration)
                    declarations.Add(declaration);
            }
            catch (ParseFailureException)
            {
                SyncToDeclaration();
                if (_pos == before)
                    Advance(); // guarantee progress
            }
            SkipNewlines();
        }
        return declarations;
    }

    /// <summary>
    /// Parses one module-level declaration, or returns null after consuming a
    /// removed <c>namespace</c> clause that hid behind leading doc comments or
    /// tag applications — those prefixes are dropped with the clause.
    /// </summary>
    private AstNode? ParseDeclaration()
    {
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
            return MakePrivate(declaration!, new SourceLocation(privateToken.Line, privateToken.Column));
        }
        return ParseDeclarationAfterModifiers(doc, tags, privateToken: null);
    }

    /// <summary>
    /// The declaration after its doc comment, its tags and its <c>private</c>
    /// modifier. <paramref name="privateToken"/> is the modifier, or null when
    /// the declaration has none; a declaration kind that takes no
    /// <c>private</c> is refused at it.
    /// </summary>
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
                // A removed `namespace` clause behind a doc comment or tag
                // application still gets the migration diagnostic (#400)
                // instead of a generic expected-a-declaration error.
                if (privateToken is null && TryRejectNamespaceClause())
                    return null;
                throw ExpectedDeclarationError();
        }
    }

    /// <summary>The declaration with <see cref="Visibility.Private"/>, its
    /// span starting at the modifier.</summary>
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

    // -------------------------------------------------------------------------
    // Doc comments and tag applications
    // -------------------------------------------------------------------------

    private DocComment? ParseDocComments()
    {
        if (Kind != TokenKind.DocComment)
            return null;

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
        var loc = Loc;
        Advance(); // @
        var name = Expect(TokenKind.TypeIdentifier, "after `@` to name the tag");

        IReadOnlyList<FieldAssignment> args = Array.Empty<FieldAssignment>();
        if (Kind == TokenKind.LParen)
        {
            Advance();
            args = ParseCommaSep(ParseFieldAssignmentInternal, TokenKind.RParen);
            Expect(TokenKind.RParen, "to close the tag arguments");
        }

        return Spanned(new TagApplication(name.Value, args, loc));
    }

    // -------------------------------------------------------------------------
    // Names and type references
    // -------------------------------------------------------------------------

    internal IReadOnlyList<string> ParseQualifiedNameParts(
        string context = "for the qualified name", string? help = null)
    {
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

    /// <summary>
    /// The channels of a function's <c>rejects</c> clause, separated by
    /// <c>|</c> (#751): <c>rejects MathError | Money.Negative</c>. A channel
    /// is an error type, or one rejection an alias's check names, written
    /// <c>Alias.Name</c> or bare when exactly one visible alias names it. The
    /// first channel is returned on its own, the rest in order.
    /// </summary>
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
        var type = ParseTypeRefInternal();
        if (Kind != TokenKind.Dot || type.TypeArgs.Count > 0)
            return type;
        var name = type.Name;
        while (Kind == TokenKind.Dot)
        {
            Advance();
            name += "." + Expect(TokenKind.TypeIdentifier, "after `.` in a `rejects` channel",
                help: "a channel names an error type or one alias rejection: `rejects MathError | Money.Negative`").Value;
        }
        return Spanned(new TypeRef(name, type.TypeArgs, type.Location));
    }

    internal TypeRef ParseTypeRefInternal()
    {
        var loc = Loc;

        // A lower-case spelling of a built-in in another language (`int`,
        // `string`) parses as a type name so analysis can name the Trulic type
        // to write (TRULIC2159, ADR-0038).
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
            Advance();
            typeArgs = ParseCommaSep(ParseTypeRefInternal, TokenKind.GreaterThan);
            Expect(TokenKind.GreaterThan, "to close the generic type arguments",
                help: "generic types are written `List<Item>`, `Result<Value, Error>`");
        }

        return Spanned(new TypeRef(name, typeArgs, loc));
    }

    private List<string> ParseTypeParamList()
    {
        Advance(); // <
        var names = ParseCommaSep(
            () => Expect(TokenKind.TypeIdentifier, "for the type parameter name").Value,
            TokenKind.GreaterThan);
        Expect(TokenKind.GreaterThan, "to close the type parameter list",
            help: "type parameters are written `shape Page<T> { ... }`");
        return names;
    }

    // -------------------------------------------------------------------------
    // Fields and parameters
    // -------------------------------------------------------------------------

    internal FieldDecl ParseFieldDeclInternal(DocComment? leadingDoc = null)
    {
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

    // -------------------------------------------------------------------------
    // Type alias and check clauses
    // -------------------------------------------------------------------------

    private TypeAliasDecl ParseTypeAliasDecl(DocComment? doc)
    {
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
            var beforeDoc = _pos;
            var verifyDoc = ParseDocComments();
            if (Kind != TokenKind.Verify)
            {
                _pos = beforeDoc;
                break;
            }
            verifies.Add(ParseFunctionVerifyBlock(verifyDoc));
            SkipNewlines();
        }

        return Spanned(new TypeAliasDecl(name.Value, baseType, checks, doc, loc)
        {
            VerifyBlocks = verifies,
        });
    }

    private CheckClause ParseCheckClause()
    {
        var loc = Loc;
        Advance(); // check

        string? label = null;
        if (Kind == TokenKind.StringLiteral && !StringContinuesAsCondition(Peek()))
            label = Advance().Value;

        // A label with nothing after it reaches ParseExpr at `rejects`, whose
        // generic help is about a function signature. The clause knows better.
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

        // The optional `because` may sit on the next line; restore the
        // newlines when it doesn't follow so they remain available as
        // member/clause separators.
        string? because = null;
        var saved = _pos;
        SkipNewlines();
        if (Kind == TokenKind.Because)
        {
            Advance();
            because = Expect(TokenKind.StringLiteral, "after `because` to state the reason",
                help: "the reason is a quoted string: `because \"total must be positive\"`").Value;
        }
        else
        {
            _pos = saved;
        }

        return Spanned(new CheckClause(label, condition, error, because, loc));
    }

    /// <summary>
    /// True when the token after a leading string literal in a <c>check</c>
    /// clause makes that string the start of the <em>condition</em> rather than
    /// the clause's label (#210).
    /// <para>
    /// One question decides it: does the language define an expression that
    /// CONTINUES from a <c>String</c> through this token? The binary half is
    /// <see cref="ExpressionTypes.StringTakesOperator"/>, so a <c>String</c>
    /// pair added to the scalar table reaches this rule with no edit here. The
    /// postfix half is the two suffixes a <c>String</c> value takes, a member
    /// and an index; nothing is callable through a string literal, so <c>(</c>
    /// opens the condition after a label.
    /// </para>
    /// <para>
    /// <c>-</c> is held against that answer. It was held while a <c>check</c>
    /// condition could hold a non-<c>Boolean</c>
    /// (<c>probes/996-check-condition-is-never-boolean</c>), which is what would
    /// have accepted <c>check "high" - 1</c>. A condition is now a
    /// <c>Boolean</c> (TRULIC2004, #744), so the hold-back no longer guards
    /// against a host failure; removing it changes which programs parse and is
    /// left to its own change. <c>CheckLabelContinuationTests</c> crosses this
    /// rule against the owner and names the hold-back.
    /// </para>
    /// <para>
    /// The PRINTER asks the same question of the first token it is about to
    /// write after a label, and parenthesizes a condition this rule would
    /// otherwise swallow (<c>DocBuilder.BuildCheckClause</c>). One rule, both
    /// directions, so a token that joins or leaves it moves the reader and the
    /// writer together.
    /// </para>
    /// </summary>
    internal static bool StringContinuesAsCondition(Token afterString) =>
        afterString.Kind is TokenKind.Dot or TokenKind.LBracket or TokenKind.Minus
        || (SpellsItself(afterString) && ExpressionTypes.StringTakesOperator(afterString.Value));

    /// <summary>
    /// Whether a token's <see cref="Token.Value"/> is its own SPELLING rather
    /// than captured content. A literal carries content, so a string literal
    /// whose text is <c>+</c> has the same <c>Value</c> as a <c>Plus</c> token
    /// and would answer the operator question above as if it were one. Lexing
    /// the value settles it without a list of kinds: a spelling lexes back to
    /// the kind it came from, and content does not.
    /// </summary>
    private static bool SpellsItself(Token token)
    {
        var lexed = Lexer.Tokenize(token.Value);
        return lexed.Diagnostics.Count == 0
            && lexed.Tokens.Count > 0
            && lexed.Tokens[0].Kind == token.Kind;
    }

    // -------------------------------------------------------------------------
    // Trait
    // -------------------------------------------------------------------------

    private TraitDecl ParseTraitDecl(DocComment? doc)
    {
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

    // -------------------------------------------------------------------------
    // Union and error declarations
    // -------------------------------------------------------------------------

    private UnionDecl ParseUnionDecl(DocComment? doc)
    {
        var loc = Loc;
        Advance(); // union

        var name = Expect(TokenKind.TypeIdentifier, "after `union` to name it");

        IReadOnlyList<string> typeParams = Array.Empty<string>();
        if (Kind == TokenKind.LessThan)
            typeParams = ParseTypeParamList();

        // `union Payment(Card, Invoice) { Cash(Amount: Money) }`: existing
        // types as cases, then any inline cases (#1241, D8, D8a).
        if (Kind == TokenKind.LParen)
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
            var typeCases = ParseCommaSep(ParseTypeRefInternal, TokenKind.RParen);
            SkipNewlines();
            Expect(TokenKind.RParen, $"to close the type cases of union `{name.Value}`");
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

    /// <summary>Whether a brace of inline cases follows a union's type
    /// cases, on the same line or after line breaks.</summary>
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
        var loc = Loc;
        Advance(); // error

        var name = Expect(TokenKind.TypeIdentifier, "after `error` to name it");
        var variants = ParseVariantBody("error", name.Value, out _);
        return Spanned(new ErrorDecl(name.Value, variants, doc, loc));
    }

    /// <summary>
    /// The braced variant list of a union or an error. A union may close its
    /// body with a <c>transitions { … }</c> block (<paramref name="transitions"/>).
    /// </summary>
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

    /// <summary>
    /// Lookahead: a variant follows when, past any doc comments and newlines,
    /// the next token is a variant name. Stray doc comments before the closing
    /// brace are skipped, not treated as a variant.
    /// </summary>
    private bool VariantFollows()
    {
        var i = _pos;
        while (TokenAt(i).Kind is TokenKind.DocComment or TokenKind.Newline)
            i++;
        return TokenAt(i).Kind == TokenKind.TypeIdentifier;
    }

    private UnionVariant ParseUnionVariant()
    {
        var doc = ParseDocComments();
        var loc = Loc;
        var name = Expect(TokenKind.TypeIdentifier, "for the variant name",
            help: "variant names start with an uppercase letter");

        IReadOnlyList<FieldDecl> fields = Array.Empty<FieldDecl>();
        if (Kind == TokenKind.LParen)
        {
            Advance();
            fields = ParseCommaSep(ParseVariantField, TokenKind.RParen);
            Expect(TokenKind.RParen, $"to close the fields of variant `{name.Value}`");
        }

        return Spanned(new UnionVariant(name.Value, fields, doc, loc));
    }

    // -------------------------------------------------------------------------
    // Enum declarations (#353)
    // -------------------------------------------------------------------------

    private EnumDecl ParseEnumDecl(DocComment? doc)
    {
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

    /// <summary>
    /// One member: <c>Name</c>, then an optional <c>= &lt;integer&gt;</c>
    /// discriminant and an optional <c>as "…"</c> alias, in that order. A
    /// payload list is refused with a diagnostic that names the construct to
    /// switch to (TRULIC1011).
    /// </summary>
    private EnumMember ParseEnumMember(string enumName)
    {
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
            Advance();
            // NFC, like every identifier and like the input the boundary
            // parser normalises before matching, so a non-NFC alias literal
            // still meets its own wire string.
            alias = Expect(TokenKind.StringLiteral, $"for the alias of enum member `{name.Value}`",
                help: "an alias is a string literal: `PastDue as \"past_due\"`").Value
                .Normalize(System.Text.NormalizationForm.FormC);
        }

        return Spanned(new EnumMember(name.Value, discriminant, alias, doc, loc));
    }

    private FieldDecl ParseVariantField()
    {
        // Variant fields accept tag annotations (`UserSeen(@PII Email: String)`)
        // so events and errors can declare which fields legitimately carry
        // tagged data — the taint analyzer checks emit/reject payloads against
        // these (#117).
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

    // -------------------------------------------------------------------------
    // Shape and entity declarations
    // -------------------------------------------------------------------------

    private ShapeDecl ParseShapeDecl(DocComment? doc, IReadOnlyList<TagApplication> tags)
    {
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
        Advance(); // colon
        var traits = new List<TypeRef> { ParseTypeRefInternal() };
        while (Match(TokenKind.Comma))
            traits.Add(ParseTypeRefInternal());
        return traits;
    }

    /// <summary>
    /// Parses a shape/entity body: braces around members (fields, checks,
    /// transitions, examples, implement blocks) separated by newlines or
    /// commas. Recovers at member boundaries so one broken field doesn't hide
    /// errors in the rest of the body.
    /// </summary>
    private List<AstNode> ParseShapeBody(string kind, string name)
    {
        Expect(TokenKind.LBrace, $"to open the body of {kind} `{name}`");
        SkipNewlines();

        var members = new List<AstNode>();
        while (Kind != TokenKind.RBrace && Kind != TokenKind.Eof)
        {
            var before = _pos;
            try
            {
                members.Add(ParseShapeMember());
            }
            catch (ParseFailureException)
            {
                SyncToMember();
                if (_pos == before)
                    Advance(); // guarantee progress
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
        var doc = ParseDocComments();
        return Kind switch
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
    }

    // -------------------------------------------------------------------------
    // Example blocks
    // -------------------------------------------------------------------------

    private ExampleBlock ParseExampleBlock(DocComment? doc = null)
    {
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

    // -------------------------------------------------------------------------
    // Implement blocks
    // -------------------------------------------------------------------------

    private ImplementBlock ParseImplementBlock()
    {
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
        var loc = Loc;
        var traitField = Expect(TokenKind.TypeIdentifier, "for the trait field name");
        Expect(TokenKind.Equals, $"after the trait field `{traitField.Value}`",
            help: "mappings are written `TraitField = ShapeField.Path`");
        var sourcePath = ParseDottedNamePath();
        return Spanned(new FieldAliasMapping(traitField.Value, sourcePath, loc));
    }

    // -------------------------------------------------------------------------
    // Tag declarations
    // -------------------------------------------------------------------------

    private TagDecl ParseTagDecl()
    {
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

    // -------------------------------------------------------------------------
    // Projections
    // -------------------------------------------------------------------------

    private ProjectionDecl ParseProjectionDecl()
    {
        var loc = Loc;
        Advance(); // projection

        var name = Expect(TokenKind.TypeIdentifier, "after `projection` to name it");
        Expect(TokenKind.Handles, $"after the projection name `{name.Value}`",
            help: "projections declare the event union they fold: `projection Dashboard handles OrderEvent { ... }`");
        var eventType = ParseTypeRefInternal();

        // #370: the optional error channel. Spelled exactly like a function's —
        // `rejects <TypeRef>` after the clause that shapes the result — so one
        // rejection contract syntax covers every declaration that has one.
        TypeRef? rejects = null;
        if (Kind == TokenKind.Rejects)
        {
            Advance();
            rejects = ParseTypeRefInternal();
        }

        Expect(TokenKind.LBrace, $"to open projection `{name.Value}`");
        SkipNewlines();

        // Required init block.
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
            var verifyDoc = ParseDocComments();
            if (Kind != TokenKind.Verify)
                throw Error(
                    "a doc comment in a projection must describe a verify block",
                    Current,
                    help: "move the comment before a `verify` block, or use `//` for a regular comment");
            verifies.Add(ParseProjectionVerifyBlock(verifyDoc));
            SkipNewlines();
        }

        SkipNewlines();
        ExpectTerminator(TokenKind.RBrace, $"to close projection `{name.Value}`");
        return Spanned(new ProjectionDecl(name.Value, eventType, rejects, initBlock, handlers, verifies, loc));
    }

    private WhenHandler ParseWhenHandler()
    {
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

    // -------------------------------------------------------------------------
    // Functions
    // -------------------------------------------------------------------------

    private FunctionDecl ParseBodyFunction(DocComment? doc)
    {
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

        // Signature clauses, in any order: rejects / using / fulfills / check /
        // verify (with or without forall).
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
                var verifyDoc = ParseDocComments();
                if (Kind != TokenKind.Verify)
                    throw Error(
                        "a doc comment in a function signature must describe a verify block",
                        Current,
                        help: "move the comment before a `verify` block, or use `//` for a regular comment");
                AddFunctionVerify(verifyDoc, verifies, foralls);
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

    /// <summary>
    /// After a function name, a <c>&lt;</c> can only be an attempted
    /// type-parameter list — <c>pure Process&lt;T&gt;(…)</c> (#399 case 5). Type
    /// parameters are introduced only by <c>shape</c>/<c>union</c>/<c>entity</c>
    /// declarations; a function signature may mention only concrete
    /// instantiations (§3.9.1, data-not-logic). No speculation is needed: the
    /// only other production that could start here is the parameter list's
    /// <c>(</c>. Emitting the dedicated TRULIC2091 here replaces the misleading
    /// "expected `(`" that <see cref="ParseParamListOrEmpty"/> would otherwise
    /// raise on the <c>&lt;</c>.
    /// </summary>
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

        // Externs carry a justification, precondition checks and verification
        // clauses (in any order, matching pure/contextual functions) but never
        // a body: the check guards run in the generated wrapper before the host impl.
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

                becauseLocation = Loc;
                Advance();
                because = Expect(TokenKind.StringLiteral,
                    "after `because` to state what the domain relies on in the host implementation").Value;
            }
            else if (Kind == TokenKind.Check)
                checks.Add(ParseCheckClause());
            else if (Kind is TokenKind.Verify or TokenKind.DocComment)
            {
                var beforeDoc = _pos;
                var verifyDoc = ParseDocComments();
                if (Kind != TokenKind.Verify)
                {
                    _pos = beforeDoc;
                    break;
                }
                AddFunctionVerify(verifyDoc, verifies, foralls);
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

    /// <summary>
    /// Tag annotations preceding a function's return type:
    /// <c>): @Tag* TypeRef</c>, symmetric with parameter syntax.
    /// </summary>
    private IReadOnlyList<TagApplication> ParseReturnTags()
    {
        if (Kind != TokenKind.At)
            return Array.Empty<TagApplication>();

        var tags = new List<TagApplication>();
        while (Kind == TokenKind.At)
            tags.Add(ParseTagApplication());
        return tags;
    }

    // -------------------------------------------------------------------------
    // Verify blocks
    // -------------------------------------------------------------------------

    /// <summary>The expectation forms each verify context supports.</summary>
    private enum VerifyExpectationSet
    {
        /// <summary>Function verifies: equality (+emits), pattern, tagged, rejects, comparison.</summary>
        Full,

        /// <summary>Transition verifies, and the retired projection's rows:
        /// pattern, equality, rejects.</summary>
        Transition,
    }

    /// <summary>
    /// A function's <c>verify</c> clause: example rows, or a universal claim
    /// when <c>forall</c> follows the header.
    /// </summary>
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

    /// <summary>
    /// Whether the <c>verify</c> at the cursor is followed, after its label and
    /// an optional <c>fulfills(...)</c>, by <c>forall</c>.
    /// </summary>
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

    /// <summary>
    /// <c>proof</c> and <c>conjecture</c> are not keywords: a universal claim is
    /// <c>verify "…" forall (…)</c>. A row-leading identifier of either name
    /// followed by a label is the removed spelling.
    /// </summary>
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

    /// <summary>
    /// The header every verify site shares: the required name, an optional
    /// <c>fulfills(...)</c> list, and the opening brace (§6.8).
    /// </summary>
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
        var loc = Loc;

        // The leading subject application (ADR-0012): the terse parenthesized
        // sugar `(args)` or the explicit keyword form `it(args)`. Both desugar
        // to the same input tuple; a leading `(` at row start is always an
        // application (there is no one-tuple-vs-grouping ambiguity). Any *other*
        // `it(...)` in the row (the expectation, or nested in an input) parses
        // as an ItExpr application and is lowered later.
        var explicitSubject = Kind == TokenKind.It;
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

        var inputs = ParseCommaSep(ParseVerifyInput, TokenKind.RParen);
        Expect(TokenKind.RParen, "to close the verify inputs");
        SkipNewlines();
        if (forall && Kind == TokenKind.Rejects)
            throw Error(
                "a `rejects` row cannot sit inside a `forall` block, because a universal claim states a value, not a rejection",
                Current,
                help: "move the row to a `verify` block without `forall`: `verify \"...\" { (input) rejects Error.Kind }`");
        var expectation = ParseVerifyExpectation(VerifyExpectationSet.Full);
        return Spanned(new VerifyAssertion(inputs, expectation, loc) { SubjectExplicit = explicitSubject });
    }

    /// <summary>A verify input: a named input (<c>Moment: "..."</c>) or an expression.</summary>
    private AstNode ParseVerifyInput()
    {
        var writtenLocation = Loc;
        if (IsAnyName(Kind) && Peek().Kind == TokenKind.Colon)
        {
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

            // A `rejects` row parses in every set. In the retired projection
            // (#744 D5) it parses whether or not the header declares a
            // contract, so TRULIC2160 is the one refusal and `compile fix`
            // merges the row; the merged block refuses a row its group cannot
            // produce as TRULIC2007, as for any row of facts.
            case TokenKind.Rejects:
                {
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

    // Comparison expectations (`is not`, `!=`, `<`, `<=`, `>`, `>=`) carry an
    // implicit LHS (the call result) and are only meaningful for function
    // verifies; a transition row and a row of facts state equality or a pattern.
    // Shared by the `is not` and operator-prefixed expectation branches so the
    // two report the same diagnostic.
    private ParseFailureException ComparisonOnlyInFunctionVerifies() =>
        Error(
            "comparison expectations (`is not`, `!=`, `<`, `<=`, `>`, `>=`) are only supported in function verifies",
            Current,
            help: "a transition row and a row of facts state equality (`is value` / `== value`) or a structural pattern (`is { ... }`)");

    private VerifyExpectation ParseIsExpectation(VerifyExpectationSet set, SourceLocation loc)
    {
        Advance(); // is

        // is { Field: value, predicate, ... } — a structural pattern whose
        // items are each either a `Path: Value` equality or a bare Boolean
        // predicate (e.g. `Total > 50.00`, `Items.contains(x)`).
        if (Kind == TokenKind.LBrace)
        {
            Advance();
            SkipNewlines();
            var trailingComma = false;
            var items = InPatternContext(
                () => ParseCommaSepTrailing(ParseVerifyPatternItem, TokenKind.RBrace, out trailingComma));
            SkipNewlines();
            Expect(TokenKind.RBrace, "to close the `is` pattern");
            return Spanned(new VerifyExpectation(null, items, null, null, null, loc) { TrailingComma = trailingComma });
        }

        // is not value — negated equality. The `not` sits immediately after
        // `is`, which distinguishes it from `is value not tagged [...]` (where
        // `not` follows the value). It is a comparison, so it is gated to
        // function verifies like the other implicit-LHS comparison operators,
        // and a trailing tag clause is rejected.
        if (Kind == TokenKind.Not)
        {
            if (set != VerifyExpectationSet.Full)
                throw ComparisonOnlyInFunctionVerifies();
            Advance(); // not
            var negValue = ParseExpr();
            RejectTagClauseOnComparison("is not");
            return Spanned(new VerifyExpectation(negValue, null, null, null, null, loc) { ComparisonOp = "!=", SpelledIs = true });
        }

        var value = ParseExpr();

        // is value tagged [@Tag, ...] / is value not tagged [@Tag, ...] —
        // function verifies only. Both carry equality semantics (the tags are
        // a sidecar), so the keyword stays `is`.
        if (Kind == TokenKind.Tagged || (Kind == TokenKind.Not && Peek().Kind == TokenKind.Tagged))
        {
            if (set != VerifyExpectationSet.Full)
                throw Error(
                    $"tagged-value expectations are only supported in function verifies, found {DescribeActual(Current)}",
                    Current,
                    help: "tagged-value expectations (`is value tagged [...]`) are only supported in function verifies");

            // `not tagged [...]` negates the expectation: the value must NOT
            // carry the listed tags (declassification assertion).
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

        // Bare `is value` — equality, allowed in every verify context (a
        // synonym for `== value`, kept as written for the formatter).
        return Spanned(new VerifyExpectation(value, null, null, null, null, loc) { SpelledIs = true });
    }

    /// <summary>
    /// One item inside an <c>is { … }</c> pattern: a <c>Path: Value</c>
    /// equality when a dotted field path is followed by <c>:</c>, otherwise a
    /// bare Boolean predicate expression.
    /// </summary>
    private VerifyPatternItem ParseVerifyPatternItem()
    {
        var loc = Loc;

        // Colon-bound field expectation (ADR-0012): `Field: <expectation>` where
        // the expectation is a value (equality), a comparison predicate
        // (`Total: > 30.00`), a predicate chain (`Total: > 30.00 && < 100.00`,
        // desugared to a conjunction), or a nested `{ }` block (structural).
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

            // Nested structural block: each entry is desugared into a comparison
            // rooted at `Field.<entry>` and folded into one conjunction.
            if (Kind == TokenKind.LBrace)
            {
                var predicate = ParseNestedFieldExpectation(path, pathSpans);
                return Spanned(new VerifyPatternItem(null, predicate, loc) { ColonBound = true });
            }

            // Plain value: a `Field: value` equality (kept as a FieldAssignment so
            // the emitter's typed equality coercion applies).
            var value = ParseExpr();
            var field = Spanned(new FieldAssignment(path, value, loc) { PartSpans = pathSpans });
            return Spanned(new VerifyPatternItem(field, null, loc) { ColonBound = true });
        }

        // A bare whole-subject predicate (`Items.contains(x)`), or a colon-less
        // field comparison (`Total > 30.00`) that the analyzer flags (TRULIC2068)
        // and `compile fix` migrates to the colon form.
        var bare = ParseExpr();
        return Spanned(new VerifyPatternItem(null, bare, loc));
    }

    private static bool IsPatternComparisonOp(TokenKind kind) => kind is
        TokenKind.LessThan or TokenKind.GreaterThan or TokenKind.LessEqual
        or TokenKind.GreaterEqual or TokenKind.EqualEqual or TokenKind.NotEqual;

    /// <summary>An expression for a colon-bound field path used as the left of a
    /// desugared comparison: a bare name is an <see cref="IdentifierExpr"/>, a
    /// dotted path a <see cref="QualifiedIdentifierExpr"/> — both root at the
    /// verify subject through the emitter/verification predicate rewrite.</summary>
    /// <param name="spans">Where each name of <paramref name="path"/> is
    /// written, an outer block's names included.</param>
    private static AstNode FieldPathExpr(IReadOnlyList<string> path, SourceLocation loc, IReadOnlyList<NameSpan> spans) =>
        path.Count == 1
            ? new IdentifierExpr(path[0], loc)
            : new QualifiedIdentifierExpr(path, loc) { PartSpans = spans.Count == path.Count ? spans : null };

    /// <summary>
    /// Parses a field expectation comparison chain (`&gt; 30.00 &amp;&amp; &lt; 100.00`): each
    /// conjunct is a bare comparison whose implicit left operand is the bound
    /// field, desugared to <c>Field &gt; 30.00 &amp;&amp; Field &lt; 100.00</c>.
    /// </summary>
    private AstNode ParseFieldExpectationChain(IReadOnlyList<string> path, IReadOnlyList<NameSpan> spans)
    {
        AstNode result = ParseOneFieldComparison(path, spans);
        while (Kind is TokenKind.AndAnd or TokenKind.OrOr)
        {
            var op = Advance();
            SkipNewlines();
            AstNode right = IsPatternComparisonOp(Kind)
                ? ParseOneFieldComparison(path, spans)
                : ParseExpr();
            result = Spanned(new BinaryExpr(result, op.Value, right, result.Location));
        }
        return result;
    }

    private BinaryExpr ParseOneFieldComparison(IReadOnlyList<string> path, IReadOnlyList<NameSpan> spans)
    {
        var loc = Loc;
        var op = Advance(); // comparison operator
        var rhs = ParseAddSub();
        return Spanned(new BinaryExpr(FieldPathExpr(path, loc, spans), op.Value, rhs, loc));
    }

    /// <summary>
    /// Parses a nested structural expectation (`{ Qty: 2, Price: > 0.00 }`) bound
    /// to <paramref name="parent"/>, desugaring every entry into a predicate
    /// rooted at <c>parent.Entry</c> and folding them into one conjunction. A
    /// plain value entry becomes an equality (<c>==</c>); a comparison entry
    /// keeps its operator; a further nested block recurses.
    /// </summary>
    private AstNode ParseNestedFieldExpectation(IReadOnlyList<string> parent, IReadOnlyList<NameSpan> parentSpans)
    {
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

        // Synthetic equality: anchor the desugared nodes at the entry start, not
        // past the parsed value, so diagnostic / formatting spans stay accurate.
        var value = ParseExpr();
        return Spanned(new BinaryExpr(FieldPathExpr(fullPath, loc, fullSpans), "==", value, loc));
    }

    /// <summary>
    /// Lookahead: a pattern item is a <c>Path: Value</c> equality when the
    /// current position is a dotted field path (<c>Name(.Name)*</c>) followed
    /// by a colon. Anything else (a comparison, a method call, a bare member)
    /// is a Boolean predicate.
    /// </summary>
    private bool LooksLikeFieldPath()
    {
        var i = _pos;
        if (!IsAnyName(TokenAt(i).Kind)) return false;
        i++;
        while (TokenAt(i).Kind == TokenKind.Dot && IsAnyName(TokenAt(i + 1).Kind))
            i += 2;
        return TokenAt(i).Kind == TokenKind.Colon;
    }

    /// <summary>
    /// Tag clauses (<c>tagged [...]</c> / <c>not tagged [...]</c>) attach only
    /// to equality expectations (<c>is</c> / <c>==</c>). A comparison
    /// expectation followed by a tag clause is reported as
    /// <see cref="DiagnosticCodes.TagOnComparisonExpectation"/> instead of
    /// being left to derail the verify block's terminator.
    /// </summary>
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
        Advance(); // ==
        var value = ParseExpr();

        // Optional `emits [...]` suffix — function verifies only. It may sit on
        // the next line, so the newlines are restored when no emits follows.
        if (set == VerifyExpectationSet.Full)
        {
            var saved = _pos;
            SkipNewlines();
            if (Kind == TokenKind.Emits)
            {
                Advance();
                Expect(TokenKind.LBracket, "after `emits` to list the expected events");
                SkipNewlines();
                var events = ParseCommaSepTrailing(ParseExpr, TokenKind.RBracket, out var trailingComma);
                SkipNewlines();
                Expect(TokenKind.RBracket, "to close the expected event list");
                return Spanned(new VerifyExpectation(value, null, null, events, null, loc) { TrailingComma = trailingComma });
            }
            _pos = saved;
        }

        return Spanned(new VerifyExpectation(value, null, null, null, null, loc));
    }

    // -------------------------------------------------------------------------
    // Forall blocks (#200)
    // -------------------------------------------------------------------------

    private ForallBlock ParseForallBlock() =>
        ParseForallBlock(
            static kind => kind is TokenKind.LParen or TokenKind.It,
            parser => parser.ParseFunctionVerifyAssertion(forall: true));

    /// <summary>
    /// A <c>verify … forall</c> block in a <c>transitions</c> block (#744). Its
    /// rows call one transition, <c>Fail(state, attempts) == Failed</c>, over
    /// the bindings: the claim is about that transition, and a row that calls
    /// another is a parse error at the row's transition name.
    /// </summary>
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
        var loc = Loc;
        Advance(); // verify
        var name = ExpectVerifyName();
        var fulfills = Kind == TokenKind.Fulfills
            ? ParseFulfillsClause()
            : (IReadOnlyList<string>)Array.Empty<string>();

        Advance(); // forall
        Expect(TokenKind.LParen, "after `forall` to list the bindings");
        var bindings = ParseCommaSep(ParseForallBinding, TokenKind.RParen);
        Expect(TokenKind.RParen, "to close the `forall` bindings");
        SkipNewlines();

        AstNode? where = null;
        if (Kind == TokenKind.Where)
        {
            Advance();
            where = ParseExpr();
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

    // -------------------------------------------------------------------------
    // Transitions
    // -------------------------------------------------------------------------

    /// <summary>What the <c>transitions</c> block being parsed governs.</summary>
    private enum TransitionsHost
    {
        /// <summary>A union's own block: the union value is the state.</summary>
        Union,
        /// <summary><c>transitions on Field</c>: the field is the state.</summary>
        Field,
        /// <summary>A shape's or an entity's block with no field: the record is the state.</summary>
        WholeRecord,
    }

    private TransitionsHost _transitionsHost;
    private bool _inHandles;

    /// <summary>
    /// A <c>transitions</c> block. On a shape or an entity it is
    /// <c>transitions on Field { … }</c>, or <c>transitions { … }</c> when
    /// the whole record is the state; inside a union
    /// (<paramref name="unionHost"/>) it is <c>transitions { … }</c> and the
    /// whole union value is the state.
    /// </summary>
    private TransitionsBlock ParseTransitionsBlock(bool unionHost = false)
    {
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
                // The head a group of facts had before its union's name alone
                // headed it (#744). It was never released, so nothing
                // rewrites it.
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

    /// <summary>
    /// <c>init { Field: value, … }</c> (#744): the record a shape's or an
    /// entity's block starts from. A union's block has no record to seed.
    /// </summary>
    private List<FieldAssignment> ParseInitRecord(TransitionsHost host)
    {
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

    /// <summary>
    /// <c>init State</c>: the state the block starts in. A payload is
    /// reserved; a whole-record block seeds a record instead.
    /// </summary>
    private string ParseInitState(TransitionsHost host)
    {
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

    /// <summary>
    /// The retired keyword <c>never</c> replaced, at a transitions member position. It is
    /// read as a word rather than a keyword, so the language no longer
    /// reserves it; an entry name is a type identifier and cannot collide.
    /// </summary>
    private bool IsRetiredForbidden =>
        Kind == TokenKind.Identifier && Current.Value == RetiredTransitionSpellings.Forbidden;

    private void ParseNeverMember(List<NeverTransitionEntry> never)
    {
        // A one-line claim is located at its keyword; a claim inside the
        // retired block form at its own source state.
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

            // The retired block form, kept readable so `compile fix` can
            // rewrite it to one `never` line per claim.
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
            never[^1] = never[^1] with { End = PrevEnd };
            for (var i = firstEntry; i < never.Count; i++)
                never[i] = never[i] with { HeaderLocation = keywordLoc, RetiredKeyword = true };
            return;
        }

        never.Add(ParseNeverEntry(keywordLoc) with
        {
            HeaderLocation = keywordLoc,
            Ever = ever,
            RetiredKeyword = retired,
        });
    }

    private NeverTransitionEntry ParseNeverEntry(SourceLocation? entryLoc = null)
    {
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

    /// <summary>
    /// The source of an arrow or a <c>never</c> claim: a state, the creation
    /// source <c>init</c>, or a bracketed list of them. On an arrow
    /// (<paramref name="patterns"/>) a source is a pattern of #1241's D16
    /// grammar that names its state and may bind (<c>Hold h</c>,
    /// <c>Booking(rid)</c>, <c>Hold { Until: u }</c>, #744); a <c>never</c>
    /// claim names states alone.
    /// </summary>
    private (List<string> Names, bool FromInit, List<AstNode>? Patterns) ParseTransitionSources(bool patterns = true)
    {
        var fromInit = false;
        var written = new List<AstNode>();
        string? Source()
        {
            if (Kind == TokenKind.Init)
            {
                Advance();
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

    /// <summary>
    /// A pattern at a fact's head or an arrow's source (#744): #1241's D16
    /// arm grammar, read by the same parser as a <c>match</c> arm. It names a
    /// case and binds names only; a sub-pattern that tests a value (a
    /// literal, a comparison, a nested case) is reserved (TRULIC1014), since
    /// a condition on an arrow is its <c>when</c> guard.
    /// </summary>
    private AstNode BindingOnlyPattern(string role)
    {
        var start = Current;
        var pattern = TopBinding(InBindingPattern(role, ParseExpr));
        if (Trulic.Compiler.Analysis.TransitionPatterns.StateName(pattern) is null)
        {
            throw Error(
                $"a {role} names a case, found `{Trulic.Compiler.CodeGen.TrulicExpressionFormatter.Format(pattern)}`",
                start,
                help: role == "source"
                    ? "start the arrow from a state, and bind its value after it: `Hold h => ...`"
                    : "name the case, and bind its value after it: `Captured c: ...`");
        }
        if (Trulic.Compiler.Analysis.TransitionPatterns.FirstTest(pattern) is { } test)
        {
            // A path or a nested destructure binds only, but it reads into a
            // field of the case, which a source or a head does not read.
            if (test is FieldAssignment { Path.Count: > 1 } or ConstructExpr)
            {
                var state = Trulic.Compiler.Analysis.TransitionPatterns.StateName(pattern);
                throw Error(
                    $"a {role} pattern reads no nested destructure or path, and "
                    + $"`{Trulic.Compiler.CodeGen.TrulicExpressionFormatter.Format(test)}` is one",
                    start,
                    help: role == "source"
                        ? $"bind the whole case and read the field in a `when` guard: `{state} s => … when s.…`"
                        : $"bind the whole case and read the field in a `when` guard: `{state} s: … when s.…`",
                    code: DiagnosticCodes.ReservedTransitionForm);
            }
            throw Error(
                $"a {role} pattern binds names; `{Trulic.Compiler.CodeGen.TrulicExpressionFormatter.Format(test)}` tests a value, which is reserved",
                start,
                help: "bind it to a name and test it in a `when` guard: `... when name == ...`",
                code: DiagnosticCodes.ReservedTransitionForm);
        }
        return pattern;
    }

    /// <summary>
    /// A named transition: one arrow after a colon (<c>Ship: Paid =&gt; Shipped</c>)
    /// or a block of arrows (<c>Fail(reason: Reason) { … }</c>). A parameterless
    /// transition writes no parentheses; <c>Ship()</c> parses and is refused at
    /// analysis, so <c>compile fix</c> can drop them.
    /// </summary>
    private TransitionEntry ParseTransitionEntry(DocComment? doc = null, bool clausesOnlyAllowed = false)
    {
        var loc = Loc;
        var name = Advance(); // TypeIdentifier (dispatched by caller)

        IReadOnlyList<ParamDecl> parameters = Array.Empty<ParamDecl>();
        var emptyParens = false;
        if (Kind == TokenKind.LParen)
        {
            parameters = ParseParamListOrEmpty();
            emptyParens = parameters.Count == 0;
        }

        // `Name(params) because "…" { … }` (§3.6.3, #744): why the transition
        // exists. The header states it for a block of arrows; an arrow states
        // its own on the line after it.
        string? rationale = null;
        if (Kind == TokenKind.Because)
        {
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

        // A clauses-only transition (#744, Q5): on a shape's or an entity's
        // `on Field` block, the header names a transition of the field's
        // union and the clauses below it add to that transition's arrows.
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

        // `otherwise rejects E.Member` closes the guarded chains (#744). It is
        // the block's last member: an arrow after it could never be reached.
        AstNode? otherwise = null;
        SourceLocation? otherwiseLocation = null;
        if (IsOtherwise())
        {
            var otherwiseLoc = Loc;
            Advance(); // otherwise
            Expect(TokenKind.Rejects, "after `otherwise`",
                help: "a transition's guarded chain closes with `otherwise rejects E.Member`");
            otherwiseLocation = otherwiseLoc;
            otherwise = ParseExpr();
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

    /// <summary>
    /// A transition arrow's target: a variant reference (<c>Submitted</c>,
    /// <c>Status.Submitted</c>), a payload-carrying variant call
    /// (<c>Cancelled(reason)</c>), or <c>unchanged</c> (null). Parsed as a
    /// postfix expression, deliberately <b>below</b> the expression
    /// <c>with</c>-suffix level (<see cref="ParseExpr"/>): a <c>with { … }</c>
    /// after the target is the transition's own update clause — parsed by
    /// <see cref="ParseTransitionArrow"/> — never an expression with-suffix
    /// folded into the target. Using <see cref="ParseExpr"/> here made the same
    /// arrow parse to two different ASTs depending only on whether <c>with</c>
    /// sat on the same line as the target (#495).
    /// </summary>
    private AstNode? ParseTransitionTarget()
    {
        if (Kind == TokenKind.Identifier && Current.Value == "unchanged")
        {
            Advance();
            return null;
        }
        return ParsePostfixExpr();
    }

    /// <summary>Whether, past any newlines, the next token is <paramref name="kind"/>.</summary>
    private bool NextPastNewlinesIs(TokenKind kind)
    {
        var i = _pos;
        while (TokenAt(i).Kind == TokenKind.Newline)
            i++;
        return TokenAt(i).Kind == kind;
    }

    /// <summary>
    /// One arrow and its clauses. With <paramref name="clausesOnly"/> (#744,
    /// Q5), only the clauses: what a clauses-only transition writes under its
    /// header, returned on an arrow with no source and no target.
    /// </summary>
    private TransitionArrow ParseTransitionArrow(bool clausesOnly = false)
    {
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
                // `=> with { … }` (#744) keeps the state, and its updates
                // stand where the target would; the other clauses follow.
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

            // Each clause may sit on its own line. The newlines before a token
            // that starts no clause stay, as the separator to the next member.
            // `when` comes first (#744): it decides whether the arrow is taken at
            // all, and the clauses after it run only when it is.
            if (NextPastNewlinesIs(TokenKind.When))
            {
                SkipNewlines();
                Advance(); // when
                // Below the `with` suffix, as the target is (#495): a guard is a
                // Boolean, which takes no update, so a `with { … }` after it is
                // the arrow's own update clause.
                guard = ParseLogicalOr();
            }
        }

        // The arrow's own `because` (§3.6.3, #744) comes right after the
        // arrow and its `when`, before the clauses: a `because` after a
        // `check` is that check's.
        string? rationale = null;
        if (!clausesOnly && NextPastNewlinesIs(TokenKind.Because))
        {
            SkipNewlines();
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

    /// <summary>The clauses under a clauses-only transition's header (#744, Q5).</summary>
    private TransitionArrow ParseTransitionClauses()
    {
        var clauses = ParseTransitionArrow(clausesOnly: true);
        if (clauses.EmptyWith)
            throw Error("a clauses-only transition's `with { }` sets nothing", Previous,
                help: "drop the empty `with { }`, or name the fields it sets");
        return clauses;
    }

    /// <summary>
    /// Whether the member at the cursor is a group of facts (#744),
    /// <c>Union { Variant[(binding)]: … }</c>, rather than a transition's
    /// block of arrows, <c>Name { Source =&gt; Target }</c>. A qualified head
    /// can only mean a union, since a transition's name is one word, and
    /// <see cref="ParseFactGroup"/> refuses it naming the bare head. Otherwise the
    /// first member inside tells: a fact names a variant followed by its
    /// binding, a colon or a brace, and an arrow starts from a source
    /// followed by <c>=&gt;</c> or a comma. A block with nothing inside is a
    /// transition's; one named after a union is refused at analysis.
    /// </summary>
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

    /// <summary>
    /// Whether the member that starts at token <paramref name="i"/> is a
    /// fact: its head, a pattern (#744, #1241 D16), is followed by a colon or
    /// by the brace of its block of arrows, where an arrow's source is
    /// followed by <c>=&gt;</c>. A parenthesised payload, a type argument
    /// list and a record payload (<c>{ Field: … }</c>) are part of the head.
    /// </summary>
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

    /// <summary>
    /// <c>Union { … }</c> (#744): the facts a block takes, one member per
    /// variant, <c>Variant[(binding)]: Source =&gt; Target</c> or a block of
    /// arrows, <c>Variant[(binding)] { … }</c>. The group's error union is
    /// the one its facts' <c>check … rejects E.Member</c> names: a fact is
    /// refused only through its own check, so no head declares one.
    /// </summary>
    private HandlesGroup ParseFactGroup()
    {
        var loc = Loc;
        if (Peek().Kind == TokenKind.Dot)
        {
            // A group is headed by its union's bare name (#744), so two
            // spellings of one union never head two groups of a block.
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
                var doc = ParseDocComments();
                if (!IsTypeNameStart(Kind))
                {
                    if (doc is not null)
                        throw Error("a doc comment in a fact group must describe a fact", Current,
                            help: "move the comment before a variant, or use `//` for a regular comment");
                    break;
                }
                facts.Add(ParseFactEntry(doc));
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
        return Spanned(new HandlesGroup(union, ErrorUnionOfFacts(facts), facts, loc));
    }

    /// <summary>
    /// The error union a group's facts reject into: the union the first of
    /// their checks names (<c>E</c> in <c>rejects E.Member</c>), at that
    /// check's rejection. Null when no check names one; analysis refuses a
    /// check that names none (TRULIC2095) and one that names another union.
    /// It is the union's simple name, the segment before the member, as a
    /// command's channel takes it (<c>TransitionRejections.ErrorUnionOf</c>):
    /// a module or alias qualifier names where the union lives, and the
    /// emitter references the union by the name its declaration is keyed by.
    /// </summary>
    private static TypeRef? ErrorUnionOfFacts(IReadOnlyList<TransitionEntry> facts)
    {
        foreach (var check in facts.SelectMany(fact => fact.Arrows).SelectMany(arrow => arrow.Checks))
        {
            var owner = check.RejectsExpr switch
            {
                CallExpr { Target: QualifiedIdentifierExpr q } when q.Parts.Count >= 2 => q.Parts[q.Parts.Count - 2],
                QualifiedIdentifierExpr q when q.Parts.Count >= 2 => q.Parts[q.Parts.Count - 2],
                ConstructExpr { Type.Name: var name } when name.Contains('.') => name.Split('.')[name.Split('.').Length - 2],
                _ => null,
            };
            if (owner is not null)
                return TypeRef.Simple(owner, check.RejectsExpr.Location);
        }
        return null;
    }

    /// <summary>One fact of a group: its head, a pattern that names the
    /// case and binds (#744, #1241 D16), and its arrows.</summary>
    private TransitionEntry ParseFactEntry(DocComment? doc)
    {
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

    /// <summary>Whether the current token is the contextual word <c>otherwise</c>.</summary>
    private bool IsOtherwise() => Kind == TokenKind.Identifier && Current.Value == "otherwise";

    private VerifyBlock ParseTransitionVerifyBlock(DocComment? doc = null)
    {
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

    /// <summary>
    /// A row of facts (#744): <c>[e1, e2] is …</c>, <c>== …</c> or
    /// <c>rejects …</c>, folding from the block's seed, or
    /// <c>[e1, e2] from State is …</c>, folding from a state the row names.
    /// <c>from</c> is a soft keyword: only here, after the sequence, does the
    /// word start the state. The state is the row's second input.
    /// </summary>
    private VerifyAssertion ParseFactSequenceRow()
    {
        var loc = Loc;
        Advance(); // [
        SkipNewlines();
        var events = ParseCommaSepTrailing(ParseExpr, TokenKind.RBracket, out var trailingComma);
        SkipNewlines();
        Expect(TokenKind.RBracket, "to close the sequence of facts");
        var sequence = Spanned(new ListExpr(events, loc) { TrailingComma = trailingComma });
        SkipNewlines();
        AstNode? from = null;
        if (Kind == TokenKind.Identifier && Current.Value == "from")
        {
            Advance(); // from
            SkipNewlines();
            from = ParsePostfixExpr();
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
        var loc = Loc;
        var name = Advance(); // TypeIdentifier (dispatched by caller)

        Expect(TokenKind.LParen, $"after the transition name `{name.Value}`",
            help: "transition verify cases call the transition: `Activate(Order.Pending) == ...`");
        var args = ParseCommaSep(ParseVerifyInput, TokenKind.RParen);
        Expect(TokenKind.RParen, "to close the transition call");

        // The callee identifier ends at the transition name token, not at the
        // closing `)` that `Spanned`/`PrevEnd` would give here — stamp its own end.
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
        var loc = Loc;
        Advance(); // [
        SkipNewlines();
        var events = ParseCommaSepTrailing(ParseExpr, TokenKind.RBracket, out var eventsTrailingComma);
        SkipNewlines();
        Expect(TokenKind.RBracket, "to close the event list");
        var eventList = Spanned(new ListExpr(events, loc) { TrailingComma = eventsTrailingComma });

        SkipNewlines();
        var expectation = ParseVerifyExpectation(VerifyExpectationSet.Transition);
        return Spanned(new VerifyAssertion([eventList], expectation, loc));
    }
}
