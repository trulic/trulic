using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Hir;
using Trulic.Compiler.Syntax;
using Trulic.Compiler.Syntax.Tree;
using Trulic.Compiler.Syntax.Views;

namespace Trulic.Compiler.Analysis;

public readonly record struct ValueNameSite(string Kind, string Name, SourceLocation Location)
{
    public SourceLocation? NameEnd { get; init; }

    /// <summary>The pattern, arm or <c>forall</c> that binds the name beside others, or null for a name bound alone.</summary>
    internal SyntaxNode? Head { get; init; }
}

public static class ValueNameCase
{
    public static bool IsValueName(string name) =>
        !string.IsNullOrEmpty(name) && !char.IsUpper(name[0]);

    public static string? Suggest(string name)
    {
        if (string.IsNullOrEmpty(name) || IsValueName(name))
            return null;
        var run = 0;
        while (run < name.Length && char.IsUpper(name[run]))
            run++;
        var lowered = run > 1 && run < name.Length && char.IsLower(name[run]) ? run - 1 : run;
        var builder = new StringBuilder(name.Length);
        for (var i = 0; i < name.Length; i++)
            builder.Append(i < lowered ? char.ToLowerInvariant(name[i]) : name[i]);
        var suggestion = builder.ToString();
        return Token.Keywords.ContainsKey(suggestion) || !TrulicIdentifier.IsValid(suggestion)
            ? null
            : suggestion;
    }

    public static IReadOnlyList<ValueNameSite> Sites(ParsedModule module)
    {
        if (module is null) throw new ArgumentNullException(nameof(module));
        if (VariantDomains.TryModuleSyntax(module) is not { } syntax)
            return [];
        var sites = new List<ValueNameSite>();
        var seen = new HashSet<(string, int, int)>();
        // Where a parameter's or a binding's name ends as written, by place.
        var ends = new Dictionary<SourceLocation, SourceLocation>();
        foreach (var (at, end) in NameEnds(syntax))
            if (!ends.ContainsKey(at))
                ends[at] = end;

        void Add(string kind, string? name, SourceLocation location)
        {
            if (name is { Length: > 0 } && name != "_" && seen.Add((name, location.Line, location.Column)))
                sites.Add(new ValueNameSite(kind, name, location)
                {
                    NameEnd = ends.TryGetValue(location, out var end) ? end : null,
                });
        }

        foreach (var declaration in syntax.Declarations)
        {
            switch (declaration)
            {
                case FunctionDeclarationSyntax function:
                    foreach (var parameter in function.Params)
                        Add("parameter", parameter.Name, parameter.Location);
                    foreach (var block in function.ForallBlocks)
                        foreach (var binding in block.Bindings)
                            Add("forall binding", binding.Name, binding.Location);
                    break;
                case RecordDeclarationSyntax { Transitions: { } transitions }:
                    AddTransitionParameters(transitions, Add);
                    break;
                // A union's own block, where the union value is the state (#744).
                case UnionDeclarationSyntax { Transitions: { } transitions }:
                    AddTransitionParameters(transitions, Add);
                    break;
                case ProjectionDeclarationSyntax projection:
                    foreach (var handler in projection.Handlers)
                        Add("event binding", handler.BindingName, handler.Location);
                    break;
            }
        }

        foreach (var root in ExpressionRootEnumerator.Enumerate(module))
            Walk(root.Node, Add);

        return sites
            .OrderBy(s => s.Location.Line).ThenBy(s => s.Location.Column)
            .ToList();
    }

    private static IEnumerable<(SourceLocation At, SourceLocation End)> NameEnds(ModuleSyntax module)
    {
        foreach (var declaration in module.Declarations)
        {
            if (declaration is FunctionDeclarationSyntax function)
            {
                foreach (var parameter in function.Params)
                    if (parameter.NameEnd is { } end)
                        yield return (parameter.Location, end);
                foreach (var binding in function.ForallBlocks.SelectMany(block => block.Bindings))
                    if (binding.NameEnd is { } end)
                        yield return (binding.Location, end);
            }
            var transitions = declaration switch
            {
                RecordDeclarationSyntax record => record.Transitions,
                UnionDeclarationSyntax union => union.Transitions,
                _ => null,
            };
            foreach (var parameter in transitions?.Entries.SelectMany(entry => entry.Params) ?? [])
                if (parameter.NameEnd is { } end)
                    yield return (parameter.Location, end);
            foreach (var binding in transitions?.ForallBlocks.SelectMany(block => block.Bindings) ?? [])
                if (binding.NameEnd is { } end)
                    yield return (binding.Location, end);
        }
    }

    private static void AddTransitionParameters(TransitionsBlockSyntax transitions, Action<string, string?, SourceLocation> add)
    {
        foreach (var entry in transitions.Entries)
            foreach (var parameter in entry.Params)
                add("parameter", parameter.Name, parameter.Location);
        foreach (var group in transitions.Handles)
            foreach (var fact in group.Facts)
            {
                if (fact.HeadPattern is { } head)
                    foreach (var binder in TransitionPatterns.Binders(head))
                        add("fact binding", binder.Value, binder.Location);
                else if (fact.Binding is { } binding)
                    add("fact binding", binding, fact.Location);
            }
        foreach (var arrow in transitions.Entries.SelectMany(e => e.Arrows)
                     .Concat(transitions.Handles.SelectMany(group => group.Facts).SelectMany(f => f.Arrows)))
            foreach (var binder in TransitionPatterns.AllSourceBinders(arrow))
                add("source binding", binder.Value, binder.Location);
        foreach (var block in transitions.ForallBlocks)
            foreach (var binding in block.Bindings)
                add("forall binding", binding.Name, binding.Location);
    }

    private static void Walk(SyntaxView node, Action<string, string?, SourceLocation> add)
    {
        switch (node)
        {
            case LetStatementSyntax let:
                add("let binding", let.Name, let.Location);
                break;
            case LambdaExpressionSyntax lambda:
                foreach (var parameter in lambda.ParameterTokens)
                    add("lambda parameter", parameter.Value, parameter.Location);
                break;
            case MatchExpressionSyntax match:
                foreach (var binder in match.Arms.SelectMany(arm => arm.Pattern is null ? [] : HirReader.ArmBindingIdentifiers(arm.Pattern)))
                    add("arm binding", binder.Name, binder.Location);
                break;
            case TableExpressionSyntax table:
                foreach (var binder in table.Rows.SelectMany(row => row.Patterns).SelectMany(HirReader.ArmBindingIdentifiers))
                    add("arm binding", binder.Name, binder.Location);
                break;
            // A case followed by a name outside an arm.
            case BoundCasePatternSyntax { NameToken: { } token }:
                add("arm binding", token.Value, token.Location);
                break;
        }
        foreach (var child in SyntaxWalk.Children(node))
            Walk(child, add);
    }
}
