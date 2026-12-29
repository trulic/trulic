using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;
using Trulic.Compiler.Syntax.Views;

namespace Trulic.Compiler.Hir;

internal sealed partial class HirTyping
{
    /// <summary>How an input fits the parameter an overload has for it, from worst to best.</summary>
    private enum InputFit
    {
        None,
        /// <summary>The input has no type of its own, or the parameter is built over a type parameter.</summary>
        Open,
        Converts,
        Exact,
    }

    /// <summary>The transition a row calls: its index in the block, or in the transitions a decorating block takes over.
    /// Null with a <see cref="Refusal"/> when no overload fits the inputs, or more than one fits them equally well.
    /// <see cref="ByType"/> says that the number of inputs alone does not select it.</summary>
    private readonly record struct CalledTransition(
        int? Index, bool ByType = false, (string Code, string Message)? Refusal = null);

    /// <summary>The scope of each claim whose transition only the input types select.</summary>
    private readonly Dictionary<ForallBlockSyntax, (Dictionary<string, string> Scope, Dictionary<string, WrittenType> Types)> _claimScopes = new();

    private int? IndexCalledBy(CallExpressionSyntax call) =>
        _transitionHeads.TryGetValue(call, out var head) ? head.Called.Index : null;

    /// <summary>Selects the overload that <paramref name="call"/> names. The number of inputs leaves the candidates, and
    /// the input types select among them: each input must fit its parameter, and the overload that fits at least as well
    /// at each input and better at one is the one called.</summary>
    private CalledTransition CalledBy(
        CallExpressionSyntax call, string host, TransitionsBlockSyntax transitions, TransitionFold.Decoration? decoration,
        ForallBlockSyntax? claim)
    {
        if (call.Target is not NameExpressionSyntax { Name: { } name })
            return default;
        var passed = call.Arguments.Count(argument => argument is not FieldAssignmentSyntax);
        var taking = decoration is not null ? decoration.Taking(name, passed) : transitions.Taking(name, passed);
        if (taking.Exact.Count + taking.WithCapabilities.Count <= 1)
            return new(TransitionOverloads.OnlyOne(taking));

        foreach (var overloads in new[] { taking.Exact, taking.WithCapabilities })
        {
            var fitting = new List<(int Index, List<(InputFit Fit, BoundType? Slot)> Inputs)>();
            foreach (var index in overloads)
            {
                var inputs = InputFits(call, host, transitions, decoration, claim, index);
                if (inputs.TrueForAll(input => input.Fit != InputFit.None))
                    fitting.Add((index, inputs));
            }
            if (fitting.Count == 0)
                continue;
            foreach (var (index, inputs) in fitting)
                if (fitting.TrueForAll(other => other.Index == index || FitsBetter(inputs, other.Inputs)))
                    return new(index, ByType: true);
            // TRULIC2003 reports two overloads with the same input types at their declaration.
            if (fitting.TrueForAll(other => SameSlots(fitting[0].Inputs, other.Inputs)))
                return new(null, ByType: true);
            return new(null, ByType: true, (DiagnosticCodes.TypeNotInferred,
                $"the inputs fit more than one `{name}`: {Signatures(fitting.Select(each => each.Index))}. "
                + "To choose one, pass a constant that has the type of its parameter"));
        }
        // The one overload that takes this many inputs says which input does not fit.
        if (taking.Exact.Count == 1)
            return new(taking.Exact[0], ByType: true);
        return new(null, ByType: true, (DiagnosticCodes.ScalarSlotTypeMismatch,
            $"no `{name}` takes these inputs. The overloads are {Signatures(taking.Exact.Concat(taking.WithCapabilities))}"));

        string Signatures(IEnumerable<int> indexes) =>
            string.Join(" and ", indexes.Select(index => $"`{name}({string.Join(", ", ParametersOf(transitions, decoration, index))})`"));
    }

    private static IEnumerable<string> ParametersOf(
        TransitionsBlockSyntax transitions, TransitionFold.Decoration? decoration, int index) =>
        decoration is not null
            ? decoration.Transitions[index].Parameters.Select(parameter => $"{parameter.Name}: {parameter.Type.Format()}")
            : transitions.Entries[index].Params.Select(parameter =>
                $"{parameter.Name}: {(parameter.Type is { } type ? WrittenType.Of(type).Format() : "?")}");

    private List<(InputFit Fit, BoundType? Slot)> InputFits(
        CallExpressionSyntax call, string host, TransitionsBlockSyntax transitions, TransitionFold.Decoration? decoration,
        ForallBlockSyntax? claim, int index)
    {
        // A binding of a claim that writes no type has the type of the parameter with its name, so each overload types it.
        var (scope, types) = claim is null
            ? (new(StringComparer.Ordinal), new(StringComparer.Ordinal))
            : TransitionClaims.Scope(claim, transitions, WrittenType.Simple(host, claim.Location), decoration, _ => index);
        var inputs = new List<(InputFit, BoundType?)>();
        foreach (var (argument, slot) in TransitionRowSlots(call, host, transitions, decoration, index))
            if (argument is not FieldAssignmentSyntax)
                inputs.Add((FitOf(argument, slot, scope, types), slot.Type));
        return inputs;
    }

