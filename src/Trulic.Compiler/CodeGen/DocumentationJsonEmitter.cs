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
    public static string Emit(
        IReadOnlyList<ModuleDecl> modules,
        AnalysisResult result,
        DateTimeOffset? timestamp = null)
    {
        _ = result; // Reserved for future use (e.g., diagnostics/graph proofs in documentation JSON)
        var ts = timestamp ?? DateTimeOffset.UtcNow;

        using var stream = new MemoryStream();
        using (var w = new Utf8JsonWriter(stream, WriterOptions))
        {
            w.WriteStartObject();
            w.WriteString("version", "0.4");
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
            w.WriteString("baseType", t.BaseType.Name);
            w.WriteEndObject();
        }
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
            if (v.Fields.Count > 0)
            {
                w.WriteStartArray("fields");
                foreach (var f in v.Fields)
                {
                    w.WriteStartObject();
                    w.WriteString("name", f.Name);
                    w.WriteString("type", f.Type.Name);
                    w.WriteEndObject();
                }
                w.WriteEndArray();
            }
            w.WriteEndObject();
        }
        w.WriteEndArray();
    }

    private static void WriteUnion(Utf8JsonWriter w, UnionDecl union)
    {
        w.WriteStartObject();
        w.WriteString("name", union.Name);
        WriteVariants(w, union.Variants);
        w.WriteEndObject();
    }

    private static void WriteError(Utf8JsonWriter w, ErrorDecl error)
    {
        w.WriteStartObject();
        w.WriteString("name", error.Name);
        WriteVariants(w, error.Variants);
        w.WriteEndObject();
    }

    private static void WriteShape(Utf8JsonWriter w, ShapeDecl shape)
    {
        w.WriteStartObject();
        w.WriteString("name", shape.Name);

        // Fields
        w.WriteStartArray("fields");
        foreach (var f in shape.Fields)
        {
            w.WriteStartObject();
            w.WriteString("name", f.Name);
            w.WriteString("type", f.Type.Name);
            if (f.Tags.Count > 0)
            {
                w.WriteStartArray("tags");
                foreach (var t in f.Tags)
                    w.WriteStringValue(t.Name);
                w.WriteEndArray();
            }
            w.WriteEndObject();
        }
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

        // Identity fields
        var identityFields = entity.ExplicitIdentityFields;
        if (identityFields is null)
        {
            var entityBase = entity.Name.Contains('<') ? entity.Name[..entity.Name.IndexOf('<')] : entity.Name;
            var candidates = entity.Fields
                .Where(f => string.Equals(f.Name, "Id", StringComparison.Ordinal)
                         || string.Equals(f.Name, entityBase + "Id", StringComparison.Ordinal))
                .Select(f => f.Name)
                .ToList();
            identityFields = candidates.Count == 1 ? candidates : Array.Empty<string>();
        }

        w.WriteStartArray("identityFields");
        foreach (var id in identityFields)
            w.WriteStringValue(id);
        w.WriteEndArray();

        // Fields
        w.WriteStartArray("fields");
        foreach (var f in entity.Fields)
        {
            w.WriteStartObject();
            w.WriteString("name", f.Name);
            w.WriteString("type", f.Type.Name);
            if (f.Tags.Count > 0)
            {
                w.WriteStartArray("tags");
                foreach (var t in f.Tags)
                    w.WriteStringValue(t.Name);
                w.WriteEndArray();
            }
            w.WriteEndObject();
        }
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
        w.WriteString("kind", func.Kind.ToString().ToLowerInvariant());
        w.WriteString("returns", func.ReturnType.Name);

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
