using System;
using System.Collections.Generic;
using Trulic.Compiler.Analysis;

namespace Trulic.Verification.Smt;

/// <summary>
/// The §3.7.5 equality algebra as the SMT encoder sees it (#367): given a
/// Trulic type name, how two values of it compare and which fields decide it.
///
/// <para>Pure vocabulary translation over two verified sources of truth — the
/// dogfooded classification in <c>SmtEncodingPolicy.trulic</c>
/// (<c>EqualityEncodingFor</c>) and the declared-equality index in
/// <see cref="ModuleAnalysis"/>. The encoder consumes the plan; it never
/// re-derives which fields matter.</para>
/// </summary>
internal sealed class DeclaredEqualityModel
{
    /// <summary>How the encoder compares two values of a type.</summary>
    public enum Kind
    {
        /// <summary>The SMT sort element is the value: Z3 <c>=</c> is exact.</summary>
        ByValue,

        /// <summary>Compare every declared field (a shape's structural equality).</summary>
        ByFields,

        /// <summary>Compare the declared identity field(s) — the identity
        /// projection <c>eq(a, b) ⇔ id(a) = id(b)</c>.</summary>
        ByIdentity,

        /// <summary>The encoder has no declared equality to expand for this
        /// position (a collection, envelope, union, trait, bare type parameter,
        /// or an ambiguity-poisoned name). The obligation must refuse.</summary>
        Inexpressible,
    }

    /// <summary>A type's equality plan: its <see cref="Kind"/> plus, for the
    /// expanding kinds, the field names whose equality decides it.</summary>
    public readonly struct Plan
    {
        public Plan(Kind kind, IReadOnlyList<string> fields)
        {
            EqualityKind = kind;
            Fields = fields;
        }

        public Kind EqualityKind { get; }
        public IReadOnlyList<string> Fields { get; }
    }

    private static readonly string[] NoFields = Array.Empty<string>();

    private readonly ModuleAnalysis _analysis;
    private readonly Dictionary<string, Plan> _cache = new(StringComparer.Ordinal);

    public DeclaredEqualityModel(ModuleAnalysis analysis)
    {
        _analysis = analysis ?? throw new ArgumentNullException(nameof(analysis));
    }

    /// <summary>The declared base type of a member — the same resolution the
    /// projection encoder uses for the member's range sort, so the equality
    /// expansion classifies exactly the sort it just built.</summary>
    public string? FieldBaseType(string typeName, string fieldName)
        => _analysis.MemberBaseTypeName(typeName, fieldName);

    /// <summary>The equality plan for a resolved (alias-collapsed) type name.</summary>
    public Plan PlanFor(string typeName)
    {
        if (_cache.TryGetValue(typeName, out var cached)) return cached;
        var plan = Build(typeName);
        _cache[typeName] = plan;
        return plan;
    }

    private Plan Build(string typeName)
    {
        var aggregate = _analysis.IsAmbiguousAggregate(typeName)
            ? null
            : _analysis.AggregateEqualityFor(typeName);

        var declared = _analysis.IsAmbiguousAggregate(typeName)
            ? SmtEncodingPolicy.TypeDeclKind.Ambiguous
            : aggregate is null
                ? SmtEncodingPolicy.TypeDeclKind.Undeclared
                : aggregate.IsEntity
                    ? SmtEncodingPolicy.TypeDeclKind.EntityType
                    : SmtEncodingPolicy.TypeDeclKind.ShapeType;

        var encoding = SmtEncodingPolicy.SmtEncodingPolicyFunctions.EqualityEncodingFor(typeName, declared);
        return encoding switch
        {
            SmtEncodingPolicy.EqualityEncoding.Variants.ByValue => new Plan(Kind.ByValue, NoFields),
            SmtEncodingPolicy.EqualityEncoding.Variants.ByFields =>
                new Plan(Kind.ByFields, aggregate!.EqualityFields),
            // An entity whose identity did not resolve has nothing to project;
            // comparing on no fields would make every value equal, so refuse.
            SmtEncodingPolicy.EqualityEncoding.Variants.ByIdentity =>
                aggregate!.EqualityFields.Count == 0
                    ? new Plan(Kind.Inexpressible, NoFields)
                    : new Plan(Kind.ByIdentity, aggregate.EqualityFields),
            _ => new Plan(Kind.Inexpressible, NoFields),
        };
    }
}
