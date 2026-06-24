using System.IO;
using System.Text;
using System.Text.Json;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;

namespace Trulic.Compiler.CodeGen;

/// <summary>
/// Emits structured JSON documentation from analyzed modules.
/// v0.6: adds top-level <c>requirements</c> and <c>tagGovernance</c>
/// views so renderers can produce Requirements Coverage and Tag
/// Governance pages without traversing the per-module bodies.
/// </summary>
public static class DocumentationJsonEmitter
{
    internal const string ArtifactVersion = "0.11";

    private static readonly JsonWriterOptions WriterOptions = new()
    {
        Indented = true,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    /// <summary>
    /// Emit JSON documentation for the given modules.
    /// </summary>
    /// <param name="modules">Modules to render.</param>
    /// <param name="result">Analysis result. Accepted for API stability; the cross-module reference index is derived from the module ASTs directly because <c>SemanticAnalyzer.Analyze</c> returns only the first module's symbol table, which would make edge resolution order-dependent.</param>
    /// <param name="timestamp">Explicit timestamp for the <c>generatedAt</c> field, or <c>null</c> to use <see cref="DateTimeOffset.UtcNow"/>.</param>
    /// <param name="omitTimestamp">
    /// When <c>true</c>, the <c>generatedAt</c> field is not written at all. Callers that
    /// commit the artifact to source control (e.g., <c>docs/generated/</c>) should set this
    /// so regeneration produces byte-identical output.
    /// </param>
    /// <param name="config">
    /// Project config supplying the <c>namespace_prefix</c> (#306) so the
    /// per-module <c>emitNamespace</c> field reflects the namespace generated
    /// C# actually lands in. Null when no <c>trulic.json</c> applies.
    /// </param>
    public static string Emit(
        IReadOnlyList<ModuleDecl> modules,
        AnalysisResult result,
        DateTimeOffset? timestamp = null,
        bool omitTimestamp = false,
        Config.TrulicProjectConfig? config = null,
        IReadOnlyDictionary<string, string>? verificationStatus = null)
    {
        _ = result;
        var ts = timestamp ?? DateTimeOffset.UtcNow;

        using var stream = new MemoryStream();
        using (var w = new Utf8JsonWriter(stream, WriterOptions))
        {
            w.WriteStartObject();
            w.WriteString("version", ArtifactVersion);
            if (!omitTimestamp)
                w.WriteString("generatedAt", ts.ToString("O"));

            // Cross-module extern-taint, computed once: surfaces the
            // per-function `reachesExtern` flag (a proof on such a function is
            // TRULIC3013, undischargeable symbolically — #280).
            var externTaint = ExternTaintAnalyzer.Analyze(modules);

            // #380: the effective error surface includes variants codegen
            // injects — `Unexpected` into any union an extern rejects, and
            // `InvalidState` (#415) into any union a transition block rejects.
            // Computed across all modules so a union shared by externs in
            // different modules still shows the injected variant. The doc
            // artifact must agree with codegen, or the verified contract
            // understates the real error surface.
            var allFunctions = modules
                .SelectMany(m => m.Declarations.OfType<FunctionDecl>())
                .ToList();
            var transitionUnions = TransitionRejections.CollectUnions(modules);
            var facadeUnions = FacadeRejections.CollectUnions(modules);

            w.WriteStartArray("modules");
            foreach (var module in modules)
                WriteModule(w, module, externTaint, config, allFunctions, transitionUnions, facadeUnions, verificationStatus);
            w.WriteEndArray();

            WriteReferenceIndex(w, modules);
            WriteRequirements(w, modules);
            WriteTagGovernance(w, modules);

            w.WriteEndObject();
        }

        return Encoding.UTF8.GetString(stream.GetBuffer(), 0, (int)stream.Length);
    }

    /// <summary>Writes the <c>referenceIndex</c> array: one entry per
    /// cross-module type reference, ordered by <c>(module, name)</c>.
    /// Always emitted (empty array when no cross-module references exist)
    /// so the top-level shape is predictable for consumers.</summary>
    private static void WriteReferenceIndex(
        Utf8JsonWriter w,
        IReadOnlyList<ModuleDecl> modules)
    {
        var edges = CrossModuleGraph.Build(modules);
        w.WriteStartArray("referenceIndex");
        foreach (var edge in edges)
        {
            w.WriteStartObject();
            w.WriteString("module", edge.Module);
            w.WriteString("name", edge.Name);
            w.WriteStartArray("referencedBy");
            foreach (var referrer in edge.ReferencedBy)
                w.WriteStringValue(referrer);
            w.WriteEndArray();
            w.WriteEndObject();
        }
        w.WriteEndArray();
    }

    /// <summary>Writes the top-level <c>requirements</c> array: one
    /// entry per unique <c>REQ-*</c> identifier referenced by a
    /// <c>fulfills</c> annotation anywhere in the module graph. Each
    /// entry lists every function, verification, or transition that
    /// claims to fulfil it. Sorted deterministically so the
    /// <c>--deterministic</c> CLI path stays byte-stable.</summary>
    private static void WriteRequirements(Utf8JsonWriter w, IReadOnlyList<ModuleDecl> modules)
    {
        var entries = GovernanceViews.BuildRequirements(modules);
        w.WriteStartArray("requirements");
        foreach (var entry in entries)
        {
            w.WriteStartObject();
            w.WriteString("id", entry.Id);
            w.WriteStartArray("fulfilledBy");
            foreach (var anchor in entry.FulfilledBy)
            {
                w.WriteStartObject();
                w.WriteString("module", anchor.Module);
                w.WriteString("kind", anchor.Kind);
                if (anchor.Function.Length > 0)
                    w.WriteString("function", anchor.Function);
                if (anchor.Verification is not null)
                    w.WriteString("verification", anchor.Verification);
                if (anchor.Proof is not null)
                    w.WriteString("proof", anchor.Proof);
                if (anchor.Conjecture is not null)
                    w.WriteString("conjecture", anchor.Conjecture);
                if (anchor.Shape is not null)
                    w.WriteString("shape", anchor.Shape);
                if (anchor.Transition is not null)
                    w.WriteString("transition", anchor.Transition);
                w.WriteEndObject();
            }
            w.WriteEndArray();
            w.WriteEndObject();
        }
        w.WriteEndArray();
    }

    /// <summary>Writes the top-level <c>tagGovernance</c> array: one
    /// entry per tag name the module graph mentions, combining the
    /// tag's declaration (may be absent — tags applied without
    /// declaration are still surfaced so drift is visible), every
    /// application site, and the functions a propagating tag flows
    /// through.</summary>
    private static void WriteTagGovernance(Utf8JsonWriter w, IReadOnlyList<ModuleDecl> modules)
    {
        var entries = GovernanceViews.BuildTagGovernance(modules);
        w.WriteStartArray("tagGovernance");
        foreach (var entry in entries)
        {
            w.WriteStartObject();
            w.WriteString("name", entry.Name);

            w.WriteStartArray("declaredIn");
            foreach (var d in entry.DeclaredIn)
            {
                w.WriteStartObject();
                w.WriteString("module", d.Module);
                w.WriteBoolean("propagates", d.Propagates);
                w.WriteStartArray("blocks");
                foreach (var b in d.Blocks) w.WriteStringValue(b);
                w.WriteEndArray();
                w.WriteEndObject();
            }
            w.WriteEndArray();

            w.WriteStartArray("appliedTo");
            foreach (var s in entry.AppliedTo)
            {
                w.WriteStartObject();
                w.WriteString("module", s.Module);
                w.WriteString("target", s.Target);
                w.WriteString("owner", s.Owner);
                if (s.Field is not null)
                    w.WriteString("field", s.Field);
                w.WriteEndObject();
            }
            w.WriteEndArray();

            w.WriteStartArray("propagatesThrough");
            foreach (var fn in entry.PropagatesThrough)
                w.WriteStringValue(fn);
            w.WriteEndArray();

            w.WriteEndObject();
        }
        w.WriteEndArray();
    }

    private static void WriteModule(
        Utf8JsonWriter w, ModuleDecl module, ExternTaintAnalyzer externTaint,
        Config.TrulicProjectConfig? config,
        IReadOnlyList<FunctionDecl> allFunctions,
        HashSet<string> transitionUnions,
        HashSet<string> facadeUnions,
        IReadOnlyDictionary<string, string>? verificationStatus = null)
    {
        w.WriteStartObject();
        w.WriteString("name", module.Name);
        w.WriteBoolean("isExtern", module.IsExtern);

        // #306: the C# namespace generated code lands in, present only when a
        // namespace prefix moves it away from the module name. The module
        // `name` above stays the doc-artifact identity either way.
        var emitNamespace = EmitNamespaceResolver.Resolve(module, config);
        if (!string.Equals(emitNamespace, module.Name, StringComparison.Ordinal))
            w.WriteString("emitNamespace", emitNamespace);

        // ADR-0005: the host C# implementation file(s) bound to an extern
        // module. Surfaced so doc readers can locate the implementation of a
        // contract; emitted only when the `impl "…"` clause is present.
        if (module.ImplPaths.Count > 0)
        {
            w.WriteStartArray("implPaths");
            foreach (var path in module.ImplPaths)
                w.WriteStringValue(path);
            w.WriteEndArray();
        }

        if (module.Rationale is not null)
            w.WriteString("rationale", module.Rationale.Text.Trim());

        // Imports — always emitted (empty array when a module has none) so
        // the shape stays predictable for consumers. `alias` is only
        // included when the module declaration specified one; `symbols` is
        // only included for selective imports (`import Foo.Bar { Type, Fn }`).
        w.WriteStartArray("imports");
        foreach (var import in module.Imports)
            WriteImport(w, import);
        w.WriteEndArray();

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
            WriteTypeAlias(w, t);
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
            WriteError(w, e, allFunctions, transitionUnions.Contains(e.Name), facadeUnions.Contains(e.Name));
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
            WriteFunction(w, f, externTaint.ReachesExtern(module.Name + "." + f.Name), module.Name, verificationStatus);
        w.WriteEndArray();

        // Projections (read-side state computed from event streams)
        var projections = module.Declarations.OfType<ProjectionDecl>().ToList();
        w.WriteStartArray("projections");
        foreach (var p in projections)
            WriteProjection(w, p);
        w.WriteEndArray();

        w.WriteEndObject();
    }

    /// <summary>Writes one <c>imports[]</c> entry. <c>alias</c> is
    /// emitted only when the import explicitly declared one (via
    /// <c>import Foo.Bar as Baz</c>); downstream consumers can default
    /// the alias to the last path segment of <c>module</c> themselves.
    /// <c>symbols</c> is emitted only for selective imports so a full
    /// <c>import Foo.Bar</c> stays compact.</summary>
    private static void WriteImport(Utf8JsonWriter w, ImportDecl import)
    {
        w.WriteStartObject();
        w.WriteString("module", import.ModulePath);
        if (import.Alias is not null)
            w.WriteString("alias", import.Alias);
        if (import.TypeList.Count > 0)
        {
            w.WriteStartArray("symbols");
            foreach (var s in import.TypeList)
                w.WriteStringValue(s);
            w.WriteEndArray();
        }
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

    /// <summary>
    /// Writes a type alias entry including its constraint checks and rejection
    /// target. Each check is serialized as <c>{ condition, rejects, because? }</c>
    /// so renderers can show the real constraint instead of a bare count.
    /// </summary>
    private static void WriteTypeAlias(Utf8JsonWriter w, TypeAliasDecl t)
    {
        w.WriteStartObject();
        w.WriteString("name", t.Name);
        WriteDoc(w, t.Doc);
        w.WriteString("baseType", t.BaseType.Format());
        if (t.RejectsType is not null)
            w.WriteString("rejects", t.RejectsType.Format());
        if (t.Checks.Count > 0)
            WriteChecksArray(w, t.Checks);
        w.WriteEndObject();
    }

    /// <summary>
    /// Writes a check clause object: the formatted condition expression, the
    /// rejection expression, and (when present) the <c>because</c> rationale
    /// string. Shared between type alias checks and (future) shape/entity
    /// checks.
    /// </summary>
    private static void WriteCheckClause(Utf8JsonWriter w, CheckClause check)
    {
        w.WriteStartObject();
        w.WriteString("condition", TrulicExpressionFormatter.Format(check.Condition));
        w.WriteString("rejects", TrulicExpressionFormatter.Format(check.RejectsExpr));
        if (check.Because is not null)
            w.WriteString("because", check.Because);
        w.WriteEndObject();
    }

    /// <summary>
    /// Writes a <c>projection</c> declaration. Emits the projection name, the
    /// event union it handles, the initial state as a list of
    /// <c>{ path, value }</c> assignments, and the list of <c>when</c>
    /// handlers (event variant name, binding name, and a statement count for
    /// the body). The handler bodies themselves are not serialized — that
    /// would require a full block-to-source formatter that is out of scope
    /// for this slice.
    /// </summary>
    private static void WriteProjection(Utf8JsonWriter w, ProjectionDecl projection)
    {
        w.WriteStartObject();
        w.WriteString("name", projection.Name);
        w.WriteString("handles", projection.EventUnion.Format());

        // The parser models `init { ... }` as a Block whose Statements list
        // is always empty and whose TrailingExpr is a synthetic
        // `_Init` ConstructExpr carrying the field assignments. Pull those
        // through so downstream consumers see the real initial state.
        w.WriteStartArray("init");
        if (projection.InitBlock.TrailingExpr is ConstructExpr initCtor)
        {
            foreach (var assignment in initCtor.Assignments)
            {
                w.WriteStartObject();
                w.WriteString("path", string.Join(".", assignment.Path));
                w.WriteString("value", TrulicExpressionFormatter.Format(assignment.Value));
                w.WriteEndObject();
            }
        }
        w.WriteEndArray();

        w.WriteStartArray("handlers");
        foreach (var h in projection.Handlers)
        {
            w.WriteStartObject();
            w.WriteString("event", h.EventVariantName);
            w.WriteString("binding", h.BindingName);
            // A Block can carry a non-null TrailingExpr (implicit return). A
            // handler whose body is just `return state with { ... }` would
            // have one trailing expression and zero statements, so counting
            // only Statements.Count would report 0 for meaningful handlers.
            // Include the trailing expression so the count reflects the
            // real size of the handler body.
            w.WriteNumber("statements", h.Body.Statements.Count + (h.Body.TrailingExpr is not null ? 1 : 0));
            w.WriteEndObject();
        }
        w.WriteEndArray();

        // Verifications mirror the function shape: each verify block carries
        // a name and a list of assertions reconstructed via the shared
        // WriteVerifyAssertion helper. Surfaced unconditionally (empty array
        // when absent) so consumers see a stable schema.
        w.WriteStartArray("verifications");
        foreach (var v in projection.VerifyBlocks)
        {
            w.WriteStartObject();
            w.WriteString("name", v.Name);
            w.WriteStartArray("assertions");
            foreach (var a in v.Assertions)
                WriteVerifyAssertion(w, a);
            w.WriteEndArray();
            w.WriteEndObject();
        }
        w.WriteEndArray();

        w.WriteEndObject();
    }

    /// <summary>
    /// Writes an <c>example</c> block including its field assignments so
    /// renderers can show the real fixture values, not just the example name.
    /// Each assignment becomes a <c>{ path, value }</c> pair using the shared
    /// expression formatter.
    /// </summary>
    private static void WriteExample(Utf8JsonWriter w, ExampleBlock ex)
    {
        w.WriteStartObject();
        w.WriteString("name", ex.Name);
        if (ex.Description is not null)
            w.WriteString("description", ex.Description);
        if (ex.Assignments.Count > 0)
        {
            w.WriteStartArray("assignments");
            foreach (var a in ex.Assignments)
            {
                w.WriteStartObject();
                w.WriteString("path", string.Join(".", a.Path));
                w.WriteString("value", TrulicExpressionFormatter.Format(a.Value));
                w.WriteEndObject();
            }
            w.WriteEndArray();
        }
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
        if (tag.Fields.Count > 0)
        {
            // Typed tag parameters (e.g. `tag Owner(Name: String)`) share the
            // same field-object shape as shape/entity/trait fields so renderers
            // can treat them uniformly.
            w.WriteStartArray("fields");
            foreach (var f in tag.Fields)
                WriteField(w, f);
            w.WriteEndArray();
        }
        w.WriteEndObject();
    }

    private static void WriteVariants(
        Utf8JsonWriter w,
        IReadOnlyList<UnionVariant> variants,
        HashSet<string>? injectedNames = null)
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
            // #380: a variant codegen injects (Unexpected for extern-rejected
            // unions, InvalidState for transition-rejected unions) is part of
            // the real error surface but not the source declaration. Flag it so
            // consumers can tell the synthesized variant from the declared ones.
            if (injectedNames is not null && injectedNames.Contains(v.Name))
                w.WriteBoolean("injected", true);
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

    private static void WriteError(
        Utf8JsonWriter w,
        ErrorDecl error,
        IReadOnlyList<FunctionDecl> allFunctions,
        bool injectInvalidState,
        bool injectInvalidInput)
    {
        // #380: render the *effective* variants — declared plus any codegen
        // injects — so the doc artifact matches the emitted error surface.
        var declaredNames = new HashSet<string>(
            error.Variants.Select(v => v.Name), System.StringComparer.Ordinal);
        var effectiveVariants = ExternContracts.GetEffectiveErrorVariants(
            error.Name, error.Variants, allFunctions, injectInvalidState, injectInvalidInput);
        var injectedNames = new HashSet<string>(
            effectiveVariants.Select(v => v.Name).Where(n => !declaredNames.Contains(n)),
            System.StringComparer.Ordinal);

        w.WriteStartObject();
        w.WriteString("name", error.Name);
        WriteDoc(w, error.Doc);
        WriteVariants(w, effectiveVariants, injectedNames);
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

        // Top-level invariants (shape-wide checks). Each entry carries the
        // formatted condition, the rejection expression, and the optional
        // `because` rationale — mirrors the type-alias check shape so
        // renderers can treat them uniformly.
        if (shape.Checks.Count > 0)
            WriteChecksArray(w, shape.Checks);

        // Examples
        w.WriteStartArray("examples");
        foreach (var ex in shape.Examples)
            WriteExample(w, ex);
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

        // Top-level invariants (entity-wide checks). Same shape as type-alias
        // and shape checks so downstream renderers stay uniform.
        if (entity.Checks.Count > 0)
            WriteChecksArray(w, entity.Checks);

        // Examples
        w.WriteStartArray("examples");
        foreach (var ex in entity.Examples)
            WriteExample(w, ex);
        w.WriteEndArray();

        // Transition graph
        if (entity.Transitions is not null)
            WriteTransitionGraph(w, entity.Transitions);
        else
            w.WriteNull("transitionGraph");

        w.WriteEndObject();
    }

    /// <summary>
    /// Writes a <c>checks</c> array of <see cref="CheckClause"/> entries. Used
    /// by type aliases, shapes, entities, and transition arrows so every place
    /// a <c>check ... because ...</c> is declared round-trips through the
    /// documentation pipeline with identical shape.
    /// </summary>
    private static void WriteChecksArray(Utf8JsonWriter w, IReadOnlyList<CheckClause> checks)
    {
        w.WriteStartArray("checks");
        foreach (var check in checks)
            WriteCheckClause(w, check);
        w.WriteEndArray();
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
                var target = CommonEmitter.ResolveVariantName(arrow.TargetVariant);
                foreach (var source in arrow.SourceVariants)
                {
                    w.WriteStartObject();
                    w.WriteString("from", source);
                    w.WriteString("to", target);
                    w.WriteString("name", entry.Name);
                    // Arrow-level guards carry any `because` rationale
                    // attached to a transition check. Emit them alongside
                    // the edge so consumers can show "why" next to "what".
                    if (arrow.Checks.Count > 0)
                        WriteChecksArray(w, arrow.Checks);
                    if (arrow.Fulfills.Count > 0)
                    {
                        w.WriteStartArray("fulfills");
                        foreach (var f in arrow.Fulfills)
                            w.WriteStringValue(f);
                        w.WriteEndArray();
                    }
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

    private static void WriteFunction(
        Utf8JsonWriter w, FunctionDecl func, bool reachesExtern,
        string moduleName = "",
        IReadOnlyDictionary<string, string>? verificationStatus = null)
    {
        var targetFunction = moduleName.Length == 0 ? func.Name : moduleName + "." + func.Name;
        w.WriteStartObject();
        w.WriteString("name", func.Name);
        WriteDoc(w, func.Doc);
        w.WriteString("kind", func.Kind.ToString().ToLowerInvariant());
        // ADR-0005 visibility, surfaced only for externs (the only declaration
        // kind with a visibility concept today). `public` externs are
        // host-callable; bare externs are library-internal. Pure/contextual
        // functions omit the field and default to public for consumers.
        if (func.Kind == FunctionKind.Extern)
            w.WriteString("visibility", func.IsPublic ? "public" : "internal");
        // #280: a function whose call graph transitively reaches an extern. A
        // `proof` on it is TRULIC3013 (undischargeable symbolically); verify /
        // conjecture remain the executable obligations. Omitted when false to
        // keep the common case quiet.
        if (reachesExtern)
            w.WriteBoolean("reachesExtern", true);
        w.WriteString("returns", func.ReturnType.Format());

        // Return-type tag annotations (#117): the checked declassification
        // contract for bodied functions, the trusted output tags for externs.
        // Omitted when the function declares none.
        if (func.ReturnTags.Count > 0)
        {
            w.WriteStartArray("returnTags");
            foreach (var t in func.ReturnTags)
                w.WriteStringValue(t.Name);
            w.WriteEndArray();
        }

        // Parameters
        w.WriteStartArray("params");
        foreach (var p in func.Params)
        {
            w.WriteStartObject();
            w.WriteString("name", p.Name);
            w.WriteString("type", p.Type.Format());
            if (p.Tags.Count > 0)
            {
                w.WriteStartArray("tags");
                foreach (var t in p.Tags)
                    w.WriteStringValue(t.Name);
                w.WriteEndArray();
            }
            w.WriteEndObject();
        }
        w.WriteEndArray();

        // Rejection target (for functions that can reject domain errors)
        var effectiveRejects = ExternContracts.GetEffectiveRejects(func);
        if (effectiveRejects is not null)
            w.WriteString("rejects", effectiveRejects.Format());

        // Ambient capabilities required by contextual functions
        if (func.Capabilities.Count > 0)
        {
            w.WriteStartArray("capabilities");
            foreach (var cap in func.Capabilities)
                w.WriteStringValue(cap);
            w.WriteEndArray();
        }

        // Preconditions (check ... rejects ...)
        if (func.Checks.Count > 0)
            WriteChecksArray(w, func.Checks);

        // Fulfills from function, verify, proof, and conjecture blocks. All
        // four sites round-trip into the function-level `fulfills` so a
        // single sweep over the artifact surfaces every claim the function
        // owns; the per-block arrays below still carry the original site.
        var allFulfills = func.Fulfills
            .Concat(func.VerifyBlocks.SelectMany(v => v.Fulfills))
            .Concat(func.ProofBlocks.SelectMany(p => p.Fulfills))
            .Concat(func.ConjectureBlocks.SelectMany(c => c.Fulfills))
            .Distinct()
            .ToList();
        if (allFulfills.Count > 0)
        {
            w.WriteStartArray("fulfills");
            foreach (var f in allFulfills)
                w.WriteStringValue(f);
            w.WriteEndArray();
        }

        // Verifications — full assertion content, not just a count.
        // Each assertion is serialized as `{ inputs: [...], expected: {...} }`
        // so renderers can reconstruct the "Verified Behavior" list the
        // language reference (§2.2.3) promises.
        w.WriteStartArray("verifications");
        foreach (var v in func.VerifyBlocks)
        {
            w.WriteStartObject();
            w.WriteString("name", v.Name);
            WriteStatus(w, verificationStatus, targetFunction, DocVerificationStatus.Verify, v.Location);
            w.WriteStartArray("assertions");
            foreach (var a in v.Assertions)
                WriteVerifyAssertion(w, a);
            w.WriteEndArray();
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

        // Universal claims (§6.9) and sampled claims (§6.10). Omitted when
        // absent so existing artifacts stay byte-identical — these slots
        // only materialize on functions that actually declare them.
        if (func.ProofBlocks.Count > 0)
        {
            w.WriteStartArray("proofs");
            foreach (var p in func.ProofBlocks)
                WritePropertyBlock(w, p.Name, p.Bindings, p.Where, p.Assertions, p.Fulfills,
                    StatusFor(verificationStatus, targetFunction, DocVerificationStatus.Proof, p.Location));
            w.WriteEndArray();
        }
        if (func.ConjectureBlocks.Count > 0)
        {
            w.WriteStartArray("conjectures");
            foreach (var c in func.ConjectureBlocks)
                WritePropertyBlock(w, c.Name, c.Bindings, c.Where, c.Assertions, c.Fulfills,
                    StatusFor(verificationStatus, targetFunction, DocVerificationStatus.Conjecture, c.Location));
            w.WriteEndArray();
        }

        w.WriteEndObject();
    }

    /// <summary>
    /// Writes a <c>proof</c> or <c>conjecture</c> block — both share the
    /// same forall-bindings + optional where-clause + assertions + fulfills
    /// shape, so the JSON shape is shared too. Assertions reuse the
    /// existing <c>verifyAssertion</c> shape, with the comparison operator
    /// surfaced via the optional <c>comparisonOp</c> field on
    /// <c>expected</c> (omitted when <c>==</c> for compactness).
    /// </summary>
    private static void WritePropertyBlock(
        Utf8JsonWriter w,
        string name,
        IReadOnlyList<ForallBinding> bindings,
        AstNode? whereClause,
        IReadOnlyList<VerifyAssertion> assertions,
        IReadOnlyList<string> fulfills,
        string? status = null)
    {
        w.WriteStartObject();
        w.WriteString("name", name);
        if (status is not null)
            w.WriteString("status", status);

        w.WriteStartArray("bindings");
        foreach (var binding in bindings)
        {
            w.WriteStartObject();
            w.WriteString("name", binding.Name);
            if (binding.Type is not null)
                w.WriteString("type", binding.Type.Format());
            w.WriteEndObject();
        }
        w.WriteEndArray();

        if (whereClause is not null)
            w.WriteString("where", TrulicExpressionFormatter.Format(whereClause));

        w.WriteStartArray("assertions");
        foreach (var a in assertions)
            WriteVerifyAssertion(w, a);
        w.WriteEndArray();

        if (fulfills.Count > 0)
        {
            w.WriteStartArray("fulfills");
            foreach (var f in fulfills)
                w.WriteStringValue(f);
            w.WriteEndArray();
        }

        w.WriteEndObject();
    }

    /// <summary>
    /// The verification status for a claim, or null when no status map is
    /// supplied or it has no entry — so an AST-only artifact omits the field
    /// and stays byte-identical to before (#407).
    /// </summary>
    private static string? StatusFor(
        IReadOnlyDictionary<string, string>? verificationStatus,
        string targetFunction, string claimKind, SourceLocation location)
    {
        if (verificationStatus is null) return null;
        verificationStatus.TryGetValue(
            DocVerificationStatus.KeyFor(targetFunction, claimKind, location.Line, location.Column),
            out var status);
        return status;
    }

    private static void WriteStatus(
        Utf8JsonWriter w,
        IReadOnlyDictionary<string, string>? verificationStatus,
        string targetFunction, string claimKind, SourceLocation location)
    {
        var status = StatusFor(verificationStatus, targetFunction, claimKind, location);
        if (status is not null)
            w.WriteString("status", status);
    }

    /// <summary>
    /// Writes a single verify-block assertion. An assertion captures the
    /// inputs to the verified function and exactly one of several expected
    /// outcomes (equality value, <c>is {...}</c> pattern match,
    /// <c>rejects</c> error, <c>emits</c> event list, or a <c>tagged with</c>
    /// set). Inputs are formatted via <see cref="TrulicExpressionFormatter"/>
    /// so the emitted JSON is a faithful transcription of the source.
    /// </summary>
    private static void WriteVerifyAssertion(Utf8JsonWriter w, VerifyAssertion assertion)
    {
        w.WriteStartObject();

        w.WriteStartArray("inputs");
        foreach (var input in assertion.Inputs)
            w.WriteStringValue(TrulicExpressionFormatter.Format(input));
        w.WriteEndArray();

        w.WriteStartObject("expected");
        var expected = assertion.Expected;

        // Primary outcome kind. Compound forms like `== x emits [...]` set
        // both EqualityValue and EmitsValues on the same expectation, so we
        // pick the primary kind here and add sidecar fields below.
        if (expected.EqualityValue is not null)
        {
            w.WriteString("kind", "equality");
            w.WriteString("value", TrulicExpressionFormatter.Format(expected.EqualityValue));
            // Proof / conjecture rows carry ordering operators here; emit
            // the operator only when it differs from the verify-row default
            // so existing artifacts stay byte-identical for verify-only
            // functions.
            if (!string.Equals(expected.ComparisonOp, "==", StringComparison.Ordinal))
                w.WriteString("comparisonOp", expected.ComparisonOp);
        }
        else if (expected.PatternItems is not null)
        {
            w.WriteString("kind", "pattern");
            w.WriteStartArray("fields");
            foreach (var item in expected.PatternItems)
            {
                w.WriteStartObject();
                if (item.Field is not null)
                {
                    w.WriteString("path", string.Join(".", item.Field.Path));
                    w.WriteString("value", TrulicExpressionFormatter.Format(item.Field.Value));
                }
                else
                {
                    w.WriteString("predicate", TrulicExpressionFormatter.Format(item.Predicate!));
                }
                w.WriteEndObject();
            }
            w.WriteEndArray();
        }
        else if (expected.RejectsValue is not null)
        {
            w.WriteString("kind", "rejects");
            w.WriteString("value", TrulicExpressionFormatter.Format(expected.RejectsValue));
        }
        else
        {
            w.WriteString("kind", "unknown");
        }

        // Sidecars — always checked, independent of the primary kind so
        // `== x emits [...]` and `is x tagged [@A]` don't silently drop
        // information.
        if (expected.EmitsValues is not null)
        {
            w.WriteStartArray("emits");
            foreach (var v in expected.EmitsValues)
                w.WriteStringValue(TrulicExpressionFormatter.Format(v));
            w.WriteEndArray();
        }
        if (expected.TaggedWith is not null)
        {
            // Use the shared tag formatter so parameterized tags like
            // `@Owner(Level: 2)` round-trip with their arguments intact.
            // Consumers that need to compare or reconstruct the verified
            // expectation rely on the arg payload being preserved.
            w.WriteStartArray("taggedWith");
            foreach (var t in expected.TaggedWith)
                w.WriteStringValue(TrulicExpressionFormatter.FormatTag(t));
            w.WriteEndArray();
            // `not tagged [...]` asserts absence; the key is omitted for the
            // positive form so existing artifacts are unchanged.
            if (expected.NotTagged)
                w.WriteBoolean("notTagged", true);
        }
        w.WriteEndObject();

        w.WriteEndObject();
    }
}
