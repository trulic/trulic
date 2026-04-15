using System.Text;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;

namespace Trulic.Compiler.CodeGen;

/// <summary>
/// Emits human-readable Markdown documentation for a module.
/// Sibling to <see cref="DocumentationJsonEmitter"/>: the JSON is the machine
/// contract, this is the committable rendering.
/// </summary>
public static class DocumentationMarkdownEmitter
{
    /// <summary>
    /// Render a module to Markdown. The output is self-contained: it lists the
    /// module name, rationale, tags, types, traits, unions, errors, shapes,
    /// entities, and functions — each surfacing its doc comment when present.
    /// </summary>
    public static string Emit(ModuleDecl module)
    {
        var sb = new StringBuilder();
        sb.Append("# Module: ").Append(module.Name).Append("\n\n");

        if (module.Rationale is not null)
        {
            sb.Append("## Rationale\n\n");
            sb.Append("> ").Append(module.Rationale.Text.Trim().Replace("\n", "\n> ")).Append("\n\n");
        }

        var tags = module.Declarations.OfType<TagDecl>().ToList();
        if (tags.Count > 0)
            WriteTagsSection(sb, tags);

        var types = module.Declarations.OfType<TypeAliasDecl>().ToList();
        if (types.Count > 0)
            WriteTypesSection(sb, types);

        var traits = module.Declarations.OfType<TraitDecl>().ToList();
        if (traits.Count > 0)
            WriteTraitsSection(sb, traits);

        var unions = module.Declarations.OfType<UnionDecl>().ToList();
        if (unions.Count > 0)
            WriteUnionsSection(sb, unions);

        var errors = module.Declarations.OfType<ErrorDecl>().ToList();
        if (errors.Count > 0)
            WriteErrorsSection(sb, errors);

        var shapes = module.Declarations.OfType<ShapeDecl>().ToList();
        if (shapes.Count > 0)
            WriteShapesSection(sb, shapes, unions);

        var entities = module.Declarations.OfType<EntityDecl>().ToList();
        if (entities.Count > 0)
            WriteEntitiesSection(sb, entities, unions);

        var functions = module.Declarations.OfType<FunctionDecl>().ToList();
        if (functions.Count > 0)
            WriteFunctionsSection(sb, functions);

        return sb.ToString();
    }

    // -------------------------------------------------------------------------
    // Sections
    // -------------------------------------------------------------------------

    private static void WriteTagsSection(StringBuilder sb, List<TagDecl> tags)
    {
        sb.Append("## Tags\n\n");
        sb.Append("| Tag | Propagates | Blocks |\n");
        sb.Append("|-----|:---------:|--------|\n");
        foreach (var t in tags)
        {
            var blocks = t.Blocks.Count == 0 ? "—" : string.Join(", ", t.Blocks);
            sb.Append("| `@").Append(t.Name).Append("` | ")
              .Append(t.Propagates ? "yes" : "no").Append(" | ")
              .Append(blocks).Append(" |\n");
        }
        sb.Append('\n');
    }

    private static void WriteTypesSection(StringBuilder sb, List<TypeAliasDecl> types)
    {
        sb.Append("## Types\n\n");
        foreach (var t in types)
        {
            sb.Append("### `").Append(t.Name).Append("`\n\n");
            WriteDoc(sb, t.Doc);
            sb.Append("**Base type:** `").Append(t.BaseType.Format()).Append("`\n\n");
            if (t.Checks.Count > 0)
            {
                sb.Append("**Checks:** ").Append(t.Checks.Count).Append("\n\n");
            }
        }
    }

    private static void WriteTraitsSection(StringBuilder sb, List<TraitDecl> traits)
    {
        sb.Append("## Traits\n\n");
        foreach (var t in traits)
        {
            sb.Append("### `").Append(t.Name).Append("`\n\n");
            WriteDoc(sb, t.Doc);
            if (t.Fields.Count > 0)
                WriteFieldsTable(sb, t.Fields);
        }
    }

    private static void WriteUnionsSection(StringBuilder sb, List<UnionDecl> unions)
    {
        sb.Append("## Unions\n\n");
        foreach (var u in unions)
        {
            sb.Append("### `").Append(u.Name).Append("`\n\n");
            WriteDoc(sb, u.Doc);
            WriteVariantList(sb, u.Variants);
        }
    }

