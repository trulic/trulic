using global::System.Text;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Config;

namespace Trulic.Compiler.CodeGen;

/// <summary>
/// Emits accumulating boundary parsers (<c>Parse</c> / <c>ParseDraft</c>) for
/// each constrained alias, shape, entity, and union, conforming to the contract
/// locked in <c>docs/spec/parse-result.schema.json</c> (#269): structural
/// dot-and-indexer paths, the standard error-code vocabulary, deterministic
/// accumulation order, referenced-field-gated cross-field checks, draft-mode
/// semantics, and <c>@PII</c> subtree redaction.
/// <para>
/// The parsers are emitted as <c>static</c> members <em>on the type itself</em>
/// (<c>Customer.Parse(raw)</c>), spliced into the record/struct body by each
/// type emitter via <see cref="EmitMembers"/>, so they sit alongside
/// <c>Validate</c> and surface under the type in IDE completion. Input is
/// framework-agnostic untyped data: <c>IReadOnlyDictionary&lt;string,
/// object?&gt;</c> for a shape/entity/union, <c>object?</c> for a scalar alias,
/// <c>IReadOnlyList&lt;object?&gt;</c> for a list field. A union is encoded
/// internally-tagged (<c>{ "$type": "Variant", …fields }</c>). The coercion
/// routines live in a once-per-module <c>__TrulicParseSupport</c> class.
/// </para>
/// </summary>
public static class ParserEmitter
{
    /// <summary>The discriminator key for internally-tagged unions (collision-proof: not a legal Trulic identifier).</summary>
    private const string UnionTag = "$type";

    /// <summary>
    /// The one coercion that reports two structural codes: a value carrying no
    /// zone is <c>MissingTimeZone</c>, not <c>InvalidFormat</c> (#724). Its
    /// emitted signature therefore carries the code out, and every call site
    /// reads the code from the helper instead of hard-coding it.
    /// </summary>
    private const string InstantTryMethod = "TryDateTimeOffset";

    /// <summary>
    /// Resolves each declared type occurrence through the module analysis that
    /// owns its binding. Parser selection therefore keeps built-ins, type
    /// parameters, and same-named declarations distinct across modules.
    /// </summary>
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

        /// <summary>The analysis of the module the parsers are emitted for.</summary>
        internal ModuleAnalysis Analysis => _analysis;

        /// <summary>A bound type as C#.</summary>
        internal string Render(BoundType type) => Render(type, substituteTypeParameter: null);

        internal bool IsBuiltIn(TypeRef type, string name) =>
            Bind(type)?.Identity is BoundTypeIdentity.BuiltIn builtIn
            && string.Equals(builtIn.Name, name, StringComparison.Ordinal);

