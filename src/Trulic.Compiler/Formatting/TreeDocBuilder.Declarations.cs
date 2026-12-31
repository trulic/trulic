using System.Text;
using Trulic.Compiler.Syntax;
using Trulic.Compiler.Syntax.Tree;
using Trulic.Compiler.Syntax.Views;

namespace Trulic.Compiler.Formatting;

internal sealed partial class TreeDocBuilder
{
    private Doc BuildDeclaration(SyntaxNode node) => node.Kind switch
    {
        SyntaxKind.DecisionDefinition => BuildDecision(node),
        SyntaxKind.TypeAliasDeclaration => BuildTypeAlias(node),
        SyntaxKind.ShapeDeclaration => BuildShape(node),
        SyntaxKind.EntityDeclaration => BuildEntity(node),
        SyntaxKind.UnionDeclaration => BuildUnion(node),
        SyntaxKind.EnumDeclaration => BuildEnum(node),
        SyntaxKind.ErrorDeclaration => BuildError(node),
        SyntaxKind.TraitDeclaration => BuildTrait(node),
        SyntaxKind.TagDeclaration => BuildTagDecl(node),
        SyntaxKind.FunctionDeclaration => BuildFunction(node),
        SyntaxKind.ProjectionDeclaration => BuildProjection(node),
        SyntaxKind.ConstDeclaration => BuildConst(node),
        _ => T($"/* unsupported declaration: {node.Kind} */"),
    };

    /// <summary>The token a member's own line starts with: its keyword or name, after its doc comment and
    /// tags.</summary>
    private static SyntaxToken SelfToken(SyntaxNode node)
    {
        foreach (var child in node.Children)
        {
            switch (child)
            {
                case SyntaxNode { Kind: SyntaxKind.DocComment or SyntaxKind.TagApplication }:
                case SyntaxToken { Kind: TokenKind.Newline }:
                    continue;
                case SyntaxToken token:
                    return token;
                case SyntaxNode inner when inner.FirstToken() is { } first:
                    return first;
            }
        }
        return First(node);
    }

    private static int SelfLine(SyntaxNode node) => LineOf(SelfToken(node));

    private static MemberItem Member(SyntaxNode node, Func<Doc> build) => new(First(node), node.LastToken()!, SelfLine(node), build);

    private static string PrivatePrefix(SyntaxNode declaration) =>
        declaration.ChildToken(TokenKind.Private) is null ? "" : "private ";

    /// <summary>The name a declaration or member is given: the first name token after its keyword.</summary>
    private static string NameOf(SyntaxNode node) => node.ChildToken(TokenKind.TypeIdentifier)!.Value;

    private Doc DocCommentDoc(SyntaxNode doc)
    {
        var parts = new List<Doc>();
        foreach (var line in doc.ChildTokens(TokenKind.DocComment))
        {
            _emitted.Add(line.Span.Start);
            parts.Add(T(line.Value.Length == 0 ? "///" : "/// " + line.Value));
        }
        return Doc.Join(Doc.Hardline, parts);
    }

    private Doc TagDoc(SyntaxNode tag)
    {
        var name = tag.ChildToken(TokenKind.TypeIdentifier)!.Value;
        if (tag.ChildNode(SyntaxKind.TagArgumentList) is not { } list)
            return T("@" + name);
        var args = list.ChildNodes().Select(BuildFieldAssignment).ToList();
        if (args.Count == 0)
            return T("@" + name);
        return Doc.Concat(T("@" + name + "("), Doc.Join(T(", "), args), T(")"));
    }

    /// <summary>The line of each tag, with the comment after it. A declaration builds these lines before the rest of
    /// itself, because a comment that waits on a line above keeps a later list from its own comments.</summary>
    private List<Doc> TagLines(IEnumerable<SyntaxNode> tags) =>
        tags.Select(tag => WithComment(TagDoc(tag), TrailingAtLineEnd(tag.LastToken()!))).ToList();

    private Doc WithDocAndTags(SyntaxNode node, Doc body, List<Doc>? tags = null)
    {
        var parts = new List<Doc>();
        if (node.ChildNode(SyntaxKind.DocComment) is { } doc)
            parts.Add(DocCommentDoc(doc));
        if (tags is not null)
            parts.AddRange(tags);
        parts.Add(body);
        return Doc.Join(Doc.Hardline, parts);
    }

    private static SyntaxToken Closing(SyntaxNode node) => node.ChildTokens(TokenKind.RBrace).LastOrDefault() ?? node.LastToken()!;

