using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Trulic.Compiler.Ast;

namespace Trulic.Compiler.Formatting;

internal sealed partial class DocBuilder
{
    private Doc BuildDeclaration(AstNode node) => node switch
    {
        TypeAliasDecl t => BuildTypeAlias(t),
        ShapeDecl s => BuildShape(s),
        EntityDecl e => BuildEntity(e),
        UnionDecl u => BuildUnion(u),
        EnumDecl en => BuildEnum(en),
        ErrorDecl e => BuildError(e),
        TraitDecl tr => BuildTrait(tr),
        TagDecl tag => BuildTagDecl(tag),
        FunctionDecl f => BuildFunction(f),
        ProjectionDecl p => BuildProjection(p),
        _ => T($"/* unsupported declaration: {node.GetType().Name} */"),
    };

    /// <summary>The first source line a declaration's leading comments attach
    /// above: the minimum of its doc comment, its tags, and its keyword.</summary>
    private static int EffectiveTopLine(AstNode node)
    {
        var line = node.Location.Line;
        var doc = DocOf(node);
        if (doc is not null)
            line = Math.Min(line, doc.Location.Line);
        foreach (var tag in TagsOf(node))
            line = Math.Min(line, tag.Location.Line);
        return line;
    }

    private static DocComment? DocOf(AstNode node) => node switch
    {
        TypeAliasDecl t => t.Doc,
        ShapeDecl s => s.Doc,
        EntityDecl e => e.Doc,
        UnionDecl u => u.Doc,
        EnumDecl en => en.Doc,
        ErrorDecl e => e.Doc,
        TraitDecl tr => tr.Doc,
        FunctionDecl f => f.Doc,
        FieldDecl fd => fd.Doc,
        UnionVariant v => v.Doc,
        EnumMember m => m.Doc,
        _ => null,
    };

    private static IReadOnlyList<TagApplication> TagsOf(AstNode node) => node switch
    {
        ShapeDecl s => s.Tags,
        EntityDecl e => e.Tags,
        FieldDecl f => f.Tags,
        _ => Array.Empty<TagApplication>(),
    };

    // -------------------------------------------------------------------------
    // Doc comments and tags
    // -------------------------------------------------------------------------

    private static Doc DocCommentDoc(DocComment doc)
    {
        var lines = doc.Text.Replace("\r\n", "\n").Split('\n');
        var parts = new List<Doc>(lines.Length);
        foreach (var line in lines)
            parts.Add(T(line.Length == 0 ? "///" : "/// " + line));
        return Doc.Join(Doc.Hardline, parts);
    }

    private Doc TagDoc(TagApplication tag)
    {
        if (tag.Args.Count == 0)
            return T("@" + tag.Name);
        var args = tag.Args.Select(BuildFieldAssignment).ToList();
        return Doc.Concat(T("@" + tag.Name + "("), Doc.Join(T(", "), args), T(")"));
    }

    /// <summary>Wraps a declaration body with its doc comment and tags, each on
    /// their own preceding line.</summary>
    private Doc WithDocAndTags(DocComment? doc, IReadOnlyList<TagApplication> tags, Doc body)
    {
        var parts = new List<Doc>();
        if (doc is not null)
            parts.Add(DocCommentDoc(doc));
        foreach (var tag in tags)
            parts.Add(TagDoc(tag));
        parts.Add(body);
        return Doc.Join(Doc.Hardline, parts);
    }

    // -------------------------------------------------------------------------
    // Type alias
    // -------------------------------------------------------------------------

    private Doc BuildTypeAlias(TypeAliasDecl t)
    {
        var header = T(PrivatePrefix(t.Visibility) + "type " + t.Name + ": " + TypeRefText(t.BaseType));
        var specs = t.Checks.Select(BuildCheckClause)
            .Concat(t.VerifyBlocks.Select(v => BuildVerifyBlock(v, VerifyInputStyle.Function)))
            .ToList();
        var body = specs.Count == 0
            ? header
            : Doc.Concat(header, Doc.Indent(Doc.Concat(
                Doc.Hardline,
                Doc.Join(Doc.Hardline, specs))));
        return WithDocAndTags(t.Doc, Array.Empty<TagApplication>(), body);
    }

