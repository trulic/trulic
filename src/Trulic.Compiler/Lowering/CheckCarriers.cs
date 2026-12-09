using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;

namespace Trulic.Compiler.Lowering;

/// <summary>Which values hold checks a generated entry re-runs, and which of a function's declared
/// rejections such a re-check can raise at its entry.</summary>
internal static class CheckCarriers
{
    internal static IReadOnlyList<RejectionKind> EntryRejections(
        FunctionDecl function, ChannelSet channels, ModuleAnalysis analysis, bool includeRecordChecks = true)
    {
        if (function.Body is null || channels.IsEmpty)
            return [];
        var types = function.Params.Select(parameter => analysis.BindType(parameter.Type)).OfType<BoundType>().ToList();
        return channels.Kinds.Where(kind => types.Any(type => Carries(type, analysis, typeParametersCarry: false,
            new HashSet<string>(StringComparer.Ordinal), (owner, module) =>
                (includeRecordChecks || owner.Alias is not null)
                && RejectionChannels.AcceptedAt(channels, owner, module, analysis).Any(candidate => candidate.SameAs(kind)))))
            .ToList();
    }

    internal static bool Carries(BoundType type, ModuleAnalysis analysis, bool typeParametersCarry, HashSet<string> visiting,
        Func<CheckedType, ModuleDecl, bool>? matches = null)
    {
        switch (type.Identity)
        {
            case BoundTypeIdentity.TypeParameter:
                return typeParametersCarry;
            case BoundTypeIdentity.BuiltIn:
                return type.TypeArguments.Any(argument => Carries(argument, analysis, typeParametersCarry, visiting, matches));
            case BoundTypeIdentity.Case:
                return analysis.UnionOfCase(type) is { } union && Carries(union, analysis, typeParametersCarry, visiting, matches);
        }
        if (analysis.ResolveBaseType(type) is not { } resolved)
            return false;
        var key = Key(type);
        if (visiting.Count > MaxCarriesDepth || !visiting.Add(key))
            return false;
        try
        {
            if (analysis.DeclarationOf(type) is not { } declaration)
                return false;
            if (resolved.AliasHops > 0)
                return resolved.AliasPath.Take(resolved.AliasHops).Any(step =>
                    analysis.DeclarationOf(step) is { Declaration: TypeAliasDecl { Checks.Count: > 0 } alias } owner
                    && (matches is null || matches(CheckedType.Of(alias), owner.Module)))
                    || Carries(resolved.Base, analysis, typeParametersCarry, visiting, matches);
            if (CheckedType.OfRecord(declaration.Declaration) is { } record
                && (matches is null || matches(record, declaration.Module)))
                return true;
            return declaration.Declaration switch
            {
                ShapeDecl shape => shape.Fields.Any(field => analysis.MemberTypeOf(type, field.Name) is { } fieldType
                        && Carries(fieldType, analysis, typeParametersCarry, visiting, matches)),
                EntityDecl entity => entity.Fields.Any(field => analysis.MemberTypeOf(type, field.Name) is { } fieldType
                        && Carries(fieldType, analysis, typeParametersCarry, visiting, matches)),
                UnionDecl union => CasesOf(type, union, analysis).Any(@case => @case.Payload.Any(
                    payload => Carries(payload.Type, analysis, typeParametersCarry, visiting, matches))),
                _ => false,
            };
        }
        finally
        {
            visiting.Remove(key);
        }
    }

    private const int MaxCarriesDepth = 64;

    private static string Key(BoundType type) => type.Identity switch
    {
        BoundTypeIdentity.Declared declared => $"{declared.ModuleName}.{declared.Name}"
            + (type.TypeArguments.Count == 0 ? "" : $"<{string.Join(",", type.TypeArguments.Select(Key))}>"),
        BoundTypeIdentity.TypeParameter parameter => $"{parameter.DeclarationName}:{parameter.Name}",
        BoundTypeIdentity.BuiltIn builtIn => builtIn.Name
            + (type.TypeArguments.Count == 0 ? "" : $"<{string.Join(",", type.TypeArguments.Select(Key))}>"),
        _ => type.Type.Name,
    };

    internal sealed record UnionCaseWalk(
        string Name,
        bool TypeCase,
        IReadOnlyList<(string? Member, BoundType Type)> Payload);

    internal static List<UnionCaseWalk> CasesOf(BoundType union, UnionDecl declaration, ModuleAnalysis analysis)
    {
        var cases = new List<UnionCaseWalk>();
        var module = ((BoundTypeIdentity.Declared)union.Identity).ModuleName;
        var scope = analysis.VariantInjectionScope();
        foreach (var typeCase in declaration.TypeCases)
        {
            var name = UnionCases.NameOf(typeCase);
            if (analysis.CaseTypeOf(union, name, scope) is { } caseType)
                cases.Add(new UnionCaseWalk(name, true, [(null, caseType)]));
        }
        foreach (var variant in declaration.Variants)
        {
            var caseType = new BoundType(
                new TypeRef($"{declaration.Name}.{variant.Name}", union.Type.TypeArgs, union.Type.Location),
                new BoundTypeIdentity.Case(module, declaration.Name, variant.Name),
                union.TypeArguments);
            var payload = new List<(string?, BoundType)>();
            foreach (var field in variant.Fields)
                if (analysis.MemberTypeOf(caseType, field.Name) is { } fieldType)
                    payload.Add((field.Name, fieldType));
            cases.Add(new UnionCaseWalk(variant.Name, false, payload));
        }
        return cases;
    }
}
