using System;
using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Config;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Docs;

namespace Trulic.Testing;

/// <summary>A diagram and the diagnostics the model found in its block.</summary>
internal sealed record MermaidRender(string Diagram, IReadOnlyList<Diagnostic> Diagnostics);

/// <summary>
/// Renders the docs of parsed modules the way <c>trulic compile</c> does
/// (#1381): build the <see cref="DocSystem"/> once, then render it. One
/// definition, many callers: this file is <c>Compile</c>-linked into every
/// test project that renders docs.
/// </summary>
internal static class DocRender
{
    /// <summary>A run that answered each claim of <paramref name="results"/>,
    /// keyed by <c>DocVerificationStatus.KeyFor</c>, and no other.</summary>
    public static DocClaimRun Claims(IReadOnlyDictionary<string, ClaimResult> results) =>
        new(results, new HashSet<string>(StringComparer.Ordinal));

    /// <summary>A run that answered no claim and found each arrow of
    /// <paramref name="arrows"/> uncertified.</summary>
    public static DocClaimRun Uncertified(params string[] arrows) =>
        new(new Dictionary<string, ClaimResult>(StringComparer.Ordinal), new HashSet<string>(arrows, StringComparer.Ordinal));

    /// <summary>The page of <paramref name="module"/>, built as a system of its own.</summary>
    public static string Markdown(ModuleDecl module) => Markdown(module, config: null, out _);

    /// <summary>
    /// The page of <paramref name="module"/> in the system of
    /// <paramref name="allModules"/> (the module alone when null), its
    /// references linked through <paramref name="config"/>, with what the
    /// build measured. The model computes extern reach over the whole system,
    /// so a module that calls an extern of another module passes both.
    /// </summary>
    public static string Markdown(
        ModuleDecl module,
        TrulicProjectConfig? config,
        out IReadOnlyList<Diagnostic> diagnostics,
        DocClaimRun? claims = null,
        IReadOnlyList<ModuleDecl>? allModules = null,
        IReadOnlyList<ModuleTrustEntry>? buildTrust = null,
        DocInferredTypes? inferred = null,
        DocEvidenceReport? evidence = null)
    {
        var modules = allModules ?? [module];
        var build = DocSystemBuilder.Build(modules, inferred ?? DocInferredTypes.None, config, new DocRunFacts
        {
            Claims = claims,
            BuildTrust = buildTrust,
            Evidence = evidence,
        });
        diagnostics = [.. build.Diagnostics.Where(d => d.Module == module.Name).Select(d => d.Diagnostic)];
        return DocumentationMarkdownEmitter.Emit(build.System, ModuleOf(build.System, module.Name));
    }

    /// <summary>The <c>docs.json</c> of <paramref name="modules"/>.</summary>
    public static string Json(
        IReadOnlyList<ModuleDecl> modules,
        AnalysisResult? analysis = null,
        TrulicProjectConfig? config = null,
        DocClaimRun? claims = null,
        IReadOnlyList<ModuleTrustEntry>? buildTrust = null,
        IReadOnlyDictionary<string, DocCallerCredit>? callerCredit = null,
        IReadOnlyDictionary<string, DocOwnerFigures>? ownerFigures = null,
        DocEvidenceReport? evidence = null) =>
        DocumentationJsonEmitter.Emit(DocSystemBuilder.Build(modules, analysis, config, new DocRunFacts
        {
            Claims = claims,
            BuildTrust = buildTrust,
            CallerCredit = callerCredit,
            OwnerFigures = ownerFigures,
            Evidence = evidence,
        }).System);

    /// <summary>The module index of <paramref name="modules"/>.</summary>
    public static string Index(
        IReadOnlyList<ModuleDecl> modules,
        bool hasRequirements,
        bool hasGovernance,
        IReadOnlyDictionary<string, DocModuleBadge>? moduleBadges = null,
        TrulicProjectConfig? config = null) =>
        DocumentationMarkdownEmitter.EmitIndex(
            DocSystemBuilder.Build(modules, analysis: null, config, new DocRunFacts { ModuleBadges = moduleBadges }).System,
            hasRequirements, hasGovernance);

    /// <summary>The Requirements Coverage page of <paramref name="modules"/>.</summary>
    public static string? Requirements(
        IReadOnlyList<ModuleDecl> modules,
        TrulicProjectConfig? config = null,
        DocClaimRun? claims = null) =>
        DocumentationMarkdownEmitter.EmitRequirements(DocSystemBuilder.Build(
            modules, analysis: null, config, new DocRunFacts { Claims = claims }).System);

    /// <summary>The Tag Governance page of <paramref name="modules"/>.</summary>
    public static string? TagGovernance(IReadOnlyList<ModuleDecl> modules) =>
        DocumentationMarkdownEmitter.EmitTagGovernance(DocSystemBuilder.Build(modules).System);

    /// <summary>The HTML page of <paramref name="modules"/> from its Markdown <paramref name="pages"/>.</summary>
    public static string Html(
        IReadOnlyList<ModuleDecl> modules,
        IReadOnlyList<HtmlDocPage> pages,
        IReadOnlyList<ModuleTrustEntry>? buildTrust,
        string mermaidScript) =>
        DocumentationHtmlEmitter.Emit(
            DocSystemBuilder.Build(modules, analysis: null, run: new DocRunFacts { BuildTrust = buildTrust }).System,
            pages,
            mermaidScript);

    /// <summary>The diagram of the block <paramref name="host"/> declares within <paramref name="module"/>.</summary>
    public static MermaidRender Mermaid(ModuleDecl module, AstNode host)
    {
        var build = DocSystemBuilder.Build([module]);
        var docs = build.System.Modules.Single();
        var graph = host switch
        {
            UnionDecl union => docs.Unions.Single(u => u.Name == union.Name).TransitionGraph,
            ShapeDecl shape => docs.Shapes.Single(s => s.Name == shape.Name).TransitionGraph,
            EntityDecl entity => docs.Entities.Single(e => e.Name == entity.Name).TransitionGraph,
            _ => throw new ArgumentException($"{host.GetType().Name} declares no transitions block.", nameof(host)),
        };
        return new MermaidRender(
            graph is null ? "" : MermaidEmitter.Emit(graph),
            [.. build.Diagnostics.Select(d => d.Diagnostic)]);
    }

    /// <summary>The diagram of a union's own block.</summary>
    public static MermaidRender Mermaid(UnionDecl union) => Mermaid(union, union);

    /// <summary>The diagram of the block <paramref name="host"/> declares,
    /// over <paramref name="union"/>: the two built as one module.</summary>
    public static MermaidRender Mermaid(AstNode host, UnionDecl union)
    {
        AstNode[] declarations = ReferenceEquals(host, union) ? [union] : [union, host];
        var module = new ModuleDecl("Render", [], declarations, null, host.Location);
        return Mermaid(module, host);
    }

    private static DocModule ModuleOf(DocSystem docs, string name) =>
        docs.Modules.FirstOrDefault(m => m.Name == name)
        ?? throw new ArgumentException($"No module '{name}' in the model.", nameof(name));
}
