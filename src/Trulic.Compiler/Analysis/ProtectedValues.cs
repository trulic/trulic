using System;
using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.CoreIr.Evaluation;
using Trulic.Compiler.Hir;

namespace Trulic.Compiler.Analysis;

/// <summary>The values of a module that a redacting tag hides because of where they go: what a row, a call, an example,
/// a seed, a record or an update gives a tagged parameter or field, what a function returns as a protected result, and
/// the <c>let</c> that computes one of them. An error about a landing does not quote them.</summary>
internal sealed class ProtectedValues(BoundModule hir)
{
    private readonly Lazy<HashSet<BoundNode>> _hidden = new(() => Collect(hir));

    /// <summary>Whether the source of <paramref name="value"/> states a hidden value.</summary>
    public bool Holds(BoundNode value) =>
        _hidden.Value is { Count: > 0 } hidden && HirWalk.DescendantsAndSelf(value).Any(hidden.Contains);

    private static HashSet<BoundNode> Collect(BoundModule hir)
    {
        var redacting = hir.Analysis.RedactingTags;
        bool Tagged(BoundParameter? parameter) => parameter is not null && parameter.Tags.Any(tag => redacting.Contains(tag.Name));
        var hidden = new HashSet<BoundNode>(SameSyntax.Instance);
        var followed = new HashSet<BoundLet>(SameSyntax.Instance);
        var results = TaintAnalyzer.ProtectedResults.Reaching(hir);
        if (results.IsEmpty)
            return hidden;
        foreach (var declaration in hir.TargetDeclarations)
        {
            if (declaration is BoundFunctionDecl function)
            {
                foreach (var row in function.Verify.SelectMany(block => block.Rows))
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
            foreach (var row in transitions.Verify.SelectMany(block => block.Rows))
                if (row.Inputs.Length > 0 && HirBinder.Unwrap(row.Inputs[0].Value) is BoundCall head)
                    for (var i = 0; i < head.Arguments.Length; i++)
                        if (Tagged(transitions.ParameterPassedBy(row, i)))
                            Hide(head.Arguments[i]);
        }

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
