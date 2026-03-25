using Pidgin;
using static Pidgin.Parser;
using Trulic.Compiler.Ast;
using static Trulic.Compiler.Syntax.Parsers.CommonParsers;

// Pidgin LINQ query comprehensions produce false-positive nullable warnings
#pragma warning disable CS8602, CS8603, CS8604

namespace Trulic.Compiler.Syntax.Parsers;

/// <summary>
/// Parses all Trulic top-level and nested declarations: module, import, type alias,
/// shape, union, trait, error, functions, tags, projections, verify blocks, etc.
/// </summary>
public static class DeclarationParsers
{
    // -------------------------------------------------------------------------
    // Module declaration: module Dotted.Name
    // -------------------------------------------------------------------------

    public static readonly Parser<Token, string> ModuleDecl = Rec(() => ModuleDeclImpl);
    private static Parser<Token, string> ModuleDeclImpl =>
        from _mod in Tok(TokenKind.Module)
        from name in QualifiedNameString
        select name;

    // -------------------------------------------------------------------------
    // Import declaration
    // -------------------------------------------------------------------------

    public static readonly Parser<Token, ImportDecl> ImportDecl = Rec(() => ImportDeclImpl);
    private static Parser<Token, ImportDecl> ImportDeclImpl =>
        from loc in CurrentPos
        from _import in Tok(TokenKind.Import)
        from path in QualifiedNameString
        from alias in AliasClause.Optional()
        from types in ImportTypeList.Optional()
        select new ImportDecl(
            path,
            alias.HasValue ? alias.Value : null,
            types.HasValue ? types.Value : Array.Empty<string>(),
            loc);

    private static readonly Parser<Token, string> AliasClause = Rec(() => AliasClauseImpl);
    private static Parser<Token, string> AliasClauseImpl =>
        from _as in Tok(TokenKind.As)
        from alias in CommonParsers.TypeIdentifier
        select alias;

    private static readonly Parser<Token, IReadOnlyList<string>> ImportTypeList = Rec(() => ImportTypeListImpl);
    private static Parser<Token, IReadOnlyList<string>> ImportTypeListImpl =>
        from _lb in Tok(TokenKind.LBrace)
        from _nl in SkipNewlines
        from _types in CommonParsers.Identifier // "types"
        from _colon in Tok(TokenKind.Colon)
        from _lbr in Tok(TokenKind.LBracket)
        from names in CommaSep(CommonParsers.TypeIdentifier)
        from _rbr in Tok(TokenKind.RBracket)
        from _nl2 in SkipNewlines
        from _rb in Tok(TokenKind.RBrace)
        select names;

    // -------------------------------------------------------------------------
    // Rationale block
    // -------------------------------------------------------------------------

    public static readonly Parser<Token, RationaleBlock> RationaleBlock = Rec(() => RationaleBlockImpl);
    private static Parser<Token, RationaleBlock> RationaleBlockImpl =>
        from loc in CurrentPos
        from _rat in Tok(TokenKind.Rationale)
        from _lb in Tok(TokenKind.LBrace)
        from content in RationaleContent
        from _rb in Tok(TokenKind.RBrace)
        select new RationaleBlock(content.Trim(), loc);

    /// <summary>
    /// Collects all tokens between { } as rationale text.
    /// Stops when RBrace is found (via lookahead).
    /// </summary>
    private static readonly Parser<Token, string> RationaleContent =
        Parser<Token>.Token(t => t.Kind != TokenKind.RBrace).Many()
            .Select(tokens =>
                string.Join(" ", tokens
                    .Where(t => t.Kind != TokenKind.Newline)
                    .Select(t => t.Value)));

    // -------------------------------------------------------------------------
    // Type alias: type Name: Base check condition rejects Error
    // -------------------------------------------------------------------------

    public static readonly Parser<Token, AstNode> TypeAliasDecl = Rec(() => TypeAliasDeclImpl);
    private static Parser<Token, AstNode> TypeAliasDeclImpl =>
        from doc in DocComments
        from loc in CurrentPos
        from _type in Tok(TokenKind.Type)
        from name in CommonParsers.TypeIdentifier
        from _colon in Tok(TokenKind.Colon)
        from baseType in CommonParsers.TypeRef
        from _nl in SkipNewlines
        from checks in CheckClause.Before(SkipNewlines).Many()
        select (AstNode)new Ast.TypeAliasDecl(
            name,
            baseType,
            checks.ToList(),
            null,
            doc,
            loc);

