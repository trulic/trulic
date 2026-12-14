using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;

namespace Trulic.Compiler.Lowering;

/// <summary>Which values hold checks a generated entry re-runs, and which of a function's declared
/// rejections such a re-check can raise at its entry.</summary>
internal static class CheckCarriers
{
    internal static IReadOnlyList<RejectionKind> EntryRejections(
        Hir.BoundFunctionDecl function, ChannelSet channels, ModuleAnalysis analysis, bool includeRecordChecks = true)
    {
        if (function.Body is null || channels.IsEmpty)
            return [];
        var types = function.Parameters.Select(parameter => parameter.Type.Type).OfType<BoundType>().ToList();
        return EntryRejections(types, channels, analysis, includeRecordChecks);
    }

    internal static IReadOnlyList<RejectionKind> EntryRejections(
        Syntax.Views.FunctionDeclarationSyntax function, ChannelSet channels, ModuleAnalysis analysis, bool includeRecordChecks = true)
    {
        if (function.Body is null || channels.IsEmpty)
            return [];
        var types = new List<BoundType>(function.Params.Count);
        foreach (var parameter in function.Params)
            if (parameter.Type is { } written && BindTypeName(TypeName.Of(written), analysis) is { } bound)
                types.Add(bound);
        return EntryRejections(types, channels, analysis, includeRecordChecks);
    }

    internal static IReadOnlyList<RejectionKind> EntryRejections(
        FunctionDecl function, ChannelSet channels, ModuleAnalysis analysis, bool includeRecordChecks = true)
    {
        if (function.Body is null || channels.IsEmpty)
            return [];
        var types = function.Params.Select(parameter => analysis.BindType(parameter.Type)).OfType<BoundType>().ToList();
        return EntryRejections(types, channels, analysis, includeRecordChecks);
    }

    private static List<RejectionKind> EntryRejections(
        List<BoundType> types, ChannelSet channels, ModuleAnalysis analysis, bool includeRecordChecks) =>
        channels.Kinds.Where(kind => types.Any(type => Carries(type, analysis, typeParametersCarry: false,
            new HashSet<string>(StringComparer.Ordinal), (owner, module) =>
                (includeRecordChecks || owner.Alias is not null)
                && RejectionChannels.AcceptedAt(channels, owner, module, analysis).Any(candidate => candidate.SameAs(kind)))))
            .ToList();

    private static BoundType? BindTypeName(TypeName typeName, ModuleAnalysis analysis)
    {
        if (analysis.BindTypeNamed(typeName.Head) is not { } head)
            return null;
        if (typeName.Arguments.Count == 0)
            return head;
        var arguments = new List<BoundType>(typeName.Arguments.Count);
        foreach (var argument in typeName.Arguments)
        {
            if (BindTypeName(argument, analysis) is not { } boundArgument)
                return null;
            arguments.Add(boundArgument);
        }
        return BoundTypeOrigins.Derived(
            BoundType.Made(head.Name.Head, head.Identity, arguments, head.Location), head);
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
                    analysis.DeclarationOf(step) is { Kind: TypeDeclarationKind.Alias, HasChecks: true, Checked: { } alias } owner
                    && (matches is null || matches(alias, owner.Module)))
                    || Carries(resolved.Base, analysis, typeParametersCarry, visiting, matches);
            if (declaration is { IsRecord: true, Checked: { } record }
                && (matches is null || matches(record, declaration.Module)))
                return true;
            return declaration.Kind switch
            {
                TypeDeclarationKind.Shape or TypeDeclarationKind.Entity => declaration.FieldNames.Any(field =>
                    analysis.MemberTypeOf(type, field) is { } fieldType
                    && Carries(fieldType, analysis, typeParametersCarry, visiting, matches)),
                TypeDeclarationKind.Union => CasesOf(type, declaration, analysis).Any(@case => @case.Payload.Any(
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
        _ => type.Name.Head,
    };

    internal sealed record UnionCaseWalk(
        string Name,
        bool TypeCase,
        IReadOnlyList<(string? Member, BoundType Type)> Payload);

    /// <summary>The cases of the union <paramref name="union"/>, which <paramref name="declaration"/> declares: each type
    /// case, then each named case, with the payload a value of it holds.</summary>
    internal static List<UnionCaseWalk> CasesOf(BoundType union, BoundTypeDeclaration declaration, ModuleAnalysis analysis)
    {
        var cases = new List<UnionCaseWalk>();
        var module = ((BoundTypeIdentity.Declared)union.Identity).ModuleName;
        var scope = analysis.VariantInjectionScope();
        foreach (var name in declaration.TypeCaseNames)
        {
            if (analysis.CaseTypeOf(union, name, scope) is { } caseType)
                cases.Add(new UnionCaseWalk(name, true, [(null, caseType)]));
        }
        foreach (var variant in declaration.CaseNames)
        {
            var caseType = union.Respelled(
                $"{declaration.Name}.{variant}", new BoundTypeIdentity.Case(module, declaration.Name, variant));
            var payload = new List<(string?, BoundType)>();
            foreach (var field in declaration.CaseFieldNames(variant) ?? [])
                if (analysis.MemberTypeOf(caseType, field) is { } fieldType)
                    payload.Add((field, fieldType));
            cases.Add(new UnionCaseWalk(variant, false, payload));
        }
        return cases;
    }
}
