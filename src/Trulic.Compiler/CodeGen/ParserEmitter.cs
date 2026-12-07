using global::System.Text;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Config;

namespace Trulic.Compiler.CodeGen;

public static class ParserEmitter
{
    private const string UnionTag = "$type";

    private const string InstantTryMethod = "TryDateTimeOffset";

    public sealed class Registry
    {
        private readonly ModuleAnalysis _analysis;
        private readonly IReadOnlyDictionary<string, string> _namespaces;

        private Registry(
            ModuleAnalysis analysis,
            IReadOnlyDictionary<string, string> namespaces)
        {
            _analysis = analysis;
            _namespaces = namespaces;
        }

        public static Registry Build(
            ModuleDecl module,
            IReadOnlyList<ModuleDecl> modules,
            TrulicProjectConfig? config = null) =>
            new(
                ModuleAnalysis.Build(module, modules),
                modules.GroupBy(candidate => candidate.Name, StringComparer.Ordinal)
                    .ToDictionary(
                        group => group.Key,
                        group => EmitNamespaceResolver.Resolve(group.First(), config),
                        StringComparer.Ordinal));

        internal BoundType? Bind(TypeRef type) => _analysis.BindType(type);

        internal ModuleAnalysis Analysis => _analysis;

        internal string Render(BoundType type) => Render(type, substituteTypeParameter: null);

        internal bool IsBuiltIn(TypeRef type, string name) =>
            Bind(type)?.Identity is BoundTypeIdentity.BuiltIn builtIn
            && string.Equals(builtIn.Name, name, StringComparison.Ordinal);

        internal bool TryParser(TypeRef type, out ParserType parser, Func<TypeRef, string>? render = null)
        {
            var bound = Bind(type);
            var declaration = ParserDeclarationOf(bound, _analysis);
            if (bound is null || declaration is null)
            {
                parser = default!;
                return false;
            }

            var host = render?.Invoke(type) ?? Render(bound, substituteTypeParameter: null);
            if (declaration.Declaration is EnumDecl)
                host = EmittedTypeNames.ForEnumBoundary(host);
            parser = new ParserType(declaration.Arity, host);
            return true;
        }

        internal string Render(TypeRef type, Func<string, string?>? substituteTypeParameter = null) =>
            Bind(type) is { } bound
                ? Render(bound, substituteTypeParameter)
                : CommonEmitter.ResolveType(type, context: null, substituteTypeParameter);

        internal string Render(BoundType type, Func<string, string?>? substituteTypeParameter) => CommonEmitter.SpellBoundType(
            type,
            moduleName => _namespaces.TryGetValue(moduleName, out var resolved)
                ? resolved
                : null,
            substituteTypeParameter);
    }

    internal static BoundTypeDeclaration? ParserDeclarationOf(BoundType? type, ModuleAnalysis analysis)
    {
        var declaration = type is null ? null : analysis.DeclarationOf(type);
        return declaration?.Declaration is TypeAliasDecl or ShapeDecl or EntityDecl or UnionDecl or EnumDecl
            ? declaration
            : null;
    }

    internal sealed record ParserType(int Arity, string CSharpType);

    private static void EmitEntryPoints(StringBuilder sb, string resultType, string inputType,
        string delegateParams = "", string delegateArgs = "")
    {
        var parse = delegateArgs.Length == 0
            ? "ParseAt"
            : $"(object? __input, string __path, bool __draft) => ParseAt(__input, __path, __draft{delegateArgs})";
        sb.AppendLine($"    public static {EmittedTypeNames.ParseResult}<{resultType}> Parse({inputType} input{delegateParams}) => ParseAt(input, \"\", false{delegateArgs});");
        sb.AppendLine($"    public static {EmittedTypeNames.ParseResult}<{EmittedTypeNames.Draft}<{resultType}>> ParseDraft({inputType} input{delegateParams}) => {EmittedTypeNames.Draft}.Parse<{resultType}>(input, {parse});");
    }

    public static string? EmitMembers(
        AstNode decl,
        Registry registry,
        IReadOnlyDictionary<string, string>? genericParameterNames = null) => decl switch
    {
        TypeAliasDecl a => EmitAlias(a, registry),
        ShapeDecl s => EmitShapeLike(s.Name, s.TypeParams, s.Fields, s.Checks, registry, genericParameterNames),
        EntityDecl e => EmitShapeLike(e.Name, e.TypeParams, e.Fields, e.Checks, registry, genericParameterNames),
        UnionDecl u => EmitUnion(u, registry),
        EnumDecl en => EmitEnum(en),
        _ => null,
    };

    private static string EmitAlias(TypeAliasDecl decl, Registry registry)
    {
        var name = decl.Name;
        var sb = new StringBuilder();

        EmitEntryPoints(sb, name, "object?");
        sb.AppendLine();
        sb.AppendLine($"    internal static {EmittedTypeNames.ParseResult}<{name}> ParseAt(object? input, string path, bool draft)");
        sb.AppendLine("    {");
        sb.AppendLine($"        {EmittedFrameworkTypeNames.List}<{EmittedTypeNames.ParseError}> errors = new {EmittedFrameworkTypeNames.List}<{EmittedTypeNames.ParseError}>();");
        sb.AppendLine($"        if ({NullExpr("input")}) {{ errors.Add(new {EmittedTypeNames.ParseError}(path, \"MissingRequired\")); return {EmittedTypeNames.ParseResult}.Failure<{name}>(errors); }}");

        EmitScalarCoercion(sb, "        ", "input", "value", decl.BaseType, registry, name,
            onFail: code => $"errors.Add(new {EmittedTypeNames.ParseError}(path, {code})); return {EmittedTypeNames.ParseResult}.Failure<{name}>(errors);");

        for (var index = 0; index < decl.Checks.Count; index++)
        {
            var check = decl.Checks[index];
            var condition = CheckOwnerEmitter.Condition(check, index, [("value", CommonEmitter.ResolveType(decl.BaseType))]);
            var failure = CheckFailureDescriptor.Of(check, name, decl.BaseType, allowInference: true);
            var message = failure.Message is null ? "" : $", {Quote(failure.Message)}";
            sb.AppendLine($"        if (!({condition})) errors.Add(new {EmittedTypeNames.ParseError}(path, {Quote(failure.Code)}{message}));");
        }

        sb.AppendLine($"        return errors.Count == 0 ? {EmittedTypeNames.ParseResult}.Success<{name}>(new {name}(value, __checked: true)) : {EmittedTypeNames.ParseResult}.Failure<{name}>(errors);");
        sb.AppendLine("    }");
        return sb.ToString();
    }

