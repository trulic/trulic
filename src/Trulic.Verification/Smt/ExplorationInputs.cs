using System.Collections;
using System.Numerics;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Analysis.Binding;
using Trulic.Verification.Coverage;
using Trulic.Compiler.Docs;
using Trulic.Compiler.Hir;
using Trulic.Runtime;
using Trulic.Verification.Internal;
using Trulic.Verification.Mutation;
using static Trulic.Verification.Smt.ConjectureSampler;

namespace Trulic.Verification.Smt;

// Keep only detached values. A generated object would keep the verification assembly alive.
internal sealed class ExplorationInputs
{
    private readonly Dictionary<string, List<SearchInput>> _inputs = new(StringComparer.Ordinal);
    private readonly Dictionary<string, (BoundModule Module, BoundFunctionDecl Function)> _rules;
    private readonly CallSiteSecrets _secrets;
    private readonly IReadOnlyList<BoundModule> _modules;
    private readonly Hashtable _traces = new(StructuralComparisons.StructuralEqualityComparer);

    internal ExplorationInputs(IReadOnlyList<BoundModule> bound)
    {
        _modules = bound;
        _secrets = new(bound);
        _rules = bound.SelectMany(m => m.DeclarationsOf<BoundFunctionDecl>().Select(f => (Module: m, Function: f)))
            .ToDictionary(pair => pair.Module.Name + "." + pair.Function.Name, StringComparer.Ordinal);
    }

    private void Add(string target, SearchInput input)
    {
        if (!_inputs.TryGetValue(target, out var list)) _inputs[target] = list = [];
        list.Add(input);
    }

    internal void Outcome(string target, BoundFunctionDecl function, BoundModule hir,
        IReadOnlyDictionary<string, OutcomeReachability.ModelInput> model)
    {
        if (ModelArguments(function, hir, model) is { } values)
            Add(target, new(InputSource.Outcome, values));
    }

    internal void Trace(VerificationResult row, CapturingRunContext context)
    {
        if (row is not { State: VerificationState.Verified, Calls: { } calls, Subject: { } subject }
            || subject.To <= subject.From + 1 || !_rules.TryGetValue(row.TargetFunction, out var owner)
            || _secrets.ProtectedTrace(row) || _secrets.ProtectsInputs(owner.Module, owner.Function)
            || CallerRows.Locate(_modules, row) is not { } location) return;
        var hidden = _secrets.Of(row, location.Row);
        for (var i = subject.From + 1; i < subject.To; i++)
        {
            var call = calls[i];
            if (hidden[i] is not { Count: 0 } || call.CheckClause is not null || !_rules.TryGetValue(call.Function, out var rule)
                || _secrets.ProtectsInputs(rule.Module, rule.Function)) continue;
            var parameters = rule.Function.Parameters;
            var arguments = context.ArgumentsAt(i);
            if (parameters.Length != arguments.Count) continue;
            var values = new Dictionary<string, object>(StringComparer.Ordinal);
            for (var j = 0; j < parameters.Length; j++)
            {
                if (parameters[j].Type.Type is not { } type
                    || Detached(arguments[j], type, rule.Module) is not { } value) break;
                values.Add(parameters[j].Name, value);
            }
            if (values.Count != parameters.Length) continue;
            foreach (var slot in InputsOf(rule.Function).Where(slot => slot.Capability))
                if (context.CapabilityAt(i, slot.Name) is { } held) values.Add(slot.Name, held);
            var key = Key(call.Function, values);
            if (_traces.ContainsKey(key)) continue;
            _traces.Add(key, true);
            Add(call.Function, new(InputSource.Trace, values));
        }
    }

