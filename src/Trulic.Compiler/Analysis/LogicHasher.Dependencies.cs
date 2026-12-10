using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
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
        var module = hashes.Modules.Where(module => self.StartsWith(module.Name + ".", StringComparison.Ordinal))
            .OrderByDescending(module => module.Name.Length).FirstOrDefault();
        if (module is null) return seed;
        var analysis = hashes.Analyses.GetOrAdd(module.Name, _ => ModuleAnalysis.Build(module, hashes.Modules));
        var references = new HashSet<string>(StringComparer.Ordinal);
        CollectBoundReferences(block, analysis, references, SpecifiedPropertiesOf);
        return FoldQualified(seed, references, self, hashes);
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
        CollectBoundReferences(node, analysis, references, SpecifiedPropertiesOf);
        return references;
    }

    private static void CollectBoundReferences(object? value, ModuleAnalysis analysis, HashSet<string> references,
        Func<Type, PropAccessor[]> propertiesOf)
    {
        if (value is AstNode node)
        {
            AddType(analysis.Facts.TypeOf(node));
            if (node is TypeRef type) AddType(analysis.BindType(type));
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
                AddSymbol(analysis.Facts.SymbolOf(node));
            if (node is QualifiedIdentifierExpr path) AddSymbol(analysis.Facts.PathHeadSymbolOf(path));
            if (node is CallExpr call) AddSymbol(analysis.Facts.ReceiverFunctionOf(call));
            foreach (var property in propertiesOf(node.GetType()))
                CollectBoundReferences(property.Get(node), analysis, references, propertiesOf);
        }
        else if (value is IEnumerable items && value is not string)
            foreach (var item in items) CollectBoundReferences(item, analysis, references, propertiesOf);

        void AddSymbol(Symbol? symbol)
        {
            switch (symbol)
            {
                case Symbol.Declaration declaration: references.Add(declaration.Module + "." + declaration.Name); break;
                case Symbol.Variant variant: AddType(variant.Owner); break;
                case Symbol.Example example: AddType(example.Owner); break;
                case Symbol.Member member: AddType(member.Owner); break;
            }
        }

        void AddDomain(VariantDomain? domain)
        {
            if (domain?.DeclaringModule is { } module) references.Add(module + "." + domain.Name);
        }

        void AddType(BoundType? type)
        {
            if (type is null) return;
            if (type.Identity is BoundTypeIdentity.Declared declared) references.Add(declared.ModuleName + "." + declared.Name);
            if (type.Identity is BoundTypeIdentity.Case narrowed) references.Add(narrowed.ModuleName + "." + narrowed.UnionName);
            foreach (var argument in type.TypeArguments) AddType(argument);
        }
    }
}