        internal bool TryParser(TypeRef type, out ParserType parser)
        {
            var bound = Bind(type);
            var declaration = ParserDeclarationOf(bound, _analysis);
            if (bound is null || declaration is null)
            {
                parser = default!;
                return false;
            }

            // A C# enum holds no members, so its parsers live in the companion
            // class beside it (#353); every other declaration hosts its own.
            var host = Render(bound, substituteTypeParameter: null);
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

    /// <summary>
    /// Emits the <c>Parse</c> / <c>ParseDraft</c> / <c>ParseAt</c> members to
    /// splice into a type's body, or null when the declaration is not parseable.
    /// </summary>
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

    // -------------------------------------------------------------------------
    // Constrained aliases
    // -------------------------------------------------------------------------

    private static string EmitAlias(TypeAliasDecl decl, Registry registry)
    {
        var name = decl.Name;
        var sb = new StringBuilder();

        EmitEntryPoints(sb, name, "object?");
        sb.AppendLine();
        sb.AppendLine($"    internal static {EmittedTypeNames.ParseResult}<{name}> ParseAt(object? input, string path, bool draft)");
        sb.AppendLine("    {");
        sb.AppendLine($"        {EmittedFrameworkTypeNames.List}<{EmittedTypeNames.ParseError}> errors = new {EmittedFrameworkTypeNames.List}<{EmittedTypeNames.ParseError}>();");
        // An alias over an Option reads null as None (null ≡ absent ≡ None,
        // #379), as a field of its base does, so its checks see the None.
        if (!ResolvesToOption(decl.BaseType, registry))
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

    // -------------------------------------------------------------------------
    // Shapes and entities
    // -------------------------------------------------------------------------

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

        // A generic type threads an element parser per type parameter, taken
        // from the enclosing type's own type parameters (no method generics).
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

        // A field's ok-flag is read only by check gating and Option wrapping;
        // declaring it for other fields leaves an assigned-never-read local
        // (CS0219), which breaks adopters building with TreatWarningsAsErrors.
        // Unconsumed flags are emitted as `_` discard assignments instead.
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

        // Cross-field checks: each is deferred only behind the ok-flags of the
        // fields it actually references (not the whole shape), anchored to the
        // shape root, and skipped in draft mode.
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
        // The constructor runs the record's guard (§3.6). A draft may hold a
        // value the checks refuse, so it is built without it. ParseAt is a
        // member of the record, so `__Unguarded` is named bare: the type's own
        // name in an expression would find an inherited method first where
        // the record is named after one (`GetType`).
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
        // The Option re-wrap below reads the flag itself, so an optional field
        // always needs the named flag even if no check consumes it.
        flagConsumed |= isOptional;
        var ok = flagConsumed ? OkVar(field.Name) : "_";

        sb.AppendLine($"{ind}// {field.Name}");
        sb.AppendLine($"{ind}{csType} {local} = default!;");
        if (flagConsumed)
            sb.AppendLine($"{ind}bool {ok} = false;");

        if (isOptional)
        {
            // null ≡ absent ≡ None for an Option field (#379): a present-but-null
            // key binds to None exactly as an omitted key does, so the presence
            // bool is not needed here.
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

        // A required field distinguishes present-but-null from absent (#379):
        // both are non-values (null ≡ absent ≡ MissingRequired), but only a
        // genuinely absent field is deferred in draft mode. An explicit null is
        // an affirmatively-sent invalid value, reported even in draft.
        var presentVar = "__present_" + field.Name;
        sb.AppendLine($"{ind}bool {presentVar} = map.TryGetValue({Quote(field.Name)}, out object? {rawVar});");
        sb.AppendLine($"{ind}bool __has_{field.Name} = {presentVar} && !{NullExpr(rawVar)};");
        sb.AppendLine(IsOptionAlias(field.Type, registry)
            ? $"{ind}if (!__has_{field.Name}){OptionAliasNull(field.Type, registry, local, ok, pathExpr)}"
            : $"{ind}if (!__has_{field.Name}) {{ if (!draft || {presentVar}) errors.Add(new {EmittedTypeNames.ParseError}({pathExpr}, \"MissingRequired\")); }}");
        sb.AppendLine($"{ind}else");
        sb.AppendLine($"{ind}{{");
        EmitParseValue(sb, ind + "    ", rawVar, pathExpr, field.Type, local,
            registry, typeParams, render, redact, okFlag: ok, ctr);
        sb.AppendLine($"{ind}}}");
    }

    /// <summary>
    /// A static <c>ParseValue(object? input, string path, bool draft)</c> that
    /// reads a value of the field type <paramref name="type"/> as the
    /// declaration's own parser reads that field (#1241): the read side of a
    /// field's JSON converter (<see cref="WireFormWriter.FieldConverters"/>).
    /// </summary>
    internal static string EmitValueParser(
        TypeRef type, Registry registry, bool redact,
        IReadOnlyList<string>? typeParams = null, Func<string, string?>? substituteTypeParameter = null)
    {
        typeParams ??= [];
        string Render(TypeRef t) => registry.Render(t, substituteTypeParameter);
        var resultType = Render(type);
        // A value of a type parameter is read by the parser the caller passes
        // for its argument, as a generic declaration's own Parse takes one.
        var delegateParams = string.Concat(typeParams.Select(tp =>
            $", {EmittedFrameworkTypeNames.Func}<object?, string, bool, {EmittedTypeNames.ParseResult}<{substituteTypeParameter?.Invoke(tp) ?? tp}>> {DelegateName(tp)}"));
        var sb = new StringBuilder();
        sb.AppendLine($"    internal static {EmittedTypeNames.ParseResult}<{resultType}> ParseValue(object? input, string path, bool draft{delegateParams})");
        sb.AppendLine("    {");
        sb.AppendLine($"        {EmittedFrameworkTypeNames.List}<{EmittedTypeNames.ParseError}> errors = new {EmittedFrameworkTypeNames.List}<{EmittedTypeNames.ParseError}>();");
        sb.AppendLine($"        {resultType} value = default!;");
        sb.AppendLine("        bool ok = false;");
        // A null is none for an option, as a map's null value is, and
        // missing for anything else.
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

    /// <summary>Generates fresh, collision-free local-variable suffixes.</summary>
    private sealed class Ctr
    {
        private int _n;
        public string Next() => "_" + _n++;
    }

    /// <summary>
    /// Emits code that parses the (known non-null) <paramref name="rawExpr"/>
    /// into <paramref name="assignTo"/>, accumulating into <c>errors</c> and
    /// setting <paramref name="okFlag"/> true on success. When
    /// <paramref name="redact"/> is set (a value under a <c>@PII</c> field), the
    /// offending value never reaches a <see cref="Trulic.Runtime.ParseError"/>'s Message/Meta —
    /// for the whole subtree.
    /// </summary>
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

        // Named parseable type (alias / shape / entity / union), possibly a
        // generic instantiation that threads element parsers for its type args.
        if (registry.TryParser(type, out var parser))
        {
            if (parser.Arity > 0 && type.TypeArgs.Count > 0)
            {
                if (!TryBuildElementParsers(type, registry, render, out var elemDelegates))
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

    /// <summary>Merges a nested ParseResult into the accumulator, redacting under PII.</summary>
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
        // A null element of List<Option<T>> is None — consistent with how an
        // Option<T> field treats null/absent — not a missing element.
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

    /// <summary>Whether a map key of <paramref name="keyType"/> is a shape
    /// or a union, through any alias: a value the key's text holds as
    /// JSON. An error key orders too, but its parser reads only a host
    /// value, so its text stays text.</summary>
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
        // A shape or union key travels as the JSON text of its own form, the
        // text the wire form writes (WireFormWriter); any other key that
        // orders is a scalar, or an alias over one, read from the text itself.
        var keyRaw = StructuredKey(keyType, registry)
            ? $"{EmittedTypeNames.ParseSupportClass}.KeyValue(__k{t})"
            : $"(object?)__k{t}";
        EmitParseValue(sb, ind + "        ", keyRaw, $"__entryPath{t}", keyType, $"__key{t}", registry, typeParams, render, redact, $"__keyOk{t}", ctr);
        sb.AppendLine($"{ind}        {valCs} __val{t} = default!;");
        sb.AppendLine($"{ind}        bool __valOk{t} = false;");
        sb.AppendLine($"{ind}        object? __rawVal{t} = __srcMap{t}[__k{t}];");
        // A null value of Map<K, Option<V>> is None for that key — consistent
        // with how an Option<T> field treats null/absent — not a missing entry.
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

    /// <summary>
    /// Builds the comma-prefixed element-parser delegate arguments for a generic
    /// instantiation field (e.g. <c>Page&lt;Order&gt;</c> → <c>, Order.ParseAt</c>).
    /// Returns false when a type argument is not composable (deep/opaque), so the
    /// caller can emit a build-time diagnostic instead of broken C#.
    /// </summary>
    private static bool TryBuildElementParsers(
        TypeRef type, Registry registry, Func<TypeRef, string> render, out string args)
    {
        var sb = new StringBuilder();
        foreach (var arg in type.TypeArgs)
        {
            if (!TryBuildElementParser(arg, registry, render, out var expr))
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
        TypeRef arg, Registry registry, Func<TypeRef, string> render, out string expr)
    {
        var cs = render(arg);
        if (registry.TryParser(arg, out var parser))
        {
            if (parser.Arity == 0 || arg.TypeArgs.Count == 0)
            {
                expr = $"{parser.CSharpType}.ParseAt";
                return true;
            }
            if (!TryBuildElementParsers(arg, registry, render, out var nested))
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

    // -------------------------------------------------------------------------
    // Unions (internally-tagged)
    // -------------------------------------------------------------------------

    /// <summary>The tag key of a union with type cases (#1241, D7): the
    /// case as its declaration writes it.</summary>
    private const string CaseTag = "case";

    /// <summary>The key of the case's value in a union with type cases.</summary>
    private const string CaseValue = "value";

    /// <summary>
    /// The parser of a union with type cases (#1241, D7, D8): the wire form
    /// is tagged, <c>{ "case": "Card", "value": { … } }</c>, because the
    /// value alone cannot tell the cases of <c>union Mail(Email, String)</c>
    /// apart. A type case's value parses as its type does; an inline case's
    /// value is the map of its payload fields.
    /// </summary>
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
                : IsOptionAlias(typeCase, registry)
                    ? $"                if ({NullExpr("__raw")}){OptionAliasNull(typeCase, registry, "__value", "_", "__vp")}"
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
                    sb.AppendLine(IsOptionAlias(f.Type, registry)
                        ? $"                if ({NullExpr($"__raw_{f.Name}")}){OptionAliasNull(f.Type, registry, fLocal, "_", fPath)}"
                        : $"                if ({NullExpr($"__raw_{f.Name}")}) {{ if (!draft || __present_{f.Name}) errors.Add(new {EmittedTypeNames.ParseError}({fPath}, \"MissingRequired\")); }}");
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

    /// <summary>Whether a value of this type reads absent or null as
    /// <c>None</c> (null ≡ absent ≡ None, #379): an <c>Option</c>.</summary>
    private static bool IsOption(TypeRef type, Registry registry) =>
        type.TypeArgs.Count == 1 && registry.IsBuiltIn(type, "Option");

    /// <summary>The <c>None</c> of an <c>Option</c> type, as C#.</summary>
    private static string NoneOf(TypeRef option, Registry registry) =>
        $"{EmittedTypeNames.Option}.None<{registry.Render(option.TypeArgs[0])}>()";

    /// <summary>Whether <paramref name="type"/>, through its aliases, is an
    /// <c>Option</c>.</summary>
    private static bool ResolvesToOption(TypeRef type, Registry registry) =>
        registry.Bind(type) is { } bound
        && registry.Analysis.ResolveBaseType(bound)?.Base is { Identity: BoundTypeIdentity.BuiltIn { Name: "Option" } };

    /// <summary>Whether <paramref name="type"/> is an alias over an
    /// <c>Option</c>, which reads absent or null as its own parser reads null:
    /// <c>None</c>, then its checks.</summary>
    private static bool IsOptionAlias(TypeRef type, Registry registry) =>
        registry.Bind(type) is { Identity: BoundTypeIdentity.Declared } bound
        && registry.Analysis.DeclarationOf(bound)?.Declaration is TypeAliasDecl
        && ResolvesToOption(type, registry);

    /// <summary>The block that reads an absent or null value of an alias over
    /// an <c>Option</c> through the alias's own parser.</summary>
    private static string OptionAliasNull(TypeRef alias, Registry registry, string assignTo, string okFlag, string pathExpr)
    {
        if (!registry.TryParser(alias, out var parser))
            return $" errors.Add(new {EmittedTypeNames.ParseError}({pathExpr}, \"MissingRequired\"));";
        return $" {{ {EmittedTypeNames.ParseResult}<{registry.Render(alias)}> __none = {parser.CSharpType}.ParseAt(null, {pathExpr}, draft); "
            + $"if (__none.IsSuccess) {{ {assignTo} = __none.Value; {okFlag} = true; }} "
            + $"else foreach ({EmittedTypeNames.ParseError} __noneError in __none.Errors) errors.Add(__noneError); }}";
    }

    /// <summary>
    /// The union as a case's factory is reached from, in an expression: from
    /// <c>global::</c>, since each payload field is read into a local of its
    /// own name, and a field named like its union (<c>union K { Other(K: Integer) }</c>)
    /// would hide the union in <c>K.Other(K)</c>.
    /// </summary>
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
                // Internally-tagged: payload fields are siblings of `$type` in
                // `map`; the variant name is synthesized into the error path.
                sb.AppendLine($"                string __vp = {EmittedTypeNames.ParseSupportClass}.Combine(path, {Quote(variant.Name)});");
                var ctr = new Ctr();
                foreach (var f in variant.Fields)
                {
                    var fLocal = CommonEmitter.EscapeCSharpIdentifier(f.Name);
                    var fCs = registry.Render(f.Type);
                    var fPath = $"{EmittedTypeNames.ParseSupportClass}.Combine(__vp, {Quote(f.Name)})";
                    var redact = f.Tags.Any(tg => string.Equals(tg.Name, "PII", StringComparison.Ordinal));
                    // Variant fields carry no checks and no Option re-wrap, so
                    // their ok-flag is never read — success is `errors.Count == 0`
                    // (draft mode returns defaults). A named flag here would be an
                    // assigned-never-read local (CS0219) in TreatWarningsAsErrors
                    // adopters; discard the assignments instead.
                    sb.AppendLine($"                {fCs} {fLocal} = default!;");
                    if (IsOption(f.Type, registry))
                    {
                        // An absent-or-null optional variant field is None (null ≡
                        // absent ≡ None, #379), not MissingRequired.
                        sb.AppendLine($"                map.TryGetValue({Quote(f.Name)}, out object? __raw_{f.Name});");
                        sb.AppendLine($"                if ({NullExpr($"__raw_{f.Name}")}) {{ {fLocal} = {NoneOf(f.Type, registry)}; }}");
                    }
                    else
                    {
                        // Required variant field: an explicit null is reported even
                        // in draft; a genuinely absent field is deferred (#379).
                        sb.AppendLine($"                bool __present_{f.Name} = map.TryGetValue({Quote(f.Name)}, out object? __raw_{f.Name});");
                        sb.AppendLine(IsOptionAlias(f.Type, registry)
                            ? $"                if ({NullExpr($"__raw_{f.Name}")}){OptionAliasNull(f.Type, registry, fLocal, "_", fPath)}"
                            : $"                if ({NullExpr($"__raw_{f.Name}")}) {{ if (!draft || __present_{f.Name}) errors.Add(new {EmittedTypeNames.ParseError}({fPath}, \"MissingRequired\")); }}");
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

    // -------------------------------------------------------------------------
    // Enums (#353): one scalar token — a member name, a declared alias, or a
    // declared discriminant — spliced into the {Name}Boundary companion.
    // -------------------------------------------------------------------------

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

    // -------------------------------------------------------------------------
    // Support class (once per module)
    // -------------------------------------------------------------------------

    /// <summary>
    /// The once-per-module coercion helper class. <paramref name="includeDateAndTime"/>
    /// splices the DateOnly/TimeOnly helpers only for modules that use
    /// `Date`/`Time` fields — those BCL types do not exist on netstandard2.0,
    /// and every other module's output must stay consumable there (the
    /// bootstrapped compiler is such a host, ADR-0018).
    /// </summary>
    public static string EmitSupportClass(bool includeDateAndTime) =>
        SupportClassBody + ExactOptionsMembers(includeDateAndTime)
        + (includeDateAndTime ? DateTimeOnlySupport : $"#if {DateAndTimeSymbol}{Environment.NewLine}{DateTimeOnlySupport}#endif{Environment.NewLine}")
        + SupportClassTail;

    /// <summary>
    /// The symbol a target that has <c>DateOnly</c> and <c>TimeOnly</c>
    /// defines. A module that names no <c>Date</c> or <c>Time</c> still emits
    /// their readers under it, since a host can give either as the type
    /// argument of a generic declaration (<c>Pair&lt;DateOnly&gt;</c>).
    /// </summary>
    internal const string DateAndTimeSymbol = "NET6_0_OR_GREATER";

    /// <summary>
    /// The options a value is read and written with where the host's
    /// <c>JsonSerializer</c> reads it. <c>ExactOptions</c> reads a number
    /// exactly. <c>OptionsFor</c> also reads a time value by its boundary text
    /// rule (an <c>Instant</c> only with an offset, a <c>Duration</c> in ISO
    /// 8601 or .NET text), but only for a type that is a time value or a
    /// runtime container of time values and plain scalars: an options
    /// converter governs every value of its type in the graph, so a host type
    /// keeps the host's own rule for the times it holds. The options are those
    /// the serializer hands a converter, which it locks on first use, so they
    /// are derived once for each instance and kept, and the serializer's
    /// metadata is built once for each. The derived options are frozen where
    /// the API exists (<c>NET8_0_OR_GREATER</c>); the code uses nothing newer
    /// than System.Text.Json 7 otherwise.
    /// </summary>
    private static string ExactOptionsMembers(bool includeDateAndTime)
    {
        var times = new List<(string Scalar, string Host, string Read, string Refusal, bool DateOrTime)>
        {
            ("Instant", EmittedFrameworkTypeNames.DateTimeOffset, "TryDateTimeOffset(raw, out value, out _)", "not an Instant", false),
            ("LocalDateTime", EmittedFrameworkTypeNames.DateTime, "TryDateTime(raw, out value)", "not a date-time without a zone", false),
            ("Duration", EmittedFrameworkTypeNames.TimeSpan, "TryDuration(raw, out value)", "not a Duration", false),
            ("Date", EmittedFrameworkTypeNames.DateOnly, "TryDateOnly(raw, out value)", "not a Date", true),
            ("Time", EmittedFrameworkTypeNames.TimeOnly, "TryTimeOnly(raw, out value)", "not a Time", true),
        };
        var converters = new StringBuilder();
        foreach (var (scalar, host, read, refusal, dateOrTime) in times)
        {
            if (dateOrTime && !includeDateAndTime && scalar == "Date")
                converters.AppendLine($"#if {DateAndTimeSymbol}");
            converters.AppendLine($"        new __TimeText<{host}>(static (object? raw, out {host} value) => {read},");
            converters.AppendLine($"            static ({host} value) => {WireFormWriter.ScalarText(scalar, "value")}, {Quote(refusal)}),");
            if (dateOrTime && !includeDateAndTime && scalar == "Time")
                converters.AppendLine("#endif");
        }
        return $$"""
                private static readonly global::System.Text.Json.Serialization.JsonConverter[] __exactConverters =
                {
                    new __UnsupportedNumberFactory(),
                    new __ExactBigInteger(),
                    new __ExactRational(),
                    new __ExactDecimal(),
                };

                private static readonly global::System.Text.Json.Serialization.JsonConverter[] __timeConverters = __Join(__exactConverters, new global::System.Text.Json.Serialization.JsonConverter[]
                {
            {{converters.ToString().TrimEnd()}}
                });

                private static readonly global::System.Runtime.CompilerServices.ConditionalWeakTable<global::System.Text.Json.JsonSerializerOptions, global::System.Text.Json.JsonSerializerOptions> __exactCache =
                    new global::System.Runtime.CompilerServices.ConditionalWeakTable<global::System.Text.Json.JsonSerializerOptions, global::System.Text.Json.JsonSerializerOptions>();

                private static readonly global::System.Runtime.CompilerServices.ConditionalWeakTable<global::System.Text.Json.JsonSerializerOptions, global::System.Text.Json.JsonSerializerOptions> __timeCache =
                    new global::System.Runtime.CompilerServices.ConditionalWeakTable<global::System.Text.Json.JsonSerializerOptions, global::System.Text.Json.JsonSerializerOptions>();

                internal static global::System.Text.Json.JsonSerializerOptions ExactOptions(global::System.Text.Json.JsonSerializerOptions options) =>
                    __Owns(options, __exactConverters) ? options
                    : __exactCache.GetValue(options, static (global::System.Text.Json.JsonSerializerOptions source) => __Derive(source, __exactConverters));

                internal static global::System.Text.Json.JsonSerializerOptions OptionsFor(global::System.Text.Json.JsonSerializerOptions options, global::System.Type type) =>
                    !IsTimeValue(type) ? ExactOptions(options)
                    : __Owns(options, __timeConverters) ? options
                    : __timeCache.GetValue(options, static (global::System.Text.Json.JsonSerializerOptions source) => __Derive(source, __timeConverters));

                internal static bool IsTimeValue(global::System.Type type)
                {
                    global::System.Type? inner = global::System.Nullable.GetUnderlyingType(type);
                    if (inner != null) type = inner;
                    if (type == typeof({{EmittedFrameworkTypeNames.DateTimeOffset}}) || type == typeof({{EmittedFrameworkTypeNames.DateTime}}) || type == typeof({{EmittedFrameworkTypeNames.TimeSpan}})
                        || type.FullName is "{{EmittedFrameworkTypeNames.DateOnly.Substring("global::".Length)}}" or "{{EmittedFrameworkTypeNames.TimeOnly.Substring("global::".Length)}}") return true;
                    if (!type.IsGenericType || type.Namespace != "Trulic.Runtime"
                        || type.GetGenericTypeDefinition().Name is not ("Option`1" or "TrulicList`1" or "TrulicMap`2")) return false;
                    bool holds = false;
                    foreach (global::System.Type argument in type.GetGenericArguments())
                    {
                        if (IsTimeValue(argument)) holds = true;
                        else if (!__IsPlainScalar(argument)) return false;
                    }
                    return holds;
                }

                private static bool __IsPlainScalar(global::System.Type type) =>
                    type.IsPrimitive || type == typeof(string) || type == typeof(decimal) || type == typeof({{EmittedFrameworkTypeNames.Guid}})
                    || type == typeof({{EmittedFrameworkTypeNames.BigInteger}}) || type == typeof(global::Trulic.Runtime.Rational) || type == typeof({{EmittedTypeNames.TrulicBytes}});

                private static bool __Owns(global::System.Text.Json.JsonSerializerOptions options, global::System.Text.Json.Serialization.JsonConverter[] wanted)
                {
                    if (options.Converters.Count < wanted.Length) return false;
                    for (int i = 0; i < wanted.Length; i++)
                        if (!global::System.Object.ReferenceEquals(options.Converters[i], wanted[i])) return false;
                    return options.Converters.Count == wanted.Length || !__IsOwn(options.Converters[wanted.Length]);
                }

                private static bool __IsOwn(global::System.Text.Json.Serialization.JsonConverter converter)
                {
                    foreach (global::System.Text.Json.Serialization.JsonConverter own in __timeConverters)
                        if (global::System.Object.ReferenceEquals(own, converter)) return true;
                    return false;
                }

                private static global::System.Text.Json.JsonSerializerOptions __Derive(global::System.Text.Json.JsonSerializerOptions source, global::System.Text.Json.Serialization.JsonConverter[] wanted)
                {
                    global::System.Text.Json.JsonSerializerOptions derived = new global::System.Text.Json.JsonSerializerOptions(source);
                    for (int i = derived.Converters.Count - 1; i >= 0; i--)
                        if (__IsOwn(derived.Converters[i])) derived.Converters.RemoveAt(i);
                    for (int i = wanted.Length - 1; i >= 0; i--) derived.Converters.Insert(0, wanted[i]);
            #if NET8_0_OR_GREATER
                    if (derived.TypeInfoResolver != null) derived.MakeReadOnly();
            #endif
                    return derived;
                }

                private static global::System.Text.Json.Serialization.JsonConverter[] __Join(global::System.Text.Json.Serialization.JsonConverter[] first, global::System.Text.Json.Serialization.JsonConverter[] second)
                {
                    global::System.Text.Json.Serialization.JsonConverter[] joined = new global::System.Text.Json.Serialization.JsonConverter[first.Length + second.Length];
                    first.CopyTo(joined, 0);
                    second.CopyTo(joined, first.Length);
                    return joined;
                }

                private delegate bool __TryText<T>(object? raw, out T value);

                private sealed class __TimeText<T> : global::System.Text.Json.Serialization.JsonConverter<T> where T : struct
                {
                    private readonly __TryText<T> _read;
                    private readonly {{EmittedFrameworkTypeNames.Func}}<T, string> _text;
                    private readonly string _refusal;
                    internal __TimeText(__TryText<T> read, {{EmittedFrameworkTypeNames.Func}}<T, string> text, string refusal)
                    {
                        _read = read;
                        _text = text;
                        _refusal = refusal;
                    }
                    private T ParseValue(object? raw)
                    {
                        if (_read(raw, out T value)) return value;
                        throw new global::System.Text.Json.JsonException(_refusal);
                    }
                    public override T Read(ref global::System.Text.Json.Utf8JsonReader reader, global::System.Type type, global::System.Text.Json.JsonSerializerOptions options)
                    {
                        using global::System.Text.Json.JsonDocument document = global::System.Text.Json.JsonDocument.ParseValue(ref reader);
                        return ParseValue(document.RootElement);
                    }
                    public override void Write(global::System.Text.Json.Utf8JsonWriter writer, T value, global::System.Text.Json.JsonSerializerOptions options) => writer.WriteStringValue(_text(value));
                    public override T ReadAsPropertyName(ref global::System.Text.Json.Utf8JsonReader reader, global::System.Type type, global::System.Text.Json.JsonSerializerOptions options) => ParseValue(reader.GetString());
                    public override void WriteAsPropertyName(global::System.Text.Json.Utf8JsonWriter writer, T value, global::System.Text.Json.JsonSerializerOptions options) => writer.WritePropertyName(_text(value));
                }

            """;
    }

    // -------------------------------------------------------------------------
    // Helpers
    // -------------------------------------------------------------------------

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

    /// <summary>
    /// The shape/entity fields a check condition reads — the binder's
    /// referenced-names walk restricted to EVALUATED positions
    /// (<see cref="FreeIdentifiers.CollectEvaluatedHeads"/>), narrowed to
    /// declared field names.
    /// <para>
    /// This placement decision must never UNDER-report. A field a check reads
    /// but this set omits lets <see cref="ClassifyChecks"/> call the check
    /// single-field and emit it inline after some EARLIER field, ahead of the
    /// omitted field's local — <c>CS0841: cannot use local variable before it
    /// is declared</c> on a program analysis accepted. That is
    /// exactly what the hand-rolled walk this replaced did: it enumerated
    /// expression node kinds by hand and had no case for <c>ExprStatement</c>,
    /// which is what a <c>match</c> arm body parses to, so
    /// <c>check (match S { Draft =&gt; true, _ =&gt; N &gt; 0 })</c> reported
    /// only the subject <c>S</c> and lost <c>N</c> (#621).
    /// </para>
    /// <para>
    /// Riding the shared traversal makes completeness structural rather than
    /// enumerated: a node kind added to it is covered here with no edit, so
    /// the next statement-shaped construct in a check clause (a <c>table</c>,
    /// a nested block) cannot reintroduce the defect.
    /// </para>
    /// <para>
    /// EVALUATED, not merely mentioned. Replacing a hand-rolled walk with the
    /// shared one widens in both directions, and the pattern edges are the
    /// other one: the walk this replaced visited a match's subject, guards and
    /// arm bodies but never <c>arm.Pattern</c>, so riding
    /// <see cref="Analysis.AstWalk.Children"/> would newly count a payload binder
    /// (<c>Active(Level) =&gt; true</c>) as a read of a field named
    /// <c>Level</c>. That is over-approximation on the SAFE side for
    /// placement — a surplus name can only defer a check past every field it
    /// names, never move it ahead of a local it reads — but it is wrong about
    /// the emitted error's path and draft gating, and today it is invisible
    /// only because <c>MatchBindingShadowRenamer</c> happens to have renamed
    /// exactly the colliding binders before this runs. Depending on another
    /// pass's incidental output is not an invariant anyone stated or gated,
    /// so this asks the evaluated walk and owns the answer outright.
    /// </para>
    /// <para>
    /// The remaining over-approximation is deliberate and safe: the walk still
    /// ignores binder SHADOWING, so a lambda parameter re-using a field's name
    /// counts as a read. That can only defer a check further, never advance it.
    /// </para>
    /// </summary>
    private static HashSet<string> ReferencedFields(AstNode node, HashSet<string> fieldNames)
    {
        return CheckOwnerEmitter.References(node, fieldNames);
    }

    /// <summary>
    /// Coerces an alias's boundary input to its base type. <paramref name="onFail"/>
    /// takes the C# expression for the failure code, because a coercion chooses
    /// its own code (#724) rather than always reporting <c>InvalidFormat</c>.
    /// </summary>
    private static void EmitScalarCoercion(
        StringBuilder sb, string ind, string rawExpr, string assignTo, TypeRef baseType,
        Registry registry, string resultTypeName, Func<string, string> onFail)
    {
        if (registry.TryParser(baseType, out var parser))
        {
            // A generic alias base (e.g. `type X: Page<Order>`) threads an element
            // parser per type argument, exactly like a generic field; a
            // non-composable instantiation is rejected up front by
            // BoundaryParserTypeAnalyzer (TRULIC2052), with this #error as a backstop.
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
        // An Option base (`type MaybeAt: Option<Instant>`): null is None, and
        // any other value is the inner type's, as an Option field reads it.
        if (registry.IsBuiltIn(baseType, "Option") && baseType.TypeArgs.Count == 1)
        {
            sb.AppendLine($"{ind}{registry.Render(baseType)} {assignTo} = {NoneOf(baseType, registry)};");
            sb.AppendLine($"{ind}bool __covok = {NullExpr(rawExpr)};");
            sb.AppendLine($"{ind}if (!__covok)");
            sb.AppendLine($"{ind}{{");
            EmitParseValue(sb, ind + "    ", rawExpr, "path", baseType, assignTo,
                registry, new HashSet<string>(StringComparer.Ordinal), type => registry.Render(type),
                redact: false, "__covok", new Ctr());
            sb.AppendLine($"{ind}}}");
            sb.AppendLine($"{ind}if (!__covok) return {EmittedTypeNames.ParseResult}.Failure<{resultTypeName}>(errors);");
            return;
        }
        // Container base type (e.g. `type NonEmptyItems: List<Item>`): coerce the
        // untyped boundary input (IReadOnlyList / IReadOnlyDictionary) structurally
        // — parsing each element — so the alias accepts the same shape as a field
        // of that type and its own checks (e.g. value.Length > 0) can run.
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

    /// <summary>Whether the built-in <paramref name="trulicType"/> has a scalar
    /// parser, so it composes as a generic type argument's element parser.</summary>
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

    /// <summary>
    /// The body for a null collection element/value. An <c>Option&lt;T&gt;</c>
    /// element binds to <c>None</c> (null is the untyped encoding of absence,
    /// matching how an <c>Option&lt;T&gt;</c> field treats null); anything else
    /// is a <c>MissingRequired</c> at the element/entry path.
    /// </summary>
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
        if (IsOptionAlias(elem, registry))
            return OptionAliasNull(elem, registry, assignTo, okFlag, pathVar);
        return $" errors.Add(new {EmittedTypeNames.ParseError}({pathVar}, \"MissingRequired\"));";
    }

    internal static string DelegateName(string typeParam) => "__parse_" + typeParam;

    private static string OkVar(string fieldName) => "__ok_" + fieldName;

    private static string NullExpr(string raw) => $"{EmittedTypeNames.ParseSupportClass}.IsNull({raw})";

    private static string CombineExpr(string pathVar, string segment) =>
        $"{EmittedTypeNames.ParseSupportClass}.Combine({pathVar}, {Quote(segment)})";

    private static string Quote(string s) => "\"" + CommonEmitter.EscapeStringLiteral(s) + "\"";

    // The instant format arrays are RENDERED from `HostInstantFormats`, not
    // written out here: the compile-time `LocalDateTime`-literal rule matches the
    // same table, so a text the boundary refuses cannot compile as a literal.
    private static readonly string SupportClassBody = $$"""
        [{{EmittedFrameworkTypeNames.ExcludeFromCodeCoverageAttribute}}]
        internal static class __TrulicParseSupport
        {
            internal static string Combine(string path, string seg) => path.Length == 0 ? seg : path + "." + seg;
            internal static string Index(string path, int i) => path + "[" + i.ToString({{EmittedFrameworkTypeNames.InvariantCulture}}) + "]";
            internal static string Key(string path, string key) => path + "[\"" + key.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"]";

            internal static {{EmittedTypeNames.ParseError}} Redact({{EmittedTypeNames.ParseError}} e) => new {{EmittedTypeNames.ParseError}}(e.Path, e.Code);

            internal static {{EmittedFrameworkTypeNames.IReadOnlyDictionary}}<string, string> MetaActual(object? raw) =>
                new {{EmittedFrameworkTypeNames.Dictionary}}<string, string>
                {
                    // Convert.ToString returns "" (not null) for a null input, so guard it explicitly.
                    ["actual"] = raw is null ? "null" : ({{EmittedFrameworkTypeNames.Convert}}.ToString(raw, {{EmittedFrameworkTypeNames.InvariantCulture}}) ?? "null"),
                };

            // A map key that is a shape or a union is the JSON text of its
            // value; a text that is no JSON stays a string, which its parser
            // refuses as InvalidFormat.
            internal static object? KeyValue(string key) =>
                Unwrap({{EmittedTypeNames.Draft}}.ReadKey(key, static (string text) =>
                {
                    try
                    {
                        using ({{EmittedFrameworkTypeNames.JsonDocument}} document = {{EmittedFrameworkTypeNames.JsonDocument}}.Parse(text))
                            return document.RootElement.Clone();
                    }
                    catch ({{EmittedFrameworkTypeNames.JsonException}})
                    {
                        return text;
                    }
                }));

            private static {{EmittedFrameworkTypeNames.JsonElement}} ReadJson(object raw) =>
                {{EmittedTypeNames.Draft}}.Retain<{{EmittedFrameworkTypeNames.JsonElement}}>(({{EmittedFrameworkTypeNames.JsonElement}})raw,
                    static ({{EmittedFrameworkTypeNames.JsonElement}} value) => value.ValueKind == {{EmittedFrameworkTypeNames.JsonValueKind}}.Undefined ? value : value.Clone());

            internal static bool IsNull(object? raw) => raw is null || (raw is {{EmittedFrameworkTypeNames.JsonElement}}
                && ReadJson(raw).ValueKind is {{EmittedFrameworkTypeNames.JsonValueKind}}.Null or {{EmittedFrameworkTypeNames.JsonValueKind}}.Undefined);

            internal static bool AsMap(object? raw, out {{EmittedFrameworkTypeNames.IReadOnlyDictionary}}<string, object?> map)
            {
                if (raw is {{EmittedFrameworkTypeNames.IReadOnlyDictionary}}<string, object?> ro) { map = ro; return true; }
                if (raw is {{EmittedFrameworkTypeNames.IDictionary}}<string, object?> d)
                {
                    {{EmittedFrameworkTypeNames.Dictionary}}<string, object?> copy = new {{EmittedFrameworkTypeNames.Dictionary}}<string, object?>();
                    foreach ({{EmittedFrameworkTypeNames.KeyValuePair}}<string, object?> kv in d) copy[kv.Key] = kv.Value;
                    map = copy; return true;
                }
                // Value-type dictionaries (e.g. Dictionary<string, int>, Hashtable,
                // form collections) satisfy neither generic interface above because
                // IReadOnlyDictionary<,> is covariant only over reference types.
                if (raw is {{EmittedFrameworkTypeNames.NonGenericIDictionary}} ng)
                {
                    {{EmittedFrameworkTypeNames.Dictionary}}<string, object?> copy = new {{EmittedFrameworkTypeNames.Dictionary}}<string, object?>();
                    foreach ({{EmittedFrameworkTypeNames.DictionaryEntry}} kv in ng)
                        if (kv.Key is string sk) copy[sk] = kv.Value;
                    map = copy; return true;
                }
                // global::System.Text.Json object: project its properties into a boxed map.
                if (raw is {{EmittedFrameworkTypeNames.JsonElement}} && ReadJson(raw) is { ValueKind: {{EmittedFrameworkTypeNames.JsonValueKind}}.Object } jo)
                {
                    {{EmittedFrameworkTypeNames.Dictionary}}<string, object?> copy = new {{EmittedFrameworkTypeNames.Dictionary}}<string, object?>();
                    foreach ({{EmittedFrameworkTypeNames.JsonProperty}} prop in jo.EnumerateObject()) copy[prop.Name] = Unwrap(prop.Value);
                    map = copy; return true;
                }
                map = {{EmittedFrameworkTypeNames.ImmutableDictionary}}<string, object?>.Empty; return false;
            }

            // Normalizes a global::System.Text.Json scalar to a boxed CLR primitive (or
            // null), so the Try* coercions and null checks see the same shapes a
            // Newtonsoft/form/CSV host produces. Objects and arrays pass through
            // as JsonElement for AsMap/AsList to recurse into.
            internal static object? Unwrap(object? raw)
            {
                if (raw is not {{EmittedFrameworkTypeNames.JsonElement}}) return raw;
                {{EmittedFrameworkTypeNames.JsonElement}} je = ReadJson(raw);
                switch (je.ValueKind)
                {
                    case {{EmittedFrameworkTypeNames.JsonValueKind}}.String: return je.GetString();
                    case {{EmittedFrameworkTypeNames.JsonValueKind}}.True: return true;
                    case {{EmittedFrameworkTypeNames.JsonValueKind}}.False: return false;
                    case {{EmittedFrameworkTypeNames.JsonValueKind}}.Null:
                    case {{EmittedFrameworkTypeNames.JsonValueKind}}.Undefined: return null;
                    case {{EmittedFrameworkTypeNames.JsonValueKind}}.Number:
                        return je;
                    default: return je;
                }
            }

            internal static bool AsList(object? raw, out {{EmittedFrameworkTypeNames.IReadOnlyList}}<object?> list)
            {
                if (raw is {{EmittedFrameworkTypeNames.IReadOnlyList}}<object?> rl) { list = rl; return true; }
                // global::System.Text.Json array: project its elements (scalars boxed).
                if (raw is {{EmittedFrameworkTypeNames.JsonElement}})
                {
                    {{EmittedFrameworkTypeNames.JsonElement}} je = ReadJson(raw);
                    if (je.ValueKind != {{EmittedFrameworkTypeNames.JsonValueKind}}.Array) { list = {{EmittedFrameworkTypeNames.Array}}.Empty<object?>(); return false; }
                    {{EmittedFrameworkTypeNames.List}}<object?> jl = new {{EmittedFrameworkTypeNames.List}}<object?>();
                    foreach ({{EmittedFrameworkTypeNames.JsonElement}} __el in je.EnumerateArray()) jl.Add(Unwrap(__el));
                    list = jl; return true;
                }
                // A string is IEnumerable<char>, a dictionary is IEnumerable of
                // entries, and byte[] is IEnumerable<byte>; none of these is a list.
                if (raw is string || raw is {{EmittedFrameworkTypeNames.NonGenericIDictionary}} || raw is byte[]) { list = {{EmittedFrameworkTypeNames.Array}}.Empty<object?>(); return false; }
                if (raw is {{EmittedFrameworkTypeNames.NonGenericIEnumerable}} e)
                {
                    list = {{EmittedTypeNames.Draft}}.Read<{{EmittedFrameworkTypeNames.List}}<object?>>(e, static (object input) =>
                    {
                        {{EmittedFrameworkTypeNames.List}}<object?> items = new {{EmittedFrameworkTypeNames.List}}<object?>();
                        foreach (object? item in ({{EmittedFrameworkTypeNames.NonGenericIEnumerable}})input) items.Add(item);
                        return items;
                    });
                    return true;
                }
                list = {{EmittedFrameworkTypeNames.Array}}.Empty<object?>(); return false;
            }

            // NFC-normalize at the ingest boundary (#375): one visual string,
            // one value, so checks and equality are independent of the caller's
            // encoding form. Ill-formed UTF-16 (a lone surrogate) cannot be
            // normalized and is InvalidFormat, never an unnormalized admit.
            internal static bool TryString(object? raw, out string value)
            {
                if (Unwrap(raw) is string s && {{EmittedTypeNames.TrulicString}}.TryNfc(s, out string normalized)) { value = normalized; return true; }
                value = ""; return false;
            }

            internal static bool TryLong(object? raw, out long value)
            {
                raw = Unwrap(raw);
                switch (raw)
                {
                    case long l: value = l; return true;
                    case int i: value = i; return true;
                    case short sh: value = sh; return true;
                    case byte b: value = b; return true;
                    case sbyte sb: value = sb; return true;
                    case ushort us: value = us; return true;
                    case uint ui: value = ui; return true;
                    case ulong ul when ul <= long.MaxValue: value = (long)ul; return true;
                    case decimal d when d >= long.MinValue && d <= long.MaxValue && decimal.Truncate(d) == d: value = (long)d; return true;
                    case {{EmittedFrameworkTypeNames.JsonElement}} number when number.ValueKind == {{EmittedFrameworkTypeNames.JsonValueKind}}.Number:
                        if (TryRational(number, out global::Trulic.Runtime.Rational rational))
                        {
                            try { value = rational.ToIntegerExact(); return true; }
                            catch (global::System.InvalidOperationException) { }
                            catch (global::System.OverflowException) { }
                        }
                        break;
                }
                if (raw is string s && long.TryParse(s, {{EmittedFrameworkTypeNames.NumberStyles}}.Integer, {{EmittedFrameworkTypeNames.InvariantCulture}}, out long p)) { value = p; return true; }
                value = 0; return false;
            }

            internal static bool TryRational(object? raw, out global::Trulic.Runtime.Rational value)
            {
                raw = Unwrap(raw);
                switch (raw)
                {
                    case {{EmittedFrameworkTypeNames.JsonElement}} number when number.ValueKind == {{EmittedFrameworkTypeNames.JsonValueKind}}.Number:
                        return TryRational(number.GetRawText(), out value);
                    case byte b: value = new global::Trulic.Runtime.Rational((global::System.Numerics.BigInteger)b); return true;
                    case sbyte b: value = new global::Trulic.Runtime.Rational((global::System.Numerics.BigInteger)b); return true;
                    case short sh: value = new global::Trulic.Runtime.Rational((global::System.Numerics.BigInteger)sh); return true;
                    case ushort sh: value = new global::Trulic.Runtime.Rational((global::System.Numerics.BigInteger)sh); return true;
                    case uint u: value = new global::Trulic.Runtime.Rational((global::System.Numerics.BigInteger)u); return true;
                    case ulong u: value = new global::Trulic.Runtime.Rational((global::System.Numerics.BigInteger)u); return true;
                    case global::Trulic.Runtime.Rational r: value = r; return true;
                    case decimal d: value = global::Trulic.Runtime.Rational.FromDecimal(d); return true;
                    case int i: value = new global::Trulic.Runtime.Rational((global::System.Numerics.BigInteger)i); return true;
                    case long l: value = new global::Trulic.Runtime.Rational((global::System.Numerics.BigInteger)l); return true;
                    case string s:
                        try { value = global::Trulic.Runtime.Rational.ParseExact(s); return true; }
                        catch (global::System.FormatException) { break; }
                        catch (global::System.DivideByZeroException) { break; }
                }
                value = default; return false;
            }

            internal static bool TryDecimal(object? raw, out decimal value)
            {
                if (TryRational(raw, out global::Trulic.Runtime.Rational rational))
                {
                    try { value = rational.ToDecimalExact(); return true; }
                    catch (global::System.InvalidOperationException) { }
                    catch (global::System.OverflowException) { }
                }
                value = default; return false;
            }

            private sealed class __ExactDecimal : global::System.Text.Json.Serialization.JsonConverter<decimal>
            {
                private static decimal ParseValue(object? raw)
                {
                    if (__TrulicParseSupport.TryDecimal(raw, out decimal value)) return value;
                    throw new global::System.Text.Json.JsonException("not an exact Decimal");
                }
                public override decimal Read(ref global::System.Text.Json.Utf8JsonReader reader, global::System.Type type, global::System.Text.Json.JsonSerializerOptions options)
                {
                    using global::System.Text.Json.JsonDocument document = global::System.Text.Json.JsonDocument.ParseValue(ref reader);
                    return ParseValue(document.RootElement);
                }
                public override void Write(global::System.Text.Json.Utf8JsonWriter writer, decimal value, global::System.Text.Json.JsonSerializerOptions options) => writer.WriteNumberValue(value);
                public override decimal ReadAsPropertyName(ref global::System.Text.Json.Utf8JsonReader reader, global::System.Type type, global::System.Text.Json.JsonSerializerOptions options) => ParseValue(reader.GetString());
                public override void WriteAsPropertyName(global::System.Text.Json.Utf8JsonWriter writer, decimal value, global::System.Text.Json.JsonSerializerOptions options) => writer.WritePropertyName(value.ToString({{EmittedFrameworkTypeNames.InvariantCulture}}));
            }
            private sealed class __ExactRational : global::System.Text.Json.Serialization.JsonConverter<global::Trulic.Runtime.Rational>
            {
                private static global::Trulic.Runtime.Rational ParseValue(object? raw)
                {
                    if (__TrulicParseSupport.TryRational(raw, out global::Trulic.Runtime.Rational value)) return value;
                    throw new global::System.Text.Json.JsonException("not an exact Rational");
                }
                public override global::Trulic.Runtime.Rational Read(ref global::System.Text.Json.Utf8JsonReader reader, global::System.Type type, global::System.Text.Json.JsonSerializerOptions options)
                {
                    using global::System.Text.Json.JsonDocument document = global::System.Text.Json.JsonDocument.ParseValue(ref reader);
                    return ParseValue(document.RootElement);
                }
                public override void Write(global::System.Text.Json.Utf8JsonWriter writer, global::Trulic.Runtime.Rational value, global::System.Text.Json.JsonSerializerOptions options) => writer.WriteStringValue(value.ToString());
                public override global::Trulic.Runtime.Rational ReadAsPropertyName(ref global::System.Text.Json.Utf8JsonReader reader, global::System.Type type, global::System.Text.Json.JsonSerializerOptions options) => ParseValue(reader.GetString());
                public override void WriteAsPropertyName(global::System.Text.Json.Utf8JsonWriter writer, global::Trulic.Runtime.Rational value, global::System.Text.Json.JsonSerializerOptions options) => writer.WritePropertyName(value.ToString());
            }
            private sealed class __ExactBigInteger : global::System.Text.Json.Serialization.JsonConverter<{{EmittedFrameworkTypeNames.BigInteger}}>
            {
                private static {{EmittedFrameworkTypeNames.BigInteger}} ParseInteger(string? text)
                {
                    if ({{EmittedFrameworkTypeNames.BigInteger}}.TryParse(text, {{EmittedFrameworkTypeNames.NumberStyles}}.Integer, {{EmittedFrameworkTypeNames.InvariantCulture}}, out {{EmittedFrameworkTypeNames.BigInteger}} value)) return value;
                    throw new global::System.Text.Json.JsonException("not an exact integer");
                }
                public override {{EmittedFrameworkTypeNames.BigInteger}} Read(ref global::System.Text.Json.Utf8JsonReader reader, global::System.Type type, global::System.Text.Json.JsonSerializerOptions options)
                {
                    using global::System.Text.Json.JsonDocument document = global::System.Text.Json.JsonDocument.ParseValue(ref reader);
                    global::System.Text.Json.JsonElement value = document.RootElement;
                    return ParseInteger(value.ValueKind == global::System.Text.Json.JsonValueKind.String ? value.GetString()
                        : value.ValueKind == global::System.Text.Json.JsonValueKind.Number ? value.GetRawText() : null);
                }
                public override void Write(global::System.Text.Json.Utf8JsonWriter writer, {{EmittedFrameworkTypeNames.BigInteger}} value, global::System.Text.Json.JsonSerializerOptions options) => writer.WriteRawValue(value.ToString({{EmittedFrameworkTypeNames.InvariantCulture}}));
                public override {{EmittedFrameworkTypeNames.BigInteger}} ReadAsPropertyName(ref global::System.Text.Json.Utf8JsonReader reader, global::System.Type type, global::System.Text.Json.JsonSerializerOptions options) => ParseInteger(reader.GetString());
                public override void WriteAsPropertyName(global::System.Text.Json.Utf8JsonWriter writer, {{EmittedFrameworkTypeNames.BigInteger}} value, global::System.Text.Json.JsonSerializerOptions options) => writer.WritePropertyName(value.ToString({{EmittedFrameworkTypeNames.InvariantCulture}}));
            }
            private sealed class __UnsupportedNumberFactory : global::System.Text.Json.Serialization.JsonConverterFactory
            {
                public override bool CanConvert(global::System.Type type)
                {
                    if (type == typeof(double) || type == typeof(float)
                        || type.FullName is "{{EmittedFrameworkTypeNames.Half.Substring("global::".Length)}}" or "{{EmittedFrameworkTypeNames.NFloat.Substring("global::".Length)}}" or "{{EmittedFrameworkTypeNames.Complex.Substring("global::".Length)}}") return true;
                    bool numeric = false;
                    foreach (global::System.Type contract in type.GetInterfaces())
                        if (contract.IsGenericType && contract.GetGenericTypeDefinition().FullName == "{{EmittedFrameworkTypeNames.NumberBase.Substring("global::".Length)}}`1") numeric = true;
                    if (!numeric || type == typeof(decimal) || type == typeof({{EmittedFrameworkTypeNames.BigInteger}})) return false;
                    if (type.{{nameof(global::System.Type.Assembly)}} != typeof(decimal).{{nameof(global::System.Type.Assembly)}}) return true;
                    if (type.FullName is "{{EmittedFrameworkTypeNames.Int128.Substring("global::".Length)}}" or "{{EmittedFrameworkTypeNames.UInt128.Substring("global::".Length)}}") return false;
                    return global::System.Type.GetTypeCode(type) is not ({{EmittedFrameworkTypeNames.TypeCode}}.{{nameof(global::System.TypeCode.SByte)}} or {{EmittedFrameworkTypeNames.TypeCode}}.{{nameof(global::System.TypeCode.Byte)}}
                        or {{EmittedFrameworkTypeNames.TypeCode}}.{{nameof(global::System.TypeCode.Int16)}} or {{EmittedFrameworkTypeNames.TypeCode}}.{{nameof(global::System.TypeCode.UInt16)}} or {{EmittedFrameworkTypeNames.TypeCode}}.{{nameof(global::System.TypeCode.Int32)}} or {{EmittedFrameworkTypeNames.TypeCode}}.{{nameof(global::System.TypeCode.UInt32)}}
                        or {{EmittedFrameworkTypeNames.TypeCode}}.{{nameof(global::System.TypeCode.Int64)}} or {{EmittedFrameworkTypeNames.TypeCode}}.{{nameof(global::System.TypeCode.UInt64)}} or {{EmittedFrameworkTypeNames.TypeCode}}.{{nameof(global::System.TypeCode.Char)}});
                }
                public override global::System.Text.Json.Serialization.JsonConverter CreateConverter(global::System.Type type, global::System.Text.Json.JsonSerializerOptions options) =>
                    (global::System.Text.Json.Serialization.JsonConverter)global::System.Activator.CreateInstance(typeof(__NoApproximation<>).MakeGenericType(type), nonPublic: true)!;
            }
            private sealed class __NoApproximation<T> : global::System.Text.Json.Serialization.JsonConverter<T>
            {
                public override T Read(ref global::System.Text.Json.Utf8JsonReader reader, global::System.Type type, global::System.Text.Json.JsonSerializerOptions options) => throw new global::System.Text.Json.JsonException("numeric host type has no exact JSON codec");
                public override void Write(global::System.Text.Json.Utf8JsonWriter writer, T value, global::System.Text.Json.JsonSerializerOptions options) => throw new global::System.Text.Json.JsonException("numeric host type has no exact JSON codec");
                public override T ReadAsPropertyName(ref global::System.Text.Json.Utf8JsonReader reader, global::System.Type type, global::System.Text.Json.JsonSerializerOptions options) => throw new global::System.Text.Json.JsonException("numeric host type has no exact JSON codec");
                public override void WriteAsPropertyName(global::System.Text.Json.Utf8JsonWriter writer, T value, global::System.Text.Json.JsonSerializerOptions options) => throw new global::System.Text.Json.JsonException("numeric host type has no exact JSON codec");
            }

            internal static bool TryBool(object? raw, out bool value)
            {
                raw = Unwrap(raw);
                if (raw is bool b) { value = b; return true; }
                if (raw is string s && bool.TryParse(s, out bool p)) { value = p; return true; }
                value = false; return false;
            }

            // {{EmittedFrameworkTypeNames.TimeSpan}} exists on netstandard2.0, unlike DateOnly and
            // TimeOnly, so this helper needs no conditional splice. The accepted
            // texts come from Trulic.Runtime, not from a set rendered here. The
            // compiler's literal rule calls the same method, so a text this
            // refuses cannot compile as a literal.
            internal static bool TryDuration(object? raw, out {{EmittedFrameworkTypeNames.TimeSpan}} value)
            {
                raw = Unwrap(raw);
                if (raw is {{EmittedFrameworkTypeNames.TimeSpan}} t) { value = t; return true; }
                if (raw is string s) return {{EmittedTypeNames.TrulicDuration}}.TryParse(s, out value);
                value = default; return false;
            }

            internal static bool TryGuid(object? raw, out {{EmittedFrameworkTypeNames.Guid}} value)
            {
                raw = Unwrap(raw);
                if (raw is {{EmittedFrameworkTypeNames.Guid}} g) { value = g; return true; }
                if (raw is string s && {{EmittedFrameworkTypeNames.Guid}}.TryParse(s, out {{EmittedFrameworkTypeNames.Guid}} p)) { value = p; return true; }
                value = default; return false;
            }

            // The offset comes from the value, never from the machine (#724).
            // A value that carries no zone denotes no instant, so it is refused
            // as MissingTimeZone rather than stamped with the local offset.
            internal static bool TryDateTimeOffset(object? raw, out {{EmittedFrameworkTypeNames.DateTimeOffset}} value, out string code)
            {
                raw = Unwrap(raw);
                code = "InvalidFormat";
                if (raw is {{EmittedFrameworkTypeNames.DateTimeOffset}} d) { value = d.ToUniversalTime(); return true; }
                // JSON deserializers and DB drivers commonly hand back a System.DateTime
                // with Kind.Unspecified, which names no instant. TimeSpan.Zero is
                // explicit because the one-argument constructor, like the implicit
                // conversion, takes the offset from the machine.
                if (raw is {{EmittedFrameworkTypeNames.DateTime}} dt)
                {
                    if (dt.Kind == {{EmittedFrameworkTypeNames.DateTime}}Kind.Utc) { value = new {{EmittedFrameworkTypeNames.DateTimeOffset}}(dt, {{EmittedFrameworkTypeNames.TimeSpan}}.Zero); return true; }
                    value = default; code = "MissingTimeZone"; return false;
                }
                if (raw is string s)
                {
                    // Both questions are answered by matching closed format sets.
                    // A zoned format carries a designator, so a match proves the
                    // text supplied its own offset; AssumeUniversal |
                    // AdjustToUniversal then reads that offset from the text and
                    // never from the machine.
                    if ({{EmittedFrameworkTypeNames.DateTimeOffset}}.TryParseExact(s, ZonedInstantFormats, {{EmittedFrameworkTypeNames.InvariantCulture}}, InstantStyles, out {{EmittedFrameworkTypeNames.DateTimeOffset}} p)) { value = p; return true; }
                    // The same shapes without a designator. A match here says the
                    // zone is the one part the text is missing, which is the case
                    // a host can act on.
                    if ({{EmittedFrameworkTypeNames.DateTimeOffset}}.TryParseExact(s, ZonelessInstantFormats, {{EmittedFrameworkTypeNames.InvariantCulture}}, InstantStyles, out _)) code = "MissingTimeZone";
                    value = default; return false;
                }
                value = default; return false;
            }

            // A zoneless date-time names a `Date` and a `Time`, and no zone (ADR-0029).
            // So Kind.Unspecified is the shape it takes, and a stated zone is refused.
            internal static bool TryDateTime(object? raw, out {{EmittedFrameworkTypeNames.DateTime}} value)
            {
                raw = Unwrap(raw);
                if (raw is {{EmittedFrameworkTypeNames.DateTime}} dt) { value = {{EmittedFrameworkTypeNames.DateTime}}.SpecifyKind(dt, {{EmittedFrameworkTypeNames.DateTime}}Kind.Unspecified); return true; }
                if (raw is string s
                    && {{EmittedFrameworkTypeNames.DateTime}}.TryParseExact(s, ZonelessInstantFormats, {{EmittedFrameworkTypeNames.InvariantCulture}}, {{EmittedFrameworkTypeNames.DateTimeStyles}}.None, out {{EmittedFrameworkTypeNames.DateTime}} p))
                {
                    value = {{EmittedFrameworkTypeNames.DateTime}}.SpecifyKind(p, {{EmittedFrameworkTypeNames.DateTime}}Kind.Unspecified); return true;
                }
                value = default; return false;
            }

            private const {{EmittedFrameworkTypeNames.DateTimeStyles}} InstantStyles =
                {{Analysis.HostInstantFormats.RenderCSharpStyles(EmittedFrameworkTypeNames.DateTimeStyles)}};

            // A text names an instant only when it gives a date, a time of day,
            // and a zone. Every format here demands all three, so no zone-less
            // text can match one. The set is closed and published (ISO 8601), and
            // a text outside it is refused. That loses input — a sub-tick
            // fraction and an RFC 1123 date among it. Reading the zone off the
            // text instead would classify a format space this code does not own,
            // and a misread there returns a wrong instant rather than a refusal.
            private static readonly string[] ZonedInstantFormats =
            {
        {{Analysis.HostInstantFormats.RenderCSharpZonedFormats("        ")}}
            };

            // The zoned shapes above with the designator removed. These separate
            // "the zone is missing" from "this is not a date at all", so the code
            // a host branches on names the part it has to supply.
            private static readonly string[] ZonelessInstantFormats =
            {
        {{Analysis.HostInstantFormats.RenderCSharpZonelessFormats("        ")}}
            };

        """;

    // DateOnly/TimeOnly do not exist on netstandard2.0. The helpers are
    // spliced in only when the module actually uses `Date`/`Time` fields, so
    // every other module's generated code stays consumable by netstandard2.0
    // hosts — including the bootstrapped compiler itself (ADR-0018).
    private static readonly string DateTimeOnlySupport = $$"""
            internal static bool TryDateOnly(object? raw, out {{EmittedFrameworkTypeNames.DateOnly}} value)
            {
                raw = Unwrap(raw);
                if (raw is {{EmittedFrameworkTypeNames.DateOnly}} d) { value = d; return true; }
                if (raw is {{EmittedFrameworkTypeNames.DateTime}} dt) { value = {{EmittedFrameworkTypeNames.DateOnly}}.FromDateTime(dt); return true; }
                if (raw is {{EmittedFrameworkTypeNames.DateTimeOffset}} dto) { value = {{EmittedFrameworkTypeNames.DateOnly}}.FromDateTime(dto.UtcDateTime); return true; }
                if (raw is string s && {{EmittedFrameworkTypeNames.DateOnly}}.TryParse(s, {{EmittedFrameworkTypeNames.InvariantCulture}}, {{EmittedFrameworkTypeNames.DateTimeStyles}}.None, out {{EmittedFrameworkTypeNames.DateOnly}} p)) { value = p; return true; }
                value = default; return false;
            }

            internal static bool TryTimeOnly(object? raw, out {{EmittedFrameworkTypeNames.TimeOnly}} value)
            {
                raw = Unwrap(raw);
                if (raw is {{EmittedFrameworkTypeNames.TimeOnly}} t) { value = t; return true; }
                if (raw is {{EmittedFrameworkTypeNames.DateTime}} dt) { value = {{EmittedFrameworkTypeNames.TimeOnly}}.FromDateTime(dt); return true; }
                if (raw is {{EmittedFrameworkTypeNames.DateTimeOffset}} dto) { value = {{EmittedFrameworkTypeNames.TimeOnly}}.FromDateTime(dto.UtcDateTime); return true; }
                if (raw is string s && {{EmittedFrameworkTypeNames.TimeOnly}}.TryParse(s, {{EmittedFrameworkTypeNames.InvariantCulture}}, {{EmittedFrameworkTypeNames.DateTimeStyles}}.None, out {{EmittedFrameworkTypeNames.TimeOnly}} p)) { value = p; return true; }
                value = default; return false;
            }

        """;

    private static readonly string SupportClassTail = $$"""
            internal static bool TryBytes(object? raw, out {{EmittedTypeNames.TrulicBytes}} value)
            {
                raw = Unwrap(raw);
                if (raw is {{EmittedTypeNames.TrulicBytes}} tb) { value = tb; return true; }
                if (raw is byte[] b) { value = {{EmittedTypeNames.TrulicBytes}}.From(b); return true; }
                if (raw is string s)
                {
                    try { value = {{EmittedTypeNames.TrulicBytes}}.From({{EmittedFrameworkTypeNames.Convert}}.FromBase64String(s)); return true; }
                    catch ({{EmittedFrameworkTypeNames.FormatException}}) { }
                }
                value = {{EmittedTypeNames.TrulicBytes}}.Empty; return false;
            }
        }
        """;
}