    private Doc BuildTypeAlias(SyntaxNode t)
    {
        var baseType = t.ChildNode(SyntaxKind.TypeReference)!;
        var header = WithComment(
            WithDecisions(t, T(PrivatePrefix(t) + "type " + NameOf(t) + ": " + TypeText(baseType))), TrailingAtLineEnd(baseType.LastToken()!));
        var specs = new List<Doc>();
        foreach (var spec in t.ChildNodes().Where(n => n.Kind is SyntaxKind.CheckClause or SyntaxKind.VerifyBlock))
        {
            AppendMemberLeading(specs, TakeLeading(First(spec)), isFirst: specs.Count == 0);
            specs.Add(BuildMember(Member(spec, () => BuildFunctionSpec(spec))));
        }
        var body = specs.Count == 0
            ? header
            : Doc.Concat(header, Doc.Indent(Doc.Concat(Doc.Hardline, Doc.Join(Doc.Hardline, specs))));
        return WithDocAndTags(t, body);
    }

    private Doc BuildConst(SyntaxNode c)
    {
        var tags = TagLines(c.ChildNodes(SyntaxKind.TagApplication));
        var header = T(PrivatePrefix(c) + "const " + NameOf(c) + ": " + TypeText(c.ChildNode(SyntaxKind.TypeReference)!) + " = ");
        return WithDocAndTags(c, WithDecisions(c, Doc.Concat(header, Expr(WithoutDecisions(c).Last()))), tags);
    }

    private Doc BuildShape(SyntaxNode s)
    {
        var tags = TagLines(s.ChildNodes(SyntaxKind.TagApplication));
        var header = WithDecisions(s, T(PrivatePrefix(s) + "shape " + NameOf(s) + TypeParams(s) + TraitImpls(s)));
        var body = BracedMembers(header, SelfLine(s), ShapeMembers(s), Closing(s));
        return WithDocAndTags(s, body, tags);
    }

    private Doc BuildEntity(SyntaxNode e)
    {
        var tags = TagLines(e.ChildNodes(SyntaxKind.TagApplication));
        var identity = e.ChildNode(SyntaxKind.IdentityClause) is { } clause
            ? "(" + string.Join(", ", clause.ChildTokens(TokenKind.TypeIdentifier).Select(t => t.Value)) + ")"
            : string.Empty;
        var header = WithDecisions(e, T(PrivatePrefix(e) + "entity " + NameOf(e) + TypeParams(e) + identity + TraitImpls(e)));
        var body = BracedMembers(header, SelfLine(e), ShapeMembers(e), Closing(e));
        return WithDocAndTags(e, body, tags);
    }

    private List<MemberItem> ShapeMembers(SyntaxNode declaration)
    {
        var items = new List<MemberItem>();
        foreach (var member in declaration.ChildNodes())
        {
            switch (member.Kind)
            {
                case SyntaxKind.FieldDeclaration:
                    items.Add(Member(member, () => BuildField(member)));
                    break;
                case SyntaxKind.ImplementBlock:
                    items.Add(Member(member, () => BuildImplementBlock(member)));
                    break;
                case SyntaxKind.CheckClause:
                    items.Add(Member(member, () => BuildCheckClause(member)));
                    break;
                case SyntaxKind.TransitionsBlock:
                    items.Add(Member(member, () => BuildTransitions(member)));
                    break;
                case SyntaxKind.ExampleBlock:
                    items.Add(Member(member, () => BuildExample(member)));
                    break;
            }
        }
        return items;
    }

    private Doc BuildField(SyntaxNode f) =>
        WithDocAndTags(f, WithDecisions(f, T(NameOf(f) + ": " + TypeText(f.ChildNode(SyntaxKind.TypeReference)!))), TagLines(f.ChildNodes(SyntaxKind.TagApplication)));

    private Doc BuildExample(SyntaxNode ex)
    {
        var type = ex.ChildNode(SyntaxKind.TypeReference) is { } t ? ": " + TypeText(t) : "";
        var header = WithDecisions(ex, T("example " + NameOf(ex) + type));
        return WithDocAndTags(ex, BracedFieldList(header, ex));
    }

    private Doc BuildImplementBlock(SyntaxNode b)
    {
        var rows = b.ChildNodes(SyntaxKind.FieldAliasMapping)
            .Select(m => Member(m, () => T(NameOf(m) + " = " + FieldPath(m.ChildNode(SyntaxKind.FieldPath)!))))
            .ToList();
        return BracedMembers(T("implement " + NameOf(b)), SelfLine(b), rows, Closing(b));
    }