    // -------------------------------------------------------------------------
    // Check clause: check condition rejects Error because "reason"
    // -------------------------------------------------------------------------

    public static readonly Parser<Token, CheckClause> CheckClause = Rec(() => CheckClauseImpl);
    private static Parser<Token, CheckClause> CheckClauseImpl =>
        from loc in CurrentPos
        from _check in Tok(TokenKind.Check)
        from condition in ExpressionParser.Expr
        from _rejects in Tok(TokenKind.Rejects)
        from error in ExpressionParser.Expr
        from _nl in SkipNewlines
        from because in BecauseClause.Optional()
        select new CheckClause(
            condition,
            error,
            because.HasValue ? because.Value : null,
            loc);

    private static readonly Parser<Token, string> BecauseClause = Rec(() => BecauseClauseImpl);
    private static Parser<Token, string> BecauseClauseImpl =>
        from _because in Tok(TokenKind.Because)
        from reason in TokValue(TokenKind.StringLiteral)
        select reason;

    // -------------------------------------------------------------------------
    // Trait declaration
    // -------------------------------------------------------------------------

    public static readonly Parser<Token, AstNode> TraitDecl = Rec(() => TraitDeclImpl);
    private static Parser<Token, AstNode> TraitDeclImpl =>
        from doc in DocComments
        from loc in CurrentPos
        from _trait in Tok(TokenKind.Trait)
        from name in CommonParsers.TypeIdentifier
        from _lb in Tok(TokenKind.LBrace)
        from _nl in SkipNewlines
        from fields in CommonParsers.FieldDecl.SeparatedAndOptionallyTerminated(Newline)
        from _nl2 in SkipNewlines
        from _rb in Tok(TokenKind.RBrace)
        select (AstNode)new Ast.TraitDecl(name, fields.ToList(), doc, loc);

    // -------------------------------------------------------------------------
    // Union declaration
    // -------------------------------------------------------------------------

    public static readonly Parser<Token, AstNode> UnionDecl = Rec(() => UnionDeclImpl);
    private static Parser<Token, AstNode> UnionDeclImpl =>
        from doc in DocComments
        from loc in CurrentPos
        from _union in Tok(TokenKind.Union)
        from name in CommonParsers.TypeIdentifier
        from typeParams in TypeParamList.Optional()
        from _lb in Tok(TokenKind.LBrace)
        from _nl in SkipNewlines
        from variants in UnionVariant.Before(SkipNewlines).AtLeastOnce()
        from _rb in Tok(TokenKind.RBrace)
        select (AstNode)new Ast.UnionDecl(
            name,
            typeParams.HasValue ? typeParams.Value : Array.Empty<string>(),
            variants.ToList(),
            doc,
            loc);

    private static readonly Parser<Token, UnionVariant> UnionVariant = Rec(() => UnionVariantImpl);
    private static Parser<Token, UnionVariant> UnionVariantImpl =>
        from loc in CurrentPos
        from name in CommonParsers.TypeIdentifier
        from fields in VariantFields.Optional()
        select new UnionVariant(
            name,
            fields.HasValue ? fields.Value : Array.Empty<FieldDecl>(),
            loc);

    private static readonly Parser<Token, IReadOnlyList<FieldDecl>> VariantFields = Rec(() => VariantFieldsImpl);
    private static Parser<Token, IReadOnlyList<FieldDecl>> VariantFieldsImpl =>
        from _lp in Tok(TokenKind.LParen)
        from fields in CommaSep(VariantField)
        from _rp in Tok(TokenKind.RParen)
        select fields;

    private static readonly Parser<Token, FieldDecl> VariantField = Rec(() => VariantFieldImpl);
    private static Parser<Token, FieldDecl> VariantFieldImpl =>
        from loc in CurrentPos
        from name in CommonParsers.TypeIdentifier
        from _colon in Tok(TokenKind.Colon)
        from type in CommonParsers.TypeRef
        select new FieldDecl(name, type, Array.Empty<TagApplication>(), null, null, loc);