    private static string EmitShapeLike(
        string name,
        IReadOnlyList<string> typeParams,
        IReadOnlyList<FieldDecl> fields,
        IReadOnlyList<CheckClause> checks,
        Registry registry,
        IReadOnlyDictionary<string, string>? genericParameterNames)
    {
        genericParameterNames ??= typeParams.ToDictionary(name => name, name => name, StringComparer.Ordinal);
        string? SubstituteTypeParameter(string source) =>
            GenericParameterEmission.Substitute(genericParameterNames, source);
        string Render(TypeRef type) => registry.Render(type, SubstituteTypeParameter);
        var fieldNames = new HashSet<string>(fields.Select(f => f.Name), StringComparer.Ordinal);
        var fieldTypes = fields.ToDictionary(f => f.Name, f => f.Type, StringComparer.Ordinal);
        var (singleFieldChecks, crossFieldChecks) = ClassifyChecks(checks, fieldNames);
        var checkIndices = checks.Select((check, index) => (check, index)).ToDictionary(pair => pair.check, pair => pair.index);
        var checkParameters = fields.Select(field => (field.Name, Render(field.Type))).ToArray();

        var tpDecl = GenericParameterEmission.TypeParameterList(typeParams, genericParameterNames);
        var resultType = $"{name}{tpDecl}";
        var tpSet = new HashSet<string>(typeParams, StringComparer.Ordinal);

        var delegateParams = string.Concat(typeParams
            .Select(tp => $", {EmittedFrameworkTypeNames.Func}<object?, string, bool, {EmittedTypeNames.ParseResult}<{GenericParameterEmission.Emitted(genericParameterNames, tp)}>> {DelegateName(tp)}"));
        var delegateArgs = string.Concat(typeParams.Select(tp => $", {DelegateName(tp)}"));

        var sb = new StringBuilder();
        EmitEntryPoints(sb, resultType, $"{EmittedFrameworkTypeNames.IReadOnlyDictionary}<string, object?>", delegateParams, delegateArgs);
        sb.AppendLine();
        sb.AppendLine($"    internal static {EmittedTypeNames.ParseResult}<{resultType}> ParseAt(object? input, string path, bool draft{delegateParams})");
        sb.AppendLine("    {");
        sb.AppendLine($"        {EmittedFrameworkTypeNames.List}<{EmittedTypeNames.ParseError}> errors = new {EmittedFrameworkTypeNames.List}<{EmittedTypeNames.ParseError}>();");
        sb.AppendLine($"        {EmittedFrameworkTypeNames.IReadOnlyDictionary}<string, object?> map;");
        sb.AppendLine($"        if ({NullExpr("input")}) map = {EmittedFrameworkTypeNames.ImmutableDictionary}<string, object?>.Empty;");
        sb.AppendLine($"        else if (!{EmittedTypeNames.ParseSupportClass}.AsMap(input, out map)) {{ errors.Add(new {EmittedTypeNames.ParseError}(path, \"InvalidFormat\")); return {EmittedTypeNames.ParseResult}.Failure<{resultType}>(errors); }}");

        var consumedFlags = new HashSet<string>(singleFieldChecks.Keys, StringComparer.Ordinal);
        foreach (var field in fields)
            if (field.Type.TypeArgs.Count == 1 && registry.IsBuiltIn(field.Type, "Option"))
                consumedFlags.Add(field.Name);
        foreach (var check in crossFieldChecks)
            consumedFlags.UnionWith(ReferencedFields(check.Condition, fieldNames));

        foreach (var field in fields)
        {
            EmitFieldBinding(sb, field, registry, tpSet, Render, consumedFlags.Contains(field.Name));
            if (singleFieldChecks.TryGetValue(field.Name, out var fchecks))
                foreach (var check in fchecks)
                {
                    var condition = CheckOwnerEmitter.Condition(check, checkIndices[check], checkParameters);
                    var failure = CheckFailureDescriptor.Of(check, null, fieldTypes[field.Name], allowInference: true);
                    var message = failure.Message is null ? "" : $", {Quote(failure.Message)}";
                    sb.AppendLine($"        if ({OkVar(field.Name)} && !({condition})) errors.Add(new {EmittedTypeNames.ParseError}({CombineExpr("path", field.Name)}, {Quote(failure.Code)}{message}));");
                }
        }

        foreach (var check in crossFieldChecks)
        {
            var refs = ReferencedFields(check.Condition, fieldNames);
            var gate = refs.Count == 0 ? "true" : string.Join(" && ", refs.OrderBy(r => r, StringComparer.Ordinal).Select(OkVar));
            var condition = CheckOwnerEmitter.Condition(check, checkIndices[check], checkParameters);
            var failure = CheckFailureDescriptor.Of(check, null, null, allowInference: false);
            var message = failure.Message is null ? "" : $", {Quote(failure.Message)}";
            sb.AppendLine($"        if (!draft && {gate} && !({condition})) errors.Add(new {EmittedTypeNames.ParseError}(path, {Quote(failure.Code)}{message}));");
        }

        var ctorArgs = string.Join(", ", fields.Select(f => CommonEmitter.EscapeCSharpIdentifier(f.Name)));
        var built = checks.Count == 0
            ? $"new {resultType}({ctorArgs})"
            : $"(draft ? __Unguarded(() => new {resultType}({ctorArgs})) : new {resultType}({ctorArgs}))";
        sb.AppendLine($"        return errors.Count == 0 ? {EmittedTypeNames.ParseResult}.Success<{resultType}>({built}) : {EmittedTypeNames.ParseResult}.Failure<{resultType}>(errors);");
        sb.AppendLine("    }");
        return sb.ToString();
    }

    private static void EmitFieldBinding(
        StringBuilder sb,
        FieldDecl field,
        Registry registry,
        HashSet<string> typeParams,
        Func<TypeRef, string> render,
        bool flagConsumed)
    {
        const string ind = "        ";
        var ctr = new Ctr();
        var local = CommonEmitter.EscapeCSharpIdentifier(field.Name);
        var csType = render(field.Type);
        var rawVar = "__raw_" + field.Name;
        var pathExpr = CombineExpr("path", field.Name);
        var redact = field.Tags.Any(t => string.Equals(t.Name, "PII", StringComparison.Ordinal));
        var isOptional = field.Type.TypeArgs.Count == 1
            && registry.IsBuiltIn(field.Type, "Option");
        flagConsumed |= isOptional;
        var ok = flagConsumed ? OkVar(field.Name) : "_";

        sb.AppendLine($"{ind}// {field.Name}");
        sb.AppendLine($"{ind}{csType} {local} = default!;");
        if (flagConsumed)
            sb.AppendLine($"{ind}bool {ok} = false;");

        if (isOptional)
        {
            sb.AppendLine($"{ind}bool __has_{field.Name} = map.TryGetValue({Quote(field.Name)}, out object? {rawVar}) && !{NullExpr(rawVar)};");
            var innerType = field.Type.TypeArgs[0];
            var innerCs = render(innerType);
            sb.AppendLine($"{ind}if (!__has_{field.Name}) {{ {local} = {EmittedTypeNames.Option}.None<{innerCs}>(); {ok} = true; }}");
            sb.AppendLine($"{ind}else");
            sb.AppendLine($"{ind}{{");
            sb.AppendLine($"{ind}    {innerCs} __opt_{field.Name} = default!;");
            EmitParseValue(sb, ind + "    ", rawVar, pathExpr, innerType, $"__opt_{field.Name}",
                registry, typeParams, render, redact, okFlag: ok, ctr);
            sb.AppendLine($"{ind}    if ({ok}) {local} = {EmittedTypeNames.Option}.Some<{innerCs}>(__opt_{field.Name});");
            sb.AppendLine($"{ind}}}");
            return;
        }

        var presentVar = "__present_" + field.Name;
        sb.AppendLine($"{ind}bool {presentVar} = map.TryGetValue({Quote(field.Name)}, out object? {rawVar});");
        sb.AppendLine($"{ind}bool __has_{field.Name} = {presentVar} && !{NullExpr(rawVar)};");
        sb.AppendLine($"{ind}if (!__has_{field.Name}) {{ if (!draft || {presentVar}) errors.Add(new {EmittedTypeNames.ParseError}({pathExpr}, \"MissingRequired\")); }}");
        sb.AppendLine($"{ind}else");
        sb.AppendLine($"{ind}{{");
        EmitParseValue(sb, ind + "    ", rawVar, pathExpr, field.Type, local,
            registry, typeParams, render, redact, okFlag: ok, ctr);
        sb.AppendLine($"{ind}}}");
    }