    private static void WriteErrorsSection(StringBuilder sb, List<ErrorDecl> errors)
    {
        sb.Append("## Errors\n\n");
        foreach (var e in errors)
        {
            sb.Append("### `").Append(e.Name).Append("`\n\n");
            WriteDoc(sb, e.Doc);
            WriteVariantList(sb, e.Variants);
        }
    }

    private static void WriteShapesSection(StringBuilder sb, List<ShapeDecl> shapes, List<UnionDecl> unionsInModule)
    {
        sb.Append("## Shapes\n\n");
        foreach (var s in shapes)
        {
            sb.Append("### `").Append(s.Name).Append("`\n\n");
            WriteDoc(sb, s.Doc);
            if (s.TraitImpls.Count > 0)
                sb.Append("**Implements:** ").Append(string.Join(", ", s.TraitImpls.Select(t => $"`{t.Format()}`"))).Append("\n\n");
            if (s.Fields.Count > 0)
                WriteFieldsTable(sb, s.Fields);
            if (s.Examples.Count > 0)
                WriteExamplesLine(sb, s.Examples);
            if (s.Transitions is not null)
                WriteTransitionDiagram(sb, s.Transitions, unionsInModule.FirstOrDefault());
        }
    }

    private static void WriteEntitiesSection(StringBuilder sb, List<EntityDecl> entities, List<UnionDecl> unionsInModule)
    {
        sb.Append("## Entities\n\n");
        foreach (var e in entities)
        {
            sb.Append("### `").Append(e.Name).Append("`\n\n");
            WriteDoc(sb, e.Doc);
            if (e.TraitImpls.Count > 0)
                sb.Append("**Implements:** ").Append(string.Join(", ", e.TraitImpls.Select(t => $"`{t.Format()}`"))).Append("\n\n");

            var identity = EntityIdentityAnalyzer.ResolveForCodeGen(e);
            if (identity.Count > 0)
                sb.Append("**Identity:** ").Append(string.Join(", ", identity.Select(id => $"`{id}`"))).Append("\n\n");

            if (e.Fields.Count > 0)
                WriteFieldsTable(sb, e.Fields);
            if (e.Examples.Count > 0)
                WriteExamplesLine(sb, e.Examples);
            if (e.Transitions is not null)
                WriteTransitionDiagram(sb, e.Transitions, unionsInModule.FirstOrDefault());
        }
    }

    private static void WriteFunctionsSection(StringBuilder sb, List<FunctionDecl> functions)
    {
        sb.Append("## Functions\n\n");
        foreach (var f in functions)
        {
            var paramList = string.Join(", ", f.Params.Select(p => $"{p.Name}: {p.Type.Format()}"));
            sb.Append("### `").Append(f.Kind.ToString().ToLowerInvariant()).Append(' ')
              .Append(f.Name).Append('(').Append(paramList).Append("): ").Append(f.ReturnType.Format()).Append("`\n\n");

            WriteDoc(sb, f.Doc);

            var allFulfills = f.Fulfills.Concat(f.VerifyBlocks.SelectMany(v => v.Fulfills)).Distinct().ToList();
            if (allFulfills.Count > 0)
                sb.Append("**Fulfills:** ").Append(string.Join(", ", allFulfills.Select(x => $"`{x}`"))).Append("\n\n");

            if (f.VerifyBlocks.Count > 0)
            {
                sb.Append("**Verified behaviors:**\n\n");
                foreach (var v in f.VerifyBlocks)
                {
                    sb.Append("- ").Append(v.Name)
                      .Append(" (").Append(v.Assertions.Count)
                      .Append(v.Assertions.Count == 1 ? " assertion" : " assertions").Append(")\n");
                }
                sb.Append('\n');
            }
        }
    }

    // -------------------------------------------------------------------------
    // Helpers
    // -------------------------------------------------------------------------

    private static void WriteDoc(StringBuilder sb, DocComment? doc)
    {
        if (doc is null) return;
        var cleaned = DocCommentNormalizer.Normalize(doc.Text);
        if (cleaned.Length == 0) return;
        sb.Append(cleaned).Append("\n\n");
    }

