using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;

namespace Trulic.Compiler.CodeGen;

/// <summary>
/// The entry re-check (§3.6, Q1 = B). A host may copy a record with C#'s
/// <c>with</c>, which runs no check, so a value a host hands to a generated
/// entry point may hold a record whose checks fail, at any depth: a field, an
/// item of a list, the payload of a union case. Each entry walks its record
/// arguments before it runs and re-runs every check it reaches, fail-fast.
/// Inside Trulic every value was built by a guarded constructor or re-checked
/// by <c>with</c>, so a call from Trulic does not walk again.
/// <para>
/// The walk of a declared type is the static <c>__Verify</c> it carries: a
/// shape or an entity re-runs its own checks and walks its fields, a union
/// walks the payload of the case it holds. A generic declaration takes one
/// verifier per type parameter, null where the argument holds no checks.
/// </para>
/// </summary>
public static partial class ExpressionEmitter
{
    /// <summary>The type analysis of the module being emitted, or null outside
    /// one.</summary>
    internal static ModuleAnalysis? TypeAnalysis => _typeAnalysis;

    /// <summary><see cref="ModuleAnalysis.StringAliasHops"/> in the module
    /// being emitted, or null when no analysis is in scope.</summary>
    internal static int? StringAliasHops(TypeRef type) => _typeAnalysis?.StringAliasHops(type);

    /// <summary>
    /// Whether a value of <paramref name="type"/> can hold a shape or an
    /// entity with checks. With <paramref name="typeParametersCarry"/>, a type
    /// parameter counts as one that can (a generic declaration's own walk).
    /// </summary>
    internal static bool CarriesChecks(BoundType type, bool typeParametersCarry = false) =>
        _typeAnalysis is { } analysis
        && Carries(type, analysis, typeParametersCarry, new HashSet<string>(StringComparer.Ordinal));

    /// <summary>Whether the declaration <paramref name="declaration"/> of
    /// <paramref name="module"/> carries a <c>__Verify</c>: its checks, or a
    /// field or a case payload that can hold a record with checks.</summary>
    internal static bool DeclarationVerifies(string module, AstNode declaration) =>
        OpenInstance(module, declaration) is { } open && CarriesChecks(open, typeParametersCarry: true);

    /// <summary>The declaration applied to its own type parameters.</summary>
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

    /// <summary>Kinds a host-supplied argument can raise at the public entry.
    /// A Trulic call reaches the body directly, so it owes no row for these.</summary>
    internal static IReadOnlyList<RejectionKind> EntryRejections(FunctionDecl function, ChannelSet channels, ModuleAnalysis analysis)
    {
        if (function.Body is null || channels.IsEmpty)
            return [];
        var types = function.Params.Select(parameter => analysis.BindType(parameter.Type)).OfType<BoundType>().ToList();
        return channels.Kinds.Where(kind => types.Any(type => Carries(type, analysis, typeParametersCarry: false,
            new HashSet<string>(StringComparer.Ordinal), (record, module) =>
                RejectionChannels.AcceptedAt(channels, record, module, analysis).Any(candidate => candidate.SameAs(kind)))))
            .ToList();
    }

    private static bool Carries(BoundType type, ModuleAnalysis analysis, bool typeParametersCarry, HashSet<string> visiting,
        Func<CheckedType, ModuleDecl, bool>? matchesRecord = null)
    {
        switch (type.Identity)
        {
            case BoundTypeIdentity.TypeParameter:
                return typeParametersCarry;
            case BoundTypeIdentity.BuiltIn:
                return type.TypeArguments.Any(argument => Carries(argument, analysis, typeParametersCarry, visiting, matchesRecord));
            case BoundTypeIdentity.Case:
                return analysis.UnionOfCase(type) is { } union && Carries(union, analysis, typeParametersCarry, visiting, matchesRecord);
        }
        if (analysis.ResolveBaseType(type) is not { } resolved)
            return false;
        // An alias joins the cycle guard too: one may name itself through a
        // list or a map (`type Tree: List<Tree>`). A generic declaration
        // whose fields instantiate it ever deeper has no fixed point; the cap
        // stops that walk, which finds nothing new past it.
        var key = Key(type);
        if (visiting.Count > MaxCarriesDepth || !visiting.Add(key))
            return false;
        try
        {
            if (resolved.AliasHops > 0)
                return Carries(resolved.Base, analysis, typeParametersCarry, visiting, matchesRecord);
            if (analysis.DeclarationOf(type) is not { } declaration)
                return false;
            if (CheckedType.OfRecord(declaration.Declaration) is { } record
                && (matchesRecord is null || matchesRecord(record, declaration.Module)))
                return true;
            return declaration.Declaration switch
            {
                ShapeDecl shape => shape.Fields.Any(field => analysis.MemberTypeOf(type, field.Name) is { } fieldType
                        && Carries(fieldType, analysis, typeParametersCarry, visiting, matchesRecord)),
                EntityDecl entity => entity.Fields.Any(field => analysis.MemberTypeOf(type, field.Name) is { } fieldType
                        && Carries(fieldType, analysis, typeParametersCarry, visiting, matchesRecord)),
                UnionDecl union => CasesOf(type, union, analysis).Any(@case => @case.Payload.Any(
                    payload => Carries(payload.Type, analysis, typeParametersCarry, visiting, matchesRecord))),
                _ => false,
            };
        }
        finally
        {
            visiting.Remove(key);
        }
    }