    // -------------------------------------------------------------------------
    // Error declaration (same structure as union)
    // -------------------------------------------------------------------------

    public static readonly Parser<Token, AstNode> ErrorDecl = Rec(() => ErrorDeclImpl);
    private static Parser<Token, AstNode> ErrorDeclImpl =>
        from doc in DocComments
        from loc in CurrentPos
        from _error in Tok(TokenKind.Error)
        from name in CommonParsers.TypeIdentifier
        from _lb in Tok(TokenKind.LBrace)
        from _nl in SkipNewlines
        from variants in UnionVariant.SeparatedAndOptionallyTerminated(Newline)
        from _nl2 in SkipNewlines
        from _rb in Tok(TokenKind.RBrace)
        select (AstNode)new Ast.ErrorDecl(name, variants.ToList(), doc, loc);

    // -------------------------------------------------------------------------
    // Type parameters: <T, E>
    // -------------------------------------------------------------------------

    private static readonly Parser<Token, IReadOnlyList<string>> TypeParamList =
        from _lt in Tok(TokenKind.LessThan)
        from names in CommaSep(CommonParsers.TypeIdentifier)
        from _gt in Tok(TokenKind.GreaterThan)
        select names;

    // -------------------------------------------------------------------------
    // Shape declaration
    // -------------------------------------------------------------------------

    public static readonly Parser<Token, AstNode> ShapeDecl = Rec(() => ShapeDeclImpl);
    private static Parser<Token, AstNode> ShapeDeclImpl =>
        from doc in DocComments
        from tags in CommonParsers.TagApplication.Before(SkipNewlines).Many()
        from loc in CurrentPos
        from _shape in Tok(TokenKind.Shape)
        from name in CommonParsers.TypeIdentifier
        from typeParams in TypeParamList.Optional()
        from traits in TraitImplList.Optional()
        from _lb in Tok(TokenKind.LBrace)
        from _nl in SkipNewlines
        from members in ShapeMember.SeparatedAndOptionallyTerminated(Newline)
        from _nl2 in SkipNewlines
        from _rb in Tok(TokenKind.RBrace)
        let memberList = members.ToList()
        select (AstNode)new Ast.ShapeDecl(
            name,
            typeParams.HasValue ? typeParams.Value : Array.Empty<string>(),
            traits.HasValue ? traits.Value : Array.Empty<TypeRef>(),
            memberList.OfType<FieldDecl>().ToList(),
            memberList.OfType<CheckClause>().ToList(),
            memberList.OfType<TransitionsBlock>().FirstOrDefault(),
            memberList.OfType<ExampleBlock>().ToList(),
            tags.ToList(),
            doc,
            loc);

    private static readonly Parser<Token, IReadOnlyList<TypeRef>> TraitImplList = Rec(() => TraitImplListImpl);
    private static Parser<Token, IReadOnlyList<TypeRef>> TraitImplListImpl =>
        from _colon in Tok(TokenKind.Colon)
        from types in CommonParsers.TypeRef.SeparatedAtLeastOnce(Tok(TokenKind.Comma))
        select (IReadOnlyList<TypeRef>)types.ToList();

    /// <summary>
    /// A shape member is either a field, check, transitions block, or example block.
    /// </summary>
    private static readonly Parser<Token, AstNode> ShapeMember = Rec(() =>
        OneOf(
            Try(TransitionsBlock.Select(t => (AstNode)t)),
            Try(ExampleBlock.Select(e => (AstNode)e)),
            Try(CheckClause.Select(c => (AstNode)c)),
            CommonParsers.FieldDecl.Select(f => (AstNode)f)
        ));

    // -------------------------------------------------------------------------
    // Transitions block
    // -------------------------------------------------------------------------

    public static readonly Parser<Token, TransitionsBlock> TransitionsBlock = Rec(() => TransitionsBlockImpl);
    private static Parser<Token, TransitionsBlock> TransitionsBlockImpl =>
        from loc in CurrentPos
        from _trans in Tok(TokenKind.Transitions)
        from _on in Tok(TokenKind.On)
        from fieldName in CommonParsers.TypeIdentifier
        from _lb in Tok(TokenKind.LBrace)
        from _nl in SkipNewlines
        from caps in Try(UsingCapabilities.Before(SkipNewlines)).Optional()
        from entries in TransitionEntry.SeparatedAndOptionallyTerminated(Newline)
        from _nl2 in SkipNewlines
        from _rb in Tok(TokenKind.RBrace)
        select new TransitionsBlock(
            fieldName,
            caps.HasValue ? caps.Value : Array.Empty<string>(),
            entries.ToList(),
            loc);

