using System;
using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Ast;

namespace Trulic.Verification.Smt;

/// <summary>
/// Cached per-module lookups shared across every proof and conjecture in
/// the same module. <see cref="ProofConjectureDispatcher"/> builds one
/// instance per module and passes it into <see cref="ProofDischargeEngine"/>
/// and <see cref="ConjectureSampler"/> so the dictionary construction
/// (linear in the module's declaration count) happens once per module
/// instead of once per block — O(N+K) instead of O(N·K).
/// </summary>
internal sealed class ModuleAnalysis
{
    public IReadOnlyDictionary<string, FunctionDecl> FunctionsByName { get; }
    public IReadOnlyDictionary<string, TypeAliasDecl> AliasesByName { get; }

    // Declared field type per (shape/entity name, field name). Lets the SMT
    // encoder pick a member projection's range sort from the field's *declared
    // type* rather than guessing by field name (#364).
    private readonly IReadOnlyDictionary<(string Type, string Field), TypeRef> _fieldTypes;

    private ModuleAnalysis(
        IReadOnlyDictionary<string, FunctionDecl> functions,
        IReadOnlyDictionary<string, TypeAliasDecl> aliases,
        IReadOnlyDictionary<(string, string), TypeRef> fieldTypes)
    {
        FunctionsByName = functions;
        AliasesByName = aliases;
        _fieldTypes = fieldTypes;
    }

    public static ModuleAnalysis Build(ModuleDecl module)
    {
        ArgumentNullException.ThrowIfNull(module);
        var functions = module.Declarations
            .OfType<FunctionDecl>()
            .GroupBy(f => f.Name)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
        var aliases = module.Declarations
            .OfType<TypeAliasDecl>()
            .ToDictionary(a => a.Name, a => a, StringComparer.Ordinal);

        var fieldTypes = new Dictionary<(string, string), TypeRef>();
        void Index(string typeName, IReadOnlyList<FieldDecl> fields)
        {
            foreach (var f in fields)
                fieldTypes[(typeName, f.Name)] = f.Type;
        }
        foreach (var shape in module.Declarations.OfType<ShapeDecl>())
            Index(shape.Name, shape.Fields);
        foreach (var entity in module.Declarations.OfType<EntityDecl>())
            Index(entity.Name, entity.Fields);

        return new ModuleAnalysis(functions, aliases, fieldTypes);
    }

    /// <summary>
    /// The declared base-type name of a member projection — e.g. the field
    /// <c>Rate: Decimal</c> on shape <c>Order</c> resolves
    /// <c>("Order", "Rate")</c> to <c>"Decimal"</c>, and an alias-typed field
    /// resolves through its alias chain to the underlying primitive. Returns
    /// <see langword="null"/> when the type isn't a known shape/entity or the
    /// member isn't a declared field (e.g. a built-in projection like
    /// <c>String.length</c>), so the caller can fall back to its heuristic.
    /// </summary>
    public string? MemberBaseTypeName(string typeName, string memberName)
    {
        if (!_fieldTypes.TryGetValue((typeName, memberName), out var fieldType))
            return null;
        return ResolveBaseTypeName(fieldType.Name);
    }

    /// <summary>
    /// Walk the alias chain to the underlying primitive (Integer, Decimal,
    /// Boolean, String, …) so type-mapping and sort-gate decisions don't
    /// silently degrade refined-type aliases to uninterpreted sorts.
    /// Cycles are not possible by construction (the semantic analyzer
    /// rejects them), but the loop bounds at <paramref name="maxDepth"/>
    /// as a defensive limit.
    /// </summary>
    public string ResolveBaseTypeName(string typeName, int maxDepth = 32)
    {
        var current = typeName;
        for (int i = 0; i < maxDepth; i++)
        {
            if (!AliasesByName.TryGetValue(current, out var alias)) return current;
            current = alias.BaseType.Name;
        }
        return current;
    }

    /// <summary>
    /// Collect every <c>check</c> clause inherited along the alias chain
    /// starting at <paramref name="typeName"/>. Each clause is expressed
    /// against the same <c>value</c> binding, so the caller can feed them
    /// all into one Z3 conjunction. A refined alias
    /// (<c>type Quantity: PositiveInt check value > 0</c>) inherits the
    /// base alias's check, so any satisfiability discharge against
    /// <c>Quantity</c> must assert <c>value &gt; 0</c> on the base
    /// <strong>and</strong> any check on <c>Quantity</c> itself.
    /// </summary>
    public IReadOnlyList<CheckClause> CollectInheritedChecks(string typeName, int maxDepth = 32)
    {
        var current = typeName;
        var result = new List<CheckClause>();
        for (int i = 0; i < maxDepth; i++)
        {
            if (!AliasesByName.TryGetValue(current, out var alias)) break;
            // Order doesn't matter for the conjunction, but walking
            // base-first preserves the source ordering when a debugger
            // inspects the list.
            result.AddRange(alias.Checks);
            current = alias.BaseType.Name;
        }
        return result;
    }
}
