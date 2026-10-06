using System;
using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Ast;

namespace Trulic.Compiler.Analysis.Binding;

/// <summary>
/// The bare names at a payload position of a <c>match</c> arm or a
/// <c>table</c> row that name a variant of the position's type (#1134): a
/// <c>Some(…)</c> payload, a variant payload and the field of a shape or entity
/// destructure, at any depth. The positions and their types are
/// <see cref="PatternSlots{TSubject}"/>'s, over the subject the binder types.
/// Keyed by the location of the name. <see cref="UfcsRewriter"/> writes the
/// union in on the analysis and the code-gen path, so every later phase reads
/// the name as its qualified spelling. Any other bare name in a payload binds,
/// and a bare name at the top of an arm answers to the subject and is not here.
/// A subject that may be a rejecting call declines, as TRULIC2098 does.
/// </summary>
internal static class BarePayloadVariants
{
    private static readonly IReadOnlyDictionary<SourceLocation, VariantDomain> None =
        new Dictionary<SourceLocation, VariantDomain>();

    public static IReadOnlyDictionary<SourceLocation, VariantDomain> Collect(
        ModuleDecl module,
        ModuleAnalysis analysis,
        IReadOnlyDictionary<string, ModuleDecl> moduleLookup)
    {
        var roots = ExpressionRootEnumerator.Enumerate(module).ToList();
        if (roots.Count == 0)
            return None;

        var symbols = new SymbolTable(module.Name);
        symbols.Register(module);
        foreach (var import in module.Imports)
        {
            if (string.Equals(import.ModulePath, module.Name, StringComparison.Ordinal)
                || !moduleLookup.TryGetValue(import.ModulePath, out var imported))
            {
                continue;
            }
            var source = new SymbolTable(imported.Name);
            source.Register(imported);
            symbols.ImportFrom(source, import);
        }

        var injectionScope = VariantDomains.InjectionScope.Build([.. moduleLookup.Values]);
        var resolver = new DeclaredTypeSubjects(symbols, moduleLookup, module.Name, analysis, injectionScope);
        var scope = new PatternScope(moduleLookup, module.Name);
        var functions = RejectionSites.IndexModuleFunctions(module);
        IReadOnlyDictionary<CallExpr, TemporalMembers.Member>? conversions = null;
        var found = new Dictionary<SourceLocation, VariantDomain>();

        foreach (var root in roots)
        foreach (var site in BoundSites.Collect(root, analysis, static node => node is MatchExpr or TableExpr))
        {
            IEnumerable<(AstNode Subject, AstNode Pattern)> cells = site.Node switch
            {
                MatchExpr match => match.Arms.Select(arm => (match.Subject, arm.Pattern)),
                TableExpr table => table.Rows.SelectMany(row => row.Patterns
                    .Take(table.InputVars.Count)
                    .Select((pattern, column) => (table.InputVars[column], pattern))),
                _ => [],
            };
            foreach (var (subjectExpr, pattern) in cells)
            {
                if (pattern is not (SomeExpr or CallExpr or ConstructExpr))
                    continue;
                conversions ??= TemporalRejectionSites.Collect(module, analysis).ByNode;
                if (ForeignVariantPatternAnalyzer.MayReject(subjectExpr, site.Scope, symbols, functions, conversions)
                    || ExpressionTypes.ResolveBoundType(
                        subjectExpr, site.Scope, site.Types, site.BoundTypes, analysis) is not { } bound
                    || DeclaredTypeSubjects.ResolveBound(bound, analysis, injectionScope) is not { } subject)
                {
                    continue;
                }
                var slots = new List<PatternSlots<DeclaredTypeSubject>.Slot>();
                PatternSlots<DeclaredTypeSubject>.Collect(
                    pattern, subject, describes: null, analysis, resolver, scope,
                    static node => node is IdentifierExpr or QualifiedIdentifierExpr or MemberAccessExpr
                        or LiteralExpr or BinaryExpr or UnaryExpr,
                    slots);
                foreach (var slot in slots)
                {
                    if (slot.Node is IdentifierExpr { Name: not "_" } name
                        && slot.Subject?.Domain is { } domain
                        && domain.Declares(name.Name))
                    {
                        found[name.Location] = domain;
                    }
                }
            }
        }
        return found;
    }
}