    internal static string EmitValueParser(
        TypeRef type, Registry registry, bool redact,
        IReadOnlyList<string>? typeParams = null, Func<string, string?>? substituteTypeParameter = null)
    {
        typeParams ??= [];
        string Render(TypeRef t) => registry.Render(t, substituteTypeParameter);
        var resultType = Render(type);
        var delegateParams = string.Concat(typeParams.Select(tp =>
            $", {EmittedFrameworkTypeNames.Func}<object?, string, bool, {EmittedTypeNames.ParseResult}<{substituteTypeParameter?.Invoke(tp) ?? tp}>> {DelegateName(tp)}"));
        var sb = new StringBuilder();
        sb.AppendLine($"    internal static {EmittedTypeNames.ParseResult}<{resultType}> ParseValue(object? input, string path, bool draft{delegateParams})");
        sb.AppendLine("    {");
        sb.AppendLine($"        {EmittedFrameworkTypeNames.List}<{EmittedTypeNames.ParseError}> errors = new {EmittedFrameworkTypeNames.List}<{EmittedTypeNames.ParseError}>();");
        sb.AppendLine($"        {resultType} value = default!;");
        sb.AppendLine("        bool ok = false;");
        sb.AppendLine($"        if ({NullExpr("input")}){NullElementBranch(type, registry, Render, "value", "ok", "path")}");
        sb.AppendLine("        else");
        sb.AppendLine("        {");
        EmitParseValue(sb, "            ", "input", "path", type, "value", registry,
            new HashSet<string>(typeParams, StringComparer.Ordinal), Render, redact, "ok", new Ctr());
        sb.AppendLine("        }");
        sb.AppendLine($"        return ok && errors.Count == 0 ? {EmittedTypeNames.ParseResult}.Success<{resultType}>(value) : {EmittedTypeNames.ParseResult}.Failure<{resultType}>(errors);");
        sb.AppendLine("    }");
        return sb.ToString();
    }

    private sealed class Ctr
    {
        private int _n;
        public string Next() => "_" + _n++;
    }

    private static void EmitParseValue(
        StringBuilder sb, string ind, string rawExpr, string pathExpr, TypeRef type,
        string assignTo, Registry registry, HashSet<string> typeParams,
        Func<TypeRef, string> render,
        bool redact, string okFlag, Ctr ctr)
    {
        var t = ctr.Next();

        // Type parameter (generic) — defer to the threaded element parser.
        if (typeParams.Contains(type.Name))
        {
            sb.AppendLine($"{ind}{EmittedTypeNames.ParseResult}<{render(type)}> __r{t} = {DelegateName(type.Name)}({rawExpr}, {pathExpr}, draft);");
            EmitMerge(sb, ind, $"__r{t}", assignTo, okFlag, redact, t);
            return;
        }

        if (registry.IsBuiltIn(type, "List") && type.TypeArgs.Count == 1)
        {
            EmitListParse(sb, ind, rawExpr, pathExpr, type.TypeArgs[0], assignTo, registry, typeParams, render, redact, okFlag, ctr);
            return;
        }
        if (registry.IsBuiltIn(type, "Map") && type.TypeArgs.Count == 2)
        {
            EmitMapParse(sb, ind, rawExpr, pathExpr, type.TypeArgs[0], type.TypeArgs[1], assignTo, registry, typeParams, render, redact, okFlag, ctr);
            return;
        }
        if (registry.IsBuiltIn(type, "Option") && type.TypeArgs.Count == 1)
        {
            var innerCs = render(type.TypeArgs[0]);
            sb.AppendLine($"{ind}{innerCs} __inopt{t} = default!;");
            sb.AppendLine($"{ind}bool __inok{t} = false;");
            EmitParseValue(sb, ind, rawExpr, pathExpr, type.TypeArgs[0], $"__inopt{t}", registry, typeParams, render, redact, $"__inok{t}", ctr);
            sb.AppendLine($"{ind}if (__inok{t}) {{ {assignTo} = {EmittedTypeNames.Option}.Some<{innerCs}>(__inopt{t}); {okFlag} = true; }}");
            return;
        }

        if (registry.TryParser(type, out var parser, render))
        {
            if (parser.Arity > 0 && type.TypeArgs.Count > 0)
            {
                if (!TryBuildElementParsers(type, registry, render, out var elemDelegates, typeParams))
                {
                    sb.AppendLine($"#error Trulic: cannot generate a parser for generic field type '{type.Name}' with an unsupported type argument");
                    sb.AppendLine($"{ind}errors.Add(new {EmittedTypeNames.ParseError}({pathExpr}, \"InvalidFormat\"));");
                    return;
                }
                sb.AppendLine($"{ind}{EmittedTypeNames.ParseResult}<{render(type)}> __r{t} = {parser.CSharpType}.ParseAt({rawExpr}, {pathExpr}, draft{elemDelegates});");
                EmitMerge(sb, ind, $"__r{t}", assignTo, okFlag, redact, t);
                return;
            }
            sb.AppendLine($"{ind}{EmittedTypeNames.ParseResult}<{render(type)}> __r{t} = {parser.CSharpType}.ParseAt({rawExpr}, {pathExpr}, draft);");
            EmitMerge(sb, ind, $"__r{t}", assignTo, okFlag, redact, t);
            return;
        }

        // Built-in scalar.
        if (registry.Bind(type)?.Identity is BoundTypeIdentity.BuiltIn
            && TryScalarSupport(type.Name, out var tryMethod, out var scalarCs))
        {
            var failMeta = redact
                ? ""  // PII: never carry the offending value into the error.
                : $", null, {EmittedTypeNames.ParseSupportClass}.MetaActual({rawExpr})";
            if (tryMethod == InstantTryMethod)
            {
                sb.AppendLine($"{ind}if ({EmittedTypeNames.ParseSupportClass}.{tryMethod}({rawExpr}, out {scalarCs} __v{t}, out string __code{t})) {{ {assignTo} = __v{t}; {okFlag} = true; }}");
                sb.AppendLine($"{ind}else errors.Add(new {EmittedTypeNames.ParseError}({pathExpr}, __code{t}{failMeta}));");
                return;
            }
            sb.AppendLine($"{ind}if ({EmittedTypeNames.ParseSupportClass}.{tryMethod}({rawExpr}, out {scalarCs} __v{t})) {{ {assignTo} = __v{t}; {okFlag} = true; }}");
            sb.AppendLine($"{ind}else errors.Add(new {EmittedTypeNames.ParseError}({pathExpr}, \"InvalidFormat\"{failMeta}));");
            return;
        }

        // Opaque / trait-typed: accept a value already of the target CLR type.
        var opaque = render(type);
        sb.AppendLine($"{ind}if ({rawExpr} is {opaque} __cast{t}) {{ {assignTo} = __cast{t}; {okFlag} = true; }}");
        sb.AppendLine($"{ind}else errors.Add(new {EmittedTypeNames.ParseError}({pathExpr}, \"InvalidFormat\"));");
    }

    private static void EmitMerge(StringBuilder sb, string ind, string resultVar, string assignTo, string okFlag, bool redact, string t)
    {
        sb.AppendLine($"{ind}if ({resultVar}.IsSuccess) {{ {assignTo} = {resultVar}.Value; {okFlag} = true; }}");
        var add = redact
            ? $"errors.Add({EmittedTypeNames.ParseSupportClass}.Redact(__e{t}))"
            : $"errors.Add(__e{t})";
        sb.AppendLine($"{ind}else foreach ({EmittedTypeNames.ParseError} __e{t} in {resultVar}.Errors) {add};");
    }

