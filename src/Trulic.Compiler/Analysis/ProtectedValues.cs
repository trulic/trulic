using System;
using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Analysis.Mutation;
using Trulic.Compiler.CoreIr.Evaluation;
using Trulic.Compiler.Docs;
using Trulic.Compiler.Hir;
using Trulic.Compiler.Syntax;
using Trulic.Compiler.Syntax.Tree;

namespace Trulic.Compiler.Analysis;

/// <summary>The values of a module that a redacting tag hides because of where they go: what a row, a call, an example,
/// a seed, a record or an update gives a tagged parameter or field, what a function returns as a protected result, and
/// the <c>let</c> that computes one of them. An error about a landing does not quote them.</summary>
internal sealed class ProtectedValues(BoundModule hir)
{
    private readonly Lazy<Known> _known = new(() => Known.Of(hir));
    private readonly Lazy<DocDiagnosticRedaction> _evidence = new(() => DocDiagnosticRedaction.ForBoundModules(hir.WithImports()));

    private sealed record Known(HashSet<BoundNode> Hidden, Func<BoundExpr, bool> Flows, bool Any)
    {
        public static Known Of(BoundModule hir) => TaintAnalyzer.ProtectedResults.Reaching(hir) is { IsEmpty: false } results
            ? new Known(Collect(hir, results), results.FlowOf(hir, []), Any: true)
            : new Known([], _ => false, Any: false);
    }

    /// <summary>Whether the source of <paramref name="value"/> states a hidden value or names one.</summary>
    public bool Holds(BoundNode value) => _known.Value.Any && HirWalk.DescendantsAndSelf(value).Any(Hides);

    /// <summary>Whether an input that a proof finds in the declaration at <paramref name="at"/> can state a protected
    /// value. A report withholds the inputs of a claim by the same rule.</summary>
    public bool DecidesAt(SourceLocation at) =>
        _known.Value.Any && _evidence.Value.ProtectsEvidenceAt(hir.Name, at, generated: true);

    /// <summary>Whether a protected value flows into <paramref name="value"/>, which reads no parameter.</summary>
    public bool FlowsInto(BoundExpr value)
    {
        lock (_known)
            return _known.Value.Flows(value);
    }

    /// <summary>Whether <see cref="Spell"/> leaves a part of <paramref name="node"/> out.</summary>
    public bool Cuts(BoundNode node) => PartsLeftOut(node).Any();

    // A name states no value, unless it is a case of a union.
    private IEnumerable<BoundNode> PartsLeftOut(BoundNode node) => !_known.Value.Any ? [] : HirWalk.DescendantsAndSelf(node)
        .Where(part => Hides(part) && !(part.IsWrittenName && BoundModule.SymbolOf(part) is not BoundVariantSymbol));

    /// <summary>The source of <paramref name="node"/> with <see cref="DocRedaction.Placeholder"/> for each hidden
    /// value.</summary>
    public string Spell(BoundNode node)
    {
        var parts = PartsLeftOut(node).ToList();
        if (parts.Count == 0)
            return AstShape.Format(node);
        return parts.Exists(part => part.Synthesized)
            ? DocRedaction.Placeholder
            : DocBoundSpelling.Format(node, new HashSet<SyntaxNode>(parts.Select(part => part.Syntax)));
    }

    // A check of an imported type is code of the module that declares it.
    private bool Hides(BoundNode node) =>
        (hir.ForeignCheckOwner(node) is { } owner ? hir.Declaring(owner).Protected : this)._known.Value.Hidden.Contains(node);

    private static HashSet<BoundNode> Collect(BoundModule hir, TaintAnalyzer.ProtectedResults results)
    {
        var redacting = hir.Analysis.RedactingTags;
        bool Tagged(BoundParameter? parameter) => parameter is not null && parameter.Tags.Any(tag => redacting.Contains(tag.Site));
        var hidden = new HashSet<BoundNode>(SameSyntax.Instance);
        var followed = new HashSet<BoundLet>(SameSyntax.Instance);
        foreach (var declaration in hir.TargetDeclarations)
        {
            if (declaration is BoundFunctionDecl function)
            {
                foreach (var row in RowsOf(function.Verify, function.Forall))
                    foreach (var input in row.Inputs)
                        if (input.Slot is { Kind: BoundRowSlotKind.Parameter, Name: var name }
                            && Tagged(function.Parameters.FirstOrDefault(parameter => parameter.Name == name)))
                            Hide(input.Value);
                if (function.Body is { } body && results.Contains(function))
                {
                    foreach (var returned in HirWalk.DescendantsAndSelf(body).OfType<BoundReturn>())
                        Hide(returned.Value);
                    if (body.Result is { } trailing)
                        Hide(trailing);
                }
            }
            if (declaration is BoundRecordDecl record)
                foreach (var value in results.GivenToProtected(hir, CoreJudge.TypeOf(record, hir), FieldValuesOf(record)))
                    Hide(value);
            if (declaration is BoundRecordDecl { Transitions: { } moves })
                HideTransitionArguments(moves);
            if (declaration is BoundUnionDecl { Transitions: { } states })
                HideTransitionArguments(states);
        }
        foreach (var (root, _) in SureLandingAnalyzer.EmittedRoots(hir))
            foreach (var node in HirWalk.DescendantsAndSelf(root))
                foreach (var value in results.GivenToProtected(hir, node))
                    Hide(value);
        return hidden;

        void Hide(BoundNode value)
        {
            foreach (var node in HirWalk.DescendantsAndSelf(value))
            {
                hidden.Add(node);
                if ((node is BoundPath path ? path.Head : BoundModule.SymbolOf(node)) is BoundLocalSymbol local
                    && hir.Node(local.Declaration) is BoundLet step && followed.Add(step))
                    Hide(step.Value);
            }
        }

        void HideTransitionArguments(BoundTransitions transitions)
        {
            foreach (var row in RowsOf(transitions.Verify, transitions.Forall))
                if (row.Inputs.Length > 0 && HirBinder.Unwrap(row.Inputs[0].Value) is BoundCall head)
                    for (var i = 0; i < head.Arguments.Length; i++)
                        if (transitions.ParametersPassedBy(row, i).Any(Tagged))
                            Hide(head.Arguments[i]);
        }

        static IEnumerable<BoundVerifyRow> RowsOf(IEnumerable<BoundVerify> examples, IEnumerable<BoundForall> claims) =>
            examples.SelectMany(block => block.Rows).Concat(claims.SelectMany(claim => claim.Rows));

        static IEnumerable<BoundFieldInit> FieldValuesOf(BoundRecordDecl record)
        {
            var written = record.Examples.SelectMany(example => example.Fields);
            if (record.Transitions is not { } transitions)
                return written;
            return written
                .Concat(transitions.InitRecord ?? [])
                .Concat(transitions.Entries.Concat(transitions.Handles.SelectMany(group => group.Facts))
                    .SelectMany(SureLandingAnalyzer.ArrowsAndClauses).SelectMany(arrow => arrow.Updates));
        }
    }
}
