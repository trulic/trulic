using System.Linq;
using Superpower;
using Trulic.Compiler.Ast;
using static Trulic.Compiler.Syntax.Parsers.CommonParsers;

#pragma warning disable CS8602, CS8603, CS8604

namespace Trulic.Compiler.Syntax.Parsers;

/// <summary>
/// Parses all Trulic top-level and nested declarations: module, import, type alias,
/// shape, union, trait, error, functions, tags, projections, verify blocks, etc.
/// </summary>
public static class DeclarationParsers
{
    // -------------------------------------------------------------------------
    // Module declaration: [extern] module Dotted.Name
    // -------------------------------------------------------------------------

    public record ModuleHeaderInfo(string Name, bool IsExtern, IReadOnlyList<string> ImplPaths);

    public static readonly TokenListParser<TokenKind, ModuleHeaderInfo> ModuleHeader =
        Parse.Ref(() => ModuleHeaderImpl);
    private static TokenListParser<TokenKind, ModuleHeaderInfo> ModuleHeaderImpl =>
        from externKw in Tok(TokenKind.Extern).Optional()
        from _mod in Tok(TokenKind.Module)
        from name in QualifiedNameString
        from impl in ImplClause.Optional()
        select new ModuleHeaderInfo(
            name,
            externKw.HasValue,
            impl.HasValue ? impl.Value : Array.Empty<string>());

    /// <summary>
    /// Binds an <c>extern module</c> to its host C# implementation file(s):
    /// <c>impl "Security.impl.cs"</c> or <c>impl "a.cs", "b.cs"</c>. Paths are
    /// resolved relative to the declaring <c>.trulic</c> file (ADR-0005).
    /// </summary>
    private static readonly TokenListParser<TokenKind, IReadOnlyList<string>> ImplClause = Parse.Ref(() => ImplClauseImpl);
    private static TokenListParser<TokenKind, IReadOnlyList<string>> ImplClauseImpl =>
        from _impl in Tok(TokenKind.ImplKeyword)
        from paths in TokValue(TokenKind.StringLiteral).AtLeastOnceDelimitedBy(Tok(TokenKind.Comma))
        select (IReadOnlyList<string>)paths.ToList();

    // -------------------------------------------------------------------------
    // Namespace clause: namespace Dotted.Prefix  (#306, ADR-0006)
    // -------------------------------------------------------------------------

    /// <summary>
    /// The optional emit-namespace prefix line that follows the module header.
    /// The dotted name is a prefix prepended to the module name when emitting
    /// C# — never a replacement for it.
    /// </summary>
    public static readonly TokenListParser<TokenKind, string> NamespaceClause = Parse.Ref(() => NamespaceClauseImpl);
    private static TokenListParser<TokenKind, string> NamespaceClauseImpl =>
        from _ns in Tok(TokenKind.Namespace)
        from prefix in QualifiedNameString
        select prefix;

    // -------------------------------------------------------------------------
    // Import declaration
    // -------------------------------------------------------------------------

    public static readonly TokenListParser<TokenKind, ImportDecl> ImportDecl = Parse.Ref(() => ImportDeclImpl);
    private static TokenListParser<TokenKind, ImportDecl> ImportDeclImpl =>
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

    private static readonly TokenListParser<TokenKind, string> AliasClause = Parse.Ref(() => AliasClauseImpl);
    private static TokenListParser<TokenKind, string> AliasClauseImpl =>
        from _as in Tok(TokenKind.As)
        from alias in CommonParsers.TypeIdentifier
        select alias;

    private static readonly TokenListParser<TokenKind, IReadOnlyList<string>> ImportTypeList = Parse.Ref(() => ImportTypeListImpl);
    private static TokenListParser<TokenKind, IReadOnlyList<string>> ImportTypeListImpl =>
        from _lb in Tok(TokenKind.LBrace)
        from _nl in SkipNewlines
        from first in CommonParsers.TypeIdentifier
        from rest in Tok(TokenKind.Comma).Between(SkipNewlines, SkipNewlines).Try()
            .IgnoreThen(CommonParsers.TypeIdentifier).Many()
        from _nl2 in SkipNewlines
        from _rb in Tok(TokenKind.RBrace)
        select (IReadOnlyList<string>)new[] { first }.Concat(rest).ToList();

    // -------------------------------------------------------------------------
    // Rationale block
    // -------------------------------------------------------------------------

    public static readonly TokenListParser<TokenKind, RationaleBlock> RationaleBlock = Parse.Ref(() => RationaleBlockImpl);
    private static TokenListParser<TokenKind, RationaleBlock> RationaleBlockImpl =>
        from loc in CurrentPos
        from _rat in Tok(TokenKind.Rationale)
        from _lb in Tok(TokenKind.LBrace)
        from content in TokValue(TokenKind.RationaleText)
        from _rb in Tok(TokenKind.RBrace)
        select new RationaleBlock(NormalizeRationale(content), loc);

