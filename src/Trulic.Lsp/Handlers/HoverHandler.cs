using System.Text;

namespace Trulic.Lsp.Handlers;

/// <summary>Result of a hover request — Markdown-formatted info.</summary>
public record HoverResult(string Markdown);

/// <summary>
/// Produces hover documentation for the symbol at a given position.
/// </summary>
public static class HoverProvider
{
    public static HoverResult? GetHover(
        TrulicWorkspace workspace, string uri, int line, int column)
    {
        var result = SymbolFinder.FindSymbolAtPosition(workspace, uri, line, column);
        if (result is null)
            return null;

        var markdown = FormatSymbol(result.Symbol);
        return markdown is not null ? new HoverResult(markdown.ReplaceLineEndings("\n")) : null;
    }

    private static string? FormatSymbol(SymbolEntry symbol)
    {
        return symbol.Declaration switch
        {
            ShapeDecl s => FormatShape(s),
            UnionDecl u => FormatUnion(u),
            EnumDecl en => FormatEnum(en),
            ErrorDecl e => FormatError(e),
            TraitDecl t => FormatTrait(t),
            TypeAliasDecl a => FormatTypeAlias(a),
            FunctionDecl f => FormatFunction(f),
            TagDecl tag => FormatTag(tag),
            ProjectionDecl p => FormatProjection(p),
            BuiltInMarker b => $"```trulic\n(built-in) {b.TypeName}\n```",
            _ => null,
        };
    }

    private static string FormatShape(ShapeDecl s)
    {
        var sb = new StringBuilder();
        sb.Append("```trulic\nshape ").Append(s.Name);

        if (s.TraitImpls.Count > 0)
            sb.Append(" : ").Append(string.Join(", ", s.TraitImpls.Select(t => t.Name)));

        sb.AppendLine();

        foreach (var field in s.Fields)
            sb.Append("  ").Append(field.Name).Append(": ").AppendLine(field.Type.Name);

        sb.Append("```");
        AppendDocComment(sb, s.Doc);
        return sb.ToString();
    }

    private static string FormatUnion(UnionDecl u)
    {
        var sb = new StringBuilder();
        sb.Append("```trulic\nunion ").AppendLine(u.Name);

        foreach (var v in u.Variants)
        {
            sb.Append("  ").Append(v.Name);
            if (v.Fields.Count > 0)
                sb.Append('(').Append(string.Join(", ",
                    v.Fields.Select(f => $"{f.Name}: {f.Type.Name}"))).Append(')');
            sb.AppendLine();
        }

        sb.Append("```");
        AppendDocComment(sb, u.Doc);
        return sb.ToString();
    }

    private static string FormatEnum(EnumDecl en)
    {
        var sb = new StringBuilder();
        sb.Append("```trulic\nenum ").AppendLine(en.Name);

        foreach (var m in en.Members)
        {
            sb.Append("  ").Append(m.Name);
            if (m.Discriminant is { } discriminant)
                sb.Append(" = ").Append(discriminant.ToString(System.Globalization.CultureInfo.InvariantCulture));
            if (m.Alias is not null)
                sb.Append(" as \"").Append(m.Alias.Replace("\\", "\\\\").Replace("\"", "\\\"")).Append('"');
            sb.AppendLine();
        }

        sb.Append("```");
        AppendDocComment(sb, en.Doc);
        return sb.ToString();
    }

    private static string FormatError(ErrorDecl e)
    {
        var sb = new StringBuilder();
        sb.Append("```trulic\nerror ").AppendLine(e.Name);

        foreach (var v in e.Variants)
        {
            sb.Append("  ").Append(v.Name);
            if (v.Fields.Count > 0)
                sb.Append('(').Append(string.Join(", ",
                    v.Fields.Select(f => $"{f.Name}: {f.Type.Name}"))).Append(')');
            sb.AppendLine();
        }

        sb.Append("```");
        AppendDocComment(sb, e.Doc);
        return sb.ToString();
    }

    private static string FormatTrait(TraitDecl t)
    {
        var sb = new StringBuilder();
        sb.Append("```trulic\ntrait ").AppendLine(t.Name);

        foreach (var field in t.Fields)
            sb.Append("  ").Append(field.Name).Append(": ").AppendLine(field.Type.Name);

        sb.Append("```");
        AppendDocComment(sb, t.Doc);
        return sb.ToString();
    }

    private static string FormatTypeAlias(TypeAliasDecl a)
    {
        var sb = new StringBuilder();
        sb.Append("```trulic\ntype ").Append(a.Name).Append(": ").AppendLine(a.BaseType.Name);
        sb.Append("```");
        AppendDocComment(sb, a.Doc);
        return sb.ToString();
    }

    private static string FormatFunction(FunctionDecl f)
    {
        var sb = new StringBuilder();
        sb.Append("```trulic\n");
        sb.Append(f.Kind.ToString().ToLowerInvariant()).Append(' ').Append(f.Name);
        sb.Append('(');
        sb.Append(string.Join(", ", f.Params.Select(p => $"{p.Name}: {p.Type.Name}")));
        sb.Append("): ").Append(f.ReturnType.Name);

        if (f.Rejects is not null)
            sb.Append(" rejects ").Append(f.Rejects.Name);

        sb.AppendLine();
        sb.Append("```");
        AppendDocComment(sb, f.Doc);
        return sb.ToString();
    }

    private static string FormatTag(TagDecl tag)
    {
        var sb = new StringBuilder();
        sb.Append("```trulic\ntag ").Append(tag.Name);

        if (tag.Propagates)
            sb.Append(" propagates");

        if (tag.Blocks.Count > 0)
            sb.Append(" blocks ").Append(string.Join(", ", tag.Blocks));

        sb.AppendLine();
        sb.Append("```");
        return sb.ToString();
    }

    private static string FormatProjection(ProjectionDecl p)
    {
        var sb = new StringBuilder();
        sb.Append("```trulic\nprojection ").Append(p.Name);
        sb.Append(" handles ").Append(p.EventUnion.Name);
        // #370: the declared error channel is part of the projection's contract.
        if (p.Rejects is not null)
            sb.Append(" rejects ").Append(p.Rejects.Name);
        sb.AppendLine();
        sb.Append("```");
        return sb.ToString();
    }

    private static void AppendDocComment(StringBuilder sb, DocComment? doc)
    {
        if (doc is not null)
        {
            sb.AppendLine();
            sb.AppendLine("---");
            sb.AppendLine(doc.Text.Trim());
        }
    }
}
