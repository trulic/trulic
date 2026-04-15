using System.IO;
using System.Text;
using System.Text.Json;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;

namespace Trulic.Compiler.CodeGen;

/// <summary>
/// Emits structured JSON documentation from analyzed modules.
/// v0.4: living documentation for governance tools.
/// </summary>
public static class DocumentationJsonEmitter
{
    private static readonly JsonWriterOptions WriterOptions = new()
    {
        Indented = true,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    /// <summary>
    /// Emit JSON documentation for the given modules.
    /// </summary>
    /// <param name="modules">Modules to render.</param>
    /// <param name="result">Analysis result (reserved for diagnostics/graph proofs in future versions).</param>
    /// <param name="timestamp">Explicit timestamp for the <c>generatedAt</c> field, or <c>null</c> to use <see cref="DateTimeOffset.UtcNow"/>.</param>
    /// <param name="omitTimestamp">
    /// When <c>true</c>, the <c>generatedAt</c> field is not written at all. Callers that
    /// commit the artifact to source control (e.g., <c>docs/generated/</c>) should set this
    /// so regeneration produces byte-identical output.
    /// </param>
    public static string Emit(
        IReadOnlyList<ModuleDecl> modules,
        AnalysisResult result,
        DateTimeOffset? timestamp = null,
        bool omitTimestamp = false)
    {
        _ = result; // Reserved for future use (e.g., diagnostics/graph proofs in documentation JSON)
        var ts = timestamp ?? DateTimeOffset.UtcNow;

        using var stream = new MemoryStream();
        using (var w = new Utf8JsonWriter(stream, WriterOptions))
        {
            w.WriteStartObject();
            w.WriteString("version", "0.4");
            if (!omitTimestamp)
                w.WriteString("generatedAt", ts.ToString("O"));

            w.WriteStartArray("modules");
            foreach (var module in modules)
                WriteModule(w, module);
            w.WriteEndArray();

            w.WriteEndObject();
        }

        return Encoding.UTF8.GetString(stream.GetBuffer(), 0, (int)stream.Length);
    }

    private static void WriteModule(Utf8JsonWriter w, ModuleDecl module)
    {
        w.WriteStartObject();
        w.WriteString("name", module.Name);

        if (module.Rationale is not null)
            w.WriteString("rationale", module.Rationale.Text.Trim());

        // Tags
        var tags = module.Declarations.OfType<TagDecl>().ToList();
        w.WriteStartArray("tags");
        foreach (var tag in tags)
            WriteTag(w, tag);
        w.WriteEndArray();

        // Types
        var types = module.Declarations.OfType<TypeAliasDecl>().ToList();
        w.WriteStartArray("types");
        foreach (var t in types)
        {
            w.WriteStartObject();
            w.WriteString("name", t.Name);
            WriteDoc(w, t.Doc);
            w.WriteString("baseType", t.BaseType.Format());
            w.WriteEndObject();
        }
        w.WriteEndArray();

        // Traits
        var traits = module.Declarations.OfType<TraitDecl>().ToList();
        w.WriteStartArray("traits");
        foreach (var t in traits)
            WriteTrait(w, t);
        w.WriteEndArray();

        // Unions
        var unions = module.Declarations.OfType<UnionDecl>().ToList();
        w.WriteStartArray("unions");
        foreach (var u in unions)
            WriteUnion(w, u);
        w.WriteEndArray();

        // Errors
        var errors = module.Declarations.OfType<ErrorDecl>().ToList();
        w.WriteStartArray("errors");
        foreach (var e in errors)
            WriteError(w, e);
        w.WriteEndArray();

        // Shapes
        var shapes = module.Declarations.OfType<ShapeDecl>().ToList();
        w.WriteStartArray("shapes");
        foreach (var s in shapes)
            WriteShape(w, s);
        w.WriteEndArray();

        // Entities
        var entities = module.Declarations.OfType<EntityDecl>().ToList();
        w.WriteStartArray("entities");
        foreach (var e in entities)
            WriteEntity(w, e);
        w.WriteEndArray();

        // Functions
        var functions = module.Declarations.OfType<FunctionDecl>().ToList();
        w.WriteStartArray("functions");
        foreach (var f in functions)
            WriteFunction(w, f);
        w.WriteEndArray();

        w.WriteEndObject();
    }

    /// <summary>
    /// Writes a <c>docs</c> string property when a <see cref="DocComment"/> is present
    /// and its normalized text is non-empty. Emitting <c>"docs": ""</c> is avoided so the
    /// JSON artifact stays honest about which nodes actually carry documentation.
    /// </summary>
    private static void WriteDoc(Utf8JsonWriter w, DocComment? doc)
    {
        if (doc is null) return;
        var cleaned = DocCommentNormalizer.Normalize(doc.Text);
        if (cleaned.Length == 0) return;
        w.WriteString("docs", cleaned);
    }

    private static void WriteTrait(Utf8JsonWriter w, TraitDecl trait)
    {
        w.WriteStartObject();
        w.WriteString("name", trait.Name);
        WriteDoc(w, trait.Doc);
        w.WriteStartArray("fields");
        foreach (var f in trait.Fields)
            WriteField(w, f);
        w.WriteEndArray();
        w.WriteEndObject();
    }

    private static void WriteTag(Utf8JsonWriter w, TagDecl tag)
    {
        w.WriteStartObject();
        w.WriteString("name", tag.Name);
        w.WriteBoolean("propagates", tag.Propagates);
        if (tag.Blocks.Count > 0)
        {
            w.WriteStartArray("blocks");
            foreach (var b in tag.Blocks)
                w.WriteStringValue(b);
            w.WriteEndArray();
        }
        w.WriteEndObject();
    }

    private static void WriteVariants(Utf8JsonWriter w, IReadOnlyList<UnionVariant> variants)
    {
        w.WriteStartArray("variants");
        foreach (var v in variants)
        {
            w.WriteStartObject();
            w.WriteString("name", v.Name);
            WriteDoc(w, v.Doc);
            if (v.Fields.Count > 0)
            {
                w.WriteStartArray("fields");
                foreach (var f in v.Fields)
                    WriteField(w, f);
                w.WriteEndArray();
            }
            w.WriteEndObject();
        }
        w.WriteEndArray();
    }

    /// <summary>
    /// Writes a field object including name, type, optional docs, and tag list.
    /// Shared between shapes, entities, traits, and union/error variants.
    /// </summary>
    private static void WriteField(Utf8JsonWriter w, FieldDecl field)
    {
        w.WriteStartObject();
        w.WriteString("name", field.Name);
        w.WriteString("type", field.Type.Format());
        WriteDoc(w, field.Doc);
        if (field.Tags.Count > 0)
        {
            w.WriteStartArray("tags");
            foreach (var t in field.Tags)
                w.WriteStringValue(t.Name);
            w.WriteEndArray();
        }
        w.WriteEndObject();
    }

    private static void WriteUnion(Utf8JsonWriter w, UnionDecl union)
    {
        w.WriteStartObject();
        w.WriteString("name", union.Name);
        WriteDoc(w, union.Doc);
        WriteVariants(w, union.Variants);
        w.WriteEndObject();
    }

    private static void WriteError(Utf8JsonWriter w, ErrorDecl error)
    {
        w.WriteStartObject();
        w.WriteString("name", error.Name);
        WriteDoc(w, error.Doc);
        WriteVariants(w, error.Variants);
        w.WriteEndObject();
    }

    private static void WriteShape(Utf8JsonWriter w, ShapeDecl shape)
    {
        w.WriteStartObject();
        w.WriteString("name", shape.Name);
        WriteDoc(w, shape.Doc);

        if (shape.TraitImpls.Count > 0)
        {
            w.WriteStartArray("traits");
            foreach (var t in shape.TraitImpls)
                w.WriteStringValue(t.Format());
            w.WriteEndArray();
        }

        // Fields
        w.WriteStartArray("fields");
        foreach (var f in shape.Fields)
            WriteField(w, f);
        w.WriteEndArray();

        // Examples
        w.WriteStartArray("examples");
        foreach (var ex in shape.Examples)
        {
            w.WriteStartObject();
            w.WriteString("name", ex.Name);
            w.WriteEndObject();
        }
        w.WriteEndArray();

        // Transition graph
        if (shape.Transitions is not null)
            WriteTransitionGraph(w, shape.Transitions);
        else
            w.WriteNull("transitionGraph");

        w.WriteEndObject();
    }

    private static void WriteEntity(Utf8JsonWriter w, EntityDecl entity)
    {
        w.WriteStartObject();
        w.WriteString("name", entity.Name);
        WriteDoc(w, entity.Doc);

        if (entity.TraitImpls.Count > 0)
        {
            w.WriteStartArray("traits");
            foreach (var t in entity.TraitImpls)
                w.WriteStringValue(t.Format());
            w.WriteEndArray();
        }

        // Identity fields — delegate to the shared analyzer helper (single source of truth)
        var identityFields = EntityIdentityAnalyzer.ResolveForCodeGen(entity);

        w.WriteStartArray("identityFields");
        foreach (var id in identityFields)
            w.WriteStringValue(id);
        w.WriteEndArray();

        // Fields
        w.WriteStartArray("fields");
        foreach (var f in entity.Fields)
            WriteField(w, f);
        w.WriteEndArray();

        // Examples
        w.WriteStartArray("examples");
        foreach (var ex in entity.Examples)
        {
            w.WriteStartObject();
            w.WriteString("name", ex.Name);
            w.WriteEndObject();
        }
        w.WriteEndArray();

        // Transition graph
        if (entity.Transitions is not null)
            WriteTransitionGraph(w, entity.Transitions);
        else
            w.WriteNull("transitionGraph");

        w.WriteEndObject();
    }

    private static void WriteTransitionGraph(Utf8JsonWriter w, TransitionsBlock transitions)
    {
        w.WriteStartObject("transitionGraph");

        // Transitions
        w.WriteStartArray("transitions");
        foreach (var entry in transitions.Entries)
        {
            foreach (var arrow in entry.Arrows)
            {
                var target = arrow.TargetVariant switch
                {
                    IdentifierExpr id => id.Name,
                    QualifiedIdentifierExpr qid => qid.Parts[qid.Parts.Count - 1],
                    _ => "Unknown"
                };
                foreach (var source in arrow.SourceVariants)
                {
                    w.WriteStartObject();
                    w.WriteString("from", source);
                    w.WriteString("to", target);
                    w.WriteString("name", entry.Name);
                    w.WriteEndObject();
                }
            }
        }
        w.WriteEndArray();

        // Forbidden
        w.WriteStartArray("forbidden");
        foreach (var f in transitions.Forbidden)
        {
            foreach (var source in f.SourceVariants)
            {
                w.WriteStartObject();
                w.WriteString("from", source);
                w.WriteString("to", f.TargetVariant);
                if (f.Because is not null)
                    w.WriteString("reason", f.Because);
                w.WriteEndObject();
            }
        }
        w.WriteEndArray();

        w.WriteEndObject();
    }

    private static void WriteFunction(Utf8JsonWriter w, FunctionDecl func)
    {
        w.WriteStartObject();
        w.WriteString("name", func.Name);
        WriteDoc(w, func.Doc);
        w.WriteString("kind", func.Kind.ToString().ToLowerInvariant());
        w.WriteString("returns", func.ReturnType.Format());

        // Fulfills from function and verify blocks
        var allFulfills = func.Fulfills.Concat(func.VerifyBlocks.SelectMany(v => v.Fulfills)).Distinct().ToList();
        if (allFulfills.Count > 0)
        {
            w.WriteStartArray("fulfills");
            foreach (var f in allFulfills)
                w.WriteStringValue(f);
            w.WriteEndArray();
        }

        // Verifications
        w.WriteStartArray("verifications");
        foreach (var v in func.VerifyBlocks)
        {
            w.WriteStartObject();
            w.WriteString("name", v.Name);
            w.WriteNumber("assertions", v.Assertions.Count);
            if (v.Fulfills.Count > 0)
            {
                w.WriteStartArray("fulfills");
                foreach (var f in v.Fulfills)
                    w.WriteStringValue(f);
                w.WriteEndArray();
            }
            w.WriteEndObject();
        }
        w.WriteEndArray();

        w.WriteEndObject();
    }
}