    private Doc BuildUnion(SyntaxNode u)
    {
        var cases = u.ChildNode(SyntaxKind.UnionTypeCases);
        var typeCases = cases is null
            ? ""
            : "(" + string.Join(", ", cases.ChildNodes(SyntaxKind.TypeReference).Select(TypeText)) + ")";
        var header = WithDecisions(u, T(PrivatePrefix(u) + "union " + NameOf(u) + TypeParams(u) + typeCases));
        var variants = u.ChildNodes(SyntaxKind.UnionVariant).ToList();
        // A union of type cases alone has no brace (#1241, D8).
        if (cases is not null && variants.Count == 0)
            return WithDocAndTags(u, header);
        var members = variants.Select(v => Member(v, () => BuildVariant(v))).ToList();
        if (u.ChildNode(SyntaxKind.TransitionsBlock) is { } transitions)
            members.Add(Member(transitions, () => BuildTransitions(transitions)));
        return WithDocAndTags(u, BracedMembers(header, SelfLine(u), members, Closing(u)));
    }

    private Doc BuildEnum(SyntaxNode en)
    {
        var header = WithDecisions(en, T(PrivatePrefix(en) + "enum " + NameOf(en)));
        var members = en.ChildNodes(SyntaxKind.EnumMember).Select(m => Member(m, () => BuildEnumMember(m))).ToList();
        return WithDocAndTags(en, BracedMembers(header, SelfLine(en), members, Closing(en)));
    }

    private Doc BuildEnumMember(SyntaxNode m)
    {
        var text = NameOf(m);
        if (m.ChildNode(SyntaxKind.EnumDiscriminant) is { } discriminant)
            text += " = " + long.Parse(discriminant.ChildToken(TokenKind.IntegerLiteral)!.Value,
                System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture)
                .ToString(System.Globalization.CultureInfo.InvariantCulture);
        if (m.ChildNode(SyntaxKind.EnumAlias) is { } alias)
            text += " as " + Quote(alias.ChildToken(TokenKind.StringLiteral)!.Value.Normalize(NormalizationForm.FormC));
        return WithDocAndTags(m, WithDecisions(m, T(text)));
    }

    private Doc BuildError(SyntaxNode e)
    {
        var header = WithDecisions(e, T(PrivatePrefix(e) + "error " + NameOf(e)));
        var members = e.ChildNodes(SyntaxKind.UnionVariant).Select(v => Member(v, () => BuildVariant(v))).ToList();
        return WithDocAndTags(e, BracedMembers(header, SelfLine(e), members, Closing(e)));
    }

    private Doc BuildVariant(SyntaxNode v)
    {
        var fields = v.ChildNode(SyntaxKind.VariantFieldList)?.ChildNodes(SyntaxKind.FieldDeclaration).ToList() ?? [];
        var body = fields.Count == 0
            ? T(NameOf(v))
            : Doc.Concat(T(NameOf(v) + "("), Doc.Join(T(", "), fields.Select(BuildVariantField).ToList()), T(")"));
        return WithDocAndTags(v, WithDecisions(v, body));
    }

    private Doc BuildVariantField(SyntaxNode f)
    {
        var sb = new StringBuilder();
        foreach (var tag in f.ChildNodes(SyntaxKind.TagApplication))
            sb.Append(SyntaxSpelling.Spell(tag)).Append(' ');
        sb.Append(NameOf(f)).Append(": ").Append(TypeText(f.ChildNode(SyntaxKind.TypeReference)!));
        return WithDecisions(f, T(sb.ToString()));
    }

    private Doc BuildTrait(SyntaxNode tr)
    {
        var header = WithDecisions(tr, T(PrivatePrefix(tr) + "trait " + NameOf(tr)));
        var members = tr.ChildNodes(SyntaxKind.FieldDeclaration).Select(f => Member(f, () => BuildField(f))).ToList();
        return WithDocAndTags(tr, BracedMembers(header, SelfLine(tr), members, Closing(tr)));
    }

    private Doc BuildTagDecl(SyntaxNode tag)
    {
        var sb = new StringBuilder("tag ").Append(NameOf(tag));
        if (tag.ChildToken(TokenKind.Propagates) is not null)
            sb.Append(" propagates");
        if (tag.ChildToken(TokenKind.Redacts) is not null)
            sb.Append(" redacts");
        if (new TagDeclarationSyntax(tag).Destinations is { Count: > 0 } destinations)
            sb.Append(" blocks [").Append(string.Join(", ", destinations.Select(d => d.Value))).Append(']');

        var fields = tag.ChildNodes(SyntaxKind.FieldDeclaration)
            .Select(f => Member(f, () => BuildField(f)))
            .ToList();
        var header = WithDecisions(tag, T(sb.ToString()));
        return WithDocAndTags(tag, fields.Count == 0 ? header : BracedMembers(header, SelfLine(tag), fields, Closing(tag)));
    }