    private static void WriteFieldsTable(StringBuilder sb, IReadOnlyList<FieldDecl> fields)
    {
        sb.Append("| Field | Type | Tags | Description |\n");
        sb.Append("|-------|------|------|-------------|\n");
        foreach (var f in fields)
        {
            var tagList = f.Tags.Count == 0 ? "—" : string.Join(" ", f.Tags.Select(t => $"`@{t.Name}`"));
            var desc = f.Doc is null ? "—" : EscapeCell(SummarizeDoc(f.Doc));
            sb.Append("| `").Append(f.Name).Append("` | `").Append(f.Type.Format()).Append("` | ")
              .Append(tagList).Append(" | ").Append(desc).Append(" |\n");
        }
        sb.Append('\n');
    }

    private static void WriteVariantList(StringBuilder sb, IReadOnlyList<UnionVariant> variants)
    {
        foreach (var v in variants)
        {
            sb.Append("- **`").Append(v.Name).Append('`');
            if (v.Fields.Count > 0)
            {
                sb.Append('(').Append(string.Join(", ", v.Fields.Select(f => $"{f.Name}: {f.Type.Format()}"))).Append(')');
            }
            sb.Append("**");
            if (v.Doc is not null)
            {
                sb.Append(" — ").Append(EscapeCell(SummarizeDoc(v.Doc)));
            }
            sb.Append('\n');
        }
        sb.Append('\n');
    }

    private static void WriteExamplesLine(StringBuilder sb, IReadOnlyList<ExampleBlock> examples)
    {
        sb.Append("**Examples:** ")
          .Append(string.Join(", ", examples.Select(e => $"`{e.Name}`")))
          .Append("\n\n");
    }

    private static void WriteTransitionDiagram(StringBuilder sb, TransitionsBlock transitions, UnionDecl? statusUnion)
    {
        if (transitions.Entries.Count == 0 && transitions.Forbidden.Count == 0)
            return;

        // If we don't have the real status union, synthesize a trivial placeholder
        // so MermaidEmitter can run — its reference is currently only reserved.
        var unionForDiagram = statusUnion
            ?? new UnionDecl("__unknown__", Array.Empty<string>(), Array.Empty<UnionVariant>(), null, transitions.Location);

        var mermaid = MermaidEmitter.Emit(
            new ShapeDecl(
                "__diagram__",
                Array.Empty<string>(),
                Array.Empty<TypeRef>(),
                Array.Empty<FieldDecl>(),
                Array.Empty<CheckClause>(),
                transitions,
                Array.Empty<ExampleBlock>(),
                Array.Empty<TagApplication>(),
                Array.Empty<ImplementBlock>(),
                null,
                transitions.Location),
            unionForDiagram);

        if (string.IsNullOrWhiteSpace(mermaid))
            return;

        sb.Append("**State transitions:**\n\n");
        sb.Append("```mermaid\n").Append(mermaid);
        // Guaranteed non-whitespace by the IsNullOrWhiteSpace check above; just
        // ensure the closing fence sits on its own line.
        if (mermaid[mermaid.Length - 1] != '\n') sb.Append('\n');
        sb.Append("```\n\n");
    }

    /// <summary>
    /// Produces a single-line summary of a doc comment for use in Markdown table cells.
    /// Normalizes leading whitespace via the shared helper, then flattens any
    /// internal whitespace into single spaces in a single linear pass.
    /// </summary>
    private static string SummarizeDoc(DocComment doc)
    {
        var normalized = DocCommentNormalizer.Normalize(doc.Text);
        if (normalized.Length == 0) return normalized;

        var sb = new StringBuilder(normalized.Length);
        var previousWasWhitespace = false;

        foreach (var ch in normalized)
        {
            if (char.IsWhiteSpace(ch))
            {
                if (!previousWasWhitespace)
                {
                    sb.Append(' ');
                    previousWasWhitespace = true;
                }
                continue;
            }

            sb.Append(ch);
            previousWasWhitespace = false;
        }

        return sb.ToString();
    }

    private static string EscapeCell(string s) =>
        s.Replace("|", "\\|");
}