    private static void EmitListParse(
        StringBuilder sb, string ind, string rawExpr, string pathExpr, TypeRef elem,
        string assignTo, Registry registry, HashSet<string> typeParams, Func<TypeRef, string> render,
        bool redact, string okFlag, Ctr ctr)
    {
        var t = ctr.Next();
        var elemCs = render(elem);
        sb.AppendLine($"{ind}if (!{EmittedTypeNames.ParseSupportClass}.AsList({rawExpr}, out {EmittedFrameworkTypeNames.IReadOnlyList}<object?> __list{t})) errors.Add(new {EmittedTypeNames.ParseError}({pathExpr}, \"InvalidFormat\"));");
        sb.AppendLine($"{ind}else");
        sb.AppendLine($"{ind}{{");
        sb.AppendLine($"{ind}    {EmittedFrameworkTypeNames.List}<{elemCs}> __acc{t} = new {EmittedFrameworkTypeNames.List}<{elemCs}>();");
        sb.AppendLine($"{ind}    bool __listOk{t} = true;");
        sb.AppendLine($"{ind}    for (int __i{t} = 0; __i{t} < __list{t}.Count; __i{t}++)");
        sb.AppendLine($"{ind}    {{");
        sb.AppendLine($"{ind}        string __elemPath{t} = {EmittedTypeNames.ParseSupportClass}.Index({pathExpr}, __i{t});");
        sb.AppendLine($"{ind}        {elemCs} __elem{t} = default!;");
        sb.AppendLine($"{ind}        bool __elemOk{t} = false;");
        sb.AppendLine($"{ind}        if ({NullExpr($"__list{t}[__i{t}]")}){NullElementBranch(elem, registry, render, $"__elem{t}", $"__elemOk{t}", "__elemPath" + t)}");
        sb.AppendLine($"{ind}        else");
        sb.AppendLine($"{ind}        {{");
        EmitParseValue(sb, ind + "            ", $"__list{t}[__i{t}]", $"__elemPath{t}", elem, $"__elem{t}", registry, typeParams, render, redact, $"__elemOk{t}", ctr);
        sb.AppendLine($"{ind}        }}");
        sb.AppendLine($"{ind}        if (__elemOk{t}) __acc{t}.Add(__elem{t}); else __listOk{t} = false;");
        sb.AppendLine($"{ind}    }}");
        sb.AppendLine($"{ind}    if (__listOk{t}) {{ {assignTo} = {EmittedTypeNames.TrulicList}.Of<{elemCs}>(__acc{t}.ToArray()); {okFlag} = true; }}");
        sb.AppendLine($"{ind}}}");
    }

    private static bool StructuredKey(TypeRef keyType, Registry registry) =>
        registry.Bind(keyType) is { } bound
        && registry.Analysis.ResolveBaseType(bound)?.Base is { Identity: BoundTypeIdentity.Declared } resolved
        && registry.Analysis.DeclarationOf(resolved)?.Declaration is ShapeDecl or UnionDecl;

    private static void EmitMapParse(
        StringBuilder sb, string ind, string rawExpr, string pathExpr, TypeRef keyType, TypeRef valType,
        string assignTo, Registry registry, HashSet<string> typeParams, Func<TypeRef, string> render,
        bool redact, string okFlag, Ctr ctr)
    {
        var t = ctr.Next();
        var keyCs = render(keyType);
        var valCs = render(valType);
        sb.AppendLine($"{ind}if (!{EmittedTypeNames.ParseSupportClass}.AsMap({rawExpr}, out {EmittedFrameworkTypeNames.IReadOnlyDictionary}<string, object?> __srcMap{t})) errors.Add(new {EmittedTypeNames.ParseError}({pathExpr}, \"InvalidFormat\"));");
        sb.AppendLine($"{ind}else");
        sb.AppendLine($"{ind}{{");
        sb.AppendLine($"{ind}    {EmittedFrameworkTypeNames.List}<{EmittedFrameworkTypeNames.KeyValuePair}<{keyCs}, {valCs}>> __pairs{t} = new {EmittedFrameworkTypeNames.List}<{EmittedFrameworkTypeNames.KeyValuePair}<{keyCs}, {valCs}>>();");
        sb.AppendLine($"{ind}    bool __mapOk{t} = true;");
        sb.AppendLine($"{ind}    foreach (string __k{t} in {EmittedFrameworkTypeNames.LinqEnumerable}.OrderBy<string, string>(__srcMap{t}.Keys, (string __kk{t}) => __kk{t}, {CommonEmitter.OrderingComparer("string")}))");
        sb.AppendLine($"{ind}    {{");
        sb.AppendLine($"{ind}        string __entryPath{t} = {EmittedTypeNames.ParseSupportClass}.Key({pathExpr}, __k{t});");
        sb.AppendLine($"{ind}        {keyCs} __key{t} = default!;");
        sb.AppendLine($"{ind}        bool __keyOk{t} = false;");
        var keyRaw = StructuredKey(keyType, registry)
            ? $"{EmittedTypeNames.ParseSupportClass}.KeyValue(__k{t})"
            : $"(object?)__k{t}";
        EmitParseValue(sb, ind + "        ", keyRaw, $"__entryPath{t}", keyType, $"__key{t}", registry, typeParams, render, redact, $"__keyOk{t}", ctr);
        sb.AppendLine($"{ind}        {valCs} __val{t} = default!;");
        sb.AppendLine($"{ind}        bool __valOk{t} = false;");
        sb.AppendLine($"{ind}        object? __rawVal{t} = __srcMap{t}[__k{t}];");
        sb.AppendLine($"{ind}        if ({NullExpr($"__rawVal{t}")}){NullElementBranch(valType, registry, render, $"__val{t}", $"__valOk{t}", "__entryPath" + t)}");
        sb.AppendLine($"{ind}        else");
        sb.AppendLine($"{ind}        {{");
        EmitParseValue(sb, ind + "            ", $"__rawVal{t}", $"__entryPath{t}", valType, $"__val{t}", registry, typeParams, render, redact, $"__valOk{t}", ctr);
        sb.AppendLine($"{ind}        }}");
        sb.AppendLine($"{ind}        if (__keyOk{t} && __valOk{t}) __pairs{t}.Add(new {EmittedFrameworkTypeNames.KeyValuePair}<{keyCs}, {valCs}>(__key{t}, __val{t})); else __mapOk{t} = false;");
        sb.AppendLine($"{ind}    }}");
        sb.AppendLine($"{ind}    if (__mapOk{t}) {{ {EmittedTypeNames.TrulicMap}<{keyCs}, {valCs}> __mb{t} = {EmittedTypeNames.TrulicMap}.Empty<{keyCs}, {valCs}>(); foreach ({EmittedFrameworkTypeNames.KeyValuePair}<{keyCs}, {valCs}> __p{t} in __pairs{t}) __mb{t} = __mb{t}.Set(__p{t}.Key, __p{t}.Value); {assignTo} = __mb{t}; {okFlag} = true; }}");
        sb.AppendLine($"{ind}}}");
    }

    private static bool TryBuildElementParsers(
        TypeRef type, Registry registry, Func<TypeRef, string> render, out string args,
        HashSet<string>? typeParams = null)
    {
        var sb = new StringBuilder();
        foreach (var arg in type.TypeArgs)
        {
            if (!TryBuildElementParser(arg, registry, render, out var expr, typeParams))
            {
                args = "";
                return false;
            }
            sb.Append(", ").Append(expr);
        }
        args = sb.ToString();
        return true;
    }

    private static bool TryBuildElementParser(
        TypeRef arg, Registry registry, Func<TypeRef, string> render, out string expr,
        HashSet<string>? typeParams)
    {
        if (arg.TypeArgs.Count == 0 && typeParams is not null && typeParams.Contains(arg.Name))
        {
            expr = DelegateName(arg.Name);
            return true;
        }
        var cs = render(arg);
        if (registry.TryParser(arg, out var parser, render))
        {
            if (parser.Arity == 0 || arg.TypeArgs.Count == 0)
            {
                expr = $"{parser.CSharpType}.ParseAt";
                return true;
            }
            if (!TryBuildElementParsers(arg, registry, render, out var nested, typeParams))
            {
                expr = "";
                return false;
            }
            expr = $"(object? __o, string __p, bool __d) => {parser.CSharpType}.ParseAt(__o, __p, __d{nested})";
            return true;
        }
        if (registry.Bind(arg)?.Identity is BoundTypeIdentity.BuiltIn
            && TryScalarSupport(arg.Name, out var tryMethod, out var scalarCs))
        {
            expr = tryMethod == InstantTryMethod
                ? $"(object? __o, string __p, bool __d) => {EmittedTypeNames.ParseSupportClass}.{tryMethod}(__o, out {scalarCs} __sv, out string __sc) "
                    + $"? {EmittedTypeNames.ParseResult}.Success<{cs}>(__sv) : {EmittedTypeNames.ParseResult}.Failure<{cs}>(new {EmittedTypeNames.ParseError}(__p, __sc))"
                : $"(object? __o, string __p, bool __d) => {EmittedTypeNames.ParseSupportClass}.{tryMethod}(__o, out {scalarCs} __sv) "
                    + $"? {EmittedTypeNames.ParseResult}.Success<{cs}>(__sv) : {EmittedTypeNames.ParseResult}.Failure<{cs}>(new {EmittedTypeNames.ParseError}(__p, \"InvalidFormat\"))";
            return true;
        }
        expr = "";
        return false;
    }

