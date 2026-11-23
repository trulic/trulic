using System.Text;
using Trulic.Compiler.Ast;

namespace Trulic.Compiler.CodeGen;

/// <summary>
/// Emits entity declarations as sealed record types with identity-based equality.
/// The generated record overrides <c>Equals</c> and <c>GetHashCode</c> using only the
/// resolved identity field(s), making two instances equal when their identities match
/// regardless of other field values.
/// </summary>
public static class EntityEmitter
{
    /// <summary>
    /// The names an entity cannot take (TRULIC2169): the members of the
    /// record it emits as, as for a shape (<see cref="ShapeEmitter.ReservedNames"/>):
    /// each would sit beside the type's own name (CS0542). <c>HostMemberNameTests</c>
    /// compiles each against the emitted record.
    /// </summary>
    internal static readonly IReadOnlyCollection<string> ReservedNames = new HashSet<string>(StringComparer.Ordinal)
    {
        "Equals", "GetHashCode", "ToString", "PrintMembers", "EqualityContract", "Deconstruct",
        "Parse", "ParseDraft", "ParseAt", "Create",
    };

    /// <summary>The member names the record of <paramref name="decl"/>
    /// declares, as for a shape (<see cref="ShapeEmitter.RecordMemberNames"/>).</summary>
    internal static IEnumerable<string> EmittedMemberNames(EntityDecl decl) =>
        ShapeEmitter.RecordMemberNames(ReservedNames, decl.Name, decl.Fields, decl.Checks, decl.Examples);

    public static string Emit(
        EntityDecl decl,
        IReadOnlyList<string> identityFields,
        IReadOnlyList<TraitDecl>? traits = null,
        IReadOnlyDictionary<string, TagDecl>? tagDecls = null,
        ParserEmitter.Registry? parserRegistry = null,
        IReadOnlyDictionary<string, string>? docCrefs = null,
        EmitContext? context = null,
        IReadOnlyDictionary<string, string>? genericParameterNames = null,
        string? nestedMembers = null,
        Func<AstNode, string?>? rejectionIdentity = null)
    {
        context ??= new EmitContext(
            traits is null
                ? new HashSet<string>(StringComparer.Ordinal)
                : new HashSet<string>(traits.Select(t => t.Name), StringComparer.Ordinal),
            tagDecls ?? new Dictionary<string, TagDecl>());
        var sb = new StringBuilder();
        var name = decl.Name;
        genericParameterNames ??= GenericParameterEmission.For(decl, parserRegistry is not null);
        using var typeParameters = CommonEmitter.EmittingTypeParameters(decl.Name, genericParameterNames);
        var typeParamStr = GenericParameterEmission.TypeParameterList(decl.TypeParams, genericParameterNames);
        string? SubstituteTypeParameter(string source) =>
            GenericParameterEmission.Substitute(genericParameterNames, source);

        // Record parameters (positional constructor); a field whose type
        // holds a map, a number or a time value is written and read in the
        // form its parser reads.
        var converters = WireFormWriter.FieldConverters([name], decl.TypeParams, decl.Fields, parserRegistry);
        string PropertyAttributes(FieldDecl f) => CommonEmitter.EmitFieldTagAttributes(f.Tags, tagDecls)
            + (converters.Attributes.TryGetValue(f.Name, out var converter) ? converter : "");
        var paramList = string.Join(",\n    ",
            decl.Fields.Select(f =>
                // Without an identity the entity declares no property (EmitEquality).
                $"{(identityFields.Count > 0 ? CommonEmitter.PositionalPropertyAttributes(f, PropertyAttributes) : PropertyAttributes(f))}{CommonEmitter.ResolveType(f.Type, context, SubstituteTypeParameter)} {f.Name}"));

        // Base types (traits)
        var baseTypes = decl.TraitImpls.Select(t => CommonEmitter.ResolveType(t, context)).ToList();
        if (ExpressionEmitter.DeclarationVerifies(decl))
            baseTypes.Add(ExpressionEmitter.RecheckedInterface);
        var baseClause = baseTypes.Count > 0
            ? $" : {string.Join(", ", baseTypes)}"
            : "";

        sb.Append(CommonEmitter.EmitDocComment(decl.Doc, crefs: docCrefs));
        sb.AppendLine(CommonEmitter.CoverageExclusionAttribute);
        sb.AppendLine($"{decl.Visibility.CSharpAccessibility()} sealed record {name}{typeParamStr}(");
        sb.AppendLine($"    {paramList}){baseClause}");
        sb.AppendLine("{");

        // Explicit interface implementations for aliased trait fields
        EmitAliasedTraitFields(sb, decl, traits, context, SubstituteTypeParameter);

        // Identity-based equality overrides — skipped when identity resolution failed
        // (semantic analysis will have already reported a diagnostic). Falling back to
        // the record's default structural equality keeps the emitted C# compilable even
        // for invalid entities, so the user sees the semantic error, not a codegen crash.
        if (identityFields.Count > 0)
        {
            EmitEquality(sb, name, typeParamStr, identityFields, decl.Fields,
                field => CommonEmitter.ResolveType(field.Type, context, SubstituteTypeParameter), PropertyAttributes);
        }

        // The fail-fast guard, Create, and the rejections the checks name
        // inline (#751); a generic entity's rejections are on its companion.
        ShapeEmitter.EmitGuard(
            sb, name, name + typeParamStr, decl.TypeParams,
            decl.Fields.Select(f => (f.Name, CommonEmitter.ResolveType(f.Type, context, SubstituteTypeParameter))).ToList(),
            decl.Checks, rejectionIdentity);
        // The walk an entry point re-checks a host's value with (Q1 = B).
        if (ExpressionEmitter.EmittingModuleName is { } module)
            ExpressionEmitter.EmitDeclarationVerify(sb, module, decl, name + typeParamStr, decl.Checks.Count > 0);

        // Example static properties
        if (decl.TypeParams.Count == 0)
        {
            foreach (var example in decl.Examples)
            {
                ShapeEmitter.EmitExample(sb, name, example, decl.Fields, docCrefs);
            }
        }

        // Accumulating boundary parsers (#269/#270)
        if (parserRegistry is not null && ParserEmitter.EmitMembers(decl, parserRegistry, genericParameterNames) is { } parsers)
        {
            sb.AppendLine();
            sb.Append(parsers);
        }

        // Members another emitter nests in the type: a transitions block's
        // command union (#744).
        if (!string.IsNullOrEmpty(nestedMembers))
        {
            sb.AppendLine();
            sb.Append(nestedMembers);
        }

        sb.AppendLine("}");
        ShapeEmitter.EmitExampleCompanion(sb, name, decl.Visibility, decl.TypeParams, decl.Examples, decl.Fields, context, docCrefs);
        ShapeEmitter.EmitRejectionCompanion(sb, name, decl.Visibility, decl.TypeParams, decl.Checks, decl.Examples.Count > 0);
        sb.Append(converters.Classes);
        return sb.ToString();
    }

