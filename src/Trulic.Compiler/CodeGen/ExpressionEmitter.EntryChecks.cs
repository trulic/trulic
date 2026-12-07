using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;

namespace Trulic.Compiler.CodeGen;

public static partial class ExpressionEmitter
{
    internal static ModuleAnalysis? TypeAnalysis => _typeAnalysis;

    internal static int? StringAliasHops(TypeRef type) => _typeAnalysis?.StringAliasHops(type);

    internal static bool CarriesChecks(BoundType type, bool typeParametersCarry = false) =>
        _typeAnalysis is { } analysis
        && Carries(type, analysis, typeParametersCarry, new HashSet<string>(StringComparer.Ordinal));

    internal static bool CarriesAliasChecks(BoundType type) =>
        _typeAnalysis is { } analysis
        && Carries(type, analysis, typeParametersCarry: false, new HashSet<string>(StringComparer.Ordinal),
            static (owner, _) => owner.Alias is not null);

    internal static bool CarriesRuntimeChecks(BoundType type) =>
        _typeAnalysis is { } analysis
        && Carries(type, analysis, typeParametersCarry: true, new HashSet<string>(StringComparer.Ordinal),
            static (_, _) => false);

    internal static bool DeclarationVerifies(string module, AstNode declaration) =>
        OpenInstance(module, declaration) is { } open && CarriesChecks(open, typeParametersCarry: true);

    private static BoundType? OpenInstance(string module, AstNode declaration)
    {
        var (name, typeParameters) = declaration switch
        {
            ShapeDecl shape => (shape.Name, shape.TypeParams),
            EntityDecl entity => (entity.Name, entity.TypeParams),
            UnionDecl union => (union.Name, union.TypeParams),
            _ => (null, (IReadOnlyList<string>)Array.Empty<string>()),
        };
        if (name is null)
            return null;
        var arguments = typeParameters
            .Select(parameter => new BoundType(
                TypeRef.Simple(parameter),
                new BoundTypeIdentity.TypeParameter(module, name, parameter),
                []))
            .ToList();
        return new BoundType(
            new TypeRef(name, arguments.Select(argument => argument.Type).ToList(), new SourceLocation(0, 0)),
            new BoundTypeIdentity.Declared(module, name),
            arguments);
    }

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

