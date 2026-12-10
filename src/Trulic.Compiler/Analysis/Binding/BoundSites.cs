using System;
using System.Collections.Generic;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Hir;

namespace Trulic.Compiler.Analysis.Binding;

/// <summary>Forwards the analysis passes that do not read the typed HIR yet to the scope walk in
/// <see cref="HirReader"/>, reading typed modules.</summary>
internal static class BoundSites
{
    internal static ISet<string> BindersUnder(
        AstNode root,
        IReadOnlyDictionary<string, string> baseScope,
        ModuleAnalysis analysis) =>
        HirReader.After.BindersUnder(root, baseScope, analysis);

    internal static IReadOnlyList<BoundSite> BranchResults(
        AstNode expression,
        IReadOnlyDictionary<string, string> scope,
        IReadOnlyDictionary<string, TypeRef> types,
        ModuleAnalysis analysis) =>
        HirReader.After.BranchResults(expression, scope, types, analysis);

    internal static IReadOnlyList<BoundSite> Collect(
        AstNode root,
        IReadOnlyDictionary<string, string> baseScope,
        ModuleAnalysis analysis,
        IReadOnlyList<PathGuard> initialGuards,
        Func<AstNode, bool> select,
        ISet<string>? binders = null,
        IReadOnlyDictionary<string, TypeRef>? baseTypes = null) =>
        HirReader.After.Collect(root, baseScope, analysis, initialGuards, select, binders, baseTypes);

    internal static IReadOnlyList<BoundSite> Collect(
        CodeRoot root,
        ModuleAnalysis analysis,
        Func<AstNode, bool> select) =>
        HirReader.After.Collect(root, analysis, select);

    internal static IReadOnlyList<BoundSite> Collect(
        ExpressionRoot root,
        ModuleAnalysis analysis,
        Func<AstNode, bool> select) =>
        HirReader.After.Collect(root, analysis, select);

    internal static IReadOnlyList<BoundSite> CollectEvaluated(
        ExpressionRoot root,
        ModuleAnalysis analysis,
        Func<AstNode, bool> select) =>
        HirReader.After.CollectEvaluated(root, analysis, select);

    internal static IReadOnlyList<BoundSite> CollectFrom(
        BoundSite seed,
        AstNode node,
        Dictionary<string, string> scope,
        Dictionary<string, TypeRef> types,
        ModuleAnalysis analysis,
        Func<AstNode, bool> select) =>
        HirReader.After.CollectFrom(seed, node, scope, types, analysis, select);

    internal static IReadOnlyList<BoundSite> CollectMemberOperations(
        CodeRoot root,
        ModuleAnalysis analysis,
        Func<AstNode, bool> select) =>
        HirReader.After.CollectMemberOperations(root, analysis, select);

    internal static IReadOnlyList<BoundSite> CollectMemberOperations(
        ExpressionRoot root,
        ModuleAnalysis analysis,
        Func<AstNode, bool> select) =>
        HirReader.After.CollectMemberOperations(root, analysis, select);

    internal static IReadOnlyList<BoundSite> CollectUnder(
        AstNode node,
        IReadOnlyDictionary<string, string> scope,
        IReadOnlyDictionary<string, TypeRef> types,
        IReadOnlyDictionary<string, BoundType>? boundTypes,
        ModuleAnalysis analysis,
        Func<AstNode, bool> select) =>
        HirReader.After.CollectUnder(node, scope, types, boundTypes, analysis, select);

    internal static IReadOnlyDictionary<AstNode, BoundSite> SitesUnder(
        AstNode node,
        IReadOnlyDictionary<string, string> scope,
        IReadOnlyDictionary<string, TypeRef> types,
        IReadOnlyDictionary<string, BoundType>? boundTypes,
        ModuleAnalysis analysis) =>
        HirReader.After.SitesUnder(node, scope, types, boundTypes, analysis);
}