    /// <summary>
    /// Normalizes a raw rationale body captured verbatim by the lexer:
    /// converts CRLF to LF, computes the common leading-whitespace prefix of
    /// non-blank lines, strips that prefix (so indented source like
    /// <c>rationale {\n  Shared aliases used ...\n}</c> renders as
    /// <c>Shared aliases used ...</c>), and trims outer whitespace.
    /// Internal punctuation, hyphens, and multi-line structure round-trip
    /// exactly (trulic/trulic#172).
    /// </summary>
    private static string NormalizeRationale(string text)
    {
        // Normalize line endings to LF before splitting. Handle CRLF first
        // so a Windows-style manifest doesn't leave empty lines behind, then
        // convert any remaining lone CR (old-Mac-style, or partial text from
        // tools that only emit `\r` as a line break). The lexer already
        // treats lone `\r` as a newline in other contexts, so the rationale
        // text preserved by the lexer should be normalized the same way.
        var lines = text.Replace("\r\n", "\n").Replace("\r", "\n").Split('\n');

        // Find the common leading-whitespace prefix across non-blank lines.
        int? commonIndent = null;
        foreach (var line in lines)
        {
            if (string.IsNullOrWhiteSpace(line)) continue;
            int indent = 0;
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
    // Type alias: type Name: Base check condition rejects Error
    // -------------------------------------------------------------------------

    public static readonly TokenListParser<TokenKind, AstNode> TypeAliasDecl = Parse.Ref(() => TypeAliasDeclImpl);
    private static TokenListParser<TokenKind, AstNode> TypeAliasDeclImpl =>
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

    public static readonly TokenListParser<TokenKind, CheckClause> CheckClause = Parse.Ref(() => CheckClauseImpl);
    private static TokenListParser<TokenKind, CheckClause> CheckClauseImpl =>
        from loc in CurrentPos
        from _check in Tok(TokenKind.Check)
        from condition in ExpressionParser.Expr
        from _nl1 in SkipNewlines
        from _rejects in Tok(TokenKind.Rejects)
        from error in ExpressionParser.Expr
        from _nl in SkipNewlines
        from because in BecauseClause.Optional()
        select new CheckClause(
            condition,
            error,
            because.HasValue ? because.Value : null,
            loc);

    private static readonly TokenListParser<TokenKind, string> BecauseClause = Parse.Ref(() => BecauseClauseImpl);
    private static TokenListParser<TokenKind, string> BecauseClauseImpl =>
        from _because in Tok(TokenKind.Because)
        from reason in TokValue(TokenKind.StringLiteral)
        select reason;

    // -------------------------------------------------------------------------
    // Trait declaration
    // -------------------------------------------------------------------------

    public static readonly TokenListParser<TokenKind, AstNode> TraitDecl = Parse.Ref(() => TraitDeclImpl);
    private static TokenListParser<TokenKind, AstNode> TraitDeclImpl =>
        from doc in DocComments
        from loc in CurrentPos
        from _trait in Tok(TokenKind.Trait)
        from name in CommonParsers.TypeIdentifier
        from _lb in Tok(TokenKind.LBrace)
        from _nl in SkipNewlines
        from fields in CommonParsers.FieldDecl.SeparatedAndOptionallyTerminated(MemberSep)
        from _nl2 in SkipNewlines
        from _rb in Tok(TokenKind.RBrace)
        select (AstNode)new Ast.TraitDecl(name, fields.ToList(), doc, loc);

    // -------------------------------------------------------------------------
    // Union declaration
    // -------------------------------------------------------------------------

    public static readonly TokenListParser<TokenKind, AstNode> UnionDecl = Parse.Ref(() => UnionDeclImpl);
    private static TokenListParser<TokenKind, AstNode> UnionDeclImpl =>
        from doc in DocComments
        from loc in CurrentPos
        from _union in Tok(TokenKind.Union)
        from name in CommonParsers.TypeIdentifier
        from typeParams in TypeParamList.Optional()
        from _lb in Tok(TokenKind.LBrace)
        // SkipNewlines (not SkipNonCode): preserve leading DocComment tokens so the
        // first variant's doc comment is attached, not swallowed as whitespace.
        from _nl in SkipNewlines
        from firstVariant in DocSkipVariant
        from moreVariants in MemberSep.IgnoreThen(DocSkipVariant).Try().Many()
        from _sep in MemberSep.Try().Optional()
        from _nl2 in SkipNonCode
        from _rb in Tok(TokenKind.RBrace)
        select (AstNode)new Ast.UnionDecl(
            name,
            typeParams.HasValue ? typeParams.Value : Array.Empty<string>(),
            new[] { firstVariant }.Concat(moreVariants).ToList(),
            doc,
            loc);

    /// <summary>Union variant preceded by optional doc comments.</summary>
    private static readonly TokenListParser<TokenKind, UnionVariant> DocSkipVariant = Parse.Ref(() =>
        from doc in DocComments
        from loc in CurrentPos
        from name in CommonParsers.TypeIdentifier
        from fields in VariantFields.Optional()
        select new UnionVariant(
            name,
            fields.HasValue ? fields.Value : Array.Empty<FieldDecl>(),
            doc,
            loc));

    private static readonly TokenListParser<TokenKind, IReadOnlyList<FieldDecl>> VariantFields = Parse.Ref(() => VariantFieldsImpl);
    private static TokenListParser<TokenKind, IReadOnlyList<FieldDecl>> VariantFieldsImpl =>
        from _lp in Tok(TokenKind.LParen)
        from fields in CommaSep(VariantField)
        from _rp in Tok(TokenKind.RParen)
        select fields;

    private static readonly TokenListParser<TokenKind, FieldDecl> VariantField = Parse.Ref(() => VariantFieldImpl);
    private static TokenListParser<TokenKind, FieldDecl> VariantFieldImpl =>
        from loc in CurrentPos
        from name in CommonParsers.TypeIdentifier
        from _colon in Tok(TokenKind.Colon)
        from type in CommonParsers.TypeRef
        select new FieldDecl(name, type, Array.Empty<TagApplication>(), null, null, loc);

    // -------------------------------------------------------------------------
    // Error declaration (same structure as union)
    // -------------------------------------------------------------------------

    public static readonly TokenListParser<TokenKind, AstNode> ErrorDecl = Parse.Ref(() => ErrorDeclImpl);
    private static TokenListParser<TokenKind, AstNode> ErrorDeclImpl =>
        from doc in DocComments
        from loc in CurrentPos
        from _error in Tok(TokenKind.Error)
        from name in CommonParsers.TypeIdentifier
        from _lb in Tok(TokenKind.LBrace)
        // SkipNewlines (not SkipNonCode): preserve leading DocComment tokens so the
        // first variant's doc comment is attached, not swallowed as whitespace.
        from _nl in SkipNewlines
        from firstVariant in DocSkipVariant
        from moreVariants in MemberSep.IgnoreThen(DocSkipVariant).Try().Many()
        from _sep in MemberSep.Try().Optional()
        from _nl2 in SkipNonCode
        from _rb in Tok(TokenKind.RBrace)
        select (AstNode)new Ast.ErrorDecl(name, new[] { firstVariant }.Concat(moreVariants).ToList(), doc, loc);

    // -------------------------------------------------------------------------
    // Type parameters: <T, E>
    // -------------------------------------------------------------------------

    private static readonly TokenListParser<TokenKind, IReadOnlyList<string>> TypeParamList =
        from _lt in Tok(TokenKind.LessThan)
        from names in CommaSep(CommonParsers.TypeIdentifier)
        from _gt in Tok(TokenKind.GreaterThan)
        select names;

    // -------------------------------------------------------------------------
    // Shape declaration
    // -------------------------------------------------------------------------

    public static readonly TokenListParser<TokenKind, AstNode> ShapeDecl = Parse.Ref(() => ShapeDeclImpl);
    private static TokenListParser<TokenKind, AstNode> ShapeDeclImpl =>
        from doc in DocComments
        from tags in CommonParsers.TagApplication.Before(SkipNewlines).Many()
        from loc in CurrentPos
        from _shape in Tok(TokenKind.Shape)
        from name in CommonParsers.TypeIdentifier
        from typeParams in TypeParamList.Optional()
        from traits in TraitImplList.Optional()
        from _lb in Tok(TokenKind.LBrace)
        from _nl in SkipNewlines
        from members in ShapeMember.SeparatedAndOptionallyTerminated(MemberSep)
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
            memberList.OfType<Ast.ImplementBlock>().ToList(),
            doc,
            loc);

    // -------------------------------------------------------------------------
    // Identity clause: (Field1, Field2, ...)
    // -------------------------------------------------------------------------

    private static readonly TokenListParser<TokenKind, IReadOnlyList<string>> IdentityClause = Parse.Ref(() => IdentityClauseImpl);
    private static TokenListParser<TokenKind, IReadOnlyList<string>> IdentityClauseImpl =>
        from _lp in Tok(TokenKind.LParen)
        from fields in CommonParsers.TypeIdentifier.AtLeastOnceDelimitedBy(Tok(TokenKind.Comma))
        from _rp in Tok(TokenKind.RParen)
        select (IReadOnlyList<string>)fields.ToList();

    // -------------------------------------------------------------------------
    // Entity declaration
    // -------------------------------------------------------------------------

    public static readonly TokenListParser<TokenKind, AstNode> EntityDecl = Parse.Ref(() => EntityDeclImpl);
    private static TokenListParser<TokenKind, AstNode> EntityDeclImpl =>
        from doc in DocComments
        from tags in CommonParsers.TagApplication.Before(SkipNewlines).Many()
        from loc in CurrentPos
        from _entity in Tok(TokenKind.Entity)
        from name in CommonParsers.TypeIdentifier
        from typeParams in TypeParamList.Optional()
        from identity in IdentityClause.Optional()
        from traits in TraitImplList.Optional()
        from _lb in Tok(TokenKind.LBrace)
        from _nl in SkipNewlines
        from members in ShapeMember.SeparatedAndOptionallyTerminated(MemberSep)
        from _nl2 in SkipNewlines
        from _rb in Tok(TokenKind.RBrace)
        let memberList = members.ToList()
        select (AstNode)new Ast.EntityDecl(
            name,
            typeParams.HasValue ? typeParams.Value : Array.Empty<string>(),
            traits.HasValue ? traits.Value : Array.Empty<TypeRef>(),
            memberList.OfType<FieldDecl>().ToList(),
            memberList.OfType<CheckClause>().ToList(),
            memberList.OfType<TransitionsBlock>().FirstOrDefault(),
            memberList.OfType<ExampleBlock>().ToList(),
            tags.ToList(),
            memberList.OfType<Ast.ImplementBlock>().ToList(),
            identity.HasValue ? identity.Value : null,
            doc,
            loc);

    private static readonly TokenListParser<TokenKind, IReadOnlyList<TypeRef>> TraitImplList = Parse.Ref(() => TraitImplListImpl);
    private static TokenListParser<TokenKind, IReadOnlyList<TypeRef>> TraitImplListImpl =>
        from _colon in Tok(TokenKind.Colon)
        from types in CommonParsers.TypeRef.AtLeastOnceDelimitedBy(Tok(TokenKind.Comma))
        select (IReadOnlyList<TypeRef>)types.ToList();

    /// <summary>
    /// A shape member is either an implement block, field, check, transitions block, or example block.
    /// </summary>
    private static readonly TokenListParser<TokenKind, AstNode> ShapeMember = Parse.Ref(() =>
        TransitionsBlock.Select(t => (AstNode)t).Try()
            .Or(ExampleBlock.Select(e => (AstNode)e).Try())
            .Or(ImplementBlockParser.Select(i => (AstNode)i).Try())
            .Or(CheckClause.Select(c => (AstNode)c).Try())
            .Or(CommonParsers.FieldDecl.Select(f => (AstNode)f)));

    // -------------------------------------------------------------------------
    // Implement block: implement TraitName { field = source }
    // -------------------------------------------------------------------------

    private static readonly TokenListParser<TokenKind, Ast.ImplementBlock> ImplementBlockParser = Parse.Ref(() => ImplementBlockParserImpl);
    private static TokenListParser<TokenKind, Ast.ImplementBlock> ImplementBlockParserImpl =>
        from loc in CurrentPos
        from _impl in Tok(TokenKind.Implement)
        from traitName in CommonParsers.TypeIdentifier
        from _lb in Tok(TokenKind.LBrace)
        from _nl in SkipNewlines
        from firstMapping in FieldAliasMapping
        from moreMappings in MemberSep.IgnoreThen(FieldAliasMapping).Try().Many()
        let mappings = new[] { firstMapping }.Concat(moreMappings).ToArray()
        from _nl2 in SkipNewlines
        from _rb in Tok(TokenKind.RBrace)
        select new Ast.ImplementBlock(traitName, mappings.ToList(), loc);

    private static readonly TokenListParser<TokenKind, Ast.FieldAliasMapping> FieldAliasMapping = Parse.Ref(() => FieldAliasMappingImpl);
    private static TokenListParser<TokenKind, Ast.FieldAliasMapping> FieldAliasMappingImpl =>
        from loc in CurrentPos
        from traitField in CommonParsers.TypeIdentifier
        from _eq in Tok(TokenKind.Equals)
        from sourcePath in CommonParsers.AnyName.AtLeastOnceDelimitedBy(Tok(TokenKind.Dot))
        select new Ast.FieldAliasMapping(traitField, sourcePath.ToList(), loc);

    // -------------------------------------------------------------------------
    // Transitions block
    // -------------------------------------------------------------------------

    public static readonly TokenListParser<TokenKind, TransitionsBlock> TransitionsBlock = Parse.Ref(() => TransitionsBlockImpl);

    // Helper to hold a TransitionEntry, a list of ForbiddenTransitionEntries,
    // or a verify block. Both flat `forbidden A => B` and block
    // `forbidden { A => B \n C => D }` map to the list field.
    private sealed record TransitionsBlockMember(
        TransitionEntry? Entry,
        IReadOnlyList<Ast.ForbiddenTransitionEntry>? ForbiddenEntries,
        VerifyBlock? Verify);

    private static readonly TokenListParser<TokenKind, string> BecauseReason =
        from _kw in Tok(TokenKind.Because)
        from reason in TokValue(TokenKind.StringLiteral)
        select reason;

    // A single `sources => target [because "..."]` entry used inside the block form
    private static readonly TokenListParser<TokenKind, Ast.ForbiddenTransitionEntry> ForbiddenEntry =
        Parse.Ref(() => ForbiddenEntryImpl);
    private static TokenListParser<TokenKind, Ast.ForbiddenTransitionEntry> ForbiddenEntryImpl =>
        from loc in CurrentPos
        from entry in ForbiddenEntryAt(loc)
        select entry;

    private static TokenListParser<TokenKind, Ast.ForbiddenTransitionEntry> ForbiddenEntryAt(SourceLocation loc) =>
        from sources in TransitionSources
        from _arrow in Tok(TokenKind.Arrow)
        from target in CommonParsers.TypeIdentifier
        from because in BecauseReason.Try().Optional()
        select new Ast.ForbiddenTransitionEntry(sources, target, because.HasValue ? because.Value : null, loc);

    // Block form: `forbidden { A => B because "..." \n C => D }` — groups multiple forbidden entries
    private static readonly TokenListParser<TokenKind, TransitionsBlockMember> ForbiddenBlockMember =
        Parse.Ref(() => ForbiddenBlockMemberImpl);
    private static TokenListParser<TokenKind, TransitionsBlockMember> ForbiddenBlockMemberImpl =>
        from _kw in Tok(TokenKind.Forbidden)
        from _lb in Tok(TokenKind.LBrace)
        from _nl in SkipNewlines
        from first in ForbiddenEntry
        from more in MemberSep.IgnoreThen(ForbiddenEntry).Try().Many()
        from _trailingSep in MemberSep.Try().Optional()
        from _nl2 in SkipNewlines
        from _rb in Tok(TokenKind.RBrace)
        select new TransitionsBlockMember(null, [first, .. more], null);

    // Flat form: `forbidden A => B [because "..."]`
    private static readonly TokenListParser<TokenKind, TransitionsBlockMember> ForbiddenFlatMember =
        Parse.Ref(() => ForbiddenFlatMemberImpl);
    private static TokenListParser<TokenKind, TransitionsBlockMember> ForbiddenFlatMemberImpl =>
        from loc in CurrentPos
        from _kw in Tok(TokenKind.Forbidden)
        from entry in ForbiddenEntryAt(loc)
        select new TransitionsBlockMember(null, new[] { entry }, null);

    private static readonly TokenListParser<TokenKind, TransitionsBlockMember> EntryMember =
        Parse.Ref(() => TransitionEntry.Select(e => new TransitionsBlockMember(e, null, null)));

    // A transition verify case: `TransitionName(self, args...) <expectation>`.
    // The leading call names the transition; its first argument is the
    // starting shape value. A dedicated call parser (rather than a general
    // expression) stops cleanly at the closing paren, so the trailing
    // `== ...` / `is ...` / `rejects ...` is parsed as the expectation
    // instead of being swallowed as a binary operator.
    private static readonly TokenListParser<TokenKind, AstNode> TransitionVerifyCall = Parse.Ref(() =>
        from loc in CurrentPos
        from name in CommonParsers.TypeIdentifier
        from _lp in Tok(TokenKind.LParen)
        from args in CommaSep(VerifyInput)
        from _rp in Tok(TokenKind.RParen)
        select (AstNode)new Ast.CallExpr(new Ast.IdentifierExpr(name, loc), args, loc));

    /// <summary>
    /// The expectation forms a transition verify case may use: equality
    /// (<c>==</c>), pattern (<c>is { ... }</c>), and rejection
    /// (<c>rejects ...</c>). The wider <see cref="VerifyExpectation"/> set
    /// also includes <c>emits [...]</c> and <c>is &lt;value&gt; tagged [...]</c>,
    /// which the transition test emitter has no way to discharge — accepting
    /// them at the parser would yield <c>[Fact]</c>s with no assertions and
    /// silently passing tests, so reject them at the parse layer.
    /// </summary>
    private static readonly TokenListParser<TokenKind, VerifyExpectation> TransitionVerifyExpectation = Parse.Ref(() =>
        IsPatternExpectation.Try()
            .Or(EqualityExpectation.Try())
            .Or(RejectsExpectation.Try()));

    private static readonly TokenListParser<TokenKind, VerifyAssertion> TransitionVerifyAssertion = Parse.Ref(() =>
        from loc in CurrentPos
        from call in TransitionVerifyCall
        from _nl in SkipNewlines
        from expectation in TransitionVerifyExpectation
        select new VerifyAssertion(new[] { call }, expectation, loc));

    private static readonly TokenListParser<TokenKind, VerifyBlock> TransitionVerifyBlock = Parse.Ref(() =>
        from loc in CurrentPos
        from _verify in Tok(TokenKind.Verify)
        from name in TokValue(TokenKind.StringLiteral)
        from _lb in Tok(TokenKind.LBrace)
        from _nl in SkipNewlines
        from assertions in TransitionVerifyAssertion.SeparatedAndOptionallyTerminated(Newline)
        from _nl2 in SkipNewlines
        from _rb in Tok(TokenKind.RBrace)
        select new VerifyBlock(name, assertions.ToList(), Array.Empty<string>(), loc));

    private static readonly TokenListParser<TokenKind, TransitionsBlockMember> VerifyTransitionMember =
        Parse.Ref(() => TransitionVerifyBlock.Select(v => new TransitionsBlockMember(null, null, v)));

    private static readonly TokenListParser<TokenKind, TransitionsBlockMember> TransitionsMember =
        Parse.Ref(() => ForbiddenBlockMember.Try()
            .Or(ForbiddenFlatMember.Try())
            .Or(VerifyTransitionMember.Try())
            .Or(EntryMember));

    private static TokenListParser<TokenKind, TransitionsBlock> TransitionsBlockImpl =>
        from loc in CurrentPos
        from _trans in Tok(TokenKind.Transitions)
        from _on in Tok(TokenKind.On)
        from fieldName in CommonParsers.TypeIdentifier
        from _lb in Tok(TokenKind.LBrace)
        from _nl in SkipNewlines
        from caps in UsingCapabilities.Before(SkipNewlines).Try().Optional()
        from members in TransitionsMember.SeparatedAndOptionallyTerminated(MemberSep)
        from _nl2 in SkipNewlines
        from _rb in Tok(TokenKind.RBrace)
        let memberList = members.ToList()
        select new TransitionsBlock(
            fieldName,
            caps.HasValue ? caps.Value : Array.Empty<string>(),
            memberList.Where(m => m.Entry is not null).Select(m => m.Entry!).ToList(),
            memberList.Where(m => m.ForbiddenEntries is not null).SelectMany(m => m.ForbiddenEntries!).ToList(),
            memberList.Where(m => m.Verify is not null).Select(m => m.Verify!).ToList(),
            loc);

    private static readonly TokenListParser<TokenKind, TransitionEntry> TransitionEntry = Parse.Ref(() => TransitionEntryImpl);
    private static TokenListParser<TokenKind, TransitionEntry> TransitionEntryImpl =>
        from loc in CurrentPos
        from name in CommonParsers.TypeIdentifier
        from parms in ParamListOrEmpty
        from _lb in Tok(TokenKind.LBrace)
        from _nl in SkipNewlines
        from arrows in TransitionArrow.SeparatedAndOptionallyTerminated(MemberSep)
        from _nl2 in SkipNewlines
        from _rb in Tok(TokenKind.RBrace)
        select new TransitionEntry(name, parms, arrows.ToList(), loc);

    private static readonly TokenListParser<TokenKind, TransitionArrow> TransitionArrow = Parse.Ref(() => TransitionArrowImpl);
    private static TokenListParser<TokenKind, TransitionArrow> TransitionArrowImpl =>
        from loc in CurrentPos
        from sources in TransitionSources
        from _arrow in Tok(TokenKind.Arrow)
        from target in ExpressionParser.Expr
        from _nl in SkipNewlines
        from checks in CheckClause.Before(SkipNewlines).Try().Many()
        from withUpdates in WithUpdatesClause.Try().Optional()
        from fulfills in TransitionFulfillsClause.Try().Optional()
        select new TransitionArrow(
            sources,
            target,
            checks.ToList(),
            withUpdates.HasValue ? withUpdates.Value : Array.Empty<Ast.FieldAssignment>(),
            fulfills.HasValue ? fulfills.Value : Array.Empty<string>(),
            loc);

    private static readonly TokenListParser<TokenKind, IReadOnlyList<string>> TransitionFulfillsClause = Parse.Ref(() =>
        from _nl in SkipNewlines
        from _kw in Tok(TokenKind.Fulfills)
        from _lp in Tok(TokenKind.LParen)
        from refs in FulfillsArgList
        from _rp in Tok(TokenKind.RParen)
        select refs);

    /// <summary>
    /// Source variants: either a single TypeIdentifier or [V1, V2, V3].
    /// </summary>
    private static readonly TokenListParser<TokenKind, IReadOnlyList<string>> TransitionSources = Parse.Ref(() =>
        BracketedSources.Try().Or(SingleSource));

    private static readonly TokenListParser<TokenKind, IReadOnlyList<string>> SingleSource =
        CommonParsers.TypeIdentifier
            .Select(name => (IReadOnlyList<string>)new[] { name });

    private static readonly TokenListParser<TokenKind, IReadOnlyList<string>> BracketedSources = Parse.Ref(() => BracketedSourcesImpl);
    private static TokenListParser<TokenKind, IReadOnlyList<string>> BracketedSourcesImpl =>
        from _lb in Tok(TokenKind.LBracket)
        from names in CommaSep(CommonParsers.TypeIdentifier)
        from _rb in Tok(TokenKind.RBracket)
        select names;

    private static readonly TokenListParser<TokenKind, IReadOnlyList<Ast.FieldAssignment>> WithUpdatesClause = Parse.Ref(() => WithUpdatesClauseImpl);
    private static TokenListParser<TokenKind, IReadOnlyList<Ast.FieldAssignment>> WithUpdatesClauseImpl =>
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

    public static readonly TokenListParser<TokenKind, ExampleBlock> ExampleBlock = Parse.Ref(() => ExampleBlockImpl);
    private static TokenListParser<TokenKind, ExampleBlock> ExampleBlockImpl =>
        from loc in CurrentPos
        from _example in Tok(TokenKind.Example)
        from name in CommonParsers.TypeIdentifier
        from _lb in Tok(TokenKind.LBrace)
        from _nl in SkipNewlines
        from fields in CommonParsers.FieldAssignment.SeparatedAndOptionallyTerminated(MemberSep)
        from _nl2 in SkipNewlines
        from _rb in Tok(TokenKind.RBrace)
        select new ExampleBlock(name, fields.ToList(), null, loc);

    /// <summary>
    /// Member separator: comma (with optional surrounding newlines) or plain newline.
    /// Allows both C#/TS-style comma-separated and newline-separated members.
    /// Uses shared MemberSep from CommonParsers.
    /// </summary>
    private static readonly TokenListParser<TokenKind, Unit> MemberSep = CommonParsers.MemberSep;

    // -------------------------------------------------------------------------
    // Verify block
    // -------------------------------------------------------------------------

    public static readonly TokenListParser<TokenKind, VerifyBlock> VerifyBlock = Parse.Ref(() => VerifyBlockImpl);
    private static TokenListParser<TokenKind, VerifyBlock> VerifyBlockImpl =>
        from loc in CurrentPos
        from _verify in Tok(TokenKind.Verify)
        from name in TokValue(TokenKind.StringLiteral)
        from _lb in Tok(TokenKind.LBrace)
        from _nl in SkipNewlines
        from assertions in VerifyAssertion.SeparatedAndOptionallyTerminated(Newline)
        from _nl2 in SkipNewlines
        from _rb in Tok(TokenKind.RBrace)
        select new VerifyBlock(name, assertions.ToList(), Array.Empty<string>(), loc);

    private static readonly TokenListParser<TokenKind, VerifyAssertion> VerifyAssertion = Parse.Ref(() => VerifyAssertionImpl);
    private static TokenListParser<TokenKind, VerifyAssertion> VerifyAssertionImpl =>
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
    private static readonly TokenListParser<TokenKind, AstNode> VerifyInput = Parse.Ref(() =>
        NamedVerifyInput.Try().Or(ExpressionParser.Expr));

    private static readonly TokenListParser<TokenKind, AstNode> NamedVerifyInput = Parse.Ref(() => NamedVerifyInputImpl);
    private static TokenListParser<TokenKind, AstNode> NamedVerifyInputImpl =>
        from loc in CurrentPos
        from name in CommonParsers.AnyName
        from _colon in Tok(TokenKind.Colon)
        from value in ExpressionParser.Expr
        select (AstNode)new Ast.FieldAssignment(
            new[] { name },
            value,
            loc);

    // -------------------------------------------------------------------------
    // Verify expectations
    // -------------------------------------------------------------------------

    private static readonly TokenListParser<TokenKind, VerifyExpectation> VerifyExpectation = Parse.Ref(() =>
        IsValueTaggedExpectation.Try()
            .Or(IsPatternExpectation.Try())
            .Or(EqualityWithEmitsExpectation.Try())
            .Or(EqualityExpectation.Try())
            .Or(ComparisonExpectation.Try())
            .Or(RejectsExpectation.Try()));

    /// <summary>
    /// Comparison expectations for proof / conjecture rows: <c>&lt;= expr</c>,
    /// <c>&gt;= expr</c>, <c>&lt; expr</c>, <c>&gt; expr</c>, <c>!= expr</c>.
    /// Parser accepts them anywhere an expectation is expected; semantic
    /// analysis is responsible for refusing them inside <c>verify</c> bodies
    /// (verify rows must be exact equality / pattern / rejects / emits).
    /// </summary>
    private static readonly TokenListParser<TokenKind, VerifyExpectation> ComparisonExpectation = Parse.Ref(() => ComparisonExpectationImpl);
    private static TokenListParser<TokenKind, VerifyExpectation> ComparisonExpectationImpl =>
        from loc in CurrentPos
        from opTok in TokOneOf(TokenKind.LessEqual, TokenKind.GreaterEqual, TokenKind.LessThan, TokenKind.GreaterThan, TokenKind.NotEqual)
        from value in ExpressionParser.Expr
        select new VerifyExpectation(value, null, null, null, null, loc)
        {
            ComparisonOp = TokenOpToString(opTok),
        };

    private static string TokenOpToString(TokenKind k) => k switch
    {
        TokenKind.LessEqual => "<=",
        TokenKind.GreaterEqual => ">=",
        TokenKind.LessThan => "<",
        TokenKind.GreaterThan => ">",
        TokenKind.NotEqual => "!=",
        _ => "==",
    };

    private static TokenListParser<TokenKind, TokenKind> TokOneOf(params TokenKind[] kinds) =>
        kinds.Aggregate((TokenListParser<TokenKind, TokenKind>?)null, (acc, k) =>
            acc is null
                ? Tok(k).Value(k)
                : acc.Or(Tok(k).Value(k))) ?? throw new InvalidOperationException("no kinds");

    /// <summary>is value tagged [@Tag1, @Tag2]</summary>
    private static readonly TokenListParser<TokenKind, VerifyExpectation> IsValueTaggedExpectation = Parse.Ref(() => IsValueTaggedExpectationImpl);
    private static TokenListParser<TokenKind, VerifyExpectation> IsValueTaggedExpectationImpl =>
        from loc in CurrentPos
        from _is in Tok(TokenKind.Is)
        from value in ExpressionParser.Expr
        from _tagged in Tok(TokenKind.Tagged)
        from _lb in Tok(TokenKind.LBracket)
        from _nl in SkipNewlines
        from tags in CommaSep(CommonParsers.TagApplication)
        from _nl2 in SkipNewlines
        from _rb in Tok(TokenKind.RBracket)
        select new VerifyExpectation(value, null, null, null, tags, loc);

    /// <summary>is { field: value, ... }</summary>
    private static readonly TokenListParser<TokenKind, VerifyExpectation> IsPatternExpectation = Parse.Ref(() => IsPatternExpectationImpl);
    private static TokenListParser<TokenKind, VerifyExpectation> IsPatternExpectationImpl =>
        from loc in CurrentPos
        from _is in Tok(TokenKind.Is)
        from _lb in Tok(TokenKind.LBrace)
        from _nl in SkipNewlines
        from fields in CommaSepTrailing(CommonParsers.FieldAssignment)
        from _nl2 in SkipNewlines
        from _rb in Tok(TokenKind.RBrace)
        select new VerifyExpectation(null, fields, null, null, null, loc);

    /// <summary>== value</summary>
    private static readonly TokenListParser<TokenKind, VerifyExpectation> EqualityExpectation = Parse.Ref(() => EqualityExpectationImpl);
    private static TokenListParser<TokenKind, VerifyExpectation> EqualityExpectationImpl =>
        from loc in CurrentPos
        from _eq in Tok(TokenKind.EqualEqual)
        from value in ExpressionParser.Expr
        select new VerifyExpectation(value, null, null, null, null, loc);

    /// <summary>== value emits [...]</summary>
    private static readonly TokenListParser<TokenKind, VerifyExpectation> EqualityWithEmitsExpectation = Parse.Ref(() => EqualityWithEmitsExpectationImpl);
    private static TokenListParser<TokenKind, VerifyExpectation> EqualityWithEmitsExpectationImpl =>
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
    private static readonly TokenListParser<TokenKind, VerifyExpectation> RejectsExpectation = Parse.Ref(() => RejectsExpectationImpl);
    private static TokenListParser<TokenKind, VerifyExpectation> RejectsExpectationImpl =>
        from loc in CurrentPos
        from _rejects in Tok(TokenKind.Rejects)
        from error in ExpressionParser.Expr
        select new VerifyExpectation(null, null, error, null, null, loc);

    // -------------------------------------------------------------------------
    // Proof / Conjecture blocks (#200)
    // -------------------------------------------------------------------------

    private static readonly TokenListParser<TokenKind, ForallBinding> ForallBinding = Parse.Ref(() =>
        from loc in CurrentPos
        from name in CommonParsers.AnyName
        from typeMaybe in (
            from _colon in Tok(TokenKind.Colon)
            from t in CommonParsers.TypeRef
            select t).Optional()
        select new ForallBinding(name, typeMaybe.HasValue ? typeMaybe.Value : null, loc));

    private static readonly TokenListParser<TokenKind, IReadOnlyList<ForallBinding>> ForallBindings = Parse.Ref(() =>
        from _forall in Tok(TokenKind.Forall)
        from _lp in Tok(TokenKind.LParen)
        from bindings in CommaSep(ForallBinding)
        from _rp in Tok(TokenKind.RParen)
        select (IReadOnlyList<ForallBinding>)bindings.ToList());

    private static readonly TokenListParser<TokenKind, AstNode?> OptionalWhere = Parse.Ref(() =>
        (from _where in Tok(TokenKind.Where)
         from condition in ExpressionParser.Expr
         select condition).Optional().Select(o => o.HasValue ? (AstNode?)o.Value : null));

    private static readonly TokenListParser<TokenKind, IReadOnlyList<string>> OptionalFulfillsList = Parse.Ref(() =>
        (from _kw in Tok(TokenKind.Fulfills)
         from _lp in Tok(TokenKind.LParen)
         from refs in FulfillsArgList
         from _rp in Tok(TokenKind.RParen)
         select refs).Optional().Select(o => o.HasValue ? o.Value : (IReadOnlyList<string>)Array.Empty<string>()));

    public static readonly TokenListParser<TokenKind, ProofBlock> ProofBlock = Parse.Ref(() =>
        from loc in CurrentPos
        from _proof in Tok(TokenKind.Proof)
        from name in TokValue(TokenKind.StringLiteral)
        from fulfills in OptionalFulfillsList
        from bindings in ForallBindings
        from _nl in SkipNewlines
        from whereClause in OptionalWhere
        from _nl2 in SkipNewlines
        from _lb in Tok(TokenKind.LBrace)
        from _nl3 in SkipNewlines
        from assertions in VerifyAssertion.SeparatedAndOptionallyTerminated(Newline)
        from _nl4 in SkipNewlines
        from _rb in Tok(TokenKind.RBrace)
        select new ProofBlock(name, bindings, whereClause, assertions.ToList(), fulfills, loc));

    public static readonly TokenListParser<TokenKind, ConjectureBlock> ConjectureBlock = Parse.Ref(() =>
        from loc in CurrentPos
        from _conj in Tok(TokenKind.Conjecture)
        from name in TokValue(TokenKind.StringLiteral)
        from fulfills in OptionalFulfillsList
        from bindings in ForallBindings
        from _nl in SkipNewlines
        from whereClause in OptionalWhere
        from _nl2 in SkipNewlines
        from _lb in Tok(TokenKind.LBrace)
        from _nl3 in SkipNewlines
        from assertions in VerifyAssertion.SeparatedAndOptionallyTerminated(Newline)
        from _nl4 in SkipNewlines
        from _rb in Tok(TokenKind.RBrace)
        select new ConjectureBlock(name, bindings, whereClause, assertions.ToList(), fulfills, loc));

    // -------------------------------------------------------------------------
    // Function declaration
    // -------------------------------------------------------------------------

    public static readonly TokenListParser<TokenKind, AstNode> FunctionDecl = Parse.Ref(() =>
        ExternFunctionDeclImpl.Try().Or(BodyFunctionDeclImpl));

    /// <summary>
    /// A verification clause legal on an <c>extern</c>: a <c>verify</c> or
    /// <c>conjecture</c> block (executable test vectors against the bundled
    /// impl), or a <c>proof</c> block — which the parser accepts uniformly but
    /// semantic analysis rejects with <c>TRULIC2043</c>, so the error message
    /// can point the author at <c>verify</c> rather than failing as a bare
    /// syntax error.
    /// </summary>
    private static readonly TokenListParser<TokenKind, AstNode> ExternVerificationClause = Parse.Ref(() =>
        VerifyBlock.Select(v => (AstNode)v).Try()
            .Or(ProofBlock.Select(p => (AstNode)p).Try())
            .Or(ConjectureBlock.Select(c => (AstNode)c).Try()));

    /// <summary>
    /// Extern functions: signature plus optional <c>verify</c> / <c>conjecture</c>
    /// / <c>proof</c> verification clauses, never a body. An optional
    /// <c>public</c> modifier before <c>extern</c> exports the wrapper as
    /// host-callable; bare <c>extern</c> is library-internal (ADR-0005).
    /// </summary>
    private static TokenListParser<TokenKind, AstNode> ExternFunctionDeclImpl =>
        from doc in DocComments
        from loc in CurrentPos
        from pub in Tok(TokenKind.Public).Optional()
        from _kw in Tok(TokenKind.Extern)
        from name in CommonParsers.TypeIdentifier
        from parms in ParamListOrEmpty
        from _colon in Tok(TokenKind.Colon)
        from returnType in CommonParsers.TypeRef
        from _nl in SkipNewlines
        from clauses in ExternVerificationClause.Before(SkipNewlines).Many()
        let clauseList = clauses.ToList()
        select (AstNode)new Ast.FunctionDecl(
            Ast.FunctionKind.Extern,
            name,
            parms,
            returnType,
            null,
            Array.Empty<string>(),
            Array.Empty<CheckClause>(),
            clauseList.OfType<VerifyBlock>().ToList(),
            null,
            doc,
            Array.Empty<string>(),
            loc)
        {
            IsPublic = pub.HasValue,
            ProofBlocks = clauseList.OfType<ProofBlock>().ToList(),
            ConjectureBlocks = clauseList.OfType<ConjectureBlock>().ToList(),
        };

    /// <summary>Pure/contextual functions: clauses + required body.</summary>
    private static TokenListParser<TokenKind, AstNode> BodyFunctionDeclImpl =>
        from doc in DocComments
        from loc in CurrentPos
        from kind in PureOrContextualKind
        from name in CommonParsers.TypeIdentifier
        from parms in ParamListOrEmpty
        from _colon in Tok(TokenKind.Colon)
        from returnType in CommonParsers.TypeRef
        from _nl in SkipNewlines
        from clauses in FunctionClause.Before(SkipNewlines).Many()
        from body in StatementParser.Block
        let clauseList = clauses.ToList()
        let fulfillsRefs = clauseList.OfType<FulfillsHolder>().FirstOrDefault()?.Refs
                ?? Array.Empty<string>()
        select (AstNode)new Ast.FunctionDecl(
            kind == "pure" ? Ast.FunctionKind.Pure : Ast.FunctionKind.Contextual,
            name,
            parms,
            returnType,
            clauseList.OfType<RejectsHolder>().FirstOrDefault()?.Type,
            clauseList.OfType<CapsHolder>().FirstOrDefault()?.Caps
                ?? Array.Empty<string>(),
            clauseList.OfType<CheckClause>().ToList(),
            clauseList.OfType<VerifyBlock>().ToList(),
            body,
            doc,
            fulfillsRefs,
            loc)
        {
            ProofBlocks = clauseList.OfType<ProofBlock>().ToList(),
            ConjectureBlocks = clauseList.OfType<ConjectureBlock>().ToList(),
        };

    private static readonly TokenListParser<TokenKind, string> PureOrContextualKind = Parse.Ref(() =>
        TokValue(TokenKind.Pure).Or(TokValue(TokenKind.Contextual)));

    // Helper types to collect function clauses before the body
    private sealed record RejectsHolder(TypeRef Type);
    private sealed record CapsHolder(IReadOnlyList<string> Caps);
    private sealed record FulfillsHolder(IReadOnlyList<string> Refs);

    private static readonly TokenListParser<TokenKind, object> FunctionClause = Parse.Ref(() =>
        RejectsClause.Try()
            .Or(UsingClause.Try())
            .Or(FulfillsClause.Try())
            .Or(CheckClause.Select(c => (object)c).Try())
            .Or(VerifyBlock.Select(v => (object)v).Try())
            .Or(ProofBlock.Select(p => (object)p).Try())
            .Or(ConjectureBlock.Select(c => (object)c).Try()));

    private static readonly TokenListParser<TokenKind, object> RejectsClause = Parse.Ref(() => RejectsClauseImpl);
    private static TokenListParser<TokenKind, object> RejectsClauseImpl =>
        from _rejects in Tok(TokenKind.Rejects)
        from type in CommonParsers.TypeRef
        select (object)new RejectsHolder(type);

    private static readonly TokenListParser<TokenKind, object> UsingClause =
        UsingCapabilities.Select(caps => (object)new CapsHolder(caps));

    /// <summary>Shared parser for fulfills("...") argument lists.</summary>
    private static readonly TokenListParser<TokenKind, IReadOnlyList<string>> FulfillsArgList = Parse.Ref(() =>
        TokValue(TokenKind.StringLiteral)
            .AtLeastOnceDelimitedBy(Tok(TokenKind.Comma))
            .Select(refs => (IReadOnlyList<string>)refs.ToList()));

    private static readonly TokenListParser<TokenKind, object> FulfillsClause = Parse.Ref(() => FulfillsClauseImpl);
    private static TokenListParser<TokenKind, object> FulfillsClauseImpl =>
        from _kw in Tok(TokenKind.Fulfills)
        from _lp in Tok(TokenKind.LParen)
        from refs in FulfillsArgList
        from _rp in Tok(TokenKind.RParen)
        select (object)new FulfillsHolder(refs);

    // -------------------------------------------------------------------------
    // Tag declaration
    // -------------------------------------------------------------------------

    public static readonly TokenListParser<TokenKind, AstNode> TagDecl = Parse.Ref(() => TagDeclImpl);
    private static TokenListParser<TokenKind, AstNode> TagDeclImpl =>
        from loc in CurrentPos
        from _tag in Tok(TokenKind.Tag)
        from name in CommonParsers.TypeIdentifier
        from tagDef in TagDefBody(loc, name)
        select tagDef;

    private static TokenListParser<TokenKind, AstNode> TagDefBody(SourceLocation loc, string name)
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
            from fields in CommonParsers.FieldDecl.SeparatedAndOptionallyTerminated(MemberSep)
            from _nl2 in SkipNewlines
            from _rb in Tok(TokenKind.RBrace)
            select (AstNode)new Ast.TagDecl(name, false, Array.Empty<string>(), fields.ToList(), loc);

        // tag Name (simple, no body)
        var simpleForm =
            Parse.Return<TokenKind, AstNode>(new Ast.TagDecl(
                name, false, Array.Empty<string>(), Array.Empty<Ast.FieldDecl>(), loc));

        return propagatesWithBlocksForm.Try().Or(propagatesSimpleForm.Try()).Or(fieldsForm.Try()).Or(simpleForm);
    }

