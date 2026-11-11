using System.IO;
using System.Text;
using System.Text.Json;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Analysis.Binding;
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
    internal const string ArtifactVersion = "0.33";

    internal const string NumericModel = "exact-rational-v1";

    private static readonly JsonWriterOptions WriterOptions = new()
    {
        Indented = true,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    /// <summary>
    /// Emit JSON documentation for the given modules.
    /// </summary>
    /// <param name="modules">Modules to render.</param>
    /// <param name="result">Analysis result. Its typed table gives each verify-row and example value its inferred type (#1241, D5). The cross-module reference index is derived from the module ASTs directly because <c>SemanticAnalyzer.Analyze</c> returns only the first module's symbol table, which would make edge resolution order-dependent.</param>
    /// <param name="config">
    /// Project config supplying the <c>namespace_prefix</c> (#306) so the
    /// per-module <c>emitNamespace</c> field reflects the namespace generated
    /// C# actually lands in. Null when no <c>trulic.json</c> applies.
    /// </param>
    public static string Emit(
        IReadOnlyList<ModuleDecl> modules,
        AnalysisResult result,
        Config.TrulicProjectConfig? config = null,
        IReadOnlyDictionary<string, string>? verificationStatus = null,
        IReadOnlyList<ModuleTrustEntry>? buildTrust = null,
        IReadOnlyDictionary<string, DocCallerCredit>? callerCredit = null,
        IReadOnlyDictionary<string, DocOwnerFigures>? ownerFigures = null, DocEvidenceReport? evidence = null)
    {
        var inferred = DocInferredTypes.From(result);

        using var stream = new MemoryStream();
        using (var w = new Utf8JsonWriter(stream, WriterOptions))
        {
            w.WriteStartObject();
            w.WriteString("version", ArtifactVersion);
            w.WriteString("numericModel", NumericModel);
            if (evidence is not null) DocEvidenceReport.Write(w, "evidence", evidence.Total());

            // Cross-module extern-taint, computed once: surfaces the
            // per-function `reachesExtern` flag (a forall claim on such a function is
            // TRULIC3013, undischargeable symbolically — #280).
            var externTaint = ExternTaintAnalyzer.Analyze(modules);

            // #380: the effective error surface includes variants codegen
            // injects — `Unexpected` into each error an extern's Result names.
            // Computed across all modules so a union shared by externs in
            // different modules still shows the injected variant. The doc
            // artifact must agree with codegen, or the verified contract
            // understates the real error surface.
            var injected = ExternContracts.InjectedErrors(modules);

            // #406 / ADR-0017: tag names whose sample values and verify literals
            // are always redacted from the artifact, collected across the whole
            // module graph so an imported `@Secret` still redacts.
            var redactingTagNames = DocRedaction.CollectRedactingTagNames(modules);
            // ADR-0017, review N20: a row's literal reads its tagged fields
            // as the placeholder, in every section that writes a row.
            using var taggedFields = DocTaggedFields.Use(DocTaggedFields.Of(modules, redactingTagNames));

            // A field machine's states resolve through the module's imports,
            // as the generated IsTerminal resolves them.
            var moduleLookup = CSharpEmitter.BuildModuleLookup(modules);

            w.WriteStartArray("modules");
            foreach (var module in modules)
                WriteModule(w, module, modules, moduleLookup, externTaint, config, injected, redactingTagNames, verificationStatus, buildTrust, inferred, callerCredit, ownerFigures, evidence);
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
    /// docs <c>trulic compile</c> writes stay byte-stable.</summary>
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
        Utf8JsonWriter w, ModuleDecl module, IReadOnlyList<ModuleDecl> modules,
        IReadOnlyDictionary<string, ModuleDecl> moduleLookup, ExternTaintAnalyzer externTaint,
        Config.TrulicProjectConfig? config,
        HashSet<(string Module, string Name)> injected,
        IReadOnlyCollection<string> redactingTagNames,
        IReadOnlyDictionary<string, string>? verificationStatus,
        IReadOnlyList<ModuleTrustEntry>? buildTrust,
        DocInferredTypes inferred, IReadOnlyDictionary<string, DocCallerCredit>? callerCredit,
        IReadOnlyDictionary<string, DocOwnerFigures>? ownerFigures, DocEvidenceReport? evidence)
    {
        string? typeOf(AstNode value) => inferred.TypeOf(module.Name, value);
        var analysis = ModuleAnalysis.Build(module, modules);
        var typed = analysis.Typed;
        w.WriteStartObject();
        w.WriteString("name", module.Name);
        w.WriteBoolean("isExtern", module.IsExtern);
        if (evidence?.Modules.TryGetValue(module.Name, out var total) == true) DocEvidenceReport.Write(w, "evidence", total);
        w.WriteStartArray("outcomeOwners");
        foreach (var owner in DocOutcomeOwners.Of(module, analysis))
        {
            w.WriteStartObject();
            w.WriteString("target", owner.Target);
            w.WriteString("kind", owner.Kind);
            w.WriteNumber("cc", owner.Cc);
            WriteFigures(owner.Target);
            w.WriteEndObject();
        }
        w.WriteEndArray();

        void WriteFigures(string target)
        {
            if (evidence?.Owners.TryGetValue(target, out var details) == true) DocEvidenceReport.Write(w, "evidence", details);
            if (ownerFigures is null || !ownerFigures.TryGetValue(target, out var measured)) return;
            w.WriteNumber("lines", measured.Lines);
            w.WriteNumber("outcomes", measured.Outcomes);
        }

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
            WriteTypeAlias(w, t, module.Name, verificationStatus, typeOf);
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
            WriteUnion(w, u, module.Name, verificationStatus, typeOf, evidence);
        w.WriteEndArray();

        // Enums (#353)
        w.WriteStartArray("enums");
        foreach (var en in module.Declarations.OfType<EnumDecl>())
            WriteEnum(w, en);
        w.WriteEndArray();

        // Errors
        var errors = module.Declarations.OfType<ErrorDecl>().ToList();
        w.WriteStartArray("errors");
        foreach (var e in errors)
            WriteError(w, module.Name, e, injected);
        w.WriteEndArray();

        // Shapes
        var shapes = module.Declarations.OfType<ShapeDecl>().ToList();
        w.WriteStartArray("shapes");
        foreach (var s in shapes)
            WriteShape(w, s, redactingTagNames, module.Name, verificationStatus, module, moduleLookup, typeOf, evidence);
        w.WriteEndArray();

        // Entities
        var entities = module.Declarations.OfType<EntityDecl>().ToList();
        w.WriteStartArray("entities");
        foreach (var e in entities)
            WriteEntity(w, e, redactingTagNames, module.Name, verificationStatus, module, moduleLookup, typeOf, evidence);
        w.WriteEndArray();

        // Functions
        var functions = module.Declarations.OfType<FunctionDecl>().ToList();
        var obligations = DocCallerCredit.ObligationsOf(module, modules, callerCredit);
        w.WriteStartArray("functions");
        foreach (var f in functions)
            WriteFunction(w, f, externTaint.ReachesExtern(module.Name + "." + f.Name), module.Name, redactingTagNames, verificationStatus,
                obligations.TryGetValue(f.Name, out var functionObligations) ? functionObligations : null,
                typeOf, typed.RowSlotOf);
        w.WriteEndArray();

        // #1047: what the module's claims rest on, empty or not.
        w.WriteStartArray("trust");
        foreach (var entry in TrustReport.For(module, modules, externTaint, buildTrust))
        {
            w.WriteStartObject();
            w.WriteString("kind", entry.Kind);
            w.WriteString("declaration", entry.Declaration);
            w.WriteString("subject", entry.Subject);
            if (entry.Reason is not null)
                w.WriteString("reason", entry.Reason);
            if (entry.Mutation is not null) DocEvidenceReport.Write(w, "mutation", entry.Mutation);
            w.WriteEndObject();
        }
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
        w.WriteString("visibility", trait.Visibility.DocName());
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
    private static void WriteTypeAlias(
        Utf8JsonWriter w, TypeAliasDecl t, string moduleName,
        IReadOnlyDictionary<string, string>? verificationStatus, Func<AstNode, string?> typeOf)
    {
        w.WriteStartObject();
        w.WriteString("name", t.Name);
        w.WriteString("visibility", t.Visibility.DocName());
        WriteDoc(w, t.Doc);
        w.WriteString("baseType", t.BaseType.Format());
        if (t.Checks.Count > 0)
            WriteChecksArray(w, t.Checks, "/types/" + t.Name, t.Name);
        w.WriteStartArray("verifications");
        foreach (var v in t.VerifyBlocks)
        {
            w.WriteStartObject();
            w.WriteString("name", v.Name);
            WriteDoc(w, v.Doc);
            WriteStatus(
                w, verificationStatus, CheckOwners.CheckTarget(moduleName, t.Name),
                DocVerificationStatus.Verify, v.Location);
            w.WriteStartArray("assertions");
            foreach (var assertion in v.Assertions)
                WriteVerifyAssertion(w, assertion, typeOf);
            w.WriteEndArray();
            w.WriteEndObject();
        }
        w.WriteEndArray();
        w.WriteEndObject();
    }

    /// <summary>
    /// Writes a check clause object: the optional label (#210), a stable anchor
    /// fragment, the formatted condition expression, the rejection expression,
    /// and (when present) the <c>because</c> rationale string. Shared across all
    /// four check surfaces. <paramref name="anchorBase"/> is the containing
    /// declaration's fragment (e.g. <c>/types/Age</c>) and
    /// <paramref name="index"/> the check's position within its scope; a
    /// labelled check anchors on its label (<c>#/types/Age/check/at-least-18</c>)
    /// and an unlabelled one falls back to its position
    /// (<c>#/types/Age/check/0</c>).
    /// </summary>
    private static void WriteCheckClause(
        Utf8JsonWriter w, CheckClause check, string anchorBase, int index, string? aliasName = null)
    {
        w.WriteStartObject();
        if (check.Label is not null)
            w.WriteString("label", check.Label);
        w.WriteString("anchor", CheckAnchor.Fragment(anchorBase, check.Label, index));
        w.WriteString("condition", TrulicExpressionFormatter.Format(check.Condition));
        w.WriteString("rejects", TrulicExpressionFormatter.Format(check.RejectsExpr));
        // #751: an alias's, a shape's or an entity's check names a real
        // rejection, scoped to the type when the name is its own, and the
        // text after it is a message.
        if (aliasName is not null && RejectionForms.Resolve(check.RejectsExpr) is { } form)
        {
            w.WriteString("rejection", form.Owner is null ? $"{aliasName}.{form.Variant}" : form.Owner + "." + form.Variant);
            if (AliasRejectionKinds.MessageOf(check) is { } message)
                w.WriteString("message", message);
        }
        if (check.Because is not null)
            w.WriteString("because", check.Because);
        w.WriteEndObject();
    }

    /// <summary>
    /// Writes an <c>example</c> block including its field assignments so
    /// renderers can show the real fixture values, not just the example name.
    /// Each assignment becomes a <c>{ path, value }</c> pair using the shared
    /// expression formatter.
    /// </summary>
    private static void WriteExample(
        Utf8JsonWriter w, ExampleBlock ex,
        IReadOnlyList<FieldDecl> fields,
        IReadOnlyCollection<string> redactingTagNames,
        Func<AstNode, string?> typeOf)
    {
        w.WriteStartObject();
        w.WriteString("name", ex.Name);
        if (ex.Type is not null)
            w.WriteString("type", ex.Type.Format());
        WriteDoc(w, ex.Doc);
        if (ex.Assignments.Count > 0)
        {
            w.WriteStartArray("assignments");
            foreach (var a in ex.Assignments)
            {
                w.WriteStartObject();
                w.WriteString("path", string.Join(".", a.Path));
                // #406 / ADR-0017: a value bound to a `@Secret` (blocks-bearing)
                // field is dropped and flagged `redacted` rather than serialized —
                // the placeholder value never lands in the committed artifact.
                if (IsRedactedAssignment(a, fields, redactingTagNames))
                    w.WriteBoolean("redacted", true);
                else
                {
                    w.WriteString("value", TrulicExpressionFormatter.Format(a.Value));
                    if (typeOf(a.Value) is { } valueType)
                        w.WriteString("valueType", valueType);
                }
                w.WriteEndObject();
            }
            w.WriteEndArray();
        }
        w.WriteEndObject();
    }

    /// <summary>
    /// True when an example assignment targets a top-level field carrying a
    /// redacting tag (<c>@Secret</c> / any <c>blocks [...]</c> tag). Nested
    /// paths (<c>a.b</c>) are matched on their first segment, the declared field.
    /// </summary>
    private static bool IsRedactedAssignment(
        FieldAssignment assignment,
        IReadOnlyList<FieldDecl> fields,
        IReadOnlyCollection<string> redactingTagNames)
    {
        if (assignment.Path.Count == 0) return false;
        var field = fields.FirstOrDefault(f => f.Name == assignment.Path[0]);
        return field is not null && DocRedaction.ShouldRedact(field.Tags, redactingTagNames);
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
            // unions) is part of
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

    private static void WriteUnion(
        Utf8JsonWriter w, UnionDecl union, string moduleName, IReadOnlyDictionary<string, string>? verificationStatus,
        Func<AstNode, string?> typeOf, DocEvidenceReport? evidence)
    {
        w.WriteStartObject();
        w.WriteString("name", union.Name);
        w.WriteString("visibility", union.Visibility.DocName());
        WriteDoc(w, union.Doc);
        WriteTypeParams(w, union.TypeParams);
        WriteVariants(w, union.Variants);
        WriteCases(w, union);
        // A union's own transitions (#744): the state is the whole value.
        if (union.Transitions is not null)
        {
            WriteTransitionGraph(w, union.Transitions, union, "/unions/" + union.Name, TargetOf(moduleName, union.Name), verificationStatus, typeOf);
            WriteTransitionCoverage(w, union.Transitions, union, TargetOf(moduleName, union.Name), verificationStatus, evidence: evidence);
        }
        w.WriteEndObject();
    }

    /// <summary>
    /// Every case of a union in the order its declaration lists them (#1241,
    /// D8): each type case, by the name a pattern and the wire tag use and
    /// the type it holds, then each inline case. <c>variants</c> keeps the
    /// inline cases alone, as before.
    /// </summary>
    private static void WriteCases(Utf8JsonWriter w, UnionDecl union)
    {
        w.WriteStartArray("cases");
        foreach (var typeCase in union.TypeCases)
        {
            w.WriteStartObject();
            w.WriteString("name", Analysis.UnionCases.NameOf(typeCase));
            w.WriteString("kind", "type");
            w.WriteString("type", typeCase.Format());
            w.WriteEndObject();
        }
        foreach (var variant in union.Variants)
        {
            w.WriteStartObject();
            w.WriteString("name", variant.Name);
            w.WriteString("kind", "inline");
            WriteDoc(w, variant.Doc);
            if (variant.Fields.Count > 0)
            {
                w.WriteStartArray("fields");
                foreach (var f in variant.Fields)
                    WriteField(w, f);
                w.WriteEndArray();
            }
            w.WriteEndObject();
        }
        w.WriteEndArray();
    }

    /// <summary>
    /// An enum with every member's effective discriminant and wire string
    /// (#353), so a consumer reads the stored value and the boundary spelling
    /// the emitted code carries without re-deriving the host numbering.
    /// </summary>
    private static void WriteEnum(Utf8JsonWriter w, EnumDecl en)
    {
        w.WriteStartObject();
        w.WriteString("name", en.Name);
        w.WriteString("visibility", en.Visibility.DocName());
        WriteDoc(w, en.Doc);
        w.WriteStartArray("members");
        foreach (var (member, value) in en.EffectiveDiscriminants())
        {
            w.WriteStartObject();
            w.WriteString("name", member.Name);
            WriteDoc(w, member.Doc);
            w.WriteNumber("value", value);
            if (member.Alias is not null)
                w.WriteString("alias", member.Alias);
            w.WriteEndObject();
        }
        w.WriteEndArray();
        w.WriteEndObject();
    }

    /// <summary>
    /// Writes the generic type-parameter names of a declaration
    /// (<c>["T"]</c> for <c>shape Page&lt;T&gt;</c>), omitted entirely for a
    /// non-generic declaration. Type parameters are introduced only by
    /// <c>shape</c> / <c>union</c> / <c>entity</c> declarations (§3.9.1); a
    /// function signature never carries them (generic functions are not allowed,
    /// TRULIC2091), so no function writer emits this.
    /// </summary>
    private static void WriteTypeParams(Utf8JsonWriter w, IReadOnlyList<string> typeParams)
    {
        if (typeParams.Count == 0)
            return;
        w.WriteStartArray("typeParams");
        foreach (var tp in typeParams)
            w.WriteStringValue(tp);
        w.WriteEndArray();
    }

    private static void WriteError(
        Utf8JsonWriter w,
        string declaringModule,
        ErrorDecl error,
        HashSet<(string Module, string Name)> injected)
    {
        // #380: render the *effective* variants — declared plus any codegen
        // injects — so the doc artifact matches the emitted error surface.
        var declaredNames = new HashSet<string>(
            error.Variants.Select(v => v.Name), System.StringComparer.Ordinal);
        var effectiveVariants = ExternContracts.GetEffectiveErrorVariants(
            declaringModule, error.Name, error.Variants, injected);
        var injectedNames = new HashSet<string>(
            effectiveVariants.Select(v => v.Name).Where(n => !declaredNames.Contains(n)),
            System.StringComparer.Ordinal);

        w.WriteStartObject();
        w.WriteString("name", error.Name);
        w.WriteString("visibility", error.Visibility.DocName());
        WriteDoc(w, error.Doc);
        WriteVariants(w, effectiveVariants, injectedNames);
        w.WriteEndObject();
    }

    private static void WriteShape(
        Utf8JsonWriter w, ShapeDecl shape, IReadOnlyCollection<string> redactingTagNames,
        string moduleName, IReadOnlyDictionary<string, string>? verificationStatus,
        ModuleDecl module, IReadOnlyDictionary<string, ModuleDecl> moduleLookup, Func<AstNode, string?> typeOf, DocEvidenceReport? evidence)
    {
        w.WriteStartObject();
        w.WriteString("name", shape.Name);
        w.WriteString("visibility", shape.Visibility.DocName());
        WriteDoc(w, shape.Doc);
        WriteTypeParams(w, shape.TypeParams);

        if (shape.TraitImpls.Count > 0)
        {
            w.WriteStartArray("traits");
            foreach (var t in shape.TraitImpls)
                w.WriteStringValue(t.Format());
            w.WriteEndArray();
        }

        // Shape-level tag applications (#408): a governance owner such as
        // `@DataOwner(Team: "…")` is otherwise invisible in docs.
        WriteTypeLevelTags(w, shape.Tags);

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
            WriteChecksArray(w, shape.Checks, "/shapes/" + shape.Name, shape.Name);

        // `implement` blocks (#408): the trait-field alias mapping that shows
        // how the shape satisfies a trait's contract.
        WriteImplementBlocks(w, shape.ImplementBlocks);

        // Examples
        w.WriteStartArray("examples");
        foreach (var ex in shape.Examples)
            WriteExample(w, ex, shape.Fields, redactingTagNames, typeOf);
        w.WriteEndArray();

        // Transition graph
        if (shape.Transitions is not null)
        {
            var statusUnion = MermaidEmitter.ResolveStatusUnion(shape.Transitions, shape.Fields, module, moduleLookup);
            WriteTransitionGraph(w, shape.Transitions, statusUnion, "/shapes/" + shape.Name, TargetOf(moduleName, shape.Name), verificationStatus, typeOf);
            WriteTransitionCoverage(w, shape.Transitions, statusUnion, TargetOf(moduleName, shape.Name), verificationStatus,
                TransitionCoverage.UnionOwner(statusUnion, module, moduleLookup), evidence);
        }
        else
            w.WriteNull("transitionGraph");

        w.WriteEndObject();
    }

    private static void WriteEntity(
        Utf8JsonWriter w, EntityDecl entity, IReadOnlyCollection<string> redactingTagNames,
        string moduleName, IReadOnlyDictionary<string, string>? verificationStatus,
        ModuleDecl module, IReadOnlyDictionary<string, ModuleDecl> moduleLookup, Func<AstNode, string?> typeOf, DocEvidenceReport? evidence)
    {
        w.WriteStartObject();
        w.WriteString("name", entity.Name);
        w.WriteString("visibility", entity.Visibility.DocName());
        WriteDoc(w, entity.Doc);
        WriteTypeParams(w, entity.TypeParams);

        if (entity.TraitImpls.Count > 0)
        {
            w.WriteStartArray("traits");
            foreach (var t in entity.TraitImpls)
                w.WriteStringValue(t.Format());
            w.WriteEndArray();
        }

        // Entity-level tag applications (#408).
        WriteTypeLevelTags(w, entity.Tags);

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
            WriteChecksArray(w, entity.Checks, "/entities/" + entity.Name, entity.Name);

        // `implement` blocks (#408).
        WriteImplementBlocks(w, entity.ImplementBlocks);

        // Examples
        w.WriteStartArray("examples");
        foreach (var ex in entity.Examples)
            WriteExample(w, ex, entity.Fields, redactingTagNames, typeOf);
        w.WriteEndArray();

        // Transition graph
        if (entity.Transitions is not null)
        {
            var statusUnion = MermaidEmitter.ResolveStatusUnion(entity.Transitions, entity.Fields, module, moduleLookup);
            WriteTransitionGraph(w, entity.Transitions, statusUnion, "/entities/" + entity.Name, TargetOf(moduleName, entity.Name), verificationStatus, typeOf);
            WriteTransitionCoverage(w, entity.Transitions, statusUnion, TargetOf(moduleName, entity.Name), verificationStatus,
                TransitionCoverage.UnionOwner(statusUnion, module, moduleLookup), evidence);
        }
        else
            w.WriteNull("transitionGraph");

        w.WriteEndObject();
    }

    /// <summary>
    /// Writes a shape/entity-level <c>tags</c> array (#408). Each entry is the
    /// full rendered application (e.g. <c>@DataOwner(Team: "Compliance")</c>) so
    /// the governance owner and its arguments are visible, unlike field-level
    /// tags which surface as bare names. Omitted when the type carries no tags.
    /// </summary>
    private static void WriteTypeLevelTags(Utf8JsonWriter w, IReadOnlyList<TagApplication> tags)
    {
        if (tags.Count == 0) return;
        w.WriteStartArray("tags");
        foreach (var t in tags)
            w.WriteStringValue(TrulicExpressionFormatter.FormatTag(t));
        w.WriteEndArray();
    }

    /// <summary>
    /// Writes the <c>implementBlocks</c> array (#408): the trait-field alias
    /// mappings (<c>implement Trait { Field = Source.Path }</c>) that document
    /// how a shape/entity satisfies a trait's contract. Omitted when there are
    /// none.
    /// </summary>
    private static void WriteImplementBlocks(Utf8JsonWriter w, IReadOnlyList<ImplementBlock> blocks)
    {
        if (blocks.Count == 0) return;
        w.WriteStartArray("implementBlocks");
        foreach (var block in blocks)
        {
            w.WriteStartObject();
            w.WriteString("trait", block.TraitName);
            w.WriteStartArray("mappings");
            foreach (var m in block.Mappings)
            {
                w.WriteStartObject();
                w.WriteString("traitField", m.TraitField);
                w.WriteString("source", string.Join(".", m.SourcePath));
                w.WriteEndObject();
            }
            w.WriteEndArray();
            w.WriteEndObject();
        }
        w.WriteEndArray();
    }

    /// <summary>
    /// Writes a <c>checks</c> array of <see cref="CheckClause"/> entries. Used
    /// by type aliases, shapes, entities, and transition arrows so every place
    /// a <c>check ... because ...</c> is declared round-trips through the
    /// documentation pipeline with identical shape.
    /// </summary>
    private static void WriteChecksArray(
        Utf8JsonWriter w, IReadOnlyList<CheckClause> checks, string anchorBase, string? aliasName = null)
    {
        w.WriteStartArray("checks");
        for (var i = 0; i < checks.Count; i++)
            WriteCheckClause(w, checks[i], anchorBase, i, aliasName);
        w.WriteEndArray();
    }

    /// <summary>
    /// <c>transitionCoverage</c> (#744): the block's coverage matrix, one
    /// cell per state and command the command takes part in, row by row, read
    /// from <see cref="TransitionCoverage"/> as the Markdown table is. A cell
    /// carries <c>allowed</c>, its <c>arrows</c> top down (<c>to</c>,
    /// <c>unchanged</c>, <c>when</c>, and <c>pattern</c>, the source as
    /// written where it binds), the <c>otherwise</c> its chain falls
    /// through to, and <c>uncertified</c> when the solver could not state the
    /// chain. A sibling of <c>transitionGraph</c>; omitted when the block has
    /// no command or the governed union's states are not known here.
    /// </summary>
    private static void WriteTransitionCoverage(
        Utf8JsonWriter w, TransitionsBlock transitions, UnionDecl statusUnion, string targetDeclaration,
        IReadOnlyDictionary<string, string>? verificationStatus, (UnionDecl Decl, string Target)? union = null, DocEvidenceReport? evidence = null)
    {
        var states = TransitionGraph.Of(transitions, statusUnion).States;
        if (transitions.Entries.Count == 0 || states.Count == 0)
            return;
        w.WriteStartArray("transitionCoverage");
        // A decorating block's cells are its union's chains (#744, Q5).
        var shown = TransitionDecoration.Displayed(transitions, statusUnion);
        foreach (var cell in TransitionCoverage.Cells(shown, states, targetDeclaration, verificationStatus, union, evidence))
        {
            w.WriteStartObject();
            w.WriteString("state", cell.State);
            w.WriteString("command", cell.Command);
            w.WriteBoolean("allowed", cell.Allowed);
            if (cell.Allowed)
            {
                w.WriteStartArray("arrows");
                foreach (var step in cell.Steps)
                {
                    w.WriteStartObject();
                    w.WriteString("to", step.Target);
                    w.WriteBoolean("requiresEvidence", !step.Plain);
                    DocEvidenceReport.Write(w, "references", step.References);
                    if (step.Unchanged)
                        w.WriteBoolean("unchanged", true);
                    if (step.Pattern is { } pattern)
                        w.WriteString("pattern", pattern);
                    if (step.When is { } when)
                        w.WriteString("when", when);
                    w.WriteEndObject();
                }
                w.WriteEndArray();
            }
            if (cell.Otherwise is { } rejects)
                w.WriteString("otherwise", rejects);
            if (cell.Uncertified)
                w.WriteBoolean("uncertified", true);
            w.WriteEndObject();
        }
        w.WriteEndArray();
    }

    /// <summary>
    /// A <c>handles</c> group's <c>members</c> (#744): each fact as written,
    /// with its <c>binding</c>, and each of its arrows as the Markdown page's
    /// row shows it — <c>from</c>, the states it is taken from (<c>_</c> on a
    /// whole record, which has none), <c>any</c> when it is written <c>_</c>,
    /// <c>to</c> or <c>unchanged</c>, <c>with</c>, <c>when</c> and
    /// <c>checks</c>. An arm an earlier unguarded arrow takes first is no arm
    /// of <c>Apply</c> (TRULIC2049), so an arrow taken from no state is left
    /// out, as the page leaves it out. <paramref name="states"/> are the
    /// block's states, null on a whole record.
    /// </summary>
    private static void WriteFactMembers(
        Utf8JsonWriter w, HandlesGroup group, IReadOnlyList<string>? states, string anchorBase,
        string targetDeclaration, IReadOnlyDictionary<string, string>? verificationStatus)
    {
        // A check's anchor names its variant and the arrow's place among the
        // variant's arrows in the group, which two members may share.
        var ordinal = new Dictionary<string, int>(StringComparer.Ordinal);
        w.WriteStartArray("members");
        foreach (var fact in group.Facts)
        {
            w.WriteStartObject();
            w.WriteString("name", fact.Name);
            if (fact.Binding is { } binding)
                w.WriteString("binding", binding);
            else if (TransitionPatterns.Binds(fact.HeadPattern))
                w.WriteString("head", TrulicExpressionFormatter.Format(fact.HeadPattern!));
            w.WriteStartArray("arrows");
            foreach (var arrow in fact.Arrows)
            {
                var index = ordinal.TryGetValue(fact.Name, out var seen) ? seen : 0;
                ordinal[fact.Name] = index + 1;
                var taken = TransitionChains.FactArmSources(group, fact.Name, arrow, states);
                if (taken.Count == 0 && !arrow.FromInit)
                    continue;
                w.WriteStartObject();
                w.WriteStartArray("from");
                foreach (var source in arrow.FromInit ? [TransitionGraph.Entry] : taken)
                    w.WriteStringValue(source);
                w.WriteEndArray();
                if (arrow.FromAny)
                    w.WriteBoolean("any", true);
                WriteSourcePatterns(w, arrow, taken);
                if (arrow.TargetVariant is { } target)
                    w.WriteString("to", EnteredState(arrow, target));
                else if (arrow.WithUpdates.Count == 0)
                    w.WriteBoolean("unchanged", true);
                if (arrow.WithUpdates.Count > 0)
                {
                    w.WriteStartArray("with");
                    foreach (var update in arrow.WithUpdates)
                    {
                        w.WriteStartObject();
                        w.WriteString("path", string.Join(".", update.Path));
                        w.WriteString("value", TrulicExpressionFormatter.Format(update.Value));
                        w.WriteEndObject();
                    }
                    w.WriteEndArray();
                }
                if (arrow.Guard is { } guard)
                    w.WriteString("when", TrulicExpressionFormatter.Format(guard));
                if (arrow.StatedRationale is { } why)
                    w.WriteString("because", why);
                if (arrow.Checks.Count > 0)
                    WriteChecksArray(w, arrow.Checks, $"{anchorBase}/{fact.Name}/{index}");
                // The solver could not state the arrow's chain (#744), as a
                // coverage cell's `uncertified` says of a command's.
                if (verificationStatus is not null
                    && verificationStatus.TryGetValue(
                        DocVerificationStatus.KeyFor(
                            TransitionChains.FactChainOwner(targetDeclaration, group, fact.Name),
                            DocVerificationStatus.Arrow, arrow.Location.Line, arrow.Location.Column),
                        out var status)
                    && status == DocVerificationStatus.Uncertified)
                    w.WriteBoolean("uncertified", true);
                w.WriteEndObject();
            }
            w.WriteEndArray();
            w.WriteEndObject();
        }
        w.WriteEndArray();
    }

    /// <summary>
    /// The state an arrow's target enters (#744 with #1241, D8): the type
    /// case a value enters (<c>=&gt; h</c>, <c>=&gt; Hold { Until: u }</c>),
    /// which the analysis writes on the arrow, or the state the target names,
    /// as the diagram and the coverage matrix read it.
    /// </summary>
    private static string EnteredState(TransitionArrow arrow, AstNode target) =>
        arrow.EnteredCase ?? CommonEmitter.ResolveVariantName(target);

    /// <summary>
    /// An arrow's <c>patterns</c> (#744 with #1241, D16): each source of
    /// <paramref name="taken"/> written as a pattern, keyed by its state, as
    /// written. Omitted when every source names its state alone.
    /// </summary>
    private static void WriteSourcePatterns(Utf8JsonWriter w, TransitionArrow arrow, IReadOnlyList<string> taken)
    {
        var written = taken
            .Select(state => (state, pattern: TransitionPatterns.SourceFor(arrow, state)))
            .Where(source => source.pattern is not null)
            .ToList();
        if (written.Count == 0)
            return;
        w.WriteStartObject("patterns");
        foreach (var (state, pattern) in written)
            w.WriteString(state, TrulicExpressionFormatter.Format(pattern!));
        w.WriteEndObject();
    }

    /// <summary>
    /// <c>commands</c> (#744): a whole record's commands, which the graph
    /// cannot show, each with its <c>params</c> and its <c>arrows</c> as the
    /// Markdown page lists them: <c>from</c> (<c>_</c>, the record's one
    /// state), <c>any</c>, <c>unchanged</c> or its <c>with</c> updates,
    /// <c>when</c>, <c>checks</c> and <c>fulfills</c>, then the
    /// <c>otherwise</c> its chain falls through to. An arrow an earlier
    /// unguarded arrow takes first (TRULIC2049) is left out, as the emitted
    /// switch leaves it out.
    /// </summary>
    private static void WriteRecordCommands(Utf8JsonWriter w, TransitionsBlock transitions, string anchorOwnerBase)
    {
        w.WriteStartArray("commands");
        foreach (var entry in transitions.Entries)
        {
            w.WriteStartObject();
            w.WriteString("name", entry.Name);
            WriteDoc(w, entry.Doc);
            if (entry.StatedRationale is { } stated)
                w.WriteString("because", stated);
            w.WriteStartArray("params");
            foreach (var p in entry.Params)
            {
                w.WriteStartObject();
                w.WriteString("name", p.Name);
                w.WriteString("type", p.Type.Format());
                w.WriteEndObject();
            }
            w.WriteEndArray();
            w.WriteStartArray("arrows");
            var anchor = $"{anchorOwnerBase}/commands/{TransitionChains.OverloadName(transitions, entry)}";
            for (var index = 0; index < entry.Arrows.Count; index++)
            {
                var arrow = entry.Arrows[index];
                if (TransitionChains.Shadowed(entry, arrow))
                    continue;
                w.WriteStartObject();
                w.WriteStartArray("from");
                foreach (var source in TransitionChains.SourcesOf(arrow))
                    w.WriteStringValue(source == TransitionChains.Init ? TransitionGraph.Entry : source);
                w.WriteEndArray();
                if (arrow.FromAny)
                    w.WriteBoolean("any", true);
                if (arrow.WithUpdates.Count == 0)
                {
                    w.WriteBoolean("unchanged", true);
                }
                else
                {
                    w.WriteStartArray("with");
                    foreach (var update in arrow.WithUpdates)
                    {
                        w.WriteStartObject();
                        w.WriteString("path", string.Join(".", update.Path));
                        w.WriteString("value", TrulicExpressionFormatter.Format(update.Value));
                        w.WriteEndObject();
                    }
                    w.WriteEndArray();
                }
                if (arrow.Guard is { } guard)
                    w.WriteString("when", TrulicExpressionFormatter.Format(guard));
                if (arrow.StatedRationale is { } why)
                    w.WriteString("because", why);
                if (arrow.Checks.Count > 0)
                    WriteChecksArray(w, arrow.Checks, $"{anchor}/{index}");
                if (arrow.Fulfills.Count > 0)
                {
                    w.WriteStartArray("fulfills");
                    foreach (var f in arrow.Fulfills)
                        w.WriteStringValue(f);
                    w.WriteEndArray();
                }
                w.WriteEndObject();
            }
            w.WriteEndArray();
            if (entry.OtherwiseRejects is { } otherwise)
                w.WriteString("otherwise", TrulicExpressionFormatter.Format(otherwise));
            w.WriteEndObject();
        }
        w.WriteEndArray();
    }

    private static void WriteTransitionGraph(Utf8JsonWriter w, TransitionsBlock transitions, UnionDecl statusUnion, string anchorOwnerBase, string targetDeclaration, IReadOnlyDictionary<string, string>? verificationStatus, Func<AstNode, string?> typeOf)
    {
        w.WriteStartObject("transitionGraph");

        // The entry and the final states (#744, #936), read from the graph
        // the analyzer and `IsTerminal` read. Omitted when the governed union
        // is not in this module, where the states are unknown here.
        if (TransitionFacts.StatesOf(statusUnion).Count > 0)
        {
            var graph = TransitionGraph.Of(transitions, statusUnion);
            if (graph.StartStates.Count > 0)
            {
                w.WriteStartArray("startStates");
                foreach (var state in graph.StartStates)
                    w.WriteStringValue(state);
                w.WriteEndArray();
            }
            w.WriteStartArray("finalStates");
            foreach (var state in graph.FinalStates)
                w.WriteStringValue(state);
            w.WriteEndArray();
        }

        // The block's states, which a fact's `_` stands for, type cases
        // included (#1241, D8); a whole record has none.
        var factStates = TransitionFacts.StatesOf(statusUnion);
        // The unions a block handles as facts (#744): each with its
        // `rejects` union when it has one, and its members as the Markdown
        // page lists them.
        if (transitions.Handles.Count > 0)
        {
            IReadOnlyList<string>? states = transitions.WholeRecord ? null : factStates;
            w.WriteStartArray("handles");
            foreach (var group in transitions.Handles)
            {
                w.WriteStartObject();
                w.WriteString("union", group.Union.Format());
                if (group.Rejects is { } rejects)
                    w.WriteString("rejects", rejects.Format());
                w.WriteStartArray("facts");
                foreach (var name in TransitionFacts.VariantsNamed(group))
                    w.WriteStringValue(name);
                w.WriteEndArray();
                WriteFactMembers(w, group, states, $"{anchorOwnerBase}/handles/{group.Union.Name}",
                    targetDeclaration, verificationStatus);
                w.WriteEndObject();
            }
            w.WriteEndArray();
        }
        // The record a block's `init { … }` seeds (#744): a read model's first
        // state, as a projection's `init` was.
        if (transitions.InitRecord is { } record)
        {
            w.WriteStartArray("init");
            foreach (var assignment in record)
            {
                w.WriteStartObject();
                w.WriteString("path", string.Join(".", assignment.Path));
                w.WriteString("value", TrulicExpressionFormatter.Format(assignment.Value));
                w.WriteEndObject();
            }
            w.WriteEndArray();
        }
        if (transitions.WholeRecord)
        {
            w.WriteBoolean("wholeRecord", true);
            // A whole record's commands (#744) start from `_` and enter no
            // state, so no edge of `transitions` names them: they are listed
            // here as written.
            if (transitions.Entries.Count > 0)
                WriteRecordCommands(w, transitions, anchorOwnerBase);
        }

        // Capabilities required by the transitions block (#504): a
        // `transitions on Status using [Moment] { … }` clause is otherwise
        // absent from the artifact. Emitted only when the block declares any.
        if (transitions.Capabilities.Count > 0)
        {
            w.WriteStartArray("capabilities");
            foreach (var cap in transitions.Capabilities)
                w.WriteStringValue(cap);
            w.WriteEndArray();
        }

        // Transitions. A decorating block's edges are its union's arrows,
        // with its own clauses after the union's (#744, Q5).
        var shown = TransitionDecoration.Displayed(transitions, statusUnion);
        w.WriteStartArray("transitions");
        foreach (var entry in shown.Entries)
        {
            foreach (var arrow in entry.Arrows)
            {
                // A creation arrow leaves `init`; an arrow that keeps the
                // state (`=> unchanged`) ends where it starts.
                var sources = arrow.FromInit
                    ? arrow.SourceVariants.Prepend(TransitionGraph.Entry)
                    : arrow.SourceVariants;
                foreach (var source in sources)
                {
                    var target = arrow.TargetVariant is { } targetVariant
                        ? EnteredState(arrow, targetVariant)
                        : source;
                    w.WriteStartObject();
                    w.WriteString("from", source);
                    w.WriteString("to", target);
                    if (arrow.IsUnchanged)
                        w.WriteBoolean("unchanged", true);
                    w.WriteString("name", entry.Name);
                    // The source as written where it binds (#744 with #1241,
                    // D16): the guard and the checks read its names.
                    if (TransitionCoverage.SourcePattern(arrow, source) is { } edgePattern)
                        w.WriteString("pattern", edgePattern);
                    // A `when` guard (#744): the edge is taken only when it holds.
                    if (arrow.Guard is { } guard)
                        w.WriteString("when", TrulicExpressionFormatter.Format(guard));
                    WriteDoc(w, entry.Doc);
                    // Why the arrow is there, and why its transition is
                    // (#744, §3.6.3): an arrow's `because` and its header's.
                    if (arrow.StatedRationale is { } why)
                        w.WriteString("because", why);
                    if (entry.StatedRationale is { } stated)
                        w.WriteString("transitionBecause", stated);
                    // Arrow-level guards carry any `because` rationale
                    // attached to a transition check. Emit them alongside
                    // the edge so consumers can show "why" next to "what".
                    // The anchor base names the edge so each rendered guard is
                    // addressable within the transitions-block label scope.
                    if (arrow.Checks.Count > 0)
                        WriteChecksArray(
                            w, arrow.Checks,
                            $"{anchorOwnerBase}/transitions/{entry.Name}/{source}-{target}");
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
        // A fact arrow with a target (#744) is an edge named after its
        // variant; `_` leaves every state. An arm an earlier unguarded arrow
        // takes first is no arm of `Apply` (TRULIC2049), so it is no edge.
        foreach (var (group, fact) in transitions.Handles.SelectMany(group => group.Facts.Select(fact => (group, fact))))
        {
            foreach (var arrow in fact.Arrows)
            {
                if (arrow.TargetVariant is not { } targetVariant)
                    continue;
                var sources = TransitionChains.FactArmSources(group, fact.Name, arrow, factStates);
                foreach (var source in sources)
                {
                    w.WriteStartObject();
                    w.WriteString("from", source);
                    w.WriteString("to", EnteredState(arrow, targetVariant));
                    w.WriteString("name", fact.Name);
                    if (TransitionCoverage.SourcePattern(arrow, source) is { } factPattern)
                        w.WriteString("pattern", factPattern);
                    if (arrow.Guard is { } guard)
                        w.WriteString("when", TrulicExpressionFormatter.Format(guard));
                    if (arrow.StatedRationale is { } why)
                        w.WriteString("because", why);
                    w.WriteEndObject();
                }
            }
        }
        w.WriteEndArray();

        // `otherwise rejects` (#744): the rejection a listed source takes when
        // no guard of its chain holds. Omitted when no transition has one.
        var fallthrough = shown.Entries
            .Where(entry => entry.OtherwiseRejects is not null)
            .SelectMany(entry => TransitionChains.OpenSources(entry).Select(source => (Entry: entry, Source: source)))
            .ToList();
        if (fallthrough.Count > 0)
        {
            w.WriteStartArray("otherwise");
            foreach (var (entry, source) in fallthrough)
            {
                w.WriteStartObject();
                w.WriteString("from", source == TransitionChains.Init ? TransitionGraph.Entry : source);
                w.WriteString("name", entry.Name);
                w.WriteString("rejects", TrulicExpressionFormatter.Format(entry.OtherwiseRejects!));
                w.WriteEndObject();
            }
            w.WriteEndArray();
        }

        // `never` claims (#744): `ever` marks `never ever`, no route at all.
        w.WriteStartArray("never");
        foreach (var claim in transitions.Never)
        {
            var sources = claim.FromInit
                ? claim.SourceVariants.Prepend(TransitionGraph.Entry)
                : claim.SourceVariants;
            foreach (var source in sources)
            {
                w.WriteStartObject();
                w.WriteString("from", source);
                w.WriteString("to", claim.TargetVariant);
                w.WriteBoolean("ever", claim.Ever);
                if (claim.Because is not null)
                    w.WriteString("reason", claim.Because);
                w.WriteEndObject();
            }
        }
        w.WriteEndArray();

        // Transition-level verify blocks (`transitions { … verify "…" { … } }`)
        // generate real verify entries, so a shape verified exclusively through
        // transition verifies documents that behavior. Emitted only when the
        // block declares any, so artifacts without transition verifies carry
        // no empty array.
        if (transitions.VerifyBlocks.Count > 0)
        {
            w.WriteStartArray("verifications");
            foreach (var v in transitions.VerifyBlocks)
            {
                w.WriteStartObject();
                w.WriteString("name", v.Name);
                WriteDoc(w, v.Doc);
                WriteStatus(w, verificationStatus, targetDeclaration, DocVerificationStatus.Verify, v.Location);
                w.WriteStartArray("assertions");
                foreach (var a in v.Assertions)
                    WriteVerifyAssertion(w, a, typeOf);
                w.WriteEndArray();
                if (v.Fulfills.Count > 0)
                {
                    w.WriteStartArray("fulfills");
                    foreach (var fulfill in v.Fulfills)
                        w.WriteStringValue(fulfill);
                    w.WriteEndArray();
                }
                w.WriteEndObject();
            }
            w.WriteEndArray();
        }

        // A claim over a transition (#744), in a function's `forallClaims`
        // shape, filed under the host.
        if (transitions.ForallBlocks.Count > 0)
        {
            w.WriteStartArray("forallClaims");
            foreach (var p in transitions.ForallBlocks)
                WriteForallBlock(w, p,
                    StatusFor(verificationStatus, targetDeclaration, DocVerificationStatus.Forall, p.Location),
                    EvidenceFor(verificationStatus, targetDeclaration, DocVerificationStatus.Forall, p.Location),
                    redactedFor: null, typeOf);
            w.WriteEndArray();
        }

        w.WriteEndObject();
    }

    private static void WriteFunction(
        Utf8JsonWriter w, FunctionDecl func, bool reachesExtern,
        string moduleName,
        IReadOnlyCollection<string> redactingTagNames,
        IReadOnlyDictionary<string, string>? verificationStatus,
        FunctionObligations? obligations,
        Func<AstNode, string?> typeOf,
        Func<AstNode, RowSlot?> rowSlotOf)
    {
        var targetFunction = moduleName.Length == 0 ? func.Name : moduleName + "." + func.Name;
        IReadOnlyCollection<int>? RedactedFor(VerifyAssertion assertion) =>
            ComputeRedactedInputIndexes(func.Params, redactingTagNames, assertion, rowSlotOf);
        w.WriteStartObject();
        w.WriteString("name", func.Name);
        WriteDoc(w, func.Doc);
        w.WriteString("kind", func.Kind.ToString().ToLowerInvariant());
        w.WriteString("visibility", func.Visibility.DocName());
        // #1046: what the domain relies on in an extern's host implementation.
        // A blank one states no reason (TRULIC3019), so it is left out.
        if (func.Because is { } because && !string.IsNullOrWhiteSpace(because))
            w.WriteString("because", because);
        // #280: a function whose call graph transitively reaches an extern. A
        // forall claim on it is TRULIC3013 (undischargeable symbolically);
        // verify rows remain the executable obligations. Omitted when false to
        // keep the common case quiet.
        if (reachesExtern)
            w.WriteBoolean("reachesExtern", true);
        w.WriteString("returns", func.ReturnType.Format());

        // #204: the function's obligation map, for every function with a body.
        if (obligations is not null)
        {
            w.WriteStartObject("obligations");
            w.WriteString("summary", obligations.DocumentationSummary);
            w.WriteNumber("happyPaths", obligations.HappyPathsMet);
            w.WriteNumber("requiredHappyPaths", obligations.RequiredHappyPaths);
            w.WriteStartArray("rejections");
            foreach (var rejection in obligations.Rejections)
                w.WriteStringValue(rejection);
            w.WriteEndArray();
            w.WriteStartArray("missing");
            foreach (var missing in obligations.Missing)
                w.WriteStringValue(missing);
            w.WriteEndArray();
            w.WriteEndObject();
        }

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
        {
            // #751: `rejects A | B` is a set of channels. `rejects` keeps the
            // clause as written, and `rejectsChannels` lists each channel.
            var channels = func.Kind == FunctionKind.Extern
                ? [effectiveRejects]
                : func.RejectsChannels.ToList();
            w.WriteString("rejects", string.Join(" | ", channels.Select(c => c.Format())));
            w.WriteStartArray("rejectsChannels");
            foreach (var channel in channels)
                w.WriteStringValue(channel.Format());
            w.WriteEndArray();
        }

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
            WriteChecksArray(w, func.Checks, "/functions/" + func.Name);

        // Fulfills from the function and its verify blocks, with or without
        // forall. Every site round-trips into the function-level `fulfills` so a
        // single sweep over the artifact surfaces every claim the function
        // owns; the per-block arrays below still carry the original site.
        var allFulfills = func.Fulfills
            .Concat(func.VerifyBlocks.SelectMany(v => v.Fulfills))
            .Concat(func.ForallBlocks.SelectMany(p => p.Fulfills))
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
        // so a renderer can rebuild the page's "Verified behaviors" list.
        w.WriteStartArray("verifications");
        foreach (var v in func.VerifyBlocks)
        {
            w.WriteStartObject();
            w.WriteString("name", v.Name);
            WriteDoc(w, v.Doc);
            WriteStatus(w, verificationStatus, targetFunction, DocVerificationStatus.Verify, v.Location);
            w.WriteStartArray("assertions");
            foreach (var a in v.Assertions)
                WriteVerifyAssertion(w, a, typeOf, RedactedFor(a));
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

        // Universal claims (§6.9). Omitted when absent, so the slot only
        // materializes on functions that declare one.
        if (func.ForallBlocks.Count > 0)
        {
            w.WriteStartArray("forallClaims");
            foreach (var p in func.ForallBlocks)
                WriteForallBlock(w, p,
                    StatusFor(verificationStatus, targetFunction, DocVerificationStatus.Forall, p.Location),
                    EvidenceFor(verificationStatus, targetFunction, DocVerificationStatus.Forall, p.Location),
                    RedactedFor, typeOf);
            w.WriteEndArray();
        }

        w.WriteEndObject();
    }

    /// <summary>
    /// The written verify-row input indexes whose typer-owned slots name a
    /// redacting parameter. Returns <c>null</c> when no parameter is tagged.
    /// </summary>
    private static HashSet<int>? ComputeRedactedInputIndexes(
        IReadOnlyList<ParamDecl> parameters,
        IReadOnlyCollection<string> redactingTagNames,
        VerifyAssertion assertion,
        Func<AstNode, RowSlot?> rowSlotOf)
    {
        var redacting = new HashSet<string>(parameters
            .Where(parameter => DocRedaction.ShouldRedact(parameter.Tags, redactingTagNames))
            .Select(parameter => parameter.Name), StringComparer.Ordinal);
        if (redacting.Count == 0)
            return null;
        HashSet<int>? indexes = null;
        for (var i = 0; i < assertion.Inputs.Count; i++)
            if (rowSlotOf(assertion.Inputs[i]) is { Kind: RowSlotKind.Parameter } slot
                && redacting.Contains(slot.Name))
                (indexes ??= new HashSet<int>()).Add(i);
        return indexes;
    }

    /// <summary>
    /// Writes a <c>verify … forall</c> block: forall bindings, an optional
    /// where-clause, assertions and fulfills. Assertions reuse the existing
    /// <c>verifyAssertion</c> shape, with the comparison operator surfaced via
    /// the optional <c>comparisonOp</c> field on <c>expected</c> (omitted when
    /// <c>==</c> for compactness). A <c>sampled(N)</c> badge is written as
    /// <c>status: "sampled"</c> with <c>sampleCount: N</c>.
    /// </summary>
    private static void WriteForallBlock(
        Utf8JsonWriter w,
        ForallBlock block,
        string? status,
        string? assumptionEvidence,
        Func<VerifyAssertion, IReadOnlyCollection<int>?>? redactedFor,
        Func<AstNode, string?> typeOf)
    {
        var (name, bindings, whereClause, assertions, fulfills) =
            (block.Name, block.Bindings, block.Where, block.Assertions, block.Fulfills);
        w.WriteStartObject();
        w.WriteString("name", name);
        if (status is not null && DocVerificationStatus.SampledCases(status) is { } cases)
        {
            w.WriteString("status", "sampled");
            w.WriteNumber("sampleCount", cases);
        }
        else if (status is not null)
        {
            w.WriteString("status", status);
        }
        if (assumptionEvidence is not null)
            w.WriteString("assumptionEvidence", assumptionEvidence);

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
            WriteVerifyAssertion(w, a, typeOf, redactedFor?.Invoke(a));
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
    /// The status-map key's owner for a claim hanging off a declaration
    /// rather than a function: the verification driver files those rows under
    /// <c>Module.Decl</c>, so every renderer must spell it that way.
    /// </summary>
    private static string TargetOf(string moduleName, string declName) =>
        moduleName.Length == 0 ? declName : moduleName + "." + declName;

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

    private static string? EvidenceFor(
        IReadOnlyDictionary<string, string>? verificationStatus,
        string targetFunction, string claimKind, SourceLocation location)
    {
        if (verificationStatus is null) return null;
        verificationStatus.TryGetValue(
            DocVerificationStatus.EvidenceKeyFor(targetFunction, claimKind, location.Line, location.Column),
            out var evidence);
        return evidence;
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
    private static void WriteVerifyAssertion(
        Utf8JsonWriter w, VerifyAssertion assertion,
        Func<AstNode, string?> typeOf,
        IReadOnlyCollection<int>? redactedInputIndexes = null)
    {
        // A value written at a tagged field reads as the placeholder (N20).
        if (DocTaggedFields.Current is { } tagged)
            assertion = tagged.Redact(assertion);
        w.WriteStartObject();

        // A row of facts that names its starting state (#744) writes the
        // state as `from`; its one input is the sequence.
        var from = TransitionFacts.FromStateOf(assertion);
        var inputs = from is null ? assertion.Inputs : [assertion.Inputs[0]];
        w.WriteStartArray("inputs");
        for (var i = 0; i < inputs.Count; i++)
        {
            // #406 / ADR-0017: a literal supplied for a `@Secret` parameter is
            // replaced with the redaction placeholder — the value never lands
            // in the artifact.
            if (redactedInputIndexes is not null && redactedInputIndexes.Contains(i))
                w.WriteStringValue(RedactedInput(inputs[i]));
            else
                w.WriteStringValue(TrulicExpressionFormatter.Format(inputs[i]));
        }
        w.WriteEndArray();
        if (from is not null)
            w.WriteString("from", TrulicExpressionFormatter.Format(from));

        // #1241 (D5): the type the typing pass gives each input, one for
        // each, omitted when the table holds none for one.
        var inputTypes = inputs.Select(typeOf).ToList();
        if (inputTypes.All(type => type is not null))
        {
            w.WriteStartArray("inputTypes");
            foreach (var type in inputTypes)
                w.WriteStringValue(type);
            w.WriteEndArray();
        }

        w.WriteStartObject("expected");
        var expected = assertion.Expected;

        // Primary outcome kind. Compound forms like `== x emits [...]` set
        // both EqualityValue and EmitsValues on the same expectation, so we
        // pick the primary kind here and add sidecar fields below.
        if (expected.EqualityValue is not null)
        {
            w.WriteString("kind", "equality");
            w.WriteString("value", TrulicExpressionFormatter.Format(expected.EqualityValue));
            if (typeOf(expected.EqualityValue) is { } valueType)
                w.WriteString("valueType", valueType);
            // Emit the operator only when it differs from the `==` default.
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
            if (typeOf(expected.RejectsValue) is { } valueType)
                w.WriteString("valueType", valueType);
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

    private static string RedactedInput(AstNode input) => input is FieldAssignment named
        ? $"{string.Join(".", named.Path)}: {DocRedaction.Placeholder}"
        : DocRedaction.Placeholder;
}