    private static readonly Parser<Token, TransitionEntry> TransitionEntry = Rec(() => TransitionEntryImpl);
    private static Parser<Token, TransitionEntry> TransitionEntryImpl =>
        from loc in CurrentPos
        from name in CommonParsers.TypeIdentifier
        from parms in ParamListOrEmpty
        from _lb in Tok(TokenKind.LBrace)
        from _nl in SkipNewlines
        from arrows in TransitionArrow.SeparatedAndOptionallyTerminated(Newline)
        from _nl2 in SkipNewlines
        from _rb in Tok(TokenKind.RBrace)
        select new TransitionEntry(name, parms, arrows.ToList(), loc);

    private static readonly Parser<Token, TransitionArrow> TransitionArrow = Rec(() => TransitionArrowImpl);
    private static Parser<Token, TransitionArrow> TransitionArrowImpl =>
        from loc in CurrentPos
        from sources in TransitionSources
        from _arrow in Tok(TokenKind.Arrow)
        from target in ExpressionParser.Expr
        from _nl in SkipNewlines
        from checks in Try(CheckClause.Before(SkipNewlines)).Many()
        from withUpdates in Try(WithUpdatesClause).Optional()
        select new TransitionArrow(
            sources,
            target,
            checks.ToList(),
            withUpdates.HasValue ? withUpdates.Value : Array.Empty<Ast.FieldAssignment>(),
            loc);

    /// <summary>
    /// Source variants: either a single TypeIdentifier or [V1, V2, V3].
    /// </summary>
    private static readonly Parser<Token, IReadOnlyList<string>> TransitionSources = Rec(() =>
        Try(BracketedSources).Or(SingleSource));

    private static readonly Parser<Token, IReadOnlyList<string>> SingleSource =
        CommonParsers.TypeIdentifier
            .Select(name => (IReadOnlyList<string>)new[] { name });

    private static readonly Parser<Token, IReadOnlyList<string>> BracketedSources = Rec(() => BracketedSourcesImpl);
    private static Parser<Token, IReadOnlyList<string>> BracketedSourcesImpl =>
        from _lb in Tok(TokenKind.LBracket)
        from names in CommaSep(CommonParsers.TypeIdentifier)
        from _rb in Tok(TokenKind.RBracket)
        select names;

    private static readonly Parser<Token, IReadOnlyList<Ast.FieldAssignment>> WithUpdatesClause = Rec(() => WithUpdatesClauseImpl);
    private static Parser<Token, IReadOnlyList<Ast.FieldAssignment>> WithUpdatesClauseImpl =>
        from _with in Tok(TokenKind.With)
        from _lb in Tok(TokenKind.LBrace)
        from _nl in SkipNewlines
        from fields in CommaSepTrailing(CommonParsers.FieldAssignment)
        from _nl2 in SkipNewlines
        from _rb in Tok(TokenKind.RBrace)
        select fields;

    // -------------------------------------------------------------------------
    // Example block
    // -------------------------------------------------------------------------

    public static readonly Parser<Token, ExampleBlock> ExampleBlock = Rec(() => ExampleBlockImpl);
    private static Parser<Token, ExampleBlock> ExampleBlockImpl =>
        from loc in CurrentPos
        from _example in Tok(TokenKind.Example)
        from name in CommonParsers.TypeIdentifier
        from _lb in Tok(TokenKind.LBrace)
        from _nl in SkipNewlines
        from fields in CommonParsers.FieldAssignment.SeparatedAndOptionallyTerminated(FieldSep)
        from _nl2 in SkipNewlines
        from _rb in Tok(TokenKind.RBrace)
        select new ExampleBlock(name, fields.ToList(), null, loc);

    /// <summary>
    /// Field separator: newline or comma (with optional surrounding newlines).
    /// </summary>
    private static readonly Parser<Token, Unit> FieldSep =
        Try(Tok(TokenKind.Comma).Between(SkipNewlines, SkipNewlines).IgnoreResult()).Or(Newline);

