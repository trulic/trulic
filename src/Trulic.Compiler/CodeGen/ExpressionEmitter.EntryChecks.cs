using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Naming;
using Trulic.Compiler.Lowering;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.CodeGen;

internal sealed partial class ExpressionEmitSession
{
    internal ModuleAnalysis? TypeAnalysis => _typeAnalysis;

    internal int? StringAliasHops(TypeRef type) => _typeAnalysis?.StringAliasHops(type);

    internal bool CarriesChecks(BoundType type, bool typeParametersCarry = false) =>
        _typeAnalysis is { } analysis
        && CheckCarriers.Carries(type, analysis, typeParametersCarry, new HashSet<string>(StringComparer.Ordinal));

    internal bool CarriesAliasChecks(BoundType type) =>
        _typeAnalysis is { } analysis
        && CheckCarriers.Carries(type, analysis, typeParametersCarry: false, new HashSet<string>(StringComparer.Ordinal),
            static (owner, _) => owner.Alias is not null);

    internal bool CarriesRuntimeChecks(BoundType type) =>
        _typeAnalysis is { } analysis
        && CheckCarriers.Carries(type, analysis, typeParametersCarry: true, new HashSet<string>(StringComparer.Ordinal),
            static (_, _) => false);

    internal bool DeclarationVerifies(string module, AstNode declaration) =>
        OpenInstance(module, declaration) is { } open && CarriesChecks(open, typeParametersCarry: true);

    private static BoundType? OpenInstance(string module, AstNode declaration) => declaration switch
    {
        ShapeDecl shape => OpenInstance(module, shape.Name, shape.TypeParams),
        EntityDecl entity => OpenInstance(module, entity.Name, entity.TypeParams),
        UnionDecl union => OpenInstance(module, union.Name, union.TypeParams),
        _ => null,
    };

    private static BoundType? OpenInstance(string module, Hir.BoundDecl declaration) => declaration switch
    {
        Hir.BoundRecordDecl record => OpenInstance(module, record.Name, record.TypeParameters),
        Hir.BoundUnionDecl union => OpenInstance(module, union.Name, union.TypeParameters),
        _ => null,
    };

    private static BoundType OpenInstance(string module, string name, IReadOnlyList<string> typeParameters)
    {
        var arguments = typeParameters
            .Select(parameter => BoundType.Made(
                parameter, new BoundTypeIdentity.TypeParameter(module, name, parameter), [], new SourceLocation(0, 0)))
            .ToList();
        return BoundType.Made(name, new BoundTypeIdentity.Declared(module, name), arguments, new SourceLocation(0, 0));
    }

    internal string EntryWalk(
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

    private void Walk(
        StringBuilder sb,
        BoundType type,
        string value,
        string indent,
        ModuleAnalysis analysis,
        Func<BoundTypeIdentity.TypeParameter, string>? verifierOf,
        ref int counter)
    {
        var typeParametersCarry = verifierOf is not null;
        if (!CheckCarriers.Carries(type, analysis, typeParametersCarry, new HashSet<string>(StringComparer.Ordinal)))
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
            if (!CheckCarriers.Carries(argument, analysis, typeParametersCarry, new HashSet<string>(StringComparer.Ordinal)))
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

    private string Spell(BoundType type) => Common.SpellBoundType(type, BoundTypeNamespace);

    internal bool DeclarationVerifies(Hir.BoundDecl declaration) =>
        _typeAnalysis is not null
        && EmittingModuleName is { } module
        && OpenInstance(module, declaration) is { } open
        && CarriesChecks(open, typeParametersCarry: true);

    internal const string RecheckedInterface = EmittedTypeNames.IRechecked;

    internal static string RuntimeEntryWalk(string value, string indent) =>
        $"{indent}{EmittedTypeNames.EntryVerify}.Value({value});\n";

    internal void EmitDeclarationVerify(StringBuilder sb, string module, Hir.BoundDecl declaration, string self, bool ownChecks)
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
            $", {EmittedFrameworkTypeNames.Action}<{Spell(BoundType.Made(parameter.Name, parameter, [], new SourceLocation(0, 0)))}>? {VerifierOf(parameter)}"));

        var isStruct = declaration is Hir.BoundUnionDecl { TypeCases.Length: > 0 };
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
            case Hir.BoundRecordDecl record:
            {
                foreach (var field in record.Fields)
                    if (analysis.MemberTypeOf(open, field.Name) is { } fieldType)
                        Walk(sb, fieldType, $"value.{CSharpSpelling.EscapeCSharpIdentifier(field.Name)}",
                            "        ", analysis, VerifierOf, ref counter);
                break;
            }
            case Hir.BoundUnionDecl when analysis.DeclarationOf(open) is { } union:
                foreach (var @case in CheckCarriers.CasesOf(open, union, analysis))
                {
                    var walked = new StringBuilder();
                    var held = $"__case{counter++}";
                    foreach (var (member, payloadType) in @case.Payload)
                        Walk(walked, payloadType,
                            member is null ? held : $"{held}.{CSharpSpelling.EscapeCSharpIdentifier(member)}",
                            "            ", analysis, VerifierOf, ref counter);
                    if (walked.Length == 0)
                        continue;
                    var caseType = @case.TypeCase
                        ? Spell(@case.Payload[0].Type)
                        : $"Variants.{CSharpSpelling.EscapeCSharpIdentifier(@case.Name)}";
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
            $", {EmittedTypeNames.EntryVerify}.For<{Spell(BoundType.Made(parameter.Name, parameter, [], new SourceLocation(0, 0)))}>()"));
        sb.AppendLine();
        sb.AppendLine($"    void {RecheckedInterface}.Recheck() => __Verify(this{runtimeVerifiers});");
    }

    internal string EmitAliasRecheck(Hir.BoundTypeAliasDecl alias)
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
        if (alias.Checks.Length > 0)
            sb.AppendLine("        _ = __Check(alias.Value);");
        sb.AppendLine("    }");
        sb.AppendLine();
        sb.AppendLine($"    void {RecheckedInterface}.Recheck() => __Verify(this);");
        sb.AppendLine();
        return sb.ToString();
    }
}

internal sealed partial class ExpressionEmitSession
{
    internal IReadOnlyList<(Hir.BoundParameter Param, BoundType Type)> EntryCheckedParams(
        System.Collections.Immutable.ImmutableArray<Hir.BoundParameter> parameters)
    {
        if (_typeAnalysis is null)
            return [];
        var checkedParams = new List<(Hir.BoundParameter, BoundType)>();
        foreach (var parameter in parameters)
            if (parameter.Type.Type is { } type && CarriesChecks(type))
                checkedParams.Add((parameter, type));
        return checkedParams;
    }

    internal IReadOnlyList<(ParamDecl Param, BoundType Type)> EntryCheckedParams(IReadOnlyList<ParamDecl> parameters)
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
}