    // -------------------------------------------------------------------------
    // Projection declaration
    // -------------------------------------------------------------------------

    public static readonly TokenListParser<TokenKind, AstNode> ProjectionDecl = Parse.Ref(() => ProjectionDeclImpl);
    private static TokenListParser<TokenKind, AstNode> ProjectionDeclImpl =>
        from loc in CurrentPos
        from _proj in Tok(TokenKind.Projection)
        from name in CommonParsers.TypeIdentifier
        from _handles in Tok(TokenKind.Handles)
        from eventType in CommonParsers.TypeRef
        from _lb in Tok(TokenKind.LBrace)
        from _nl in SkipNewlines
        from initBlock in InitBlock
        from _nl2 in SkipNewlines
        from handlers in WhenHandler.SeparatedAndOptionallyTerminated(MemberSep)
        from _nl3 in SkipNewlines
        from verifyBlocks in ProjectionVerifyBlock.Before(SkipNewlines).Many()
        from _nl4 in SkipNewlines
        from _rb in Tok(TokenKind.RBrace)
        select (AstNode)new Ast.ProjectionDecl(
            name,
            eventType,
            initBlock,
            handlers.ToList(),
            verifyBlocks.ToList(),
            loc);

    // A projection verify case: `[event, ...] <expectation>` — the events are
    // folded from the projection's init state and the result is asserted.
    // The bracketed list is parsed explicitly so a trailing `is`/`==` is read
    // as the expectation rather than swallowed as a binary operator.
    private static readonly TokenListParser<TokenKind, AstNode> ProjectionEventList = Parse.Ref(() =>
        from loc in CurrentPos
        from _lb in Tok(TokenKind.LBracket)
        from _nl in SkipNewlines
        from items in CommaSepTrailing(ExpressionParser.Expr)
        from _nl2 in SkipNewlines
        from _rb in Tok(TokenKind.RBracket)
        select (AstNode)new Ast.ListExpr(items.ToList(), loc));