    private Doc BuildProjection(SyntaxNode p)
    {
        var types = p.ChildNodes(SyntaxKind.TypeReference).ToList();
        var rejects = types.Count > 1 ? " rejects " + TypeText(types[1]) : "";
        var header = WithDecisions(p, T("projection " + NameOf(p) + " handles " + TypeText(types[0]) + rejects));

        var entries = new List<MemberItem>();
        foreach (var member in p.ChildNodes())
        {
            switch (member.Kind)
            {
                case SyntaxKind.ProjectionInit:
                    entries.Add(Member(member, () => BuildInitBlock(member)));
                    break;
                case SyntaxKind.WhenHandler:
                    entries.Add(Member(member, () => BuildWhenHandler(member)));
                    break;
                case SyntaxKind.VerifyBlock:
                    entries.Add(Member(member, () => BuildVerifyBlock(member)));
                    break;
            }
        }
        return BracedMembers(header, SelfLine(p), entries, Closing(p), blankBetween: true);
    }

    private Doc BuildInitBlock(SyntaxNode init) => BracedFieldList(T("init"), init);

    /// <summary>A braced field list after <paramref name="header"/>, on one line with commas when the author wrote
    /// its fields on one line, otherwise one field on each line.</summary>
    private Doc BracedFieldList(Doc header, SyntaxNode node)
    {
        var assignments = node.ChildNodes(SyntaxKind.FieldAssignment).ToList();
        if (assignments.Count > 0 && !BreaksAfterOpeningBrace(node))
            return Doc.Concat(header, T(" "), BraceFields(assignments.Select(BuildFieldAssignment).ToList(), forceBreak: false));
        var fields = assignments.Select(f => Member(f, () => BuildFieldAssignment(f))).ToList();
        return BracedMembers(header, SelfLine(node), fields, Closing(node));
    }

    private static bool BreaksAfterOpeningBrace(SyntaxNode node) =>
        node.Children.SkipWhile(child => child is not SyntaxToken { Kind: TokenKind.LBrace })
            .Any(child => child is SyntaxToken { Kind: TokenKind.Newline });

    private Doc BuildWhenHandler(SyntaxNode h)
    {
        var header = T("when " + NameOf(h) + "(" + h.ChildToken(TokenKind.Identifier)!.Value + ")");
        return Doc.Concat(header, T(" "), BuildBlock(h.ChildNode(SyntaxKind.Block)!));
    }

    private static string TypeParams(SyntaxNode declaration) =>
        declaration.ChildNode(SyntaxKind.TypeParameterList) is { } list
            ? "<" + string.Join(", ", list.ChildTokens(TokenKind.TypeIdentifier).Select(t => t.Value)) + ">"
            : string.Empty;

    private static string TraitImpls(SyntaxNode declaration) =>
        declaration.ChildNode(SyntaxKind.TraitList) is { } list
            ? " : " + string.Join(", ", list.ChildNodes(SyntaxKind.TypeReference).Select(TypeText))
            : string.Empty;

    /// <summary>A type as the formatter writes it: dotted names, then its type arguments in angle
    /// brackets.</summary>
    private static string TypeText(SyntaxNode type)
    {
        var sb = new StringBuilder();
        foreach (var child in type.Children)
        {
            switch (child)
            {
                case SyntaxNode { Kind: SyntaxKind.TypeArgumentList } args:
                    sb.Append('<')
                        .Append(string.Join(", ", args.ChildNodes(SyntaxKind.TypeReference).Select(TypeText)))
                        .Append('>');
                    break;
                case SyntaxNode inner:
                    sb.Append(TypeText(inner));
                    break;
                case SyntaxToken { Kind: TokenKind.Dot }:
                    sb.Append('.');
                    break;
                case SyntaxToken { Kind: TokenKind.Newline }:
                    break;
                case SyntaxToken token:
                    sb.Append(token.Value);
                    break;
            }
        }
        return sb.ToString();
    }

    private static string FieldPath(SyntaxNode path) =>
        string.Join(".", path.ChildTokens().Where(t => t.Kind != TokenKind.Dot).Select(t => t.Value));
}
