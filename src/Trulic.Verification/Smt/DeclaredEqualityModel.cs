using System;
using System.Collections.Generic;
using Trulic.Compiler.Analysis;

namespace Trulic.Verification.Smt;

internal sealed class DeclaredEqualityModel
{
    public enum Kind
    {
        ByValue,

        ByFields,

        ByIdentity,

        Inexpressible,
    }

    public readonly struct Plan
    {
        public Plan(Kind kind, IReadOnlyList<string> fields, string? note = null)
        {
            EqualityKind = kind;
            Fields = fields;
            Note = note;
        }

        public Kind EqualityKind { get; }
        public IReadOnlyList<string> Fields { get; }
        public string? Note { get; }
    }

    private static readonly string[] NoFields = Array.Empty<string>();

    private readonly ModuleAnalysis _analysis;
    private readonly Dictionary<string, Plan> _cache = new(StringComparer.Ordinal);

    public DeclaredEqualityModel(ModuleAnalysis analysis)
    {
        _analysis = analysis ?? throw new ArgumentNullException(nameof(analysis));
    }

    public string? FieldBaseType(string typeName, string fieldName)
        => _analysis.MemberBaseTypeName(typeName, fieldName);

    public IReadOnlyList<string>? DeclaredFieldsOf(string typeName)
        => _analysis.IsAmbiguousAggregate(typeName) ? null : _analysis.AggregateEqualityFor(typeName)?.DeclaredFields;

    public Plan PlanFor(string typeName)
    {
        if (_cache.TryGetValue(typeName, out var cached)) return cached;
        var plan = Build(typeName);
        _cache[typeName] = plan;
        return plan;
    }

    private Plan Build(string typeName)
    {
        var (declared, note) = Classify(typeName);
        var aggregate = _analysis.AggregateEqualityFor(typeName);

        var encoding = SmtEncodingPolicy.SmtEncodingPolicyFunctions.EqualityEncodingFor(typeName, declared);
        return encoding switch
        {
            SmtEncodingPolicy.EqualityEncoding.Variants.ByValue => new Plan(Kind.ByValue, NoFields),
            SmtEncodingPolicy.EqualityEncoding.Variants.ByFields =>
                new Plan(Kind.ByFields, aggregate!.EqualityFields),
            SmtEncodingPolicy.EqualityEncoding.Variants.ByIdentity =>
                aggregate!.EqualityFields.Count == 0
                    ? new Plan(Kind.Inexpressible, NoFields,
                        "its identity fields did not resolve, so there is no identity to project")
                    : new Plan(Kind.ByIdentity, aggregate.EqualityFields),
            _ => new Plan(Kind.Inexpressible, NoFields, note),
        };
    }

    private (SmtEncodingPolicy.TypeDeclKind Kind, string? Note) Classify(string typeName)
    {
        if (_analysis.IsAmbiguousAggregate(typeName))
        {
            return (SmtEncodingPolicy.TypeDeclKind.Ambiguous,
                "two visible declarations claim the name with a different structure, so it pins no single declared equality");
        }

        if (_analysis.AggregateEqualityFor(typeName) is { } aggregate)
        {
            return (aggregate.IsEntity
                ? SmtEncodingPolicy.TypeDeclKind.EntityType
                : SmtEncodingPolicy.TypeDeclKind.ShapeType, null);
        }

        if (_analysis.IsDeclaredNonAggregate(typeName))
        {
            return (SmtEncodingPolicy.TypeDeclKind.NonAggregate,
                "it is declared as a union, error, trait, or alias, whose equality is not a field expansion");
        }

        if (_analysis.IsDeclaredAggregateSomewhere(typeName))
        {
            return (SmtEncodingPolicy.TypeDeclKind.Hidden,
                "a shape or entity of that name is declared elsewhere but is not visible here — import it to read its declared equality");
        }

        return (SmtEncodingPolicy.TypeDeclKind.Undeclared,
            "collections, envelopes, unions, traits and bare type parameters are opaque to the encoder");
    }
}
