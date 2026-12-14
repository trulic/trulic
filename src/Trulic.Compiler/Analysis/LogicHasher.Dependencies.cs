using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Hir;

namespace Trulic.Compiler.Analysis;

public static partial class LogicHasher
{
    private static readonly ConditionalWeakTable<ModuleAnalysis, BoundModule> AnalysisBoundCache = new();

    private sealed class SourceHashes : Dictionary<string, ulong>
    {
        internal ModuleDecl[] Modules { get; }
        internal ConcurrentDictionary<string, ModuleAnalysis> Analyses { get; } = new(StringComparer.Ordinal);
        internal ConcurrentDictionary<string, BoundModule> BoundModules { get; } = new(StringComparer.Ordinal);

        internal SourceHashes(Dictionary<string, ulong> values, IReadOnlyList<ModuleDecl> modules)
            : base(values, StringComparer.Ordinal) => Modules = modules.ToArray();

        internal SourceHashes(Dictionary<string, ulong> values, IReadOnlyList<BoundModule> modules)
            : base(values, StringComparer.Ordinal)
        {
            for (var i = 0; i < modules.Count; i++)
            {
                var bound = modules[i];
                Analyses.TryAdd(bound.Name, bound.Analysis);
                BoundModules.TryAdd(bound.Name, bound);
            }
            Modules = [];
        }
    }

    private static BoundModule BoundOf(ModuleAnalysis analysis) =>
        AnalysisBoundCache.GetValue(analysis, static a => HirBinder.BindOver(a.Module, a));

    private static ulong FoldBoundReferences(ulong seed, AstNode block, string self, SourceHashes hashes)
    {
        if (BoundFor(self, hashes) is not { } bound) return seed;
        return FoldBoundReferences(seed, ResolveBoundNode(block, bound), self, hashes);
    }

    private static ulong FoldBoundReferences(ulong seed, BoundNode block, string self, SourceHashes hashes)
    {
        if (BoundFor(self, hashes) is not { } bound) return seed;
        var references = new HashSet<string>(StringComparer.Ordinal);
        CollectBoundReferences(block, bound.Analysis, references);
        return FoldQualified(seed, references, self, hashes);
    }

    /// <summary>The bound module that declares <paramref name="self"/>, or null when none does.</summary>
    private static BoundModule? BoundFor(string self, SourceHashes hashes)
    {
        if (hashes.Modules.Length == 0)
            return hashes.BoundModules.Values
                .Where(bound => self.StartsWith(bound.Name + ".", StringComparison.Ordinal))
                .OrderByDescending(bound => bound.Name.Length).FirstOrDefault();
        var module = hashes.Modules.Where(module => self.StartsWith(module.Name + ".", StringComparison.Ordinal))
            .OrderByDescending(module => module.Name.Length).FirstOrDefault();
        if (module is null) return null;
        return hashes.BoundModules.GetOrAdd(module.Name, name =>
        {
            var analysis = hashes.Analyses.GetOrAdd(name, _ => ModuleAnalysis.Build(module, hashes.Modules));
            return BoundOf(analysis);
        });
    }

    private static ulong FoldQualified(ulong seed, HashSet<string> references, string self, IReadOnlyDictionary<string, ulong> hashes)
    {
        foreach (var name in references.OrderBy(name => name, StringComparer.Ordinal))
            if (name != self && hashes.TryGetValue(name, out var hash)) seed = Combine(seed, hash);
        return seed;
    }

    internal static ModuleAnalysisSet ReferenceAnalyses(IReadOnlyList<ModuleDecl> modules) =>
        ModuleAnalysisSet.Build(Written(modules));

    internal static HashSet<string> BoundReferences(AstNode node, ModuleAnalysis analysis)
    {
        if (node is null) throw new ArgumentNullException(nameof(node));
        if (analysis is null) throw new ArgumentNullException(nameof(analysis));
        var bound = BoundOf(analysis);
        return BoundReferences(ResolveBoundNode(node, bound), analysis);
    }

    internal static HashSet<string> BoundReferences(BoundNode node, ModuleAnalysis analysis)
    {
        if (node is null) throw new ArgumentNullException(nameof(node));
        if (analysis is null) throw new ArgumentNullException(nameof(analysis));
        var references = new HashSet<string>(StringComparer.Ordinal);
        CollectBoundReferences(node, analysis, references);
        return references;
    }

    private static BoundNode ResolveBoundNode(AstNode node, BoundModule bound)
    {
        if (bound.Node(node) is { } existing)
            return existing;
        var unbound = new UnboundHir(bound);
        return node switch
        {
            VerifyBlock verify => unbound.Verify(verify),
            ForallBlock forall => unbound.Forall(forall),
            VerifyAssertion row => unbound.Row(row),
            FunctionDecl function => unbound.Function(function),
            ParamDecl parameter => unbound.Parameter(parameter),
            TypeRef type => unbound.TypeRef(type),
            CheckClause check => unbound.Check(check),
            Block block => unbound.Block(block),
            LetStatement or ReturnStatement or RejectStatement or EmitStatement or IfStatement or ExprStatement =>
                unbound.Statement(node),
            ShapeDecl or EntityDecl or UnionDecl or ErrorDecl or EnumDecl or TypeAliasDecl or TraitDecl or TagDecl or ProjectionDecl =>
                HirBinder.BindDeclarationsOver(bound.Syntax, bound.Analysis, [node])[0],
            _ => unbound.Expression(node),
        };
    }

    /// <summary>Adds the declarations <paramref name="root"/> and every node below it refer to, specification
    /// blocks included, as the typing of <paramref name="analysis"/> resolves them.</summary>
    private static void CollectBoundReferences(BoundNode root, ModuleAnalysis analysis, HashSet<string> references)
    {
        var form = new HirForm(analysis, new StringBuilder(256), references, includeSlotLandings: root is not BoundVerifyRow);
        form.Node(root);
        if (root is BoundDecl declaration)
        {
            form.Specification(declaration);
        }
        else if (root is BoundTransitions transitions)
        {
            foreach (var verify in transitions.Verify)
                form.Node(verify);
            foreach (var forall in transitions.Forall)
                form.Node(forall);
        }
    }
}
