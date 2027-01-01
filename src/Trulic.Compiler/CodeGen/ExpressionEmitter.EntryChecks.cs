using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Naming;
using Trulic.Compiler.Lowering;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.CodeGen;

internal sealed partial class ExpressionEmitSession
{
    internal ModuleAnalysis? TypeAnalysis => _typeAnalysis;

    internal int? StringAliasHops(Hir.BoundTypeRef type) => _typeAnalysis?.StringAliasHops(type);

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
            case BoundTypeIdentity.BuiltIn { Name: MapEntry.TypeName } when type.TypeArguments.Count == 2:
                Walk(sb, type.TypeArguments[0], $"{value}.Key", indent, analysis, verifierOf, ref counter);
                Walk(sb, type.TypeArguments[1], $"{value}.Value", indent, analysis, verifierOf, ref counter);
                return;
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
        if (_session.IsExternalModule(analysis.DeclarationOf(type)?.Module.Name))
        {
            sb.AppendLine($"{indent}{EmittedTypeNames.EntryVerify}.Value({value});");
            return;
        }
        var arguments = verifiers.Count == 0 ? "" : ", " + string.Join(", ", verifiers);
        sb.AppendLine($"{indent}{Spell(type)}.__Verify({value}{arguments});");
    }

    internal string Spell(BoundType type) => Common.SpellBoundType(type, BoundTypeNamespace);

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
            || OpenInstance(module, declaration) is not { } open)
            return;

        var tree = HasTreeChildren(declaration);
        if (tree)
        {
            sb.AppendLine($"    private static void __ValidateTree({self} value, string parameter)");
            sb.AppendLine("    {");
            EmitDeclarationWalk(sb, self, open, declaration, analysis, false, null, tree, isStruct: false);
            sb.AppendLine("    }");
        }
        if (!CarriesChecks(open, typeParametersCarry: true))
            return;

        var typeParameters = open.TypeArguments
            .Select(argument => (BoundTypeIdentity.TypeParameter)argument.Identity)
            .ToList();
        string VerifierOf(BoundTypeIdentity.TypeParameter parameter) => $"__verify{parameter.Name}";
        var verifierParameters = string.Concat(typeParameters.Select(parameter =>
            $", {EmittedFrameworkTypeNames.Action}<{Spell(BoundType.Made(parameter.Name, parameter, [], new SourceLocation(0, 0)))}>? {VerifierOf(parameter)}"));

        var hasTypeCases = declaration is Hir.BoundUnionDecl { TypeCases.Length: > 0 };
        var isStruct = hasTypeCases && declaration is Hir.BoundUnionDecl { Transitions: null };
        sb.AppendLine();
        sb.AppendLine("    /// <summary>Re-runs every check this value holds, at any depth, fail-fast (§3.6).</summary>");
        sb.AppendLine("    [global::System.ComponentModel.EditorBrowsable(global::System.ComponentModel.EditorBrowsableState.Never)]");
        sb.AppendLine($"    internal static void __Verify({self} value{verifierParameters})");
        sb.AppendLine("    {");
        EmitDeclarationWalk(sb, self, open, declaration, analysis, ownChecks, VerifierOf, tree, isStruct);
        sb.AppendLine("    }");
        var runtimeVerifiers = string.Concat(typeParameters.Select(parameter =>
            $", {EmittedTypeNames.EntryVerify}.For<{Spell(BoundType.Made(parameter.Name, parameter, [], new SourceLocation(0, 0)))}>()"));
        sb.AppendLine();
        sb.AppendLine($"    void {RecheckedInterface}.Recheck() => __Verify(this{runtimeVerifiers});");
    }

    internal bool HasTreeChildren(Hir.BoundDecl declaration)
    {
        if (EmittingModuleName is not { } module || OpenInstance(module, declaration) is not { } open) return false;
        bool Child(Hir.BoundField field) => field.Type.Type is { } type && Hir.StructuralFold.RouteOf(type, open, openDeclaration: true) is not null;
        return declaration switch
        {
            Hir.BoundShapeDecl record => record.Fields.Any(Child),
            Hir.BoundUnionDecl { TypeCases.Length: 0 } union => union.Variants.Any(v => v.Fields.Any(Child)),
            _ => false,
        };
    }

    private void EmitDeclarationWalk(StringBuilder sb, string self, BoundType open, Hir.BoundDecl declaration,
        ModuleAnalysis analysis, bool ownChecks, Func<BoundTypeIdentity.TypeParameter, string>? verifierOf,
        bool tree, bool isStruct)
    {
        var host = verifierOf is null;
        var counter = 0;
        var indent = tree ? "            " : "        ";
        var node = tree ? "__node" : "value";
        if (tree)
        {
            sb.AppendLine($"        {EmittedTypeNames.TrulicTree}.Walk(value, __Visit);");
            sb.AppendLine($"        {EmittedFrameworkTypeNames.IEnumerable}<{self}> __Visit({self} {node})");
            sb.AppendLine("        {");
            sb.AppendLine(host
                ? $"{indent}if ({node} is null) throw new {EmittedFrameworkTypeNames.ArgumentNullException}(parameter);"
                : $"{indent}if ({node} is null) yield break;");
        }
        else if (!isStruct)
            sb.AppendLine("        if (value is null) return;");
        if (ownChecks)
            sb.AppendLine($"{indent}{node}.__Rechecked();");

        void Member(StringBuilder output, BoundType type, string value, string prefix)
        {
            if (tree && Hir.StructuralFold.RouteOf(type, open, openDeclaration: true) is { } child)
            {
                var held = child == Hir.StructuralFold.Route.Direct ? type : type.TypeArguments[0];
                var differs = !ModuleAnalysis.SameType(held, open);
                var cast = differs ? $"({self})(object)" : "";
                // A fixed or swapped type argument can make the child the same closed type as the parent.
                if (differs) output.AppendLine($"{prefix}if (typeof({self}) == typeof({Spell(held)}))\n{prefix}{{");
                var pad = differs ? prefix + "    " : prefix;
                output.AppendLine(child switch
                {
                    Hir.StructuralFold.Route.Direct => $"{pad}yield return {cast}{value};",
                    Hir.StructuralFold.Route.Option => $"{pad}if ({value}.IsSome) yield return {cast}{value}.Value;",
                    _ => $"{pad}foreach (var __child in {value}) yield return {cast}__child;",
                });
                if (!differs) return;
                output.AppendLine($"{prefix}}}");
                var other = new StringBuilder();
                Ordinary(other, type, value, prefix + "    ");
                if (other.Length > 0) output.AppendLine($"{prefix}else\n{prefix}{{").Append(other).AppendLine($"{prefix}}}");
                return;
            }
            Ordinary(output, type, value, prefix);
        }

        void Ordinary(StringBuilder output, BoundType type, string value, string prefix)
        {
            if (host)
            {
                var writer = new IndentedCodeWriter(level: 1, unit: prefix);
                WriteHostCheck(writer, type, value, "parameter");
                output.Append(writer);
            }
            else Walk(output, type, value, prefix, analysis, verifierOf, ref counter);
        }

        switch (declaration)
        {
            case Hir.BoundRecordDecl record:
                foreach (var field in record.Fields)
                    if (analysis.MemberTypeOf(open, field.Name) is { } fieldType)
                        Member(sb, fieldType, $"{node}.{CSharpSpelling.EscapeCSharpIdentifier(field.Name)}", indent);
                break;
            case Hir.BoundUnionDecl when analysis.DeclarationOf(open) is { } union:
                foreach (var @case in CheckCarriers.CasesOf(open, union, analysis))
                {
                    var walked = new StringBuilder();
                    var held = $"__case{counter++}";
                    foreach (var (member, payloadType) in @case.Payload)
                        Member(walked, payloadType,
                            member is null ? held : $"{held}.{CSharpSpelling.EscapeCSharpIdentifier(member)}", indent + "    ");
                    if (walked.Length == 0) continue;
                    var caseType = @case.TypeCase
                        ? Spell(@case.Payload[0].Type)
                        : $"Variants.{CSharpSpelling.EscapeCSharpIdentifier(@case.Name)}";
                    sb.AppendLine(union.TypeCaseCount > 0
                        ? $"{indent}if ({node}.TryGet(out {caseType} {held}))"
                        : $"{indent}if ({node} is {caseType} {held})");
                    sb.AppendLine($"{indent}{{");
                    sb.Append(walked);
                    sb.AppendLine($"{indent}}}");
                }
                break;
        }
        if (tree)
        {
            sb.AppendLine("            yield break;");
            sb.AppendLine("        }");
        }
    }

    internal string EmitAliasRecheck(Hir.BoundTypeAliasDecl alias)
    {
        if (_typeAnalysis is not { } analysis
            || analysis.BindTypeNamed(alias.Name) is not { } type
            || analysis.ResolveBaseType(type) is not { AliasHops: > 0 } resolved
            || !CarriesChecks(type))
            return string.Empty;
        var sb = new StringBuilder();
        sb.AppendLine($"    internal static void __Verify({alias.Name} alias)");
        sb.AppendLine("    {");
        var walk = EntryWalk(resolved.AliasPath[1], "alias.Value", "        ");
        sb.Append(walk);
        if (alias.Checks.Length > 0)
            sb.AppendLine("        _ = __Check(alias.Value);");
        else if (walk.Length == 0)
            sb.AppendLine("        _ = alias.Value;");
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

    internal bool WrapEntry(IEnumerable<BoundType?> parameters, IEnumerable<string> capabilities) =>
        parameters.Any(type => NeedsHostCheck(type) || type is not null && CarriesChecks(type)) || capabilities.Contains("Collation");

    internal bool NeedsHostCheck(BoundType? type) => type?.Identity switch
    {
        null => false,
        // Stop at containers. An alias can hold itself through a list.
        BoundTypeIdentity.Declared when _typeAnalysis?.ResolveBaseType(type) is
            { AliasHops: > 0, Base.Identity: BoundTypeIdentity.BuiltIn, Base.TypeArguments.Count: 0 } alias =>
            NeedsHostCheck(alias.Base),
        BoundTypeIdentity.BuiltIn { Name: "Boolean" or "Integer" or "Decimal" or "Rational"
            or "Bytes" or "Uuid" or "Instant" or "Date" or "Time" or "LocalDateTime"
            or "Duration" or "CalendarDuration" } => false,
        BoundTypeIdentity.BuiltIn { Name: "Option" or "List" or "Set" or "Map" } => type.TypeArguments.Any(NeedsHostCheck),
        _ => true,
    };

    internal List<Hir.BoundField> HostFields(IEnumerable<Hir.BoundField> fields) =>
        fields.Where(f => NeedsHostCheck(f.Type.Type)).ToList();

    internal void WriteHostFields(IndentedCodeWriter writer, IReadOnlyList<Hir.BoundField> fields, string contract = EmittedTypeNames.IHostInput, bool tree = false)
    {
        if (fields.Count == 0) return;
        if (tree)
        {
            writer.WriteLine($"void {contract}.ValidateInput(string parameter) => __ValidateTree(this, parameter);");
            return;
        }
        using (writer.Block($"void {contract}.ValidateInput(string parameter)"))
            foreach (var field in fields)
                WriteHostCheck(writer, field.Type.Type, $"this.{field.Name}", "parameter");
    }

    internal void WriteHostCheck(IndentedCodeWriter writer, BoundType? type, string value, string parameter, bool nullChecked = false)
    {
        if (!NeedsHostCheck(type)) return;
        if (type?.Identity is BoundTypeIdentity.BuiltIn { Name: "String" })
        {
            if (!nullChecked)
                writer.WriteLine($"if ({value} is null) throw new {EmittedFrameworkTypeNames.ArgumentNullException}({parameter});");
            return;
        }
        if (type is not null && _typeAnalysis?.DeclarationOf(type)?.Declaration is Syntax.Views.EnumDeclarationSyntax { Members.Count: > 0 } declared)
        {
            var members = string.Join(" or ", declared.Members.Select(m => $"{Spell(type)}.{m.Name}"));
            writer.WriteLine($"if ({value} is not ({members})) throw new global::System.ArgumentOutOfRangeException({parameter});");
            return;
        }
        writer.WriteLine($"{EmittedTypeNames.HostInput}.Require({value}, {parameter});");
    }

    internal void WriteHostArguments(IndentedCodeWriter writer, IEnumerable<Hir.BoundParameter> parameters, IEnumerable<string> capabilities)
    {
        foreach (var p in parameters)
        {
            var name = CSharpSpelling.EscapeCSharpIdentifier(p.Name);
            WriteHostCheck(writer, p.Type.Type, name, $"nameof({name})");
        }
        WriteHostCapabilities(writer, capabilities);
    }

    internal static void WriteHostCapabilities(IndentedCodeWriter writer, IEnumerable<string> capabilities)
    {
        foreach (var capability in capabilities.Where(c => c == "Collation"))
        {
            var name = CSharpSpelling.CapabilityReference(capability);
            writer.WriteLine($"{EmittedTypeNames.HostInput}.Require({name}, nameof({name}));");
        }
    }

    internal static string EntryBodyName(string function) => function + "__Body";
}