    private static void EmitEquality(
        StringBuilder sb,
        string name,
        string typeParamStr,
        IReadOnlyList<string> identityFields,
        IReadOnlyList<FieldDecl> allFields,
        Func<FieldDecl, string> render,
        Func<FieldDecl, string> attributes)
    {
        CommonEmitter.EmitInstantNormalization(sb, allFields, attributes: attributes);

        // An entity is equal by IDENTITY, so only the identity fields reach the
        // comparison — the domain rule, and the one the SMT model reads through
        // `ModuleAnalysis.AggregateEquality`.
        var members = identityFields
            .Select(f => (f, render(allFields.First(field => field.Name == f))))
            .ToList();
        CommonEmitter.EmitValueEquality(
            sb, $"{name}{typeParamStr}", members, derived: false);
        CommonEmitter.EmitValueRendering(
            sb, allFields.Select(f => f.Name).ToList(), derived: false);
    }

    private static string ResolveFieldType(string fieldName, IReadOnlyList<FieldDecl> fields)
    {
        var field = fields.FirstOrDefault(f => f.Name == fieldName);
        return field is not null ? CommonEmitter.ResolveType(field.Type) : "object";
    }

    private static void EmitAliasedTraitFields(
        StringBuilder sb, EntityDecl decl, IReadOnlyList<TraitDecl>? traits, EmitContext context,
        Func<string, string?> substituteTypeParameter)
    {
        if (traits is null || decl.ImplementBlocks.Count == 0)
            return;

        var traitLookup = traits.ToDictionary(t => t.Name);

        foreach (var impl in decl.ImplementBlocks)
        {
            if (!traitLookup.TryGetValue(impl.TraitName, out var trait))
                continue;

            var traitFieldTypes = trait.Fields.ToDictionary(f => f.Name, f => f.Type);

            foreach (var mapping in impl.Mappings)
            {
                if (!traitFieldTypes.TryGetValue(mapping.TraitField, out var fieldType))
                    continue;

                var csharpType = CommonEmitter.ResolveType(fieldType, context, substituteTypeParameter);
                var sourcePath = string.Join(".", mapping.SourcePath);
                var traitType = decl.TraitImpls.FirstOrDefault(t =>
                    string.Equals(t.Name, impl.TraitName, StringComparison.Ordinal));
                var traitName = traitType is null
                    ? EmittedTypeNames.ForTrait(impl.TraitName)
                    : CommonEmitter.ResolveType(traitType, context);
                sb.AppendLine($"    {csharpType} {traitName}.{mapping.TraitField} => {sourcePath};");
            }
        }
    }

}