    private const string CaseTag = "case";

    private const string CaseValue = "value";

    private static string EmitTypeUnion(UnionDecl decl, Registry registry)
    {
        var name = decl.Name;
        var tpDecl = decl.TypeParams.Count > 0 ? $"<{string.Join(", ", decl.TypeParams)}>" : "";
        var resultType = $"{name}{tpDecl}";
        var tpSet = new HashSet<string>(decl.TypeParams, StringComparer.Ordinal);
        var factoryOwner = FactoryOwner(name, tpDecl);
        var delegateParams = string.Concat(decl.TypeParams
            .Select(tp => $", {EmittedFrameworkTypeNames.Func}<object?, string, bool, {EmittedTypeNames.ParseResult}<{tp}>> {DelegateName(tp)}"));
        var delegateArgs = string.Concat(decl.TypeParams.Select(tp => $", {DelegateName(tp)}"));
        var available = string.Join(", ", decl.TypeCases.Select(UnionCases.NameOf).Concat(decl.Variants.Select(v => v.Name)));
        var unknownTag = $"errors.Add(new {EmittedTypeNames.ParseError}(path, \"UnknownUnionTag\", null, new {EmittedFrameworkTypeNames.Dictionary}<string, string> {{ [\"availableTags\"] = {Quote(available)} }}));";

        var sb = new StringBuilder();
        EmitEntryPoints(sb, resultType, $"{EmittedFrameworkTypeNames.IReadOnlyDictionary}<string, object?>", delegateParams, delegateArgs);
        sb.AppendLine();
        sb.AppendLine($"    internal static {EmittedTypeNames.ParseResult}<{resultType}> ParseAt(object? input, string path, bool draft{delegateParams})");
        sb.AppendLine("    {");
        sb.AppendLine($"        {EmittedFrameworkTypeNames.List}<{EmittedTypeNames.ParseError}> errors = new {EmittedFrameworkTypeNames.List}<{EmittedTypeNames.ParseError}>();");
        sb.AppendLine($"        if (!{EmittedTypeNames.ParseSupportClass}.AsMap(input, out {EmittedFrameworkTypeNames.IReadOnlyDictionary}<string, object?> map)) {{ errors.Add(new {EmittedTypeNames.ParseError}(path, \"InvalidFormat\")); return {EmittedTypeNames.ParseResult}.Failure<{resultType}>(errors); }}");
        sb.AppendLine($"        if (!map.TryGetValue({Quote(CaseTag)}, out object? __tagObj) || {EmittedTypeNames.ParseSupportClass}.Unwrap(__tagObj) is not string __tag)");
        sb.AppendLine($"        {{ {unknownTag} return {EmittedTypeNames.ParseResult}.Failure<{resultType}>(errors); }}");
        sb.AppendLine($"        bool __present = map.TryGetValue({Quote(CaseValue)}, out object? __raw);");
        sb.AppendLine($"        string __vp = {EmittedTypeNames.ParseSupportClass}.Combine(path, {Quote(CaseValue)});");
        sb.AppendLine("        switch (__tag)");
        sb.AppendLine("        {");
        var ctr = new Ctr();
        foreach (var typeCase in decl.TypeCases)
        {
            var caseType = registry.Render(typeCase);
            sb.AppendLine($"            case {Quote(UnionCases.NameOf(typeCase))}:");
            sb.AppendLine("            {");
            sb.AppendLine($"                {caseType} __value = default!;");
            sb.AppendLine(IsOption(typeCase, registry)
                ? $"                if ({NullExpr("__raw")}) {{ __value = {NoneOf(typeCase, registry)}; }}"
                : $"                if ({NullExpr("__raw")}) {{ if (!draft || __present) errors.Add(new {EmittedTypeNames.ParseError}(__vp, \"MissingRequired\")); }}");
            sb.AppendLine("                else");
            sb.AppendLine("                {");
            EmitParseValue(sb, "                    ", "__raw", "__vp", typeCase, "__value",
                registry, tpSet, type => registry.Render(type), redact: false, "_", ctr);
            sb.AppendLine("                }");
            sb.AppendLine($"                return errors.Count == 0 ? {EmittedTypeNames.ParseResult}.Success<{resultType}>(new {resultType}(__value)) : {EmittedTypeNames.ParseResult}.Failure<{resultType}>(errors);");
            sb.AppendLine("            }");
        }
        foreach (var variant in decl.Variants)
        {
            sb.AppendLine($"            case {Quote(variant.Name)}:");
            sb.AppendLine("            {");
            if (variant.Fields.Count == 0)
            {
                sb.AppendLine($"                return {EmittedTypeNames.ParseResult}.Success<{resultType}>({factoryOwner}.{variant.Name});");
                sb.AppendLine("            }");
                continue;
            }
            sb.AppendLine($"                if (!{EmittedTypeNames.ParseSupportClass}.AsMap(__raw, out {EmittedFrameworkTypeNames.IReadOnlyDictionary}<string, object?> fields)) {{ errors.Add(new {EmittedTypeNames.ParseError}(__vp, \"InvalidFormat\")); return {EmittedTypeNames.ParseResult}.Failure<{resultType}>(errors); }}");
            foreach (var f in variant.Fields)
            {
                var fLocal = CommonEmitter.EscapeCSharpIdentifier(f.Name);
                var fPath = $"{EmittedTypeNames.ParseSupportClass}.Combine(__vp, {Quote(f.Name)})";
                var redact = f.Tags.Any(tg => string.Equals(tg.Name, "PII", StringComparison.Ordinal));
                sb.AppendLine($"                {registry.Render(f.Type)} {fLocal} = default!;");
                if (IsOption(f.Type, registry))
                {
                    // Absent or null is None, as an inline union's field reads it.
                    sb.AppendLine($"                fields.TryGetValue({Quote(f.Name)}, out object? __raw_{f.Name});");
                    sb.AppendLine($"                if ({NullExpr($"__raw_{f.Name}")}) {{ {fLocal} = {NoneOf(f.Type, registry)}; }}");
                }
                else
                {
                    sb.AppendLine($"                bool __present_{f.Name} = fields.TryGetValue({Quote(f.Name)}, out object? __raw_{f.Name});");
                    sb.AppendLine($"                if ({NullExpr($"__raw_{f.Name}")}) {{ if (!draft || __present_{f.Name}) errors.Add(new {EmittedTypeNames.ParseError}({fPath}, \"MissingRequired\")); }}");
                }
                sb.AppendLine("                else");
                sb.AppendLine("                {");
                EmitParseValue(sb, "                    ", $"__raw_{f.Name}", fPath, f.Type, fLocal,
                    registry, tpSet, type => registry.Render(type), redact, "_", ctr);
                sb.AppendLine("                }");
            }
            var ctorArgs = string.Join(", ", variant.Fields.Select(f => CommonEmitter.EscapeCSharpIdentifier(f.Name)));
            sb.AppendLine($"                return errors.Count == 0 ? {EmittedTypeNames.ParseResult}.Success<{resultType}>({factoryOwner}.{variant.Name}({ctorArgs})) : {EmittedTypeNames.ParseResult}.Failure<{resultType}>(errors);");
            sb.AppendLine("            }");
        }
        sb.AppendLine("            default:");
        sb.AppendLine($"                {unknownTag}");
        sb.AppendLine($"                return {EmittedTypeNames.ParseResult}.Failure<{resultType}>(errors);");
        sb.AppendLine("        }");
        sb.AppendLine("    }");
        return sb.ToString();
    }

