using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Ast;

namespace Trulic.Compiler.Analysis;

public static partial class LogicHasher
{
    private sealed class SourceHashes : Dictionary<string, ulong>
    {
        internal IReadOnlyList<ModuleDecl> Modules { get; }
        internal System.Collections.Concurrent.ConcurrentDictionary<string, ModuleAnalysis> Analyses { get; } = new(StringComparer.Ordinal);
        internal SourceHashes(Dictionary<string, ulong> values, IReadOnlyList<ModuleDecl> modules) : base(values, StringComparer.Ordinal) => Modules = modules.ToArray();
    }

    private static ulong FoldBoundReferences(ulong seed, AstNode block, string self, SourceHashes hashes)
    {
        if (AnalysisFor(self, hashes) is not { } analysis) return seed;
        var references = new HashSet<string>(StringComparer.Ordinal);
        CollectBoundReferences(block, analysis, references);
        return FoldQualified(seed, references, self, hashes);
    }

    /// <summary>The analysis of the module that declares <paramref name="self"/>, or null when none does.</summary>
    private static ModuleAnalysis? AnalysisFor(string self, SourceHashes hashes)
    {
        var module = hashes.Modules.Where(module => self.StartsWith(module.Name + ".", StringComparison.Ordinal))
            .OrderByDescending(module => module.Name.Length).FirstOrDefault();
        return module is null ? null : hashes.Analyses.GetOrAdd(module.Name, _ => ModuleAnalysis.Build(module, hashes.Modules));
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
        var references = new HashSet<string>(StringComparer.Ordinal);
        CollectBoundReferences(node, analysis, references);
        return references;
    }

    /// <summary>Adds the declarations <paramref name="root"/> and every node below it refer to, specification
    /// blocks included, as the typing of <paramref name="analysis"/> resolves them.</summary>
    private static void CollectBoundReferences(AstNode root, ModuleAnalysis analysis, HashSet<string> references) =>
        new SyntaxForm(new StringBuilder(256), specification: true, visit: node => AddBoundReferences(node, analysis, references))
            .Node(root);

    /// <param name="atPlace">Reads the type and the symbol recorded at the place of <paramref name="node"/>, and no
    /// receiver function: see <see cref="ClaimHash"/>.</param>
    private static void AddBoundReferences(AstNode node, ModuleAnalysis analysis, HashSet<string> references, bool atPlace = false)
    {
        AddDeclaredType(atPlace ? analysis.Facts.TypeAtPlaceOf(node) : analysis.Facts.TypeOf(node), references);
        if (node is TypeRef type) AddDeclaredType(analysis.BindType(type), references);
        if (node is FunctionDecl function)
            foreach (var group in RejectionChannels.Of(function, analysis.RejectionDomains).Groups) AddDomain(group);
        // Inline rejections have no value symbol; their channel owner still matters.
        var rejection = node switch
        {
            CheckClause check => check.RejectsExpr,
            RejectStatement statement => statement.Error,
            VerifyExpectation expectation => expectation.RejectsValue,
            _ => null,
        };
        if (rejection is not null && RejectionForms.Resolve(rejection) is { Owner: not null } form)
            AddDomain(RejectionForms.WrittenOwner(form, RejectionScope.For(analysis.Module, analysis.BuiltOver)));

        if (node is IdentifierExpr or QualifiedIdentifierExpr or MemberAccessExpr or CallExpr or ConstructExpr)
            AddSymbol(atPlace ? analysis.Facts.SymbolAtPlaceOf(node) : analysis.Facts.SymbolOf(node));
        if (node is QualifiedIdentifierExpr path) AddSymbol(analysis.Facts.PathHeadSymbolOf(path));
        if (node is CallExpr call && !atPlace) AddSymbol(analysis.Facts.ReceiverFunctionOf(call));

        void AddSymbol(Symbol? symbol)
        {
            switch (symbol)
            {
                case Symbol.Declaration declaration: references.Add(declaration.Module + "." + declaration.Name); break;
                case Symbol.Variant variant: AddDeclaredType(variant.Owner, references); break;
                case Symbol.Example example: AddDeclaredType(example.Owner, references); break;
                case Symbol.Member member: AddDeclaredType(member.Owner, references); break;
            }
        }

        void AddDomain(VariantDomain? domain)
        {
            if (domain?.DeclaringModule is { } module) references.Add(module + "." + domain.Name);
        }
    }
}