    private const int MaxCarriesDepth = 64;

    /// <summary>The aliases whose walk is open, each with the local function
    /// that walks it, so a value of an alias that names itself is walked by a
    /// call rather than by an ever deeper copy of its walk.</summary>
    [ThreadStatic] private static Dictionary<string, string>? _openAliasWalks;

    /// <summary>Whether the walk of <paramref name="node"/>, the base of the
    /// alias keyed <paramref name="aliasKey"/>, reaches that alias again
    /// through containers and aliases only (a declared type is walked by its
    /// own <c>__Verify</c>).</summary>
    private static bool AliasRecurs(string aliasKey, BoundType node, ModuleAnalysis analysis, HashSet<string> seen)
    {
        switch (node.Identity)
        {
            case BoundTypeIdentity.TypeParameter or BoundTypeIdentity.Case:
                return false;
            case BoundTypeIdentity.BuiltIn:
                return node.TypeArguments.Any(argument => AliasRecurs(aliasKey, argument, analysis, seen));
        }
        if (analysis.ResolveBaseType(node) is not { AliasHops: > 0 } resolved)
            return false;
        var key = Key(node);
        if (string.Equals(key, aliasKey, StringComparison.Ordinal))
            return true;
        return seen.Add(key) && AliasRecurs(aliasKey, resolved.Base, analysis, seen);
    }

    /// <summary>A stable key for one instance of a type, for the cycle guard.</summary>
    private static string Key(BoundType type) => type.Identity switch
    {
        BoundTypeIdentity.Declared declared => $"{declared.ModuleName}.{declared.Name}"
            + (type.TypeArguments.Count == 0 ? "" : $"<{string.Join(",", type.TypeArguments.Select(Key))}>"),
        BoundTypeIdentity.TypeParameter parameter => $"{parameter.DeclarationName}:{parameter.Name}",
        BoundTypeIdentity.BuiltIn builtIn => builtIn.Name
            + (type.TypeArguments.Count == 0 ? "" : $"<{string.Join(",", type.TypeArguments.Select(Key))}>"),
        _ => type.Type.Name,
    };

    /// <summary>One case of a union, with the C# type a value of the case is
    /// held as and the payload a walk reads: a type case's value whole
    /// (<c>Member</c> null), an inline case's fields by name.</summary>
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

    /// <summary>
    /// The statements that walk <paramref name="value"/>, a value of
    /// <paramref name="type"/>, re-running every check of every record it
    /// holds; empty where it holds none. <paramref name="verifierOf"/> names
    /// the delegate a type parameter's values are walked with, inside a
    /// generic declaration's own walk.
    /// </summary>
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