    private static bool IsOption(TypeRef type, Registry registry) =>
        type.TypeArgs.Count == 1 && registry.IsBuiltIn(type, "Option");

    private static string NoneOf(TypeRef option, Registry registry) =>
        $"{EmittedTypeNames.Option}.None<{registry.Render(option.TypeArgs[0])}>()";

    private static string FactoryOwner(string name, string typeParameters) =>
        ExpressionEmitter.QualifiedInEmittingModule(name) + typeParameters;

    private static string EmitUnion(UnionDecl decl, Registry registry)
    {
        if (decl.TypeCases.Count > 0)
            return EmitTypeUnion(decl, registry);
        var name = decl.Name;
        var tpDecl = decl.TypeParams.Count > 0 ? $"<{string.Join(", ", decl.TypeParams)}>" : "";
        var resultType = $"{name}{tpDecl}";
        var tpSet = new HashSet<string>(decl.TypeParams, StringComparer.Ordinal);
        var factoryOwner = FactoryOwner(name, tpDecl);

        var delegateParams = string.Concat(decl.TypeParams
            .Select(tp => $", {EmittedFrameworkTypeNames.Func}<object?, string, bool, {EmittedTypeNames.ParseResult}<{tp}>> {DelegateName(tp)}"));
        var delegateArgs = string.Concat(decl.TypeParams.Select(tp => $", {DelegateName(tp)}"));
        var available = string.Join(", ", decl.Variants.Select(v => v.Name));

        var sb = new StringBuilder();
        EmitEntryPoints(sb, resultType, $"{EmittedFrameworkTypeNames.IReadOnlyDictionary}<string, object?>", delegateParams, delegateArgs);
        sb.AppendLine();
        sb.AppendLine($"    internal static {EmittedTypeNames.ParseResult}<{resultType}> ParseAt(object? input, string path, bool draft{delegateParams})");
        sb.AppendLine("    {");
        sb.AppendLine($"        {EmittedFrameworkTypeNames.List}<{EmittedTypeNames.ParseError}> errors = new {EmittedFrameworkTypeNames.List}<{EmittedTypeNames.ParseError}>();");
        sb.AppendLine($"        if (!{EmittedTypeNames.ParseSupportClass}.AsMap(input, out {EmittedFrameworkTypeNames.IReadOnlyDictionary}<string, object?> map)) {{ errors.Add(new {EmittedTypeNames.ParseError}(path, \"InvalidFormat\")); return {EmittedTypeNames.ParseResult}.Failure<{resultType}>(errors); }}");
        sb.AppendLine($"        if (!map.TryGetValue({Quote(UnionTag)}, out object? __tagObj) || __tagObj is not string __tag)");
        sb.AppendLine($"        {{ errors.Add(new {EmittedTypeNames.ParseError}(path, \"UnknownUnionTag\", null, new {EmittedFrameworkTypeNames.Dictionary}<string, string> {{ [\"availableTags\"] = {Quote(available)} }})); return {EmittedTypeNames.ParseResult}.Failure<{resultType}>(errors); }}");
        sb.AppendLine("        switch (__tag)");
        sb.AppendLine("        {");
        foreach (var variant in decl.Variants)
        {
            sb.AppendLine($"            case {Quote(variant.Name)}:");
            sb.AppendLine("            {");
            if (variant.Fields.Count == 0)
            {
                sb.AppendLine($"                return {EmittedTypeNames.ParseResult}.Success<{resultType}>({factoryOwner}.{variant.Name});");
            }
            else
            {
                sb.AppendLine($"                string __vp = {EmittedTypeNames.ParseSupportClass}.Combine(path, {Quote(variant.Name)});");
                var ctr = new Ctr();
                foreach (var f in variant.Fields)
                {
                    var fLocal = CommonEmitter.EscapeCSharpIdentifier(f.Name);
                    var fCs = registry.Render(f.Type);
                    var fPath = $"{EmittedTypeNames.ParseSupportClass}.Combine(__vp, {Quote(f.Name)})";
                    var redact = f.Tags.Any(tg => string.Equals(tg.Name, "PII", StringComparison.Ordinal));
                    sb.AppendLine($"                {fCs} {fLocal} = default!;");
                    if (IsOption(f.Type, registry))
                    {
                        sb.AppendLine($"                map.TryGetValue({Quote(f.Name)}, out object? __raw_{f.Name});");
                        sb.AppendLine($"                if ({NullExpr($"__raw_{f.Name}")}) {{ {fLocal} = {NoneOf(f.Type, registry)}; }}");
                    }
                    else
                    {
                        sb.AppendLine($"                bool __present_{f.Name} = map.TryGetValue({Quote(f.Name)}, out object? __raw_{f.Name});");
                        sb.AppendLine($"                if ({NullExpr($"__raw_{f.Name}")}) {{ if (!draft || __present_{f.Name}) errors.Add(new {EmittedTypeNames.ParseError}({fPath}, \"MissingRequired\")); }}");
                    }
                    sb.AppendLine("                else");
                    sb.AppendLine("                {");
                    EmitParseValue(sb, "                    ", $"__raw_{f.Name}", fPath, f.Type, fLocal,
                        registry, tpSet, type => registry.Render(type), redact, "_", ctr);
                    sb.AppendLine("                }");
                }
                var ctorArgs = string.Join(", ", variant.Fields.Select(f => CommonEmitter.EscapeCSharpIdentifier(f.Name)));
                sb.AppendLine($"                return errors.Count == 0 ? {EmittedTypeNames.ParseResult}.Success<{resultType}>({factoryOwner}.{variant.Name}({ctorArgs})) : {EmittedTypeNames.ParseResult}.Failure<{resultType}>(errors);");
            }
            sb.AppendLine("            }");
        }
        sb.AppendLine("            default:");
        sb.AppendLine($"                errors.Add(new {EmittedTypeNames.ParseError}(path, \"UnknownUnionTag\", null, new {EmittedFrameworkTypeNames.Dictionary}<string, string> {{ [\"availableTags\"] = {Quote(available)} }}));");
        sb.AppendLine($"                return {EmittedTypeNames.ParseResult}.Failure<{resultType}>(errors);");
        sb.AppendLine("        }");
        sb.AppendLine("    }");
        return sb.ToString();
    }