    private object? Detached(object? value, BoundType type, BoundModule module, int depth = 0)
    {
        if (depth > MaxRecordDepth) return null;
        if (value is long integer) return new BigInteger(integer);
        if (value is bool or decimal or Rational or string || HostScalar.Of(value) is not null) return value;
        if (value is null || module.Analysis.ResolveBaseType(type) is not { } resolved) return null;
        var basis = resolved.Base;
        if (value.GetType().IsValueType && value.GetType().GetProperty("Value") is { } wrapped
            && module.Analysis.DeclarationOf(type)?.Kind == TypeDeclarationKind.Alias)
            return Detached(wrapped.GetValue(value), basis, module, depth);
        if (basis is { Identity: BoundTypeIdentity.BuiltIn { Name: "Option" }, TypeArguments: [var optional] })
        {
            if (Equals(EngineValues.Read(value, "IsSome"), false)) return Option.None<object?>();
            return Detached(EngineValues.Read(value, "Value"), optional, module, depth + 1) is { } some ? Option.Some<object?>(some) : null;
        }
        if (basis is { Identity: BoundTypeIdentity.BuiltIn { Name: "Map" }, TypeArguments: [var keyType, var entryType] }
            && value is System.Collections.IEnumerable pairs)
        {
            var entries = new List<KeyValuePair<object, object?>>();
            foreach (var pair in pairs)
            {
                if (Detached(EngineValues.Read(pair, "Key"), keyType, module, depth + 1) is not { } key
                    || Detached(EngineValues.Read(pair, "Value"), entryType, module, depth + 1) is not { } entry) return null;
                entries.Add(new(key, entry));
            }
            return new MapValue(entries);
        }
        if (basis.Identity is BoundTypeIdentity.BuiltIn { Name: "List" } && value is System.Collections.IEnumerable list)
        {
            var items = new List<object>();
            foreach (var item in list)
            {
                if (Detached(item, basis.TypeArguments[0], module, depth + 1) is not { } element) return null;
                items.Add(element);
            }
            return items;
        }
        if (module.Analysis.ResolvedDeclarationOf(basis) is not { } found) return null;
        var owner = module.Declaring(found.Module);
        switch (owner.Node(found.Declaration))
        {
            case BoundRecordDecl record:
                var fields = new Dictionary<string, object>(StringComparer.Ordinal);
                foreach (var field in record.ProtectedFields())
                {
                    if (DocRedaction.ShouldRedact(field.Tags, _secrets.RedactingTagNames)
                        || module.Analysis.MemberTypeOf(basis, field.Name) is not { } fieldType
                        || Detached(value.GetType().GetProperty(field.Name)?.GetValue(value), fieldType, module, depth + 1) is not { } item)
                        return null;
                    fields.Add(field.Name, item);
                }
                return new RecordValue(record.Name, fields, EqualityFieldsOf(record));
            case BoundEnumDecl enumeration when value is Enum member:
                return new VariantValue(enumeration.Name, member.ToString());
            case BoundUnionDecl union when union.Variants.FirstOrDefault(v => v.Name == value.GetType().Name) is { } variant:
                var payload = new List<object>();
                foreach (var field in variant.Fields)
                {
                    if (DocRedaction.ShouldRedact(field.Tags, _secrets.RedactingTagNames)
                        || field.Type.Type is not { } fieldType
                        || Detached(value.GetType().GetProperty(field.Name)?.GetValue(value), fieldType, owner, depth + 1) is not { } item)
                        return null;
                    payload.Add(item);
                }
                return new VariantValue(union.Name, variant.Name, payload.Count == 0 ? null : payload);
            default: return null;
        }
    }

    internal IEnumerable<SearchInput> For(string target, int budget)
    {
        if (!_inputs.TryGetValue(target, out var inputs)) return [];
        return inputs.Where(i => i.Source == InputSource.Outcome)
            .Concat(inputs.Where(i => i.Source == InputSource.Trace).Take(Math.Max(1, budget / 10)));
    }

    private static object[] Key(string target, IReadOnlyDictionary<string, object> values) =>
        [target, .. values.OrderBy(p => p.Key, StringComparer.Ordinal).Select(p => new[] { p.Key, Identity(p.Value) })];

    internal static IEnumerable<SearchInput> Differences(string target, IEnumerable<IReadOnlyDictionary<string, object>> inputs)
    {
        var seen = new Hashtable(StructuralComparisons.StructuralEqualityComparer);
        foreach (var values in inputs)
        {
            var key = Key(target, values);
            if (seen.ContainsKey(key)) continue;
            seen.Add(key, true);
            yield return new(InputSource.Mutation, values);
        }
    }

    internal static IEnumerable<SearchInput> Witnesses(IEnumerable<VerificationResult> results, BoundModule module,
        BoundFunctionDecl function, BoundForall? selected)
    {
        foreach (var result in results)
        {
            if (result.Witness is not { } witness) continue;
            var claim = function.Forall.FirstOrDefault(c => c.Location.Line == result.Line && c.Location.Column == result.Column);
            if (claim is null || selected is not null && !ReferenceEquals(selected, claim) || claim.Bindings.Any(b => b.Type is null)) continue;
            var slots = claim.Bindings.Select(b => (b.Name, ScopeType.Of(b.Type!)));
            var (values, complete) = EquivalenceWitness.Values(slots, module.Analysis, witness, readCases: true);
            if (!complete || values is null) continue;
            if (selected is not null) yield return new(InputSource.Witness, values);
            else foreach (var row in claim.Rows)
            {
                var names = ParameterSlots(claim, row, includeNamed: true);
                if (function.Parameters.All(parameter => names.ContainsKey(parameter.Name)))
                    yield return new(InputSource.Witness, names.ToDictionary(p => p.Key, p => values[p.Value], StringComparer.Ordinal));
            }
        }
    }
}
