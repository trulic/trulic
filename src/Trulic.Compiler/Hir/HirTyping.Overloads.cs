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
        /// <summary>The input has no type of its own, or nothing pins the type parameter of its slot.</summary>
        Open,
        /// <summary>A host call writes a cast or builds a value, such as a number at an alias.</summary>
        Lands,
        /// <summary>C# converts without a cast (<see cref="ConversionLattice.IsImplicit"/>).</summary>
        Converts,
        Exact,
    }

    /// <param name="Slot">The type of the parameter in the instance of a generic host that the inputs give.</param>
    private readonly record struct FittedInput(InputFit Fit, BoundType? Declared, BoundType? Slot);

    /// <param name="Inputs">The inputs after the state. A host call passes a state that has its type already, so the
    /// state makes no overload closer.</param>
    /// <param name="Instance">The arguments of the type parameters of a generic host, by name.</param>
    private sealed record FittedInputs(bool StateFits, List<FittedInput> Inputs, Dictionary<string, BoundType>? Instance)
    {
        public bool Fit => StateFits && Inputs.TrueForAll(input => input.Fit != InputFit.None);
        public bool NeedNoCast => Inputs.TrueForAll(input => input.Fit >= InputFit.Converts);
    }

    /// <summary>The types of the names an input reads: the bindings of its claim, and the constants.
    /// <see cref="Scope"/> holds the bindings alone, and <see cref="Readable"/> holds both.</summary>
    private sealed record InputNames(
        Dictionary<string, string> Scope, Dictionary<string, WrittenType> Types, Dictionary<string, BoundType> Constants,
        Dictionary<string, string> Readable);

    /// <summary>The transition a row calls: its index in the block, or in the transitions a decorating block takes over.
    /// Null with a <see cref="Refusal"/> when no overload fits the inputs, or more than one fits them equally well.
    /// <see cref="ByType"/> says that the number of inputs alone does not select it. <see cref="Instance"/> is the
    /// instance of a generic host that the call runs, which a next step of its history starts from.</summary>
    private readonly record struct CalledTransition(
        int? Index, bool ByType = false, (string Code, string Message)? Refusal = null)
    {
        public Dictionary<string, BoundType>? Instance { get; init; }
    }

    /// <summary>The scope of each claim whose transition only the input types select.</summary>
    private readonly Dictionary<ForallBlockSyntax, (Dictionary<string, string> Scope, Dictionary<string, WrittenType> Types)> _claimScopes = new();

    private int? IndexCalledBy(CallExpressionSyntax call) =>
        _transitionHeads.TryGetValue(call, out var head) ? head.Called.Index : null;

    /// <summary>Selects the overload that <paramref name="call"/> names. The number of inputs leaves the candidates, and
    /// the input types select among them: each input must fit its parameter, and the overload that fits at least as well
    /// at each input and better at one is the one called. This is the choice C# makes for a host call.
    /// <paramref name="carried"/> is the instance of the state that the step before gives.</summary>
    private CalledTransition CalledBy(
        CallExpressionSyntax call, string host, TransitionsBlockSyntax transitions, TransitionFold.Decoration? decoration,
        ForallBlockSyntax? claim, Dictionary<string, BoundType>? carried)
    {
        if (call.Target is not NameExpressionSyntax { Name: { } name })
            return default;
        var passed = call.Arguments.Count(argument => argument is not FieldAssignmentSyntax);
        var taking = decoration is not null ? decoration.Taking(name, passed) : transitions.Taking(name, passed);
        if (taking.Exact.Count + taking.WithCapabilities.Count <= 1)
            return new(TransitionOverloads.OnlyOne(taking))
            {
                Instance = TransitionOverloads.OnlyOne(taking) is { } only ? InstanceOf(only) : null,
            };

        // The state of a host call has its instance before C# compares the overloads. A literal state that no overload
        // fits so takes the instance that the inputs give.
        var generic = decoration is null && OpenHost(host) is not null;
        foreach (var (overloads, stateFirst) in new[] { taking.Exact, taking.WithCapabilities }
            .SelectMany(each => generic ? new[] { (each, true), (each, false) } : [(each, false)]))
        {
            var fitting = overloads.Select(index => (Index: index, Fits: Fits(index, stateFirst))).Where(each => each.Fits.Fit).ToList();
            // C# compares only the overloads that take each input without a cast, when there is one.
            if (fitting.Exists(each => each.Fits.NeedNoCast))
                fitting.RemoveAll(each => !each.Fits.NeedNoCast);
            if (fitting.Count == 0)
                continue;
            foreach (var (index, fits) in fitting)
                if (fitting.TrueForAll(other => other.Index == index || FitsBetter(fits.Inputs, other.Fits.Inputs)))
                    return new(index, ByType: true) { Instance = InstanceOf(index) };
            // TRULIC2003 reports two overloads with the same input types at their declaration.
            if (fitting.TrueForAll(other => SameSlots(fitting[0].Fits.Inputs, other.Fits.Inputs)))
                return new(null, ByType: true) { Instance = carried };
            return Refused(DiagnosticCodes.TypeNotInferred,
                $"the inputs fit more than one `{name}`: {Signatures(fitting.Select(each => each.Index))}. "
                + "To choose one, pass a constant that has the type of its parameter");
        }
        // The one overload that takes this many inputs says which input does not fit.
        if (taking.Exact.Count == 1)
            return new(taking.Exact[0], ByType: true) { Instance = carried };
        return Refused(DiagnosticCodes.ScalarSlotTypeMismatch,
            $"no `{name}` takes these inputs. The overloads are {Signatures(taking.Exact.Concat(taking.WithCapabilities))}");

        FittedInputs Fits(int index, bool stateFirst) =>
            InputFits(call, host, transitions, decoration, claim, index, carried, stateFirst);

        // The row runs the instance that its inputs give, before the one of a literal state.
        Dictionary<string, BoundType>? InstanceOf(int index) =>
            decoration is null && OpenHost(host) is not null ? Fits(index, stateFirst: false).Instance : null;

        CalledTransition Refused(string code, string message) => new(null, ByType: true, (code, message)) { Instance = carried };

        string Signatures(IEnumerable<int> indexes) =>
            string.Join(" and ", indexes.Select(index => $"`{name}({string.Join(", ", ParametersOf(transitions, decoration, index))})`"));
    }

    private static IEnumerable<string> ParametersOf(
        TransitionsBlockSyntax transitions, TransitionFold.Decoration? decoration, int index) =>
        decoration is not null
            ? decoration.Transitions[index].Parameters.Select(parameter => $"{parameter.Name}: {parameter.Type.Format()}")
            : transitions.Entries[index].Params.Select(parameter =>
                $"{parameter.Name}: {(parameter.Type is { } type ? WrittenType.Of(type).Format() : "?")}");

    private FittedInputs InputFits(
        CallExpressionSyntax call, string host, TransitionsBlockSyntax transitions, TransitionFold.Decoration? decoration,
        ForallBlockSyntax? claim, int index, Dictionary<string, BoundType>? carried, bool stateFirst)
    {
        // A binding of a claim that writes no type has the type of the parameter with its name, so each overload types it.
        var (scope, types) = claim is null
            ? (new(StringComparer.Ordinal), new(StringComparer.Ordinal))
            : TransitionClaims.Scope(claim, transitions, WrittenType.Simple(host, claim.Location), decoration, _ => index);
        var constants = ConstantTypes(scope);
        var readable = new Dictionary<string, string>(scope, StringComparer.Ordinal);
        foreach (var constant in constants)
            readable[constant.Key] = constant.Value.Name.Head;
        var names = new InputNames(scope, types, constants, readable);
        var open = decoration is null ? OpenHost(host) : null;
        var inputs = new List<(SyntaxView Value, RowSlot Slot, BoundType? Declared)>();
        foreach (var (argument, slot) in TransitionRowSlots(call, host, transitions, decoration, index, forOverload: true))
            if (argument is not FieldAssignmentSyntax)
                inputs.Add((Unwrap(argument), slot, slot.Kind switch
                {
                    RowSlotKind.Receiver => open ?? slot.Type,
                    RowSlotKind.Parameter when open is not null
                        && transitions.Entries[index].Params.FirstOrDefault(parameter => parameter.Name == slot.Name)?.Type is { } written =>
                        _analysis.BindType(written),
                    _ => slot.Type,
                }));
        if (open?.Identity is not BoundTypeIdentity.Declared generic)
            return Fitted(declared => declared, null);

        // A receiver that is no literal has its own instance. A literal takes the instance that the parameters give.
        var pins = (carried ?? []).ToDictionary(pin => pin.Key, pin => new List<BoundType> { pin.Value }, StringComparer.Ordinal);
        foreach (var (value, slot, declared) in inputs.OrderBy(input =>
            input.Slot.Kind != RowSlotKind.Receiver ? 1 : stateFirst || PartsOf(input.Value, input.Declared!, names) is null ? 0 : 2))
            if (declared is not null)
                Pin(value, declared);
        var instance = pins.ToDictionary(pin => pin.Key, pin => pin.Value[0], StringComparer.Ordinal);
        return Fitted(declared => _analysis.SubstituteTypeParameters(declared, generic.ModuleName, generic.Name, instance), instance);

        FittedInputs Fitted(Func<BoundType, BoundType> inInstance, Dictionary<string, BoundType>? given)
        {
            var fits = inputs.ConvertAll(input =>
            {
                var slot = input.Declared is null ? null : inInstance(input.Declared);
                return (input.Slot.Kind, Input: new FittedInput(FitOf(input.Value, input.Slot, slot, names), input.Declared, slot));
            });
            return new(
                fits.TrueForAll(each => each.Kind != RowSlotKind.Receiver || each.Input.Fit != InputFit.None),
                [.. fits.Where(each => each.Kind != RowSlotKind.Receiver).Select(each => each.Input)], given);
        }

        void Pin(SyntaxView value, BoundType declared)
        {
            if (!Walker.MentionsTypeParameter(declared))
                return;
            if (PartsOf(value, declared, names) is { } parts)
                foreach (var (part, type) in parts)
                    Pin(part, type);
            else if (OwnType(value, declared, names) is { } type)
                ModuleAnalysis.BindTypeParameters(declared, type, generic.ModuleName, generic.Name, pins);
        }
    }

    /// <summary>The type that <paramref name="value"/> alone gives a type parameter, as it does in a row without
    /// overloads. A decimal literal gives a `Rational` there.</summary>
    private BoundType? OwnType(SyntaxView value, BoundType declared, InputNames names)
    {
        switch (value = Unwrap(value))
        {
            case var _ when IsDecimalLiteral(value):
                return _analysis.BuiltInType("Rational", value.Location);
            case SomeExpressionSyntax { Value: { } held }:
                return Container("Option", [held]);
            case ListExpressionSyntax list:
                return Container("List", list.Elements);
            case CallExpressionSyntax { Arguments: [var repeated, _] } repeat when ListBuilders.IsRepeat(repeat):
                return Container("List", [repeated]);
            case ConstructExpressionSyntax map when Walker.OpenMap(map):
                return Container("Map", map.Assignments.Select(entry => entry.Key), map.Assignments.Select(entry => entry.Value));
        }
        var type = TypeOf(value, declared, names);
        if (type is null && ResultFlow.ResultChildren(value) is { } branches)
            return Common(branches);
        if (type is null || type.TypeArguments.Count > 0 && !Walker.MentionsTypeParameter(type)
            || OpenOver(type) is not { Identity: BoundTypeIdentity.Declared generic } open || PartsOf(value, open, names) is not { } parts)
            return type;
        var pins = new Dictionary<string, List<BoundType>>(StringComparer.Ordinal);
        foreach (var part in parts)
            if (OwnType(part.Value, part.Type, names) is { } own)
                ModuleAnalysis.BindTypeParameters(part.Type, own, generic.ModuleName, generic.Name, pins);
        return open.TypeArguments.All(parameter => pins.ContainsKey(parameter.Name.Head))
            ? open with { TypeArguments = [.. open.TypeArguments.Select(parameter => pins[parameter.Name.Head][0])] }
            : type;

        BoundType? Container(string name, params IEnumerable<SyntaxView?>[] held)
        {
            var arguments = held.Select(Common).OfType<BoundType>().ToList();
            return arguments.Count == held.Length ? _analysis.BuiltInType(name, arguments, value.Location) : null;
        }

        BoundType? Common(IEnumerable<SyntaxView?> values) => ConversionLattice.CommonType(
            [.. values.OfType<SyntaxView>().Select(each => OwnType(each, declared, names)).OfType<BoundType>()], _analysis);
    }

    /// <summary>The generic host <paramref name="name"/> over its own type parameters. Null for any other host.</summary>
    private BoundType? OpenHost(string name) =>
        _analysis.BindType(WrittenType.Simple(name)) is { } host ? OpenOver(host) : null;

    private BoundType? OpenOver(BoundType host) =>
        host.Identity is BoundTypeIdentity.Declared { ModuleName: var module, Name: var name }
        && _analysis.DeclarationOf(host)?.Declaration is var declaration
        && (declaration as UnionDeclarationSyntax)?.TypeParams is var union
        && (union ?? (declaration as RecordDeclarationSyntax)?.TypeParams) is { Count: > 0 } parameters
            ? BoundType.Made(host.Name.Head, host.Identity,
                [.. parameters.Select(parameter => BoundType.Made(parameter, new BoundTypeIdentity.TypeParameter(module, name, parameter), [], host.Location))],
                host.Location)
            : null;

    private InputFit FitOf(SyntaxView value, RowSlot slot, BoundType? wanted, InputNames names)
    {
        if (value is NameExpressionSyntax { Name: NameExpressionSyntax.HistoryName })
            return slot.Kind == RowSlotKind.Receiver ? InputFit.Exact : InputFit.None;
        if (value is NameExpressionSyntax { Name: { } name } && names.Types.TryGetValue(name, out var given)
            && given.Format() == slot.Declared?.Format())
            return InputFit.Exact;
        return wanted is null ? InputFit.Open : FitOf(value, wanted, names);
    }

    private InputFit FitOf(SyntaxView value, BoundType wanted, InputNames names)
    {
        value = Unwrap(value);
        if (wanted.Identity is BoundTypeIdentity.TypeParameter)
            return InputFit.Open;
        if (PartsOf(value, wanted, names) is { } parts)
        {
            var worst = parts.Select(part => FitOf(part.Value, part.Type, names)).DefaultIfEmpty(InputFit.Exact).Min();
            return worst == InputFit.Converts ? InputFit.Lands : worst;
        }
        var given = TypeOf(value, wanted, names);
        // A branch can fit where the common type of the branches does not, such as `1.5`, which is a `Decimal` alone. A
        // branch that reads a binding of its pattern has no type here, so the common type counts there.
        if (ResultFlow.ResultChildren(value)?.ToList() is { Count: > 0 } branches
            && (given is null || branches.TrueForAll(branch => TypeOf(branch, wanted, names) is not null)))
            return branches.Min(branch => FitOf(branch, wanted, names));
        if (given is not { } type)
            return value is ListExpressionSyntax or SomeExpressionSyntax or NoneExpressionSyntax
                && _analysis.VariantDomainOf(wanted, InjectionScope) is not { HasTypeCases: true }
                    ? InputFit.None : InputFit.Open;
        if (ModuleAnalysis.SameType(type, wanted))
            return InputFit.Exact;
        if (type.Identity == wanted.Identity && type.TypeArguments.Count < wanted.TypeArguments.Count)
            return InputFit.Open;
        if (ConversionLattice.IsImplicit(type, wanted, _analysis))
            return InputFit.Converts;
        return _analysis.ValueFitsSlot(type, wanted)
                || ConversionLattice.StoredLands(type, wanted, _analysis)
                || _analysis.ResolveBaseType(wanted) is { } resolved
                    && NumericNarrowingAnalyzer.ConstantSpellsSlot(value, resolved.Base.Name.Head)
            ? InputFit.Lands
            : InputFit.None;
    }

    private BoundType? TypeOf(SyntaxView value, BoundType wanted, InputNames names) =>
        // A host call writes `1.5` as a C# decimal.
        IsDecimalLiteral(value) ? _analysis.BuiltInType("Decimal", value.Location)
        : (NamedAt(value, wanted, names.Scope)
            ?? _reader.Synthesize(value, names.Readable, names.Types, names.Constants, _analysis)) is { } type
            ? _analysis.AtItsUnion(type)
            : null;

    private static bool IsDecimalLiteral(SyntaxView value) =>
        LiteralShapes.AsNumericLiteral(value) is { LiteralKind: LiteralKind.Decimal };

    /// <summary>The values that the literal <paramref name="value"/> holds, each with the type that
    /// <paramref name="wanted"/> gives it. Null when it is no literal of that type, or the type has no type
    /// arguments.</summary>
    private IReadOnlyList<(SyntaxView Value, BoundType Type)>? PartsOf(SyntaxView value, BoundType wanted, InputNames names)
    {
        if (_analysis.ResolveBaseType(wanted)?.Base is not { TypeArguments: [var element, ..] } generic)
            return null;
        switch (Unwrap(value))
        {
            case ListExpressionSyntax list when generic.Identity is BoundTypeIdentity.BuiltIn { Name: "List" }:
                return [.. list.Elements.Select(item => (item, element))];
            case CallExpressionSyntax { Arguments: [var repeated, _] } repeat
                when ListBuilders.IsRepeat(repeat) && generic.Identity is BoundTypeIdentity.BuiltIn { Name: "List" }:
                return [(repeated, element)];
            case NoneExpressionSyntax when generic.Identity is BoundTypeIdentity.BuiltIn { Name: "Option" }:
                return [];
            case SomeExpressionSyntax { Value: { } some } when generic.Identity is BoundTypeIdentity.BuiltIn { Name: "Option" }:
                return [(some, element)];
            case ConstructExpressionSyntax map when Walker.OpenMap(map) && generic is
                { Identity: BoundTypeIdentity.BuiltIn { Name: "Map" }, TypeArguments: [_, var held] }:
                return [.. map.Assignments.Where(entry => entry.Key is not null).Select(entry => (entry.Key!, element)),
                    .. map.Assignments.Where(entry => entry.Value is not null).Select(entry => (entry.Value!, held))];
            case ConstructExpressionSyntax { Type: { TypeArgs.Count: 0 } written } construct
                when _analysis.ConstructType(written)?.Identity == generic.Identity
                    && _analysis.DeclarationOf(generic)?.Declaration is RecordDeclarationSyntax:
                return [.. construct.Assignments.Where(given => given is { Path.Count: 1, Value: not null })
                    .Select(given => (given.Value!, Type: _analysis.MemberTypeOf(generic, given.Path[0])))
                    .Where(given => given.Type is not null).Select(given => (given.Item1, given.Type!))];
            case var built when CaseNamed(built, generic, names.Scope) is { } named && named.Owner.Identity == generic.Identity
                && !WritesItsInstance(built is CallExpressionSyntax { Target: var target } ? target : built):
                var payload = _analysis.VariantDomainOf(generic, InjectionScope)?.PayloadOf(named.Name);
                var values = built switch
                {
                    CallExpressionSyntax call => call.Arguments.Select((argument, i) => (argument, payload?.ElementAtOrDefault(i))),
                    ConstructExpressionSyntax construct => construct.Assignments.Where(given => given is { Path.Count: 1, Value: not null })
                        .Select(given => (given.Value!, payload?.FirstOrDefault(field => field.Name == given.Path[0]))),
                    _ => [],
                };
                return [.. values.Where(part => part.Item2 is not null && _analysis.BindType(part.Item2.Type) is not null)
                    .Select(part => (part.Item1, _analysis.Instantiated(_analysis.BindType(part.Item2!.Type)!, generic)))];
            default:
                return null;
        }
    }

    /// <summary>The case that <paramref name="value"/> names or builds at a slot of type <paramref name="wanted"/>.</summary>
    private Symbol.Variant? CaseNamed(SyntaxView value, BoundType wanted, Dictionary<string, string> scope)
    {
        if (value is not ConstructExpressionSyntax { Type: { Name: { } name, TypeArgs.Count: 0 } written })
            return SymbolNamed(value, wanted, scope) as Symbol.Variant;
        // Braces after the name of a record build the record, also when a case has that name.
        if (_analysis.ConstructType(written) is not null)
            return null;
        var qualified = name.LastIndexOf('.');
        return VariantOf(name.Substring(qualified + 1), wanted) is Symbol.Variant named
            && (qualified < 0 || HirReader.VariantReferenceOf(value, scope, _analysis)?.Identity == named.Owner.Identity)
                ? named : null;
    }

    /// <summary>The type of the case or the constant that <paramref name="value"/> names at a parameter of type
    /// <paramref name="wanted"/>; null when it names neither.</summary>
    private BoundType? NamedAt(SyntaxView value, BoundType wanted, Dictionary<string, string> scope) =>
        (value is ConstructExpressionSyntax ? CaseNamed(value, wanted, scope) : SymbolNamed(value, wanted, scope)) switch
        {
            Symbol.Variant variant => variant.Owner,
            Symbol.Declaration constant when value is not CallExpressionSyntax => TypeOfConstant(constant),
            _ => null,
        };

    private Symbol? SymbolNamed(SyntaxView value, BoundType wanted, Dictionary<string, string> scope)
    {
        var target = value is CallExpressionSyntax call ? call.Target : value;
        if (target is not (NameExpressionSyntax or QualifiedNameExpressionSyntax)
            || target is NameExpressionSyntax { Name: { } name } && scope.ContainsKey(name)
            || target is QualifiedNameExpressionSyntax { Parts: [var head, ..] } && scope.ContainsKey(head))
            return null;
        var env = ImmutableDictionary<string, Symbol>.Empty;
        return value is CallExpressionSyntax ? ResolveCallee(target, env, null, wanted) : Resolve(target, env, null, wanted);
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

    private static bool SameSlots(List<FittedInput> one, List<FittedInput> other) =>
        one.Zip(other, (left, right) => left.Declared is { } a && right.Declared is { } b && ModuleAnalysis.SameType(a, b)).All(same => same);

    private bool FitsBetter(List<FittedInput> one, List<FittedInput> other)
    {
        var pairs = one.Zip(other, (left, right) => (left, right)).ToList();
        if (pairs.Exists(pair => Better(pair.left, pair.right) || Better(pair.right, pair.left)))
            return !pairs.Exists(pair => Better(pair.right, pair.left));
        // Of two overloads with the same types, C# calls the one that writes a type over the one that infers it.
        return pairs.TrueForAll(pair => pair is { left.Slot: { } a, right.Slot: { } b } && ModuleAnalysis.SameType(a, b))
            && pairs.Exists(pair => Written(pair.left) && !Written(pair.right))
            && !pairs.Exists(pair => Written(pair.right) && !Written(pair.left));

        // Of two parameters that an input converts to, the one that converts to the other is the closer.
        bool Better(FittedInput left, FittedInput right) =>
            left.Fit > right.Fit
            || left is { Fit: InputFit.Converts, Slot: { } near } && right is { Fit: InputFit.Converts, Slot: { } far }
                && ConversionLattice.IsImplicit(near, far, _analysis) && !ConversionLattice.IsImplicit(far, near, _analysis);

        static bool Written(FittedInput input) => input.Declared is { } declared && !Walker.MentionsTypeParameter(declared);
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