    private InputFit FitOf(
        SyntaxView argument, RowSlot slot, Dictionary<string, string> scope, Dictionary<string, WrittenType> types)
    {
        if (slot.Type is not { } wanted)
            return InputFit.Open;
        var value = Unwrap(argument);
        if (value is NameExpressionSyntax { Name: NameExpressionSyntax.HistoryName })
            return slot.Kind == RowSlotKind.Receiver ? InputFit.Exact : InputFit.None;
        var type = NamedAt(value, wanted, scope)
            ?? _reader.Synthesize(argument, scope, types, ConstantTypes(scope), _analysis);
        if (type is null)
            return TakesTheFormOf(value, wanted) ? InputFit.Converts : InputFit.Open;
        var given = _analysis.AtItsUnion(type);
        if (ModuleAnalysis.SameType(given, wanted) || slot.Kind == RowSlotKind.Receiver && given.Identity == wanted.Identity)
            return InputFit.Exact;
        if (Walker.MentionsTypeParameter(wanted))
            return wanted.Identity is BoundTypeIdentity.TypeParameter || given.Identity == wanted.Identity
                ? InputFit.Open : InputFit.None;
        return _analysis.ValueFitsSlot(type, wanted)
                || ConversionLattice.StoredLands(given, wanted, _analysis)
                || _analysis.ResolveBaseType(wanted) is { } resolved
                    && NumericNarrowingAnalyzer.ConstantSpellsSlot(value, resolved.Base.Name.Head)
            ? InputFit.Converts
            : InputFit.None;
    }

    /// <summary>The type of the case or the constant that <paramref name="value"/> names at a parameter of type
    /// <paramref name="wanted"/>; null when it names neither.</summary>
    private BoundType? NamedAt(SyntaxView value, BoundType wanted, Dictionary<string, string> scope)
    {
        var target = value is CallExpressionSyntax call ? call.Target : value;
        if (target is null
            || target is NameExpressionSyntax { Name: { } name } && scope.ContainsKey(name)
            || target is QualifiedNameExpressionSyntax { Parts: [var head, ..] } && scope.ContainsKey(head))
            return null;
        var env = ImmutableDictionary<string, Symbol>.Empty;
        return (value is CallExpressionSyntax ? ResolveCallee(target, env, null, wanted) : Resolve(target, env, null, wanted)) switch
        {
            Symbol.Variant variant => variant.Owner,
            Symbol.Declaration constant when value is not CallExpressionSyntax => TypeOfConstant(constant),
            _ => null,
        };
    }

    private BoundType? TypeOfConstant(Symbol.Declaration constant) =>
        ConstantNamed(constant.Module, constant.Name) is { Type: { } written }
            ? _analysis.BindTypeIn(written, constant.Module)
            : null;

    private Dictionary<string, BoundType> ConstantTypes(Dictionary<string, string> scope)
    {
        var types = new Dictionary<string, BoundType>(StringComparer.Ordinal);
        foreach (var name in Constants.Keys)
            if (!scope.ContainsKey(name) && ConstantSymbol(name) is { } constant && TypeOfConstant(constant) is { } type)
                types[name] = type;
        return types;
    }

    private bool TakesTheFormOf(SyntaxView value, BoundType wanted) =>
        _analysis.ResolveBaseType(wanted)?.Base.Identity is BoundTypeIdentity.BuiltIn { Name: var name }
        && value switch
        {
            ListExpressionSyntax => name == "List",
            NoneExpressionSyntax or SomeExpressionSyntax => name == "Option",
            _ => false,
        };

    private static bool SameSlots(List<(InputFit Fit, BoundType? Slot)> one, List<(InputFit Fit, BoundType? Slot)> other) =>
        one.Zip(other, (left, right) => left.Slot is { } a && right.Slot is { } b && ModuleAnalysis.SameType(a, b)).All(same => same);

    private bool FitsBetter(List<(InputFit Fit, BoundType? Slot)> one, List<(InputFit Fit, BoundType? Slot)> other)
    {
        var better = false;
        for (var i = 0; i < one.Count; i++)
        {
            if (Better(other[i], one[i])) return false;
            better |= Better(one[i], other[i]);
        }
        return better;

        // Of two parameters that an input converts to, the one that converts to the other is the closer.
        bool Better((InputFit Fit, BoundType? Slot) left, (InputFit Fit, BoundType? Slot) right) =>
            left.Fit > right.Fit
            || left is { Fit: InputFit.Converts, Slot: { } near } && right is { Fit: InputFit.Converts, Slot: { } far }
                && _analysis.ValueFitsSlot(near, far) && !_analysis.ValueFitsSlot(far, near);
    }

    /// <summary><paramref name="root"/> with the scope of its claim, when only the input types select the claim's
    /// transition: the scope walk before typing knows the number of inputs alone.</summary>
    private ExpressionRoot InClaimScope(ExpressionRoot root)
    {
        for (var node = root.Node.Node.Parent; node is not null; node = node.Parent)
            if (SyntaxView.Of(node) is ForallBlockSyntax block)
                return _claimScopes.TryGetValue(block, out var claim)
                    ? root with { Scope = claim.Scope, Types = claim.Types }
                    : root;
        return root;
    }
}