    /// <summary>
    /// The expectation forms a projection verify case may use: equality
    /// (<c>==</c>) and pattern (<c>is { ... }</c>). The wider
    /// <see cref="VerifyExpectation"/> set also includes <c>rejects ...</c>,
    /// <c>emits [...]</c>, and <c>is &lt;value&gt; tagged [...]</c>, none of
    /// which the projection test emitter can discharge — <c>rejects</c> is
    /// semantically meaningless for total event folds, and the others have
    /// no projection-state analogue. Accepting them at the parser would
    /// yield <c>[Fact]</c>s with no assertions and silently passing tests
    /// (and would also let the TRULIC3001 handler-coverage obligation be
    /// satisfied by a verify that asserts nothing), so reject them at the
    /// parse layer.
    /// </summary>
    private static readonly TokenListParser<TokenKind, VerifyExpectation> ProjectionVerifyExpectation = Parse.Ref(() =>
        IsPatternExpectation.Try()
            .Or(EqualityExpectation.Try()));

    private static readonly TokenListParser<TokenKind, VerifyAssertion> ProjectionVerifyAssertion = Parse.Ref(() =>
        from loc in CurrentPos
        from events in ProjectionEventList
        from _nl in SkipNewlines
        from expectation in ProjectionVerifyExpectation
        select new VerifyAssertion(new[] { events }, expectation, loc));