        if (analysis.ResolveBaseType(type) is not { } resolved)
            return;
        if (resolved.AliasHops > 0)
        {
            var aliasKey = Key(type);
            if (_openAliasWalks is { } open && open.TryGetValue(aliasKey, out var openWalk))
            {
                sb.AppendLine($"{indent}{openWalk}({value});");
                return;
            }
            if (!AliasRecurs(aliasKey, resolved.Base, analysis, new HashSet<string>(StringComparer.Ordinal)))
            {
                Walk(sb, resolved.Base, UnwrapAlias(value, resolved.AliasHops), indent, analysis, verifierOf, ref counter);
                return;
            }
            // An alias that names itself: a local function in a block of its
            // own walks one level and calls itself for the next.
            var walker = $"__walk{counter++}";
            var parameter = $"__alias{counter++}";
            var inner = indent + "    ";
            _openAliasWalks ??= new Dictionary<string, string>(StringComparer.Ordinal);
            _openAliasWalks[aliasKey] = walker;
            try
            {
                sb.AppendLine($"{indent}{{");
                sb.AppendLine($"{inner}void {walker}({Spell(type)} {parameter})");
                sb.AppendLine($"{inner}{{");
                Walk(sb, resolved.Base, UnwrapAlias(parameter, resolved.AliasHops), inner + "    ", analysis, verifierOf, ref counter);
                sb.AppendLine($"{inner}}}");
                sb.AppendLine($"{inner}{walker}({value});");
                sb.AppendLine($"{indent}}}");
            }
            finally
            {
                _openAliasWalks.Remove(aliasKey);
                if (_openAliasWalks.Count == 0)
                    _openAliasWalks = null;
            }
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

    /// <summary>Whether <paramref name="declaration"/> emits a
    /// <c>__Verify</c> (<see cref="EmitDeclarationVerify"/>), and so
    /// implements <c>Trulic.Runtime.IRechecked</c>: a generic entry walks a
    /// value of its type parameter through it at run time (Codex P2 on
    /// #1286).</summary>
    internal static bool DeclarationVerifies(AstNode declaration) =>
        _typeAnalysis is not null
        && EmittingModuleName is { } module
        && OpenInstance(module, declaration) is { } open
        && CarriesChecks(open, typeParametersCarry: true);

    /// <summary>The runtime interface a value with checks implements.</summary>
    internal const string RecheckedInterface = EmittedTypeNames.IRechecked;

    /// <summary>The runtime walk of a value whose type an entry knows only
    /// through a type parameter.</summary>
    internal static string RuntimeEntryWalk(string value, string indent) =>
        $"{indent}{EmittedTypeNames.EntryVerify}.Value({value});\n";

    /// <summary>
    /// The <c>__Verify</c> of a shape, an entity or a union whose values can
    /// hold a record with checks; nothing for any other. Emitted into the
    /// type's body, where <paramref name="self"/> spells it.
    /// </summary>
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
        // A generic entry knows a value of its type parameter only at run
        // time: the value walks itself, its own type arguments resolved there.
        var runtimeVerifiers = string.Concat(typeParameters.Select(parameter =>
            $", {EmittedTypeNames.EntryVerify}.For<{Spell(new BoundType(TypeRef.Simple(parameter.Name), parameter, []))}>()"));
        sb.AppendLine();
        sb.AppendLine($"    void {RecheckedInterface}.Recheck() => __Verify(this{runtimeVerifiers});");
    }

    /// <summary>The runtime walk of an alias whose values can hold a record
    /// with checks: <c>Trulic.Runtime.IRechecked</c>, through its value.
    /// Nothing for any other alias.</summary>
    internal static void EmitAliasRecheck(StringBuilder sb, TypeAliasDecl alias)
    {
        if (_typeAnalysis is not { } analysis
            || analysis.BindType(TypeRef.Simple(alias.Name)) is not { } type
            || !CarriesChecks(type))
            return;
        var walk = EntryWalk(type, "this", "        ");
        if (walk.Length == 0)
            return;
        sb.AppendLine($"    void {RecheckedInterface}.Recheck()");
        sb.AppendLine("    {");
        sb.Append(walk);
        sb.AppendLine("    }");
        sb.AppendLine();
    }

    /// <summary>Whether <paramref name="alias"/> implements
    /// <c>Trulic.Runtime.IRechecked</c> (<see cref="EmitAliasRecheck"/>).</summary>
    internal static bool AliasRechecks(TypeAliasDecl alias) =>
        _typeAnalysis is { } analysis
        && analysis.BindType(TypeRef.Simple(alias.Name)) is { } type
        && CarriesChecks(type)
        && EntryWalk(type, "this", "") is { Length: > 0 };
}

public static partial class ExpressionEmitter
{
    /// <summary>The parameters of a function whose values can hold a record
    /// with checks, with their types: the arguments its public entry walks.</summary>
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

    /// <summary>The method that holds the body of a function whose entry
    /// re-checks its arguments; a call from Trulic calls it directly.</summary>
    internal static string EntryBodyName(string function) => function + "__Body";

    /// <summary>
    /// The call target a Trulic call to <paramref name="calleeName"/> uses:
    /// the body method where the callee's entry re-checks its arguments, which
    /// a value built in Trulic has already passed. A target this does not
    /// recognize keeps the public entry, which re-checks and gives the same
    /// result.
    /// </summary>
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