    // -------------------------------------------------------------------------
    // Verify block
    // -------------------------------------------------------------------------

    public static readonly Parser<Token, VerifyBlock> VerifyBlock = Rec(() => VerifyBlockImpl);
    private static Parser<Token, VerifyBlock> VerifyBlockImpl =>
        from loc in CurrentPos
        from _verify in Tok(TokenKind.Verify)
        from name in TokValue(TokenKind.StringLiteral)
        from _lb in Tok(TokenKind.LBrace)
        from _nl in SkipNewlines
        from assertions in VerifyAssertion.SeparatedAndOptionallyTerminated(Newline)
        from _nl2 in SkipNewlines
        from _rb in Tok(TokenKind.RBrace)
        select new VerifyBlock(name, assertions.ToList(), Array.Empty<string>(), loc);

    private static readonly Parser<Token, VerifyAssertion> VerifyAssertion = Rec(() => VerifyAssertionImpl);
    private static Parser<Token, VerifyAssertion> VerifyAssertionImpl =>
        from loc in CurrentPos
        from _lp in Tok(TokenKind.LParen)
        from inputs in CommaSep(VerifyInput)
        from _rp in Tok(TokenKind.RParen)
        from _nl in SkipNewlines
        from expectation in VerifyExpectation
        select new VerifyAssertion(inputs, expectation, loc);

    /// <summary>
    /// A verify input can be an expression, or a named input like moment: "value".
    /// </summary>
    private static readonly Parser<Token, AstNode> VerifyInput = Rec(() =>
        Try(NamedVerifyInput).Or(ExpressionParser.Expr));

    private static readonly Parser<Token, AstNode> NamedVerifyInput = Rec(() => NamedVerifyInputImpl);
    private static Parser<Token, AstNode> NamedVerifyInputImpl =>
        from loc in CurrentPos
        from name in CommonParsers.Identifier
        from _colon in Tok(TokenKind.Colon)
        from value in ExpressionParser.Expr
        select (AstNode)new Ast.FieldAssignment(
            new[] { name },
            value,
            loc);

    // -------------------------------------------------------------------------
    // Verify expectations
    // -------------------------------------------------------------------------

    private static readonly Parser<Token, VerifyExpectation> VerifyExpectation = Rec(() =>
        OneOf(
            Try(IsPatternExpectation),
            Try(EqualityWithEmitsExpectation),
            Try(EqualityExpectation),
            Try(RejectsExpectation)
        ));

    /// <summary>is { field: value, ... }</summary>
    private static readonly Parser<Token, VerifyExpectation> IsPatternExpectation = Rec(() => IsPatternExpectationImpl);
    private static Parser<Token, VerifyExpectation> IsPatternExpectationImpl =>
        from loc in CurrentPos
        from _is in Tok(TokenKind.Is)
        from _lb in Tok(TokenKind.LBrace)
        from _nl in SkipNewlines
        from fields in CommaSepTrailing(CommonParsers.FieldAssignment)
        from _nl2 in SkipNewlines
        from _rb in Tok(TokenKind.RBrace)
        select new VerifyExpectation(null, fields, null, null, null, loc);

    /// <summary>== value</summary>
    private static readonly Parser<Token, VerifyExpectation> EqualityExpectation = Rec(() => EqualityExpectationImpl);
    private static Parser<Token, VerifyExpectation> EqualityExpectationImpl =>
        from loc in CurrentPos
        from _eq in Tok(TokenKind.EqualEqual)
        from value in ExpressionParser.Expr
        select new VerifyExpectation(value, null, null, null, null, loc);

    /// <summary>== value emits [...]</summary>
    private static readonly Parser<Token, VerifyExpectation> EqualityWithEmitsExpectation = Rec(() => EqualityWithEmitsExpectationImpl);
    private static Parser<Token, VerifyExpectation> EqualityWithEmitsExpectationImpl =>
        from loc in CurrentPos
        from _eq in Tok(TokenKind.EqualEqual)
        from value in ExpressionParser.Expr
        from _nl in SkipNewlines
        from _emits in Tok(TokenKind.Emits)
        from _lb in Tok(TokenKind.LBracket)
        from _nl2 in SkipNewlines
        from events in CommaSepTrailing(ExpressionParser.Expr)
        from _nl3 in SkipNewlines
        from _rb in Tok(TokenKind.RBracket)
        select new VerifyExpectation(value, null, null, events, null, loc);