    private static readonly TokenListParser<TokenKind, VerifyBlock> ProjectionVerifyBlock = Parse.Ref(() =>
        from loc in CurrentPos
        from _verify in Tok(TokenKind.Verify)
        from name in TokValue(TokenKind.StringLiteral)
        from _lb in Tok(TokenKind.LBrace)
        from _nl in SkipNewlines
        from assertions in ProjectionVerifyAssertion.SeparatedAndOptionallyTerminated(Newline)
        from _nl2 in SkipNewlines
        from _rb in Tok(TokenKind.RBrace)
        select new VerifyBlock(name, assertions.ToList(), Array.Empty<string>(), loc));

    private static readonly TokenListParser<TokenKind, Block> InitBlock = Parse.Ref(() => InitBlockImpl);
    private static TokenListParser<TokenKind, Block> InitBlockImpl =>
        from loc in CurrentPos
        from _init in Tok(TokenKind.Init)
        from _lb in Tok(TokenKind.LBrace)
        from _nl in SkipNewlines
        from fields in CommonParsers.FieldAssignment.SeparatedAndOptionallyTerminated(MemberSep)
        from _nl2 in SkipNewlines
        from _rb in Tok(TokenKind.RBrace)
        select new Block(
            Array.Empty<AstNode>(),
            new ConstructExpr(
                Ast.TypeRef.Simple("_Init"),
                (IReadOnlyList<Ast.FieldAssignment>)fields.ToList(),
                loc),
            loc);

    private static readonly TokenListParser<TokenKind, WhenHandler> WhenHandler = Parse.Ref(() => WhenHandlerImpl);
    private static TokenListParser<TokenKind, WhenHandler> WhenHandlerImpl =>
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

    public static readonly TokenListParser<TokenKind, AstNode> Declaration = Parse.Ref(() =>
        TypeAliasDecl.Try()
            .Or(TraitDecl.Try())
            .Or(UnionDecl.Try())
            .Or(ErrorDecl.Try())
            .Or(EntityDecl.Try())
            .Or(ShapeDecl.Try())
            .Or(FunctionDecl.Try())
            .Or(TagDecl.Try())
            .Or(ProjectionDecl.Try()));
}