    // -------------------------------------------------------------------------
    // Shape / Entity
    // -------------------------------------------------------------------------

    private Doc BuildShape(ShapeDecl s)
    {
        var header = T(PrivatePrefix(s.Visibility) + "shape " + s.Name + FormatTypeParams(s.TypeParams) + FormatTraitImpls(s.TraitImpls));
        var members = ShapeMembers(s.Fields, s.Checks, s.Transitions, s.Examples, s.ImplementBlocks);
        var body = BracedMembers(header, s.Location.Line, members, s.End?.Line ?? s.Location.Line);
        return WithDocAndTags(s.Doc, s.Tags, body);
    }

    private Doc BuildEntity(EntityDecl e)
    {
        var identity = e.ExplicitIdentityFields is { Count: > 0 } ids
            ? "(" + string.Join(", ", ids) + ")"
            : string.Empty;
        var header = T(PrivatePrefix(e.Visibility) + "entity " + e.Name + FormatTypeParams(e.TypeParams) + identity + FormatTraitImpls(e.TraitImpls));
        var members = ShapeMembers(e.Fields, e.Checks, e.Transitions, e.Examples, e.ImplementBlocks);
        var body = BracedMembers(header, e.Location.Line, members, e.End?.Line ?? e.Location.Line);
        return WithDocAndTags(e.Doc, e.Tags, body);
    }

    private List<MemberItem> ShapeMembers(
        IReadOnlyList<FieldDecl> fields,
        IReadOnlyList<CheckClause> checks,
        TransitionsBlock? transitions,
        IReadOnlyList<ExampleBlock> examples,
        IReadOnlyList<ImplementBlock> implementBlocks)
    {
        var items = new List<MemberItem>();
        foreach (var f in fields)
            items.Add(new MemberItem(EffectiveTopLine(f), f.Location.Line, () => BuildField(f)));
        foreach (var b in implementBlocks)
            items.Add(new MemberItem(b.Location.Line, b.Location.Line, () => BuildImplementBlock(b)));
        foreach (var c in checks)
            items.Add(new MemberItem(c.Location.Line, c.Location.Line, () => BuildCheckClause(c)));
        if (transitions is not null)
            items.Add(new MemberItem(transitions.Location.Line, transitions.Location.Line, () => BuildTransitions(transitions)));
        foreach (var ex in examples)
            items.Add(new MemberItem(ex.Doc?.Location.Line ?? ex.Location.Line, ex.Location.Line, () => BuildExample(ex)));

        items.Sort((a, b) => a.TopLine.CompareTo(b.TopLine));
        return items;
    }

    private Doc BuildField(FieldDecl f)
    {
        // Field tags sit on their own preceding lines (via WithDocAndTags), so
        // the inline part is just `Name: Type`.
        Doc body = T(f.Name + ": " + TypeRefText(f.Type));
        if (f.Default is not null)
            body = Doc.Concat(body, T(" = "), Expr(f.Default));
        return WithDocAndTags(f.Doc, f.Tags, body);
    }

    private Doc BuildExample(ExampleBlock ex)
    {
        var header = T("example " + ex.Name + (ex.Type is { } type ? ": " + TypeRefText(type) : ""));
        var fields = ex.Assignments
            .Select(f => new MemberItem(f.Location.Line, f.Location.Line, () => BuildFieldAssignment(f)))
            .ToList();
        return WithDocAndTags(ex.Doc, System.Array.Empty<TagApplication>(),
            BracedMembers(header, ex.Location.Line, fields, ex.End?.Line ?? ex.Location.Line));
    }

    private static Doc BuildImplementBlock(ImplementBlock b)
    {
        var header = T("implement " + b.TraitName);
        if (b.Mappings.Count == 0)
            return Doc.Concat(header, T(" { }"));
        var rows = b.Mappings
            .Select(m => (Doc)T(m.TraitField + " = " + string.Join(".", m.SourcePath)))
            .ToList();
        var body = Doc.Indent(Doc.Concat(Doc.Hardline, Doc.Join(Doc.Hardline, rows)));
        return Doc.Concat(header, T(" {"), body, Doc.Hardline, T("}"));
    }