    /// <summary>rejects ErrorType.Variant(...)</summary>
    private static readonly Parser<Token, VerifyExpectation> RejectsExpectation = Rec(() => RejectsExpectationImpl);
    private static Parser<Token, VerifyExpectation> RejectsExpectationImpl =>
        from loc in CurrentPos
        from _rejects in Tok(TokenKind.Rejects)
        from error in ExpressionParser.Expr
        select new VerifyExpectation(null, null, error, null, null, loc);

    // -------------------------------------------------------------------------
    // Function declaration
    // -------------------------------------------------------------------------

    public static readonly Parser<Token, AstNode> FunctionDecl = Rec(() => FunctionDeclImpl);
    private static Parser<Token, AstNode> FunctionDeclImpl =>
        from doc in DocComments
        from loc in CurrentPos
        from kind in FunctionKind
        from name in CommonParsers.TypeIdentifier
        from parms in ParamListOrEmpty
        from _colon in Tok(TokenKind.Colon)
        from returnType in CommonParsers.TypeRef
        from _nl in SkipNewlines
        from clauses in FunctionClause.Before(SkipNewlines).Many()
        from body in StatementParser.Block
        let clauseList = clauses.ToList()
        select (AstNode)new Ast.FunctionDecl(
            kind == "pure" ? Ast.FunctionKind.Pure : Ast.FunctionKind.Contextual,
            name,
            parms,
            returnType,
            clauseList.OfType<RejectsHolder>().FirstOrDefault()?.Type,
            clauseList.OfType<EmitsHolder>().FirstOrDefault()?.Type,
            clauseList.OfType<CapsHolder>().FirstOrDefault()?.Caps
                ?? Array.Empty<string>(),
            clauseList.OfType<VerifyBlock>().ToList(),
            body,
            doc,
            loc);

    private static readonly Parser<Token, string> FunctionKind = Rec(() =>
        TokValue(TokenKind.Pure).Or(TokValue(TokenKind.Contextual)));

    // Helper types to collect function clauses before the body
    private sealed record RejectsHolder(TypeRef Type);
    private sealed record EmitsHolder(TypeRef Type);
    private sealed record CapsHolder(IReadOnlyList<string> Caps);

    private static readonly Parser<Token, object> FunctionClause = Rec(() =>
        OneOf(
            Try(RejectsClause),
            Try(EmitsClause),
            Try(UsingClause),
            Try(VerifyBlock.Select(v => (object)v))
        ));

    private static readonly Parser<Token, object> RejectsClause = Rec(() => RejectsClauseImpl);
    private static Parser<Token, object> RejectsClauseImpl =>
        from _rejects in Tok(TokenKind.Rejects)
        from type in CommonParsers.TypeRef
        select (object)new RejectsHolder(type);

    private static readonly Parser<Token, object> EmitsClause = Rec(() => EmitsClauseImpl);
    private static Parser<Token, object> EmitsClauseImpl =>
        from _emits in Tok(TokenKind.Emits)
        from type in CommonParsers.TypeRef
        select (object)new EmitsHolder(type);

    private static readonly Parser<Token, object> UsingClause =
        UsingCapabilities.Select(caps => (object)new CapsHolder(caps));

    // -------------------------------------------------------------------------
    // Tag declaration
    // -------------------------------------------------------------------------

    public static readonly Parser<Token, AstNode> TagDecl = Rec(() => TagDeclImpl);
    private static Parser<Token, AstNode> TagDeclImpl =>
        from loc in CurrentPos
        from _tag in Tok(TokenKind.Tag)
        from name in CommonParsers.TypeIdentifier
        from tagDef in TagDefBody(loc, name)
        select tagDef;