    private static string EmitEnum(EnumDecl decl)
    {
        var name = EnumEmitter.SelfInBoundary(decl);
        var available = string.Join(", ", decl.Members
            .SelectMany(m => m.Alias is null || string.Equals(m.Alias, m.Name, StringComparison.Ordinal)
                ? new[] { m.Name }
                : new[] { m.Name, m.Alias }));
        var unknown = $"errors.Add(new {EmittedTypeNames.ParseError}(path, \"UnknownEnumValue\", null, new {EmittedFrameworkTypeNames.Dictionary}<string, string> {{ [\"availableValues\"] = {Quote(available)} }})); return {EmittedTypeNames.ParseResult}.Failure<{name}>(errors);";

        var sb = new StringBuilder();
        EmitEntryPoints(sb, name, "object?");
        sb.AppendLine();
        sb.AppendLine($"    internal static {EmittedTypeNames.ParseResult}<{name}> ParseAt(object? input, string path, bool draft)");
        sb.AppendLine("    {");
        sb.AppendLine($"        {EmittedFrameworkTypeNames.List}<{EmittedTypeNames.ParseError}> errors = new {EmittedFrameworkTypeNames.List}<{EmittedTypeNames.ParseError}>();");
        sb.AppendLine($"        if ({NullExpr("input")}) {{ errors.Add(new {EmittedTypeNames.ParseError}(path, \"MissingRequired\")); return {EmittedTypeNames.ParseResult}.Failure<{name}>(errors); }}");
        sb.AppendLine($"        if ({EmittedTypeNames.ParseSupportClass}.TryString(input, out string __text))");
        sb.AppendLine("        {");
        sb.AppendLine("            switch (__text)");
        sb.AppendLine("            {");
        foreach (var member in decl.Members)
        {
            sb.AppendLine($"                case {Quote(member.Name)}:");
            if (member.Alias is not null && !string.Equals(member.Alias, member.Name, StringComparison.Ordinal))
                sb.AppendLine($"                case {Quote(member.Alias)}:");
            sb.AppendLine($"                    return {EmittedTypeNames.ParseResult}.Success<{name}>({name}.{member.Name});");
        }
        sb.AppendLine("                default:");
        sb.AppendLine($"                    {unknown}");
        sb.AppendLine("            }");
        sb.AppendLine("        }");
        sb.AppendLine($"        if ({EmittedTypeNames.ParseSupportClass}.TryLong(input, out long __number))");
        sb.AppendLine("        {");
        sb.AppendLine("            switch (__number)");
        sb.AppendLine("            {");
        foreach (var (member, value) in decl.EffectiveDiscriminants())
        {
            sb.AppendLine($"                case {value.ToString(System.Globalization.CultureInfo.InvariantCulture)}:");
            sb.AppendLine($"                    return {EmittedTypeNames.ParseResult}.Success<{name}>({name}.{member.Name});");
        }
        sb.AppendLine("                default:");
        sb.AppendLine($"                    {unknown}");
        sb.AppendLine("            }");
        sb.AppendLine("        }");
        sb.AppendLine($"        errors.Add(new {EmittedTypeNames.ParseError}(path, \"InvalidFormat\")); return {EmittedTypeNames.ParseResult}.Failure<{name}>(errors);");
        sb.AppendLine("    }");
        return sb.ToString();
    }

    public static string EmitSupportClass(bool includeDateAndTime) =>
        SupportClassBody + JsonOptionsMembers(includeDateAndTime)
        + (includeDateAndTime ? DateTimeOnlySupport : $"#if {DateAndTimeSymbol}{Environment.NewLine}{DateTimeOnlySupport}#endif{Environment.NewLine}")
        + SupportClassTail;

    internal const string DateAndTimeSymbol = "NET6_0_OR_GREATER";

    private static string JsonOptionsMembers(bool includeDateAndTime)
    {
        var civilTime = includeDateAndTime ? " true;"
            : $"\n#if {DateAndTimeSymbol}\n        true;\n#else\n        false;\n#endif";
        return $$"""
            private const bool ReadCivilTime ={{civilTime}}

            internal static {{EmittedFrameworkTypeNames.JsonSerializerOptions}} ExactOptions({{EmittedFrameworkTypeNames.JsonSerializerOptions}} options) =>
                {{EmittedTypeNames.TrulicJson}}.ExactOptions(options);

            internal static {{EmittedFrameworkTypeNames.JsonSerializerOptions}} OptionsFor({{EmittedFrameworkTypeNames.JsonSerializerOptions}} options, {{EmittedFrameworkTypeNames.Type}} type) =>
                {{EmittedTypeNames.TrulicJson}}.OptionsFor(options, type, ReadCivilTime);

            internal static {{EmittedFrameworkTypeNames.JsonSerializerOptions}} ArgumentOptions({{EmittedFrameworkTypeNames.JsonSerializerOptions}} options, {{EmittedFrameworkTypeNames.Type}} type) =>
                {{EmittedTypeNames.TrulicJson}}.ArgumentOptions(options, type, ReadCivilTime);

            internal static {{EmittedTypeNames.TrulicJson}}.CivilTimeOperation BeginJsonOperation() =>
                {{EmittedTypeNames.TrulicJson}}.BeginOperation(ReadCivilTime);

        """;
    }

    private static (Dictionary<string, List<CheckClause>> Single, List<CheckClause> Cross) ClassifyChecks(
        IReadOnlyList<CheckClause> checks, HashSet<string> fieldNames)
    {
        var single = new Dictionary<string, List<CheckClause>>(StringComparer.Ordinal);
        var cross = new List<CheckClause>();
        foreach (var check in checks)
        {
            var refs = ReferencedFields(check.Condition, fieldNames);
            if (refs.Count == 1)
            {
                var f = refs.First();
                if (!single.TryGetValue(f, out var list)) single[f] = list = new List<CheckClause>();
                list.Add(check);
            }
            else
            {
                cross.Add(check);
            }
        }
        return (single, cross);
    }

    private static HashSet<string> ReferencedFields(AstNode node, HashSet<string> fieldNames)
    {
        return CheckOwnerEmitter.References(node, fieldNames);
    }

    private static void EmitScalarCoercion(
        StringBuilder sb, string ind, string rawExpr, string assignTo, TypeRef baseType,
        Registry registry, string resultTypeName, Func<string, string> onFail)
    {
        if (registry.TryParser(baseType, out var parser))
        {
            var callTarget = parser.CSharpType;
            var baseCs = registry.Render(baseType);
            var elemArgs = "";
            if (parser.Arity > 0 && baseType.TypeArgs.Count > 0)
            {
                if (!TryBuildElementParsers(baseType, registry, type => registry.Render(type), out elemArgs))
                {
                    sb.AppendLine($"#error Trulic: cannot generate a parser for generic alias base '{baseType.Name}' with an unsupported type argument");
                    sb.AppendLine($"{ind}{onFail(Quote("InvalidFormat"))}");
                    return;
                }
            }
            sb.AppendLine($"{ind}{EmittedTypeNames.ParseResult}<{baseCs}> __bv = {callTarget}.ParseAt({rawExpr}, path, draft{elemArgs});");
            sb.AppendLine($"{ind}if (!__bv.IsSuccess) {{ foreach ({EmittedTypeNames.ParseError} __e in __bv.Errors) errors.Add(__e); return {EmittedTypeNames.ParseResult}.Failure<{resultTypeName}>(errors); }}");
            sb.AppendLine($"{ind}{baseCs} {assignTo} = __bv.Value;");
            return;
        }
        if (registry.Bind(baseType)?.Identity is BoundTypeIdentity.BuiltIn
            && TryScalarSupport(baseType.Name, out var tryMethod, out var scalarCs))
        {
            if (tryMethod == InstantTryMethod)
            {
                sb.AppendLine($"{ind}if (!{EmittedTypeNames.ParseSupportClass}.{tryMethod}({rawExpr}, out {scalarCs} {assignTo}, out string __code)) {{ {onFail("__code")} }}");
                return;
            }
            sb.AppendLine($"{ind}if (!{EmittedTypeNames.ParseSupportClass}.{tryMethod}({rawExpr}, out {scalarCs} {assignTo})) {{ {onFail(Quote("InvalidFormat"))} }}");
            return;
        }
        if ((registry.IsBuiltIn(baseType, "List") || registry.IsBuiltIn(baseType, "Map"))
            && baseType.TypeArgs.Count > 0)
        {
            var containerCs = registry.Render(baseType);
            sb.AppendLine($"{ind}{containerCs} {assignTo} = default!;");
            sb.AppendLine($"{ind}bool __covok = false;");
            EmitParseValue(sb, ind, rawExpr, "path", baseType, assignTo,
                registry, new HashSet<string>(StringComparer.Ordinal), type => registry.Render(type),
                redact: false, "__covok", new Ctr());
            // EmitParseValue already accumulated the specific element/format errors.
            sb.AppendLine($"{ind}if (!__covok) return {EmittedTypeNames.ParseResult}.Failure<{resultTypeName}>(errors);");
            return;
        }
        var ct = registry.Render(baseType);
        sb.AppendLine($"{ind}if ({rawExpr} is not {ct} {assignTo}) {{ {onFail(Quote("InvalidFormat"))} }}");
    }

