using System;
using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;
using Trulic.Compiler.Syntax.Tree;
using Trulic.Compiler.Syntax.Views;

namespace Trulic.Compiler.Analysis;

/// <summary>
/// <c>self</c> names the host whose field <c>self.Field</c> reads, so no binder takes the name: a parameter, a
/// <c>let</c>, a lambda parameter, an arm binding or a <c>forall</c> binding named <c>self</c> is
/// <see cref="DiagnosticCodes.ReservedSelfBinder"/> at its declaration. <c>self.Field</c> then has one meaning
/// wherever it is written. A binder another rule already reports keeps that report: a parameter of a transition that
/// takes a state (<see cref="DiagnosticCodes.ReservedTransitionReceiverParameter"/>), and a source's or a fact head's
/// binder (<see cref="DiagnosticCodes.DuplicateDeclaration"/>).
/// <para>A pattern and a <c>forall</c> each bind a name once, so the second binding of a name is
/// <see cref="DiagnosticCodes.DuplicateDeclaration"/>.</para>
/// </summary>
internal static class SelfBinderAnalyzer
{
    public const string Self = "self";

    public static IEnumerable<Diagnostic> Analyze(ParsedModule module) =>
        module.SyntaxTree is { } tree && ModuleSyntax.Of(tree) is { } syntax
            ? Analyze(syntax)
            : [];

    internal static IEnumerable<Diagnostic> Analyze(ModuleSyntax module)
    {
        HashSet<SourceLocation>? reported = null;
        HashSet<(SyntaxNode Head, string Name)>? bound = null;
        foreach (var site in CollectValueNameSites(module))
        {
            if (site.Head is { } head && !(bound ??= []).Add((head, site.Name)))
            {
                var claim = head.Kind == SyntaxKind.VerifyForallBlock;
                yield return new Diagnostic(
                    DiagnosticCodes.DuplicateDeclaration,
                    $"This {(claim ? "`forall`" : "pattern")} binds `{site.Name}` twice, but a name stands for one value",
                    DiagnosticSeverity.Error,
                    site.Location)
                {
                    Help = claim ? "Rename this binding." : "Rename this binding, or write `_` for a value that nothing reads.",
                };
            }
            if (site.Name != Self)
                continue;
            reported ??= ReportedElsewhere(module);
            if (reported.Contains(site.Location))
                continue;
            yield return new Diagnostic(
                DiagnosticCodes.ReservedSelfBinder,
                $"{Article(site.Kind)} {site.Kind} cannot be named `self`: `self` names the host, and `self.Field` reads the host's field wherever it is written",
                DiagnosticSeverity.Error,
                site.Location)
            {
                Help = $"rename the {site.Kind}",
            };
        }
    }

    internal static IReadOnlyList<ValueNameSite> CollectValueNameSites(ModuleSyntax module)
    {
        if (module is null) throw new ArgumentNullException(nameof(module));
        var sites = new List<ValueNameSite>();
        var seen = new HashSet<(string, int, int)>();

        void Add(string kind, string? name, SourceLocation location, SourceLocation? nameEnd, SyntaxView? head)
        {
            if (!string.IsNullOrEmpty(name) && name != "_" && seen.Add((name!, location.Line, location.Column)))
                sites.Add(new ValueNameSite(kind, name!, location) { NameEnd = nameEnd, Head = head?.Node });
        }

        foreach (var declaration in module.Declarations)
        {
            switch (declaration)
            {
                case FunctionDeclarationSyntax function:
                    foreach (var parameter in function.Params)
                        Add("parameter", parameter.Name, parameter.Location, parameter.NameToken?.EndLocation, null);
                    foreach (var block in function.ForallBlocks)
                        foreach (var binding in block.Bindings)
                            Add("forall binding", binding.Name, binding.Location, binding.NameToken?.EndLocation, block);
                    break;
                case RecordDeclarationSyntax { Transitions: { } transitions }:
                    AddTransitionParameters(transitions, Add);
                    break;
                case UnionDeclarationSyntax { Transitions: { } transitions }:
                    AddTransitionParameters(transitions, Add);
                    break;
                case ProjectionDeclarationSyntax projection:
                    foreach (var handler in projection.Handlers)
                        Add("event binding", handler.BindingName, handler.Location, null, null);
                    break;
            }
        }

        foreach (var root in SyntaxWalk.WrittenRoots(module))
            Walk(root, Add);

        return sites
            .OrderBy(s => s.Location.Line).ThenBy(s => s.Location.Column)
            .ToList();
    }

