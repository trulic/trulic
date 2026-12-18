using System;
using System.Collections.Generic;
using System.Linq;

namespace Trulic.Compiler.CoreIr;

/// <summary>The order in which a statement evaluates the values it reaches (ADR-0072): each reached operand and
/// argument once, left to right. The C# emitter and the Core-IR evaluator both run a statement's prelude from
/// <see cref="Prelude"/>, so they stop at the same first rejection, defect or event.</summary>
internal static class CoreEvaluationOrder
{
    /// <summary>A value the prelude evaluates and holds before the statement's own form runs. <see cref="Spill"/> is
    /// true for an operand that runs early only because an effect to its right must wait for it.</summary>
    internal readonly record struct Step(CoreExpr Node, bool Spill);

    /// <summary>The values <paramref name="node"/> evaluates whenever it runs, in source order: not a branch of a
    /// conditional or a decision, the right side of <c>&amp;&amp;</c> or <c>||</c>, or the body of a lambda.</summary>
    internal static IEnumerable<CoreExpr> ReachedOperands(CoreExpr node) => node switch
    {
        CoreRecordUpdate { Written.IsEmpty: false } update => [update.Receiver, .. update.Written],
        CoreConditional conditional => [conditional.Condition],
        CoreDecision decision => decision.Scrutinees.Select(scrutinee => scrutinee.Value),
        CoreBinary { Operator: CoreBinaryOperator.And or CoreBinaryOperator.Or } chain => [chain.Left],
        CoreLambda => [],
        CoreBlock => [],
        _ => CoreWalk.Children(node).SelectMany(child => child switch
        {
            CoreExpr value => [value],
            CoreFieldValue field => [field.Value],
            CoreMapEntry entry => [entry.Key, entry.Value],
            _ => Enumerable.Empty<CoreExpr>(),
        }),
    };

    /// <summary>The prelude of a statement whose value is <paramref name="root"/>: each node that
    /// <paramref name="holds"/> (a call that propagates a rejection or emits), in source order, and before it every
    /// reached operand on its left that can still fail. <paramref name="holds"/> is asked once for each reached node,
    /// with whether the node is the subject of a <c>match</c> that handles a rejection.</summary>
    internal static IReadOnlyList<Step> Prelude(CoreExpr root, Func<CoreExpr, bool, bool> holds)
    {
        var planner = new Planner(holds);
        if (!planner.Mark(root, subjectPosition: false))
            return [];
        planner.Plan(root);
        return planner.Steps;
    }

    /// <summary>Whether evaluating <paramref name="value"/> early or late gives the same result and cannot fail, so
    /// the prelude leaves it in place.</summary>
    private static bool Inert(CoreExpr value) => value switch
    {
        CoreLiteral or CoreLocalRef or CoreSelf or CoreCapabilityRef or CoreLambda or CoreNone => true,
        // A symbol kind not listed here, such as an example, can run work on its read.
        CoreSymbolRef symbol => symbol.Kind is CoreSymbolKind.Function or CoreSymbolKind.TypeName or CoreSymbolKind.Variant
            or CoreSymbolKind.EnumMember or CoreSymbolKind.Transition or CoreSymbolKind.Intrinsic,
        CoreMember member => Inert(member.Object),
        CoreSome some => Inert(some.Value),
        CoreNarrowed narrowed => Inert(narrowed.Value),
        CoreConversion { Conversion: Hir.BoundConversionKind.Widen or Hir.BoundConversionKind.ToBase } conversion => Inert(conversion.Operand),
        _ => false,
    };

    /// <summary>The receiver and the values of <paramref name="update"/> that it runs first, in written order, when it
    /// rebuilds them in another order and no prelude <paramref name="held"/> them: none when at most one is left, such
    /// as in a statement whose prelude ran the others, and in a branch the prelude does not reach.</summary>
    internal static IReadOnlyList<CoreExpr> RunsFirst(CoreRecordUpdate update, Func<CoreExpr, bool> held)
    {
        if (update.Written.IsEmpty)
            return [];
        var left = update.Written.Prepend(update.Receiver).Where(value => !held(value) && !Inert(value)).ToList();
        return left.Count > 1 ? left : [];
    }

    private static bool Reorders(CoreExpr node) => node is CoreRecordUpdate { Written.IsEmpty: false };

    private sealed class Planner(Func<CoreExpr, bool, bool> holds)
    {
        private readonly HashSet<CoreExpr> _held = new(ReferenceComparer.Instance);

        private readonly HashSet<CoreExpr> _effectful = new(ReferenceComparer.Instance);

        public List<Step> Steps { get; } = [];

        /// <summary>Records which reached nodes are held and which hold a held node; true when
        /// <paramref name="node"/> does.</summary>
        public bool Mark(CoreExpr node, bool subjectPosition)
        {
            var any = false;
            var subjects = node is CoreDecision { Handled: not null };
            foreach (var operand in ReachedOperands(node))
                any |= Mark(operand, subjects);
            // An update that rebuilds its values in another order runs them first, as if each could fail.
            any |= Reorders(node);
            if (holds(node, subjectPosition))
            {
                _held.Add(node);
                any = true;
            }
            if (any)
                _effectful.Add(node);
            return any;
        }

        public void Plan(CoreExpr node)
        {
            var operands = ReachedOperands(node).ToList();
            var last = Reorders(node) ? operands.Count - 1 : operands.FindLastIndex(_effectful.Contains);
            for (var i = 0; i <= last; i++)
            {
                var operand = operands[i];
                if (_effectful.Contains(operand))
                    Plan(operand);
                if (i < last && !_held.Contains(operand) && !Inert(operand))
                    Steps.Add(new Step(operand, Spill: true));
            }
            if (_held.Contains(node))
                Steps.Add(new Step(node, Spill: false));
        }
    }

    private sealed class ReferenceComparer : IEqualityComparer<CoreExpr>
    {
        public static readonly ReferenceComparer Instance = new();

        public bool Equals(CoreExpr? x, CoreExpr? y) => ReferenceEquals(x, y);

        public int GetHashCode(CoreExpr obj) => System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(obj);
    }
}