    internal static bool HasScalarParser(string trulicType) => TryScalarSupport(trulicType, out _, out _);

    private static bool TryScalarSupport(string trulicType, out string tryMethod, out string csType)
    {
        (tryMethod, csType) = trulicType switch
        {
            "Integer" => ("TryLong", "long"),
            "Decimal" => ("TryDecimal", "decimal"),
            "Rational" => ("TryRational", "global::Trulic.Runtime.Rational"),
            "String" => ("TryString", "string"),
            "Boolean" => ("TryBool", "bool"),
            "Uuid" => ("TryGuid", EmittedFrameworkTypeNames.Guid),
            "Instant" => ("TryDateTimeOffset", EmittedFrameworkTypeNames.DateTimeOffset),
            "LocalDateTime" => ("TryDateTime", EmittedFrameworkTypeNames.DateTime),
            "Date" => ("TryDateOnly", EmittedFrameworkTypeNames.DateOnly),
            "Time" => ("TryTimeOnly", EmittedFrameworkTypeNames.TimeOnly),
            "Duration" => ("TryDuration", EmittedFrameworkTypeNames.TimeSpan),
            "Bytes" => ("TryBytes", EmittedTypeNames.TrulicBytes),
            _ => ("", ""),
        };
        return tryMethod.Length > 0;
    }

    private static string NullElementBranch(
        TypeRef elem,
        Registry registry,
        Func<TypeRef, string> render,
        string assignTo,
        string okFlag,
        string pathVar)
    {
        if (elem.TypeArgs.Count == 1 && registry.IsBuiltIn(elem, "Option"))
        {
            var innerCs = render(elem.TypeArgs[0]);
            return $" {{ {assignTo} = {EmittedTypeNames.Option}.None<{innerCs}>(); {okFlag} = true; }}";
        }
        return $" errors.Add(new {EmittedTypeNames.ParseError}({pathVar}, \"MissingRequired\"));";
    }

    internal static string DelegateName(string typeParam) => "__parse_" + typeParam;

    private static string OkVar(string fieldName) => "__ok_" + fieldName;

    private static string NullExpr(string raw) => $"{EmittedTypeNames.ParseSupportClass}.IsNull({raw})";

    private static string CombineExpr(string pathVar, string segment) =>
        $"{EmittedTypeNames.ParseSupportClass}.Combine({pathVar}, {Quote(segment)})";

    private static string Quote(string s) => "\"" + CommonEmitter.EscapeStringLiteral(s) + "\"";

    private static readonly string SupportClassBody = $$"""
        [{{EmittedFrameworkTypeNames.ExcludeFromCodeCoverageAttribute}}]
        internal static class __TrulicParseSupport
        {
            internal static string Combine(string path, string seg) => global::Trulic.Runtime.TrulicParseSupport.Combine(path, seg);
            internal static string Index(string path, int i) => global::Trulic.Runtime.TrulicParseSupport.Index(path, i);
            internal static string Key(string path, string key) => global::Trulic.Runtime.TrulicParseSupport.Key(path, key);
            internal static {{EmittedTypeNames.ParseError}} Redact({{EmittedTypeNames.ParseError}} e) => global::Trulic.Runtime.TrulicParseSupport.Redact(e);
            internal static {{EmittedFrameworkTypeNames.IReadOnlyDictionary}}<string, string> MetaActual(object? raw) => global::Trulic.Runtime.TrulicParseSupport.MetaActual(raw);
            internal static object? KeyValue(string key) => global::Trulic.Runtime.TrulicParseSupport.KeyValue(key);
            internal static bool IsNull(object? raw) => global::Trulic.Runtime.TrulicParseSupport.IsNull(raw);
            internal static bool AsMap(object? raw, out {{EmittedFrameworkTypeNames.IReadOnlyDictionary}}<string, object?> map) => global::Trulic.Runtime.TrulicParseSupport.AsMap(raw, out map);
            internal static object? Unwrap(object? raw) => global::Trulic.Runtime.TrulicParseSupport.Unwrap(raw);
            internal static bool AsList(object? raw, out {{EmittedFrameworkTypeNames.IReadOnlyList}}<object?> list) => global::Trulic.Runtime.TrulicParseSupport.AsList(raw, out list);
            internal static bool TryString(object? raw, out string value) => global::Trulic.Runtime.TrulicParseSupport.TryString(raw, out value);
            internal static bool TryLong(object? raw, out long value) => global::Trulic.Runtime.TrulicParseSupport.TryLong(raw, out value);
            internal static bool TryRational(object? raw, out global::Trulic.Runtime.Rational value) => global::Trulic.Runtime.TrulicParseSupport.TryRational(raw, out value);
            internal static bool TryDecimal(object? raw, out decimal value) => global::Trulic.Runtime.TrulicParseSupport.TryDecimal(raw, out value);
            internal static bool TryBool(object? raw, out bool value) => global::Trulic.Runtime.TrulicParseSupport.TryBool(raw, out value);
            internal static bool TryDuration(object? raw, out {{EmittedFrameworkTypeNames.TimeSpan}} value) => global::Trulic.Runtime.TrulicParseSupport.TryDuration(raw, out value);
            internal static bool TryGuid(object? raw, out {{EmittedFrameworkTypeNames.Guid}} value) => global::Trulic.Runtime.TrulicParseSupport.TryGuid(raw, out value);
            internal static bool TryDateTimeOffset(object? raw, out {{EmittedFrameworkTypeNames.DateTimeOffset}} value, out string code) => global::Trulic.Runtime.TrulicParseSupport.TryDateTimeOffset(raw, out value, out code);
            internal static bool TryDateTime(object? raw, out {{EmittedFrameworkTypeNames.DateTime}} value) => global::Trulic.Runtime.TrulicParseSupport.TryDateTime(raw, out value);
            internal static bool TryBytes(object? raw, out {{EmittedTypeNames.TrulicBytes}} value) => global::Trulic.Runtime.TrulicParseSupport.TryBytes(raw, out value);

        """;

    private static readonly string DateTimeOnlySupport = $$"""
            internal static bool TryDateOnly(object? raw, out {{EmittedFrameworkTypeNames.DateOnly}} value)
            {
                raw = Unwrap(raw);
                if (raw is {{EmittedFrameworkTypeNames.DateOnly}} d) { value = d; return true; }
                if (raw is {{EmittedFrameworkTypeNames.DateTime}} dt) { value = {{EmittedFrameworkTypeNames.DateOnly}}.FromDateTime(dt); return true; }
                if (raw is {{EmittedFrameworkTypeNames.DateTimeOffset}} dto) { value = {{EmittedFrameworkTypeNames.DateOnly}}.FromDateTime(dto.UtcDateTime); return true; }
                if (raw is string s) return {{EmittedTypeNames.TrulicJson}}.TryCivilTime<{{EmittedFrameworkTypeNames.DateOnly}}>(s, out value);
                value = default; return false;
            }

            internal static bool TryTimeOnly(object? raw, out {{EmittedFrameworkTypeNames.TimeOnly}} value)
            {
                raw = Unwrap(raw);
                if (raw is {{EmittedFrameworkTypeNames.TimeOnly}} t) { value = t; return true; }
                if (raw is {{EmittedFrameworkTypeNames.DateTime}} dt) { value = {{EmittedFrameworkTypeNames.TimeOnly}}.FromDateTime(dt); return true; }
                if (raw is {{EmittedFrameworkTypeNames.DateTimeOffset}} dto) { value = {{EmittedFrameworkTypeNames.TimeOnly}}.FromDateTime(dto.UtcDateTime); return true; }
                if (raw is string s) return {{EmittedTypeNames.TrulicJson}}.TryCivilTime<{{EmittedFrameworkTypeNames.TimeOnly}}>(s, out value);
                value = default; return false;
            }

        """;

    private static readonly string SupportClassTail = "}";
}