    // -------------------------------------------------------------------------
    // Union / Error / Trait
    // -------------------------------------------------------------------------

    private Doc BuildUnion(UnionDecl u)
    {
        var typeCases = u.TypeCases.Count == 0
            ? ""
            : "(" + string.Join(", ", u.TypeCases.Select(c => c.Format())) + ")";
        var header = T(PrivatePrefix(u.Visibility) + "union " + u.Name + FormatTypeParams(u.TypeParams) + typeCases);
        // A union of type cases alone has no brace (#1241, D8).
        if (u.TypeCases.Count > 0 && u.Variants.Count == 0)
            return WithDocAndTags(u.Doc, Array.Empty<TagApplication>(), header);
        var members = u.Variants
            .Select(v => new MemberItem(EffectiveTopLine(v), v.Location.Line, () => BuildVariant(v)))
            .ToList();
        if (u.Transitions is { } transitions)
            members.Add(new MemberItem(transitions.Location.Line, transitions.Location.Line, () => BuildTransitions(transitions)));
        var body = BracedMembers(header, u.Location.Line, members, u.End?.Line ?? u.Location.Line);
        return WithDocAndTags(u.Doc, Array.Empty<TagApplication>(), body);
    }

    private Doc BuildEnum(EnumDecl en)
    {
        var header = T(PrivatePrefix(en.Visibility) + "enum " + en.Name);
        var members = en.Members
            .Select(m => new MemberItem(EffectiveTopLine(m), m.Location.Line, () => BuildEnumMember(m)))
            .ToList();
        var body = BracedMembers(header, en.Location.Line, members, en.End?.Line ?? en.Location.Line);
        return WithDocAndTags(en.Doc, Array.Empty<TagApplication>(), body);
    }

    private Doc BuildEnumMember(EnumMember m)
    {
        var text = m.Name;
        if (m.Discriminant is { } discriminant)
            text += " = " + discriminant.ToString(System.Globalization.CultureInfo.InvariantCulture);
        var body = m.Alias is null
            ? T(text)
            : T(text + " as " + Quote(m.Alias));
        return WithDocAndTags(m.Doc, Array.Empty<TagApplication>(), body);
    }

    private Doc BuildError(ErrorDecl e)
    {
        var header = T(PrivatePrefix(e.Visibility) + "error " + e.Name);
        var members = e.Variants
            .Select(v => new MemberItem(EffectiveTopLine(v), v.Location.Line, () => BuildVariant(v)))
            .ToList();
        var body = BracedMembers(header, e.Location.Line, members, e.End?.Line ?? e.Location.Line);
        return WithDocAndTags(e.Doc, Array.Empty<TagApplication>(), body);
    }

    private Doc BuildVariant(UnionVariant v)
    {
        Doc body;
        if (v.Fields.Count == 0)
        {
            body = T(v.Name);
        }
        else
        {
            var fields = v.Fields.Select(BuildVariantField).ToList();
            body = Doc.Concat(T(v.Name + "("), Doc.Join(T(", "), fields), T(")"));
        }
        return WithDocAndTags(v.Doc, Array.Empty<TagApplication>(), body);
    }

    private Doc BuildVariantField(FieldDecl f)
    {
        var sb = new StringBuilder();
        foreach (var tag in f.Tags)
            sb.Append('@').Append(tag.Name).Append(' ');
        sb.Append(f.Name).Append(": ").Append(TypeRefText(f.Type));
        return T(sb.ToString());
    }

    private Doc BuildTrait(TraitDecl tr)
    {
        var header = T(PrivatePrefix(tr.Visibility) + "trait " + tr.Name);
        var members = tr.Fields
            .Select(f => new MemberItem(EffectiveTopLine(f), f.Location.Line, () => BuildField(f)))
            .ToList();
        var body = BracedMembers(header, tr.Location.Line, members, tr.End?.Line ?? tr.Location.Line);
        return WithDocAndTags(tr.Doc, Array.Empty<TagApplication>(), body);
    }

