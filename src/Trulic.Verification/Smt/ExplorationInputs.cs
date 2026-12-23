using System.Numerics;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Docs;
using Trulic.Compiler.Hir;
using Trulic.Compiler.Syntax;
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
    private readonly DocRedaction _disclosure;

    internal ExplorationInputs(IReadOnlyList<ParsedModule> modules)
    {
        var bound = modules.Select(m => EngineModules.Bind(m, modules)).ToArray();
        _disclosure = new(bound);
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
            || _disclosure.ProtectsGeneratedInputs(owner.Module, owner.Function)) return;
        for (var i = subject.From + 1; i < subject.To; i++)
        {
            var call = calls[i];
            if (call.CheckClause is not null || !_rules.TryGetValue(call.Function, out var rule)) continue;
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
            if (values.Count == parameters.Length) Add(call.Function, new(InputSource.Trace, values));
        }
    }

    private static object? Detached(object? value, BoundType type, BoundModule module, int depth = 0)
    {
        if (depth > MaxRecordDepth) return null;
        if (value is long integer) return new BigInteger(integer);
        if (value is bool or decimal or Rational or string) return value;
        if (value is null || module.Analysis.ResolveBaseType(type) is not { } resolved) return null;
        var basis = resolved.Base;
        if (value.GetType().IsValueType && value.GetType().GetProperty("Value") is { } wrapped
            && module.Analysis.DeclarationOf(type)?.Kind == TypeDeclarationKind.Alias)
            return Detached(wrapped.GetValue(value), basis, module, depth);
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
                foreach (var field in record.Fields)
                {
                    if (module.Analysis.MemberTypeOf(basis, field.Name) is not { } fieldType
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
                    if (field.Type.Type is not { } fieldType
                        || Detached(value.GetType().GetProperty(field.Name)?.GetValue(value), fieldType, owner, depth + 1) is not { } item)
                        return null;
                    payload.Add(item);
                }
                return new VariantValue(union.Name, variant.Name, payload.Count == 0 ? null : payload);
            default: return null;
        }
    }

    internal IEnumerable<SearchInput> For(string target) => _inputs.GetValueOrDefault(target) ?? [];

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
                if (names.Count == function.Parameters.Length)
                    yield return new(InputSource.Witness, names.ToDictionary(p => p.Key, p => values[p.Value], StringComparer.Ordinal));
            }
        }
    }
}
