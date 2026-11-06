using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Analysis;

/// <summary>One place a module declares a value name: what declares it, the
/// name, and where it is written.</summary>
public readonly record struct ValueNameSite(string Kind, string Name, SourceLocation Location)
{
    /// <summary>One past the name as written, where the parser recorded it.</summary>
    public SourceLocation? NameEnd { get; init; }
}

/// <summary>
/// The casing rule for value names (#1241, D16). A value name — a
/// parameter (of a function or of a transition), a lambda parameter, an arm
/// binding, a <c>forall</c> binding — starts lowercase or with <c>_</c>,
/// because a PascalCase name is a type or a case. A <c>let</c>, a fact's
/// binding and a projection's event binding are value names too, which the parser already
/// reads only as a lowercase identifier, so the rule never reports one; they
/// are listed as sites all the same, because a rename must not capture them
/// (<c>Amount</c> beside <c>let amount</c> keeps its spelling). A pattern reads a name by its case
/// alone: <c>previous</c> binds, <c>Previous</c> is a case. The rule is what
/// makes that reading total, so a parameter named like its type
/// (<c>Status: Status</c>) is no longer a second meaning the reader has to
/// resolve.
/// <para>
/// The sites are syntactic: <see cref="Sites"/> lists every declaration of a
/// value name in a module, PascalCase or not, and
/// <see cref="ValueNameCaseAnalyzer"/> reports the PascalCase ones.
/// <see cref="Suggest"/> is the one spelling the diagnostic, the
/// <c>compile fix</c> rename (<see cref="ValueNameCaseRewriter"/>) and the
/// editor's quick fix all write.
/// </para>
/// </summary>
public static class ValueNameCase
{
    /// <summary>Whether <paramref name="name"/> is spelled as a value: it
    /// starts with a character that is not an uppercase letter. The parser
    /// reads a pattern's top name by the same test.</summary>
    public static bool IsValueName(string name) =>
        !string.IsNullOrEmpty(name) && !char.IsUpper(name[0]);

    /// <summary>
    /// The value spelling of a PascalCase name: its leading run of capitals
    /// lowercased, except the last one when a lowercase letter follows it, so
    /// <c>ProductId</c> is <c>productId</c>, <c>ID</c> is <c>id</c> and
    /// <c>URLPath</c> is <c>urlPath</c>. Null when the spelling is a keyword
    /// or not an identifier, because no rename can write it.
    /// </summary>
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

    /// <summary>Every declaration of a value name in <paramref name="module"/>,
    /// in source order, each once.</summary>
    public static IReadOnlyList<ValueNameSite> Sites(ModuleDecl module)
    {
        if (module is null) throw new ArgumentNullException(nameof(module));
        var sites = new List<ValueNameSite>();
        var seen = new HashSet<(string, int, int)>();
        // Where a parameter's or a binding's name ends as written, by place.
        var ends = new Dictionary<SourceLocation, SourceLocation>();
        foreach (var (at, end) in NameEnds(module))
            if (!ends.ContainsKey(at))
                ends[at] = end;

        void Add(string kind, string name, SourceLocation location)
        {
            if (name.Length > 0 && name != "_" && seen.Add((name, location.Line, location.Column)))
                sites.Add(new ValueNameSite(kind, name, location)
                {
                    NameEnd = ends.TryGetValue(location, out var end) ? end : null,
                });
        }

        foreach (var declaration in module.Declarations)
        {
            switch (declaration)
            {
                case FunctionDecl function:
                    foreach (var parameter in function.Params)
                        Add("parameter", parameter.Name, parameter.Location);
                    foreach (var block in function.ForallBlocks)
                        foreach (var binding in block.Bindings)
                            Add("forall binding", binding.Name, binding.Location);
                    break;
                case ShapeDecl { Transitions: { } transitions }:
                    AddTransitionParameters(transitions, Add);
                    break;
                case EntityDecl { Transitions: { } transitions }:
                    AddTransitionParameters(transitions, Add);
                    break;
                // A union's own block, where the union value is the state (#744).
                case UnionDecl { Transitions: { } transitions }:
                    AddTransitionParameters(transitions, Add);
                    break;
                // Always lowercase (the parser reads an identifier), listed
                // for the rename's capture check.
                case ProjectionDecl projection:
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

    /// <summary>The names whose end the parser recorded: every parameter and
    /// every <c>forall</c> binding.</summary>
    private static IEnumerable<(SourceLocation At, SourceLocation End)> NameEnds(ModuleDecl module)
    {
        foreach (var declaration in module.Declarations)
        {
            if (declaration is FunctionDecl function)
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
                ShapeDecl shape => shape.Transitions,
                EntityDecl entity => entity.Transitions,
                UnionDecl union => union.Transitions,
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

    private static void AddTransitionParameters(TransitionsBlock transitions, Action<string, string, SourceLocation> add)
    {
        foreach (var entry in transitions.Entries)
            foreach (var parameter in entry.Params)
                add("parameter", parameter.Name, parameter.Location);
        // Always lowercase (the parser reads an identifier), listed for the
        // rename's capture check, as a projection's event binding is: a
        // fact binds its variant's value (#744).
        // A fact's head and an arrow's source are patterns (#1241 D16), read
        // as a match arm's is: every name the pattern binds is a site, at the
        // name, whether it binds the whole value (`Captured c`, `Hold h`), a
        // payload field by position (`Captured(amount)`) or by field
        // (`Hold { Until: u }`).
        foreach (var group in transitions.Handles)
            foreach (var fact in group.Facts)
            {
                if (fact.HeadPattern is { } head)
                    foreach (var binder in TransitionPatterns.Binders(head))
                        add("fact binding", binder.Name, binder.Location);
                else if (fact.Binding is { } binding)
                    add("fact binding", binding, fact.Location);
            }
        foreach (var entry in transitions.Entries.Concat(transitions.Handles.SelectMany(group => group.Facts)))
            foreach (var arrow in entry.Arrows.Where(arrow => !arrow.Inherited))
                foreach (var binder in TransitionPatterns.AllSourceBinders(arrow))
                    add("source binding", binder.Name, binder.Location);
        // A claim about a transition binds its values as a function's
        // `forall` does (#744's claims, merged into D16).
        foreach (var block in transitions.ForallBlocks)
            foreach (var binding in block.Bindings)
                add("forall binding", binding.Name, binding.Location);
    }

    private static void Walk(AstNode node, Action<string, string, SourceLocation> add)
    {
        switch (node)
        {
            // Always lowercase (the parser reads an identifier), listed for
            // the rename's capture check.
            case LetStatement let:
                add("let binding", let.Name, let.Location);
                break;
            case LambdaExpr lambda:
                add("lambda parameter", lambda.Parameter, lambda.Location);
                break;
            // Every name an arm's or a row's pattern binds (#1241 D16), at
            // the top (`x`), after a case (`Ready r`), by position
            // (`Ready(amount)`) or by field (`Ready { Amount: a }`).
            case MatchExpr match:
                foreach (var binder in match.Arms.SelectMany(arm => ExpressionTypes.ArmBindingIdentifiers(arm.Pattern)))
                    add("arm binding", binder.Name, binder.Location);
                break;
            case TableExpr table:
                foreach (var binder in table.Rows.SelectMany(row => row.Patterns).SelectMany(ExpressionTypes.ArmBindingIdentifiers))
                    add("arm binding", binder.Name, binder.Location);
                break;
            // A case followed by a name outside an arm.
            case BindingPattern binding:
                add("arm binding", binding.Name.Name, binding.Name.Location);
                break;
        }
        foreach (var child in AstWalk.Children(node))
            Walk(child, add);
    }
}