    private static bool Carries(BoundType type, ModuleAnalysis analysis, bool typeParametersCarry, HashSet<string> visiting,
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

    private sealed record UnionCaseWalk(
        string Name,
        bool TypeCase,
        IReadOnlyList<(string? Member, BoundType Type)> Payload);

    private static List<UnionCaseWalk> CasesOf(BoundType union, UnionDecl declaration, ModuleAnalysis analysis)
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

    internal static string EntryWalk(
        BoundType type,
        string value,
        string indent,
        Func<BoundTypeIdentity.TypeParameter, string>? verifierOf = null)
    {
        if (_typeAnalysis is not { } analysis)
            return string.Empty;
        var counter = 0;
        var sb = new StringBuilder();
        Walk(sb, type, value, indent, analysis, verifierOf, ref counter);
        return sb.ToString();
    }

    private static void Walk(
        StringBuilder sb,
        BoundType type,
        string value,
        string indent,
        ModuleAnalysis analysis,
        Func<BoundTypeIdentity.TypeParameter, string>? verifierOf,
        ref int counter)
    {
        var typeParametersCarry = verifierOf is not null;
        if (!Carries(type, analysis, typeParametersCarry, new HashSet<string>(StringComparer.Ordinal)))
            return;

        switch (type.Identity)
        {
            case BoundTypeIdentity.TypeParameter parameter:
                sb.AppendLine($"{indent}{verifierOf!(parameter)}?.Invoke({value});");
                return;
            case BoundTypeIdentity.BuiltIn { Name: "Option" } when type.TypeArguments.Count == 1:
                sb.AppendLine($"{indent}if ({value}.IsSome)");
                sb.AppendLine($"{indent}{{");
                Walk(sb, type.TypeArguments[0], $"{value}.Value", indent + "    ", analysis, verifierOf, ref counter);
                sb.AppendLine($"{indent}}}");
                return;
            case BoundTypeIdentity.BuiltIn { Name: "Result" } when type.TypeArguments.Count == 2:
            {
                var ok = new StringBuilder();
                Walk(ok, type.TypeArguments[0], $"{value}.Value", indent + "    ", analysis, verifierOf, ref counter);
                var error = new StringBuilder();
                Walk(error, type.TypeArguments[1], $"{value}.Error", indent + "    ", analysis, verifierOf, ref counter);
                // Each side that holds checks, in an `if` over the one the value holds.
                sb.AppendLine(ok.Length > 0 ? $"{indent}if ({value}.IsOk)" : $"{indent}if ({value}.IsError)");
                sb.AppendLine($"{indent}{{");
                sb.Append(ok.Length > 0 ? ok : error);
                sb.AppendLine($"{indent}}}");
                if (ok.Length > 0 && error.Length > 0)
                {
                    sb.AppendLine($"{indent}else");
                    sb.AppendLine($"{indent}{{");
                    sb.Append(error);
                    sb.AppendLine($"{indent}}}");
                }
                return;
            }
            case BoundTypeIdentity.BuiltIn { Name: "Map" } when type.TypeArguments.Count == 2:
            {
                var entry = $"__entry{counter++}";
                var entryType = $"{EmittedFrameworkTypeNames.KeyValuePair}<{Spell(type.TypeArguments[0])}, {Spell(type.TypeArguments[1])}>";
                sb.AppendLine($"{indent}foreach ({entryType} {entry} in {value})");
                sb.AppendLine($"{indent}{{");
                Walk(sb, type.TypeArguments[0], $"{entry}.Key", indent + "    ", analysis, verifierOf, ref counter);
                Walk(sb, type.TypeArguments[1], $"{entry}.Value", indent + "    ", analysis, verifierOf, ref counter);
                sb.AppendLine($"{indent}}}");
                return;
            }
            case BoundTypeIdentity.BuiltIn when type.TypeArguments.Count == 1:
            {
                // A list or a set: every item.
                var item = $"__item{counter++}";
                sb.AppendLine($"{indent}foreach ({Spell(type.TypeArguments[0])} {item} in {value})");
                sb.AppendLine($"{indent}{{");
                Walk(sb, type.TypeArguments[0], item, indent + "    ", analysis, verifierOf, ref counter);
                sb.AppendLine($"{indent}}}");
                return;
            }
            case BoundTypeIdentity.BuiltIn:
                return;
            case BoundTypeIdentity.Case:
                if (analysis.UnionOfCase(type) is { } union)
                    Walk(sb, union, value, indent, analysis, verifierOf, ref counter);
                return;
        }

        var verifiers = new List<string>();
        foreach (var argument in type.TypeArguments)
        {
            if (argument.Identity is BoundTypeIdentity.TypeParameter parameter && verifierOf is not null)
            {
                verifiers.Add(verifierOf(parameter));
                continue;
            }
            if (!Carries(argument, analysis, typeParametersCarry, new HashSet<string>(StringComparer.Ordinal)))
            {
                verifiers.Add("null");
                continue;
            }
            var parameterName = $"__value{counter++}";
            var inner = new StringBuilder();
            Walk(inner, argument, parameterName, indent + "    ", analysis, verifierOf, ref counter);
            verifiers.Add($"({Spell(argument)} {parameterName}) =>\n{indent}{{\n{inner}{indent}}}");
        }
        var arguments = verifiers.Count == 0 ? "" : ", " + string.Join(", ", verifiers);
        sb.AppendLine($"{indent}{Spell(type)}.__Verify({value}{arguments});");
    }

    private static string Spell(BoundType type) => CommonEmitter.SpellBoundType(type, BoundTypeNamespace);

    internal static bool DeclarationVerifies(AstNode declaration) =>
        _typeAnalysis is not null
        && EmittingModuleName is { } module
        && OpenInstance(module, declaration) is { } open
        && CarriesChecks(open, typeParametersCarry: true);

    internal const string RecheckedInterface = EmittedTypeNames.IRechecked;

    internal static string RuntimeEntryWalk(string value, string indent) =>
        $"{indent}{EmittedTypeNames.EntryVerify}.Value({value});\n";

    internal static void EmitDeclarationVerify(StringBuilder sb, string module, AstNode declaration, string self, bool ownChecks)
    {
        if (_typeAnalysis is not { } analysis
            || OpenInstance(module, declaration) is not { } open
            || !CarriesChecks(open, typeParametersCarry: true))
            return;

        var typeParameters = open.TypeArguments
            .Select(argument => (BoundTypeIdentity.TypeParameter)argument.Identity)
            .ToList();
        string VerifierOf(BoundTypeIdentity.TypeParameter parameter) => $"__verify{parameter.Name}";
        var verifierParameters = string.Concat(typeParameters.Select(parameter =>
            $", {EmittedFrameworkTypeNames.Action}<{Spell(new BoundType(TypeRef.Simple(parameter.Name), parameter, []))}>? {VerifierOf(parameter)}"));

        var isStruct = declaration is UnionDecl { TypeCases.Count: > 0 };
        sb.AppendLine();
        sb.AppendLine("    /// <summary>Re-runs every check this value holds, at any depth, fail-fast (§3.6).</summary>");
        sb.AppendLine("    [global::System.ComponentModel.EditorBrowsable(global::System.ComponentModel.EditorBrowsableState.Never)]");
        sb.AppendLine($"    internal static void __Verify({self} value{verifierParameters})");
        sb.AppendLine("    {");
        if (!isStruct)
            sb.AppendLine("        if (value is null) return;");
        if (ownChecks)
            sb.AppendLine("        value.__Rechecked();");
        var counter = 0;
        switch (declaration)
        {
            case ShapeDecl or EntityDecl:
            {
                var fields = declaration is ShapeDecl shape ? shape.Fields : ((EntityDecl)declaration).Fields;
                foreach (var field in fields)
                    if (analysis.MemberTypeOf(open, field.Name) is { } fieldType)
                        Walk(sb, fieldType, $"value.{CommonEmitter.EscapeCSharpIdentifier(field.Name)}",
                            "        ", analysis, VerifierOf, ref counter);
                break;
            }
            case UnionDecl union:
                foreach (var @case in CasesOf(open, union, analysis))
                {
                    var walked = new StringBuilder();
                    var held = $"__case{counter++}";
                    foreach (var (member, payloadType) in @case.Payload)
                        Walk(walked, payloadType,
                            member is null ? held : $"{held}.{CommonEmitter.EscapeCSharpIdentifier(member)}",
                            "            ", analysis, VerifierOf, ref counter);
                    if (walked.Length == 0)
                        continue;
                    var caseType = @case.TypeCase
                        ? Spell(@case.Payload[0].Type)
                        : $"Variants.{CommonEmitter.EscapeCSharpIdentifier(@case.Name)}";
                    sb.AppendLine(isStruct
                        ? $"        if (value.TryGet(out {caseType} {held}))"
                        : $"        if (value is {caseType} {held})");
                    sb.AppendLine("        {");
                    sb.Append(walked);
                    sb.AppendLine("        }");
                }
                break;
        }
        sb.AppendLine("    }");
        var runtimeVerifiers = string.Concat(typeParameters.Select(parameter =>
            $", {EmittedTypeNames.EntryVerify}.For<{Spell(new BoundType(TypeRef.Simple(parameter.Name), parameter, []))}>()"));
        sb.AppendLine();
        sb.AppendLine($"    void {RecheckedInterface}.Recheck() => __Verify(this{runtimeVerifiers});");
    }

    internal static string EmitAliasRecheck(TypeAliasDecl alias)
    {
        if (_typeAnalysis is not { } analysis
            || analysis.BindType(TypeRef.Simple(alias.Name)) is not { } type
            || analysis.ResolveBaseType(type) is not { AliasHops: > 0 } resolved
            || !CarriesChecks(type))
            return string.Empty;
        var sb = new StringBuilder();
        sb.AppendLine($"    internal static void __Verify({alias.Name} alias)");
        sb.AppendLine("    {");
        sb.Append(EntryWalk(resolved.AliasPath[1], "alias.Value", "        "));
        if (alias.Checks.Count > 0)
            sb.AppendLine("        _ = __Check(alias.Value);");
        sb.AppendLine("    }");
        sb.AppendLine();
        sb.AppendLine($"    void {RecheckedInterface}.Recheck() => __Verify(this);");
        sb.AppendLine();
        return sb.ToString();
    }
}

public static partial class ExpressionEmitter
{
    internal static IReadOnlyList<(ParamDecl Param, BoundType Type)> EntryCheckedParams(IReadOnlyList<ParamDecl> parameters)
    {
        if (_typeAnalysis is not { } analysis)
            return [];
        var checkedParams = new List<(ParamDecl, BoundType)>();
        foreach (var parameter in parameters)
            if (analysis.BindType(parameter.Type) is { } type && CarriesChecks(type))
                checkedParams.Add((parameter, type));
        return checkedParams;
    }

    internal static string EntryBodyName(string function) => function + "__Body";

    private static string EntryCallTarget(CallExpr call, string target, string? calleeName)
    {
        if (calleeName is null
            || call.Target is not (IdentifierExpr or QualifiedIdentifierExpr)
            || IsVariantConstruction(call.Target)
            || _calleeParams is null
            || !_calleeParams.TryGetValue(calleeName, out var parameters)
            || !target.EndsWith(calleeName, StringComparison.Ordinal)
            || EntryCheckedParams(parameters).Count == 0)
            return target;
        return target[..^calleeName.Length] + EntryBodyName(calleeName);
    }
}