    private static Parser<Token, AstNode> TagDefBody(SourceLocation loc, string name)
    {
        // tag Name propagates blocks [Cap1, Cap2]
        var propagatesWithBlocksForm =
            from _prop in Tok(TokenKind.Propagates)
            from _blocks in Tok(TokenKind.Blocks)
            from _lb in Tok(TokenKind.LBracket)
            from caps in CommaSep(CommonParsers.TypeIdentifier)
            from _rb in Tok(TokenKind.RBracket)
            select (AstNode)new Ast.TagDecl(name, true, caps, Array.Empty<FieldDecl>(), loc);

        // tag Name propagates (without blocks)
        var propagatesSimpleForm =
            from _prop in Tok(TokenKind.Propagates)
            select (AstNode)new Ast.TagDecl(name, true, Array.Empty<string>(), Array.Empty<FieldDecl>(), loc);

        // tag Name { Field: Type }
        var fieldsForm =
            from _lb in Tok(TokenKind.LBrace)
            from _nl in SkipNewlines
            from fields in CommonParsers.FieldDecl.SeparatedAndOptionallyTerminated(Newline)
            from _nl2 in SkipNewlines
            from _rb in Tok(TokenKind.RBrace)
            select (AstNode)new Ast.TagDecl(name, false, Array.Empty<string>(), fields.ToList(), loc);

        // tag Name (simple, no body)
        var simpleForm =
            Parser<Token>.Return((AstNode)new Ast.TagDecl(
                name, false, Array.Empty<string>(), Array.Empty<Ast.FieldDecl>(), loc));

        return Try(propagatesWithBlocksForm).Or(Try(propagatesSimpleForm)).Or(Try(fieldsForm)).Or(simpleForm);
    }

    // -------------------------------------------------------------------------
    // Projection declaration
    // -------------------------------------------------------------------------

    public static readonly Parser<Token, AstNode> ProjectionDecl = Rec(() => ProjectionDeclImpl);
    private static Parser<Token, AstNode> ProjectionDeclImpl =>
        from loc in CurrentPos
        from _proj in Tok(TokenKind.Projection)
        from name in CommonParsers.TypeIdentifier
        from _handles in Tok(TokenKind.Handles)
        from eventType in CommonParsers.TypeRef
        from _lb in Tok(TokenKind.LBrace)
        from _nl in SkipNewlines
        from initBlock in InitBlock
        from _nl2 in SkipNewlines
        from handlers in WhenHandler.SeparatedAndOptionallyTerminated(Newline)
        from _nl3 in SkipNewlines
        from _rb in Tok(TokenKind.RBrace)
        select (AstNode)new Ast.ProjectionDecl(
            name,
            eventType,
            initBlock,
            handlers.ToList(),
            loc);

    private static readonly Parser<Token, Block> InitBlock = Rec(() => InitBlockImpl);
    private static Parser<Token, Block> InitBlockImpl =>
        from loc in CurrentPos
        from _init in Tok(TokenKind.Init)
        from _lb in Tok(TokenKind.LBrace)
        from _nl in SkipNewlines
        from fields in CommonParsers.FieldAssignment.SeparatedAndOptionallyTerminated(FieldSep)
        from _nl2 in SkipNewlines
        from _rb in Tok(TokenKind.RBrace)
        select new Block(
            Array.Empty<AstNode>(),
            new ConstructExpr(
                Ast.TypeRef.Simple("_Init"),
                (IReadOnlyList<Ast.FieldAssignment>)fields.ToList(),
                loc),
            loc);

    private static readonly Parser<Token, WhenHandler> WhenHandler = Rec(() => WhenHandlerImpl);
    private static Parser<Token, WhenHandler> WhenHandlerImpl =>
        from loc in CurrentPos
        from _when in Tok(TokenKind.When)
        from variant in CommonParsers.TypeIdentifier
        from _lp in Tok(TokenKind.LParen)
        from binding in CommonParsers.Identifier
        from _rp in Tok(TokenKind.RParen)
        from body in StatementParser.Block
        select new WhenHandler(variant, binding, body, loc);

    // -------------------------------------------------------------------------
    // Top-level declaration (any)
    // -------------------------------------------------------------------------

    public static readonly Parser<Token, AstNode> Declaration = Rec(() =>
        OneOf(
            Try(TypeAliasDecl),
            Try(TraitDecl),
            Try(UnionDecl),
            Try(ErrorDecl),
            Try(ShapeDecl),
            Try(FunctionDecl),
            Try(TagDecl),
            Try(ProjectionDecl)
        ));
}