    private static void AddTransitionParameters(
        TransitionsBlockSyntax transitions,
        Action<string, string?, SourceLocation, SourceLocation?, SyntaxView?> add)
    {
        foreach (var entry in transitions.Entries)
            foreach (var parameter in entry.Params)
                add("parameter", parameter.Name, parameter.Location, parameter.NameToken?.EndLocation, null);
        foreach (var group in transitions.Handles)
            foreach (var fact in group.Facts)
                foreach (var binder in SyntaxPatternHelpers.BindingTokens(fact.HeadPattern))
                    add("fact binding", binder.Value, binder.Location, null, fact.HeadPattern);
        foreach (var entry in transitions.Entries)
            foreach (var arrow in entry.Arrows)
                foreach (var source in arrow.Sources)
                    foreach (var binder in SyntaxPatternHelpers.BindingTokens(source))
                        add("source binding", binder.Value, binder.Location, null, source);
        foreach (var group in transitions.Handles)
            foreach (var fact in group.Facts)
                foreach (var arrow in fact.Arrows)
                    foreach (var source in arrow.Sources)
                        foreach (var binder in SyntaxPatternHelpers.BindingTokens(source))
                            add("source binding", binder.Value, binder.Location, null, source);
        foreach (var block in transitions.ForallBlocks)
            foreach (var binding in block.Bindings)
                add("forall binding", binding.Name, binding.Location, binding.NameToken?.EndLocation, block);
    }

    private static void Walk(SyntaxView view, Action<string, string?, SourceLocation, SourceLocation?, SyntaxView?> add)
    {
        switch (view)
        {
            case LetStatementSyntax let:
                add("let binding", let.Name, let.Location, null, null);
                break;
            case LambdaExpressionSyntax lambda:
                foreach (var parameter in lambda.ParameterTokens)
                    add("lambda parameter", parameter.Value, parameter.Location, null, null);
                break;
            case MatchExpressionSyntax match:
                foreach (var arm in match.Arms)
                    foreach (var binder in SyntaxPatternHelpers.BindingTokens(arm.Pattern))
                        add("arm binding", binder.Value, binder.Location, null, arm);
                break;
            case TableExpressionSyntax table:
                foreach (var row in table.Rows)
                    foreach (var pattern in row.Patterns)
                        foreach (var binder in SyntaxPatternHelpers.BindingTokens(pattern))
                            add("arm binding", binder.Value, binder.Location, null, row);
                break;
            // A case followed by a name outside an arm.
            case BoundCasePatternSyntax { NameToken: { } token }:
                add("arm binding", token.Value, token.Location, null, null);
                break;
        }
        foreach (var child in SyntaxWalk.Children(view))
            Walk(child, add);
    }

    private static string Article(string kind) => kind[0] is 'a' or 'e' or 'i' or 'o' or 'u' ? "An" : "A";

    private static HashSet<SourceLocation> ReportedElsewhere(ModuleSyntax module)
    {
        var reported = new HashSet<SourceLocation>();
        foreach (var decl in module.Declarations)
        {
            var block = decl switch
            {
                RecordDeclarationSyntax record => record.Transitions,
                UnionDeclarationSyntax union => union.Transitions,
                _ => null,
            };
            if (block is null)
                continue;
            foreach (var entry in block.Entries)
            {
                if (!entry.IsCreation)
                    foreach (var parameter in entry.Params)
                        reported.Add(parameter.Location);
                foreach (var arrow in entry.Arrows)
                    foreach (var source in arrow.Sources)
                        foreach (var binder in SyntaxPatternHelpers.BindingTokens(source))
                            reported.Add(binder.Location);
            }
            foreach (var group in block.Handles)
            {
                foreach (var fact in group.Facts)
                {
                    foreach (var binder in SyntaxPatternHelpers.BindingTokens(fact.HeadPattern))
                        reported.Add(binder.Location);
                    foreach (var arrow in fact.Arrows)
                        foreach (var source in arrow.Sources)
                            foreach (var binder in SyntaxPatternHelpers.BindingTokens(source))
                                reported.Add(binder.Location);
                }
            }
        }
        return reported;
    }
}