    // -------------------------------------------------------------------------
    // Tag declaration
    // -------------------------------------------------------------------------

    private static Doc BuildTagDecl(TagDecl tag)
    {
        var sb = new StringBuilder("tag ").Append(tag.Name);
        if (tag.Propagates)
            sb.Append(" propagates");
        if (tag.Blocks.Count > 0)
            sb.Append(" blocks [").Append(string.Join(", ", tag.Blocks)).Append(']');

        if (tag.Fields.Count == 0)
            return T(sb.ToString());

        var header = T(sb.ToString());
        var fields = tag.Fields.Select(f => (Doc)T(f.Name + ": " + TypeRefText(f.Type))).ToList();
        var body = Doc.Indent(Doc.Concat(Doc.Hardline, Doc.Join(Doc.Hardline, fields)));
        return Doc.Concat(header, T(" {"), body, Doc.Hardline, T("}"));
    }

    // -------------------------------------------------------------------------
    // Projection
    // -------------------------------------------------------------------------

    private Doc BuildProjection(ProjectionDecl p)
    {
        var rejects = p.Rejects is null ? "" : " rejects " + TypeRefText(p.Rejects);
        var header = T("projection " + p.Name + " handles " + TypeRefText(p.EventUnion) + rejects);

        var entries = new List<MemberItem>
        {
            new(p.InitBlock.Location.Line, p.InitBlock.Location.Line, () => BuildInitBlock(p.InitBlock))
        };
        foreach (var h in p.Handlers)
            entries.Add(new MemberItem(h.Location.Line, h.Location.Line, () => BuildWhenHandler(h)));
        foreach (var v in p.VerifyBlocks)
            entries.Add(new MemberItem(v.Doc?.Location.Line ?? v.Location.Line, v.Location.Line,
                () => BuildVerifyBlock(v, VerifyInputStyle.Projection)));
        return BracedMembers(header, p.Location.Line, entries, p.End?.Line ?? p.Location.Line, blankBetween: true);
    }

    private Doc BuildInitBlock(Block init)
    {
        // The parser stores init fields as a `_Init` ConstructExpr in the
        // trailing position. Render them one-per-line.
        var fields = init.TrailingExpr is ConstructExpr c
            ? c.Assignments
            : Array.Empty<FieldAssignment>();
        var docs = fields
            .Select(f => new MemberItem(f.Location.Line, f.Location.Line,
                () => Doc.Concat(BuildFieldAssignment(f), T(","))))
            .ToList();
        return BracedMembers(T("init"), init.Location.Line, docs, init.End?.Line ?? init.Location.Line);
    }

    private Doc BuildWhenHandler(WhenHandler h)
    {
        var header = T("when " + h.EventVariantName + "(" + h.BindingName + ")");
        return Doc.Concat(header, T(" "), BuildBlock(h.Body));
    }

    // -------------------------------------------------------------------------
    // Shared header bits
    // -------------------------------------------------------------------------

    private static string FormatTypeParams(IReadOnlyList<string> typeParams) =>
        typeParams.Count == 0 ? string.Empty : "<" + string.Join(", ", typeParams) + ">";

    private static string FormatTraitImpls(IReadOnlyList<TypeRef> traits) =>
        traits.Count == 0 ? string.Empty : " : " + string.Join(", ", traits.Select(TypeRefText));

    // -------------------------------------------------------------------------
    // Strings
    // -------------------------------------------------------------------------

    /// <summary>Re-quotes a string whose stored value is already unescaped.</summary>
    internal static string Quote(string value)
    {
        var sb = new StringBuilder(value.Length + 2);
        sb.Append('"');
        foreach (var c in value)
        {
            switch (c)
            {
                case '\\': sb.Append("\\\\"); break;
                case '"': sb.Append("\\\""); break;
                case '\n': sb.Append("\\n"); break;
                case '\t': sb.Append("\\t"); break;
                case '\r': sb.Append("\\r"); break;
                default: sb.Append(c); break;
            }
        }
        sb.Append('"');
        return sb.ToString();
    }
}
