using global::System.Text;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Hir;
using Trulic.Compiler.Config;
using Trulic.Compiler.Lowering;
using Trulic.Compiler.Naming;

namespace Trulic.Compiler.CodeGen;

public static class ParserEmitter
{
    private const string UnionTag = "$type";

    private const string InstantTryMethod = "TryDateTimeOffset";

    public sealed class Registry
    {
        private readonly ModuleAnalysis _analysis;
        private readonly IReadOnlyDictionary<string, string> _namespaces;
        private readonly IReadOnlyDictionary<string, BoundaryConfig>? _referenceBoundaries;
        private readonly IReadOnlyDictionary<string, string?>? _referencePrefixes;
        internal CodeGenSession Session { get; }
        internal BoundaryConfig Boundary { get; }
        internal IReadOnlyCollection<string> RedactingTags { get; }

        private Registry(
            ModuleAnalysis analysis,
            IReadOnlyDictionary<string, string> namespaces,
            CodeGenSession session,
            BoundaryConfig boundary,
            IReadOnlyDictionary<string, BoundaryConfig>? referenceBoundaries,
            IReadOnlyDictionary<string, string?>? referencePrefixes,
            IReadOnlyCollection<string> redactingTags)
        {
            _analysis = analysis;
            _namespaces = namespaces;
            _referenceBoundaries = referenceBoundaries;
            _referencePrefixes = referencePrefixes;
            Session = session;
            Boundary = boundary;
            RedactingTags = redactingTags;
        }

        public static Registry Build(
            Syntax.ParsedModule module,
            IReadOnlyList<Syntax.ParsedModule> modules,
            TrulicProjectConfig? config = null)
        {
            return Build(module, modules, config, CodeGenSession.ForModule(module, modules));
        }

        internal static Registry Build(
            Syntax.ParsedModule module,
            IReadOnlyList<Syntax.ParsedModule> modules,
            TrulicProjectConfig? config,
            CodeGenSession session,
            ModuleAnalysis? precomputedAnalysis = null,
            IReadOnlyDictionary<string, string>? precomputedNamespaces = null,
            HashSet<string>? precomputedRedactingTags = null) =>
            new(
                precomputedAnalysis ?? ModuleAnalysis.Build(module, modules),
                precomputedNamespaces ?? modules.GroupBy(candidate => candidate.Name, StringComparer.Ordinal)
                    .ToDictionary(
                        group => group.Key,
                        group => EmitNamespaceResolver.Resolve(group.First(), config),
                        StringComparer.Ordinal),
                session,
                config?.BoundaryFor(module.Name) ?? BoundaryConfig.Default,
                config?.ReferenceBoundaries,
                config?.ReferencePrefixes,
                precomputedRedactingTags ?? CSharpEmitter.CollectRedactingTags(modules));

        internal bool IsExternal(string? moduleName) =>
            moduleName is not null
            && ((_referenceBoundaries is not null && _referenceBoundaries.ContainsKey(moduleName))
                || (_referencePrefixes is not null && _referencePrefixes.ContainsKey(moduleName)));

        internal BoundaryConfig BoundaryFor(string? moduleName) =>
            moduleName is not null && _referenceBoundaries is { } refs && refs.TryGetValue(moduleName, out var own)
                ? own
                : Boundary;

        internal string WireName(string fieldName) => Boundary.WireName(fieldName);

        internal string WireName(string? moduleName, string fieldName) => BoundaryFor(moduleName).WireName(fieldName);

        internal bool ShouldRedact(IEnumerable<BoundTag> tags) =>
            tags.Any(tag => RedactingTags.Contains(tag.Site));

        internal ModuleAnalysis Analysis => _analysis;

        internal string Render(BoundType type) => Render(type, substituteTypeParameter: null);

        internal static bool IsBuiltIn(BoundTypeRef type, string name) =>
            type.Type?.Identity is BoundTypeIdentity.BuiltIn builtIn
            && string.Equals(builtIn.Name, name, StringComparison.Ordinal);

        internal bool IsOptionAlias(BoundTypeRef type) =>
            type.Type is { Identity: BoundTypeIdentity.Declared } bound
            && _analysis.DeclarationOf(bound)?.Kind == TypeDeclarationKind.Alias
            && _analysis.ResolveBaseType(bound)?.Base is { Identity: BoundTypeIdentity.BuiltIn { Name: "Option" }, TypeArguments.Count: 1 };

        internal bool TryParser(BoundTypeRef type, out ParserType parser, Func<BoundTypeRef, string>? render = null)
        {
            var bound = type.Type;
            var declaration = ParserSurface.ParserDeclarationOf(bound, _analysis);
            if (bound is null || declaration is null)
            {
                parser = default!;
                return false;
            }

            var host = render?.Invoke(type) ?? Render(bound, substituteTypeParameter: null);
            if (declaration.Kind == TypeDeclarationKind.Enum)
                host = EmittedTypeNames.ForEnumBoundary(host);
            parser = new ParserType(declaration.Arity, host, IsExternal(declaration.Module.Name));
            return true;
        }

        internal string Render(BoundTypeRef type, Func<string, string?>? substituteTypeParameter = null) =>
            type.Type is { } bound
                ? Render(bound, substituteTypeParameter)
                : Session.Common.ResolveType(type, context: null, substituteTypeParameter);

        internal string Render(BoundType type, Func<string, string?>? substituteTypeParameter) => Session.Common.SpellBoundType(
            type,
            moduleName => _namespaces.TryGetValue(moduleName, out var resolved)
                ? resolved
                : null,
            substituteTypeParameter);
    }

    internal sealed record ParserType(int Arity, string CSharpType, bool IsExternal = false);

    private static void EmitEntryPoints(StringBuilder sb, string resultType, string inputType,
        string delegateParams = "", string delegateArgs = "", IReadOnlyList<string>? emittedTypeParams = null)
    {
        var genericCount = emittedTypeParams?.Count ?? 0;
        var useTypedIdentity = genericCount is >= 1 and <= 3 && delegateArgs.Length > 0;
        var useArbitraryIdentity = genericCount >= 4 && delegateArgs.Length > 0;
        var genericTypeArgList = useTypedIdentity
            ? ", " + string.Join(", ", emittedTypeParams!)
            : "";
        var elementParserArgs = genericCount > 0
            ? string.Concat(emittedTypeParams!.Select(tp => $", {EmittedTypeNames.Input}.ElementParser<{tp}>()"))
            : "";
        var elementParserArgsNoLeadingComma = genericCount > 0
            ? string.Join(", ", emittedTypeParams!.Select(tp => $"{EmittedTypeNames.Input}.ElementParser<{tp}>()"))
            : "";
        var delegateArgsNoLeadingComma = delegateArgs.StartsWith(", ", StringComparison.Ordinal)
            ? delegateArgs.Substring(2)
            : delegateArgs;
        var nullInput = delegateArgs.Length == 0
            ? "ParseAt(null, \"\", false)"
            : $"throw new {EmittedFrameworkTypeNames.ArgumentNullException}(nameof(input))";
        var inputParse = useTypedIdentity
            ? $"input.ParseWith<{string.Join(", ", emittedTypeParams!)}>(ParseAt{elementParserArgs})"
            : useArbitraryIdentity
                ? $"input.ParseWithGeneric({elementParserArgsNoLeadingComma})"
                : genericCount > 0
                    ? $"input.ParseWith((object? __input, string __path, bool __draft) => ParseAt(__input, __path, __draft{elementParserArgs}))"
                    : "input.ParseWith(ParseAt)";
        var objectInputParse = delegateArgs.Length == 0
            ? "Parse(__in)"
            : useTypedIdentity
                ? $"__in.ParseWith<{string.Join(", ", emittedTypeParams!)}>(ParseAt{delegateArgs})"
                : useArbitraryIdentity
                    ? $"__in.ParseWithGeneric({delegateArgsNoLeadingComma})"
                    : $"__in.ParseWith((object? __input, string __path, bool __draft) => ParseAt(__input, __path, __draft{delegateArgs}))";
        var createInput = useTypedIdentity
            ? $"{EmittedTypeNames.Input}.Create<{resultType}{genericTypeArgList}>(input, ParseAt{delegateArgs})"
            : useArbitraryIdentity
                ? $"{EmittedTypeNames.Input}.CreateForGeneric<{resultType}>(input{delegateArgs})"
                : delegateArgs.Length == 0
                    ? $"{EmittedTypeNames.Input}.Create<{resultType}>(input, ParseAt)"
                    : $"{EmittedTypeNames.Input}.Create<{resultType}>(input, (object? __input, string __path, bool __draft) => ParseAt(__input, __path, __draft{delegateArgs}))";
        sb.AppendLine($"    public static {EmittedTypeNames.ParseResult}<{resultType}> Parse(object? input{delegateParams}) => input is {EmittedTypeNames.Input}<{resultType}> __in ? {objectInputParse} : ParseAt(input, \"\", false{delegateArgs});");
        sb.AppendLine($"    public static {EmittedTypeNames.ParseResult}<{resultType}> Parse({EmittedTypeNames.Input}<{resultType}>? input) => input is not null ? {inputParse} : {nullInput};");
        sb.AppendLine($"    public static {EmittedTypeNames.Input}<{resultType}> ParseInput(object? input{delegateParams}) => {createInput};");
        sb.AppendLine("    [global::System.ComponentModel.EditorBrowsable(global::System.ComponentModel.EditorBrowsableState.Never)]");
        sb.AppendLine($"    public static {EmittedTypeNames.ParseResult}<{resultType}> __Restore(object? input, {EmittedTypeNames.RestorationToken} __token{delegateParams}) => __RestoreAt(input, \"\", __token{delegateArgs});");
        sb.AppendLine("    [global::System.ComponentModel.EditorBrowsable(global::System.ComponentModel.EditorBrowsableState.Never)]");
        sb.AppendLine($"    public static {EmittedTypeNames.ParseResult}<{resultType}> __RestoreAt(object? input, string path, {EmittedTypeNames.RestorationToken} __token{delegateParams}) => __token is not null ? __ParseCore(input, path, false, __token{delegateArgs}) : throw new {EmittedFrameworkTypeNames.ArgumentNullException}(nameof(__token));");
    }

    /// <summary>The parser members of <paramref name="decl"/>, a declaration of the module <paramref name="registry"/>
    /// emits. A declaration of any other module is refused: the registry's typed IR cannot describe it, and a
    /// declaration of the same name there is another type.</summary>
    internal static string? EmitMembers(
        BoundDecl decl,
        Registry registry,
        IReadOnlyDictionary<string, string>? genericParameterNames = null)
    {
        if (registry.Session.Core?.Source is { } source
            && !source.Declarations.Any(d => ReferenceEquals(d, decl)))
        {
            throw new ArgumentException(
                $"'{decl.Name}' is not a declaration of {source.Name}, the module the parser registry emits.", nameof(decl));
        }
        return decl switch
        {
            BoundTypeAliasDecl a => EmitAlias(a, registry),
            BoundShapeDecl or BoundEntityDecl => EmitShapeLike((BoundRecordDecl)decl, registry, genericParameterNames),
            BoundUnionDecl u => EmitUnion(u, registry),
            BoundErrorDecl e => EmitUnion(e.AsUnion(registry.Session.Core?.Source is { } hir ? hir.EffectiveVariantsOf(e) : e.Variants), registry),
            BoundEnumDecl en => EmitEnum(en, registry),
            _ => null,
        };
    }

    private static string EmitAlias(BoundTypeAliasDecl decl, Registry registry)
    {
        var name = decl.Name;
        var sb = new StringBuilder();
        var isOptionBase = IsOption(decl.Base);
        var isRecordBase = decl.Base.Type is { } baseBound
            && registry.Analysis.ResolveBaseType(baseBound)?.Base is { Identity: BoundTypeIdentity.Declared } resolvedBase
            && registry.Analysis.DeclarationOf(resolvedBase)?.Kind is TypeDeclarationKind.Shape or TypeDeclarationKind.Entity;

        EmitEntryPoints(sb, name, "object?");
        sb.AppendLine();
        sb.AppendLine($"    internal static {EmittedTypeNames.ParseResult}<{name}> ParseAt(object? input, string path, bool draft) => __ParseCore(input, path, draft, null);");
        sb.AppendLine();
        sb.AppendLine($"    private static {EmittedTypeNames.ParseResult}<{name}> __ParseCore(object? input, string path, bool draft, {EmittedTypeNames.RestorationToken}? __restoreToken)");
        sb.AppendLine("    {");
        sb.AppendLine($"        {EmittedFrameworkTypeNames.List}<{EmittedTypeNames.ParseError}> errors = new {EmittedFrameworkTypeNames.List}<{EmittedTypeNames.ParseError}>();");
        if (isOptionBase)
        {
            var innerType = decl.Base.Arguments[0];
            var innerCs = registry.Render(innerType);
            var optCs = registry.Render(decl.Base);
            sb.AppendLine($"        {optCs} value = default!;");
            sb.AppendLine($"        if ({NullExpr("input")}) value = {EmittedTypeNames.Option}.None<{innerCs}>();");
            sb.AppendLine("        else");
            sb.AppendLine("        {");
            sb.AppendLine($"            {innerCs} __opt = default!;");
            sb.AppendLine("            bool __optOk = false;");
            EmitParseValue(sb, "            ", "input", "path", innerType, "__opt",
                registry, new HashSet<string>(StringComparer.Ordinal), type => registry.Render(type),
                redact: false, "__optOk", new Ctr());
            sb.AppendLine($"            if (draft && !__optOk && errors.Count == 0) return default;");
            sb.AppendLine($"            if (!__optOk) return {EmittedTypeNames.ParseResult}.Failure<{name}>(errors);");
            if (TypeContainsRecordOrUnion(innerType.Type, registry.Analysis))
                sb.AppendLine($"            if (!draft) value = {EmittedTypeNames.Option}.Some<{innerCs}>(__opt);");
            else
                sb.AppendLine($"            value = {EmittedTypeNames.Option}.Some<{innerCs}>(__opt);");
            sb.AppendLine("        }");
        }
        else
        {
            if (!registry.IsOptionAlias(decl.Base))
                sb.AppendLine($"        if ({NullExpr("input")}) {{ errors.Add(new {EmittedTypeNames.ParseError}(path, \"MissingRequired\")); return {EmittedTypeNames.ParseResult}.Failure<{name}>(errors); }}");

            EmitScalarCoercion(sb, "        ", "input", "value", decl.Base, registry, name,
                onFail: code => $"errors.Add(new {EmittedTypeNames.ParseError}(path, {code})); return {EmittedTypeNames.ParseResult}.Failure<{name}>(errors);");
        }

        var owner = CheckOwnerEmitter.OfAlias(registry.Session, decl, registry.Session.Common.ResolveType(decl.Base));
        var deferAliasInDraft = TypeContainsRecordOrUnion(decl.Base.Type, registry.Analysis, includeTypeParameters: false);
        foreach (var check in owner.Checks)
        {
            var condition = owner.Condition(check);
            var failure = check.Declared.AliasFailure(check.Core, name);
            var message = failure.Message is null ? "" : $", {Quote(failure.Message)}";
            var guard = deferAliasInDraft ? "!draft && " : "";
            sb.AppendLine($"        if ({guard}!({condition})) errors.Add(new {EmittedTypeNames.ParseError}(path, {Quote(failure.Code)}{message}));");
        }

        if (deferAliasInDraft)
            sb.AppendLine("        if (draft && errors.Count == 0) return default;");
        sb.AppendLine($"        return errors.Count == 0 ? {EmittedTypeNames.ParseResult}.Success<{name}>(new {name}(value, __checked: true)) : {EmittedTypeNames.ParseResult}.Failure<{name}>(errors);");
        sb.AppendLine("    }");
        return sb.ToString();
    }

    private static string EmitShapeLike(
        BoundRecordDecl decl,
        Registry registry,
        IReadOnlyDictionary<string, string>? genericParameterNames)
    {
        var name = decl.Name;
        var typeParams = decl.TypeParameters;
        var fields = decl.ProtectedFields();
        genericParameterNames ??= typeParams.ToDictionary(name => name, name => name, StringComparer.Ordinal);
        string? SubstituteTypeParameter(string source) =>
            GenericParameterEmission.Substitute(genericParameterNames, source);
        string Render(BoundTypeRef type) => registry.Render(type, SubstituteTypeParameter);
        var owner = CheckOwnerEmitter.OfRecord(
            registry.Session, name, decl.Checks,
            [.. fields.Select(field => (field.Name, Render(field.Type)))]);
        var (singleFieldChecks, crossFieldChecks) = ClassifyChecks(owner.Checks);

        var tpDecl = GenericParameterEmission.TypeParameterList(typeParams, genericParameterNames);
        var resultType = $"{name}{tpDecl}";
        var tpSet = new HashSet<string>(typeParams, StringComparer.Ordinal);

        var delegateParams = string.Concat(typeParams
            .Select(tp => $", {EmittedFrameworkTypeNames.Func}<object?, string, bool, {EmittedTypeNames.ParseResult}<{GenericParameterEmission.Emitted(genericParameterNames, tp)}>> {DelegateName(tp)}"));
        var delegateArgs = string.Concat(typeParams.Select(tp => $", {DelegateName(tp)}"));

        var isGoverned = decl.Transitions is not null;
        var hasInitState = decl.Transitions is { WholeRecord: false, InitRecord: null, InitState: not null, TargetField: not null };
        var initTargetField = hasInitState ? decl.Transitions!.TargetField : null;
        var initStateName = hasInitState ? decl.Transitions!.InitState : null;
        string? initStateExpr = null;
        if (initTargetField is not null && initStateName is not null)
        {
            var targetBound = fields.FirstOrDefault(f => string.Equals(f.Name, initTargetField, StringComparison.Ordinal));
            if (targetBound is not null)
                initStateExpr = $"{Render(targetBound.Type)}.{CSharpSpelling.EscapeCSharpIdentifier(initStateName)}";
        }

        var emittedTypeParams = typeParams.Select(tp => GenericParameterEmission.Emitted(genericParameterNames, tp)).ToArray();
        var sb = new StringBuilder();
        EmitEntryPoints(sb, resultType, $"{EmittedFrameworkTypeNames.IReadOnlyDictionary}<string, object?>", delegateParams, delegateArgs, emittedTypeParams);
        sb.AppendLine();
        sb.AppendLine($"    internal static {EmittedTypeNames.ParseResult}<{resultType}> ParseAt(object? input, string path, bool draft{delegateParams}) => __ParseCore(input, path, draft, null{delegateArgs});");
        sb.AppendLine();
        sb.AppendLine($"    private static {EmittedTypeNames.ParseResult}<{resultType}> __ParseCore(object? input, string path, bool draft, {EmittedTypeNames.RestorationToken}? __restoreToken{delegateParams})");
        sb.AppendLine("    {");
        sb.AppendLine($"        {EmittedFrameworkTypeNames.List}<{EmittedTypeNames.ParseError}> errors = new {EmittedFrameworkTypeNames.List}<{EmittedTypeNames.ParseError}>();");
        if (isGoverned && !hasInitState)
        {
            sb.AppendLine($"        if (__restoreToken is null) {{ errors.Add(new {EmittedTypeNames.ParseError}(path, \"CreationNotAllowed\", {Quote($"'{name}' declares no initial state for creation")})); return {EmittedTypeNames.ParseResult}.Failure<{resultType}>(errors); }}");
        }
        sb.AppendLine($"        {EmittedFrameworkTypeNames.IReadOnlyDictionary}<string, object?> map;");
        sb.AppendLine($"        if ({NullExpr("input")}) map = {EmittedFrameworkTypeNames.ImmutableDictionary}<string, object?>.Empty;");
        sb.AppendLine($"        else if (!{EmittedTypeNames.ParseSupportClass}.AsMap(input, out map)) {{ errors.Add(new {EmittedTypeNames.ParseError}(path, \"InvalidFormat\")); return {EmittedTypeNames.ParseResult}.Failure<{resultType}>(errors); }}");

        var consumedFlags = new HashSet<string>(singleFieldChecks.Keys, StringComparer.Ordinal);
        foreach (var field in fields)
            if (IsOption(field.Type) || string.Equals(field.Name, initTargetField, StringComparison.Ordinal))
                consumedFlags.Add(field.Name);
        foreach (var check in crossFieldChecks)
            consumedFlags.UnionWith(check.Reads);

        foreach (var field in fields)
        {
            var isGovInitField = string.Equals(field.Name, initTargetField, StringComparison.Ordinal) && initStateExpr is not null;
            EmitFieldBinding(sb, field, registry, tpSet, Render, consumedFlags.Contains(field.Name),
                isGovInitField ? initStateName : null, isGovInitField ? initStateExpr : null);
            if (singleFieldChecks.TryGetValue(field.Name, out var fchecks))
            {
                var fieldWire = registry.WireName(field.Name);
                var fieldRedact = registry.ShouldRedact(field.Tags);
                // Checks over a nested record/union (or collection/option holding one) can read inner values omitted
                // in partial mode; defer them until full parsing just like cross-field checks.
                // Type-parameter fields handle null draft elements dynamically via okFlag so scalar instantiations
                // (e.g. Box<Integer> with check Items.Length > 0) still run their supplied-field checks in ParseInput.
                var deferInDraft = TypeContainsRecordOrUnion(field.Type.Type, registry.Analysis, includeTypeParameters: false);
                var draftGuard = deferInDraft ? "!draft && " : "";
                foreach (var check in fchecks)
                {
                    var condition = owner.Condition(check, onlyReads: true);
                    var failure = check.Declared.RecordFailure(check.Core);
                    var message = fieldRedact || failure.Message is null ? "" : $", {Quote(failure.Message)}";
                    sb.AppendLine($"        if ({draftGuard}{OkVar(field.Name)} && !({condition})) errors.Add(new {EmittedTypeNames.ParseError}({CombineExpr("path", fieldWire)}, {Quote(failure.Code)}{message}));");
                }
            }
        }

        foreach (var check in crossFieldChecks)
        {
            var gate = check.Reads.Count == 0 ? "true" : string.Join(" && ", check.Reads.OrderBy(r => r, StringComparer.Ordinal).Select(OkVar));
            var condition = owner.Condition(check);
            var failure = check.Declared.RecordFailure(check.Core);
            var message = failure.Message is null ? "" : $", {Quote(failure.Message)}";
            sb.AppendLine($"        if (!draft && {gate} && !({condition})) errors.Add(new {EmittedTypeNames.ParseError}(path, {Quote(failure.Code)}{message}));");
        }

        var ctorArgs = string.Join(", ", fields.Select(f => CSharpSpelling.EscapeCSharpIdentifier(f.Name)));
        sb.AppendLine($"        return errors.Count == 0 ? draft ? default : {EmittedTypeNames.ParseResult}.Success<{resultType}>(new {resultType}({ctorArgs})) : {EmittedTypeNames.ParseResult}.Failure<{resultType}>(errors);");
        sb.AppendLine("    }");
        return sb.ToString();
    }

    private static void EmitFieldBinding(
        StringBuilder sb,
        BoundField field,
        Registry registry,
        HashSet<string> typeParams,
        Func<BoundTypeRef, string> render,
        bool flagConsumed,
        string? initStateName = null,
        string? initStateExpr = null)
    {
        const string ind = "        ";
        var ctr = new Ctr();
        var local = CSharpSpelling.EscapeCSharpIdentifier(field.Name);
        var wireName = registry.WireName(field.Name);
        var csType = render(field.Type);
        var rawVar = "__raw_" + field.Name;
        var pathExpr = CombineExpr("path", wireName);
        var redact = registry.ShouldRedact(field.Tags);
        var isOptional = IsOption(field.Type);
        flagConsumed |= isOptional || initStateExpr is not null;
        var ok = flagConsumed ? OkVar(field.Name) : "_";

        sb.AppendLine($"{ind}// {field.Name}");
        sb.AppendLine($"{ind}{csType} {local} = default!;");
        if (flagConsumed)
            sb.AppendLine($"{ind}bool {ok} = false;");

        if (isOptional)
        {
            sb.AppendLine($"{ind}bool __has_{field.Name} = map.TryGetValue({Quote(wireName)}, out object? {rawVar}) && !{NullExpr(rawVar)};");
            var innerType = field.Type.Arguments[0];
            var innerCs = render(innerType);
            sb.AppendLine($"{ind}if (!__has_{field.Name}) {{ {local} = {EmittedTypeNames.Option}.None<{innerCs}>(); {ok} = true; }}");
            sb.AppendLine($"{ind}else if ({EmittedTypeNames.TrulicJson}.TryUnwrapHostValue<{csType}>({rawVar}, out {csType} __hv_{field.Name})) {{ {local} = __hv_{field.Name}; {ok} = true; }}");
            sb.AppendLine($"{ind}else");
            sb.AppendLine($"{ind}{{");
            sb.AppendLine($"{ind}    {innerCs} __opt_{field.Name} = default!;");
            EmitParseValue(sb, ind + "    ", rawVar, pathExpr, innerType, $"__opt_{field.Name}",
                registry, typeParams, render, redact, okFlag: ok, ctr);
            if (TypeContainsRecordOrUnion(innerType.Type, registry.Analysis, includeTypeParameters: false))
                sb.AppendLine($"{ind}    if ({ok} && !draft) {local} = {EmittedTypeNames.Option}.Some<{innerCs}>(__opt_{field.Name});");
            else if (TypeContainsTypeParameter(innerType.Type, typeParams))
                sb.AppendLine($"{ind}    if ({ok}) {{ if (!draft || typeof({innerCs}).IsValueType || !object.ReferenceEquals(__opt_{field.Name}, null)) {local} = {EmittedTypeNames.Option}.Some<{innerCs}>(__opt_{field.Name}); else {ok} = false; }}");
            else
                sb.AppendLine($"{ind}    if ({ok}) {local} = {EmittedTypeNames.Option}.Some<{innerCs}>(__opt_{field.Name});");
            sb.AppendLine($"{ind}}}");
            return;
        }

        if (registry.IsOptionAlias(field.Type))
        {
            var optPresentVar = "__present_" + field.Name;
            sb.AppendLine($"{ind}bool {optPresentVar} = map.TryGetValue({Quote(wireName)}, out object? {rawVar});");
            sb.AppendLine($"{ind}if (!{optPresentVar} && draft) {{ }}");
            sb.AppendLine($"{ind}else if ({optPresentVar} && {EmittedTypeNames.TrulicJson}.TryUnwrapHostValue<{csType}>({rawVar}, out {csType} __hv_{field.Name})) {{ {local} = __hv_{field.Name}; {ok} = true; }}");
            sb.AppendLine($"{ind}else");
            sb.AppendLine($"{ind}{{");
            EmitParseValue(sb, ind + "    ", $"({optPresentVar} ? {rawVar} : null)", pathExpr, field.Type, local,
                registry, typeParams, render, redact, okFlag: ok, ctr);
            sb.AppendLine($"{ind}}}");
            return;
        }

        var isTypeParam = field.Type.Arity == 0 && typeParams.Contains(field.Type.Head);
        var presentVar = "__present_" + field.Name;
        sb.AppendLine($"{ind}bool {presentVar} = map.TryGetValue({Quote(wireName)}, out object? {rawVar});");
        sb.AppendLine($"{ind}bool __has_{field.Name} = {presentVar} && !{NullExpr(rawVar)};");
        if (isTypeParam)
        {
            sb.AppendLine($"{ind}if (!__has_{field.Name})");
            sb.AppendLine($"{ind}{{");
            sb.AppendLine($"{ind}    if ({EmittedTypeNames.TrulicJson}.AllowsNullArgument<{csType}>())");
            sb.AppendLine($"{ind}    {{");
            sb.AppendLine($"{ind}        if (!draft || {presentVar})");
            sb.AppendLine($"{ind}        {{");
            EmitParseValue(sb, ind + "            ", $"({presentVar} ? {rawVar} : null)", pathExpr, field.Type, local,
                registry, typeParams, render, redact, okFlag: ok, ctr);
            sb.AppendLine($"{ind}        }}");
            sb.AppendLine($"{ind}    }}");
            sb.AppendLine($"{ind}    else if (!draft || {presentVar}) errors.Add(new {EmittedTypeNames.ParseError}({pathExpr}, \"MissingRequired\"));");
            sb.AppendLine($"{ind}}}");
        }
        else if (initStateExpr is not null)
        {
            sb.AppendLine($"{ind}if (!__has_{field.Name})");
            sb.AppendLine($"{ind}{{");
            sb.AppendLine($"{ind}    if (__restoreToken is null && !{presentVar}) {{ {local} = {initStateExpr}; {ok} = true; }}");
            sb.AppendLine($"{ind}    else if (!draft || {presentVar}) errors.Add(new {EmittedTypeNames.ParseError}({pathExpr}, \"MissingRequired\"));");
            sb.AppendLine($"{ind}}}");
        }
        else
        {
            sb.AppendLine($"{ind}if (!__has_{field.Name}) {{ if (!draft || {presentVar}) errors.Add(new {EmittedTypeNames.ParseError}({pathExpr}, \"MissingRequired\")); }}");
        }
        sb.AppendLine($"{ind}else if ({EmittedTypeNames.TrulicJson}.TryUnwrapHostValue<{csType}>({rawVar}, out {csType} __hv_{field.Name})) {{ {local} = __hv_{field.Name}; {ok} = true; }}");
        sb.AppendLine($"{ind}else");
        sb.AppendLine($"{ind}{{");
        EmitParseValue(sb, ind + "    ", rawVar, pathExpr, field.Type, local,
            registry, typeParams, render, redact, okFlag: ok, ctr);
        sb.AppendLine($"{ind}}}");
        if (initStateExpr is not null)
        {
            sb.AppendLine($"{ind}if ({ok} && __restoreToken is null && !{CommonEmitter.RuntimeEquality}.AreEqual<{csType}>({local}, {initStateExpr})) {{ errors.Add(new {EmittedTypeNames.ParseError}({pathExpr}, \"InvalidInitialState\", {Quote($"Expected initial state '{initStateName}'")})); {ok} = false; }}");
        }
    }

    internal static string EmitValueParser(
        BoundTypeRef type, Registry registry, bool redact,
        IReadOnlyList<string>? typeParams = null, Func<string, string?>? substituteTypeParameter = null)
    {
        typeParams ??= [];
        string Render(BoundTypeRef t) => registry.Render(t, substituteTypeParameter);
        var resultType = Render(type);
        var delegateParams = string.Concat(typeParams.Select(tp =>
            $", {EmittedFrameworkTypeNames.Func}<object?, string, bool, {EmittedTypeNames.ParseResult}<{substituteTypeParameter?.Invoke(tp) ?? tp}>> {DelegateName(tp)}"));
        var sb = new StringBuilder();
        sb.AppendLine($"    internal static {EmittedTypeNames.ParseResult}<{resultType}> ParseValue(object? input, string path, bool draft{delegateParams}, {EmittedTypeNames.RestorationToken}? __restoreToken = null)");
        sb.AppendLine("    {");
        sb.AppendLine($"        {EmittedFrameworkTypeNames.List}<{EmittedTypeNames.ParseError}> errors = new {EmittedFrameworkTypeNames.List}<{EmittedTypeNames.ParseError}>();");
        sb.AppendLine($"        {resultType} value = default!;");
        sb.AppendLine("        bool ok = false;");
        if (registry.IsOptionAlias(type))
        {
            EmitParseValue(sb, "        ", "input", "path", type, "value", registry,
                new HashSet<string>(typeParams, StringComparer.Ordinal), Render, redact, "ok", new Ctr());
        }
        else
        {
            sb.AppendLine($"        if ({NullExpr("input")}){NullElementBranch(type, Render, "value", "ok", "path")}");
            sb.AppendLine("        else");
            sb.AppendLine("        {");
            EmitParseValue(sb, "            ", "input", "path", type, "value", registry,
                new HashSet<string>(typeParams, StringComparer.Ordinal), Render, redact, "ok", new Ctr());
            sb.AppendLine("        }");
        }
        sb.AppendLine("        if (draft && errors.Count == 0 && !ok) return default;");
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
        StringBuilder sb, string ind, string rawExpr, string pathExpr, BoundTypeRef type,
        string assignTo, Registry registry, HashSet<string> typeParams,
        Func<BoundTypeRef, string> render,
        bool redact, string okFlag, Ctr ctr)
    {
        var t = ctr.Next();

        // Type parameter (generic) — defer to the threaded element parser.
        if (typeParams.Contains(type.Head))
        {
            var tpCs = render(type);
            sb.AppendLine($"{ind}{EmittedTypeNames.ParseResult}<{tpCs}> __r{t} = {DelegateName(type.Head)}({rawExpr}, {pathExpr}, draft);");
            sb.AppendLine($"{ind}if (!draft && !__r{t}.IsSuccess && __r{t}.Errors.Count == 0) throw new {EmittedFrameworkTypeNames.InvalidOperationException}(\"The element parser returned no result.\");");
            EmitMerge(sb, ind, $"__r{t}", assignTo, okFlag, redact, t);
            return;
        }

        if (Registry.IsBuiltIn(type, "List") && type.Arity == 1)
        {
            EmitListParse(sb, ind, rawExpr, pathExpr, type.Arguments[0], assignTo, registry, typeParams, render, redact, okFlag, ctr);
            return;
        }
        if (Registry.IsBuiltIn(type, MapEntry.TypeName) && type.Arity == 2)
        {
            sb.AppendLine($"{ind}if (!{EmittedTypeNames.ParseSupportClass}.AsMap({rawExpr}, out {EmittedFrameworkTypeNames.IReadOnlyDictionary}<string, object?> __pair{t})) errors.Add(new {EmittedTypeNames.ParseError}({pathExpr}, \"InvalidFormat\"));");
            sb.AppendLine($"{ind}else");
            sb.AppendLine($"{ind}{{");
            for (var i = 0; i < MapEntry.FieldNames.Count; i++)
            {
                var name = MapEntry.FieldNames[i];
                var part = type.Arguments[i];
                var raw = $"__raw{name}{t}";
                var field = $"__{name}{t}";
                var ok = $"__{name}Ok{t}";
                var path = CombineExpr(pathExpr, name);
                sb.AppendLine($"{ind}    {render(part)} {field} = default!;");
                sb.AppendLine($"{ind}    bool {ok} = false;");
                sb.AppendLine($"{ind}    bool __has{name}{t} = __pair{t}.TryGetValue({Quote(name)}, out object? {raw});");
                sb.AppendLine($"{ind}    if (!draft || __has{name}{t})");
                sb.AppendLine($"{ind}    {{");
                sb.AppendLine($"{ind}        if ({NullExpr(raw)} && !{EmittedTypeNames.TrulicJson}.AllowsNullArgument<{render(part)}>()) errors.Add(new {EmittedTypeNames.ParseError}({path}, \"MissingRequired\"));");
                sb.AppendLine($"{ind}        else");
                sb.AppendLine($"{ind}        {{");
                EmitParseValue(sb, ind + "            ", raw, path, part, field, registry, typeParams, render, redact, ok, ctr);
                sb.AppendLine($"{ind}        }}");
                sb.AppendLine($"{ind}    }}");
            }
            sb.AppendLine($"{ind}    if (__KeyOk{t} && __ValueOk{t}) {{ if (!draft) {assignTo} = new {render(type)}(__Key{t}, __Value{t}); {okFlag} = true; }}");
            sb.AppendLine($"{ind}}}");
            return;
        }
        if (Registry.IsBuiltIn(type, "Map") && type.Arity == 2)
        {
            var (key, value) = (type.Arguments[0], type.Arguments[1]);
            EmitMapParse(sb, ind, rawExpr, pathExpr, key, value, assignTo, registry, typeParams, render, redact, okFlag, ctr);
            return;
        }
        if (IsOption(type))
        {
            var inner = type.Arguments[0];
            var innerCs = render(inner);
            sb.AppendLine($"{ind}{innerCs} __inopt{t} = default!;");
            sb.AppendLine($"{ind}bool __inok{t} = false;");
            EmitParseValue(sb, ind, rawExpr, pathExpr, inner, $"__inopt{t}", registry, typeParams, render, redact, $"__inok{t}", ctr);
            if (TypeContainsRecordOrUnion(inner.Type, registry.Analysis, includeTypeParameters: false))
                sb.AppendLine($"{ind}if (__inok{t}) {{ if (!draft) {assignTo} = {EmittedTypeNames.Option}.Some<{innerCs}>(__inopt{t}); {okFlag} = true; }}");
            else if (TypeContainsTypeParameter(inner.Type, typeParams))
                sb.AppendLine($"{ind}if (__inok{t}) {{ if (!draft || typeof({innerCs}).IsValueType || !object.ReferenceEquals(__inopt{t}, null)) {{ {assignTo} = {EmittedTypeNames.Option}.Some<{innerCs}>(__inopt{t}); {okFlag} = true; }} }}");
            else
                sb.AppendLine($"{ind}if (__inok{t}) {{ {assignTo} = {EmittedTypeNames.Option}.Some<{innerCs}>(__inopt{t}); {okFlag} = true; }}");
            return;
        }

        if (registry.TryParser(type, out var parser, render))
        {
            var targetCs = render(type);
            var elemDelegates = "";
            if (parser.Arity > 0 && type.Arity > 0)
            {
                if (!TryBuildElementParsers(type, registry, render, out elemDelegates, typeParams, ctr))
                {
                    sb.AppendLine($"#error Trulic: cannot generate a parser for generic field type '{type.Head}' with an unsupported type argument");
                    sb.AppendLine($"{ind}errors.Add(new {EmittedTypeNames.ParseError}({pathExpr}, \"InvalidFormat\"));");
                    return;
                }
            }
            var acceptsExisting = AcceptsExistingChild(type, registry);
            var bodyInd = acceptsExisting ? ind + "    " : ind;
            if (acceptsExisting)
            {
                sb.AppendLine($"{ind}if ({rawExpr} is {targetCs} __existing{t}) {{ {EmittedTypeNames.EntryVerify}.Value(__existing{t}); {assignTo} = __existing{t}; {okFlag} = true; }}");
                sb.AppendLine($"{ind}else");
                sb.AppendLine($"{ind}{{");
            }
            if (parser.IsExternal)
            {
                var p = ctr.Next();
                sb.AppendLine($"{bodyInd}if (__restoreToken is not null)");
                sb.AppendLine($"{bodyInd}{{");
                sb.AppendLine($"{bodyInd}    {EmittedTypeNames.ParseResult}<{targetCs}> __rr{t} = {parser.CSharpType}.__RestoreAt({rawExpr}, {pathExpr}, __restoreToken{elemDelegates});");
                EmitMerge(sb, bodyInd + "    ", $"__rr{t}", assignTo, okFlag, redact, t + "r");
                sb.AppendLine($"{bodyInd}}}");
                sb.AppendLine($"{bodyInd}else if ({EmittedTypeNames.TrulicJson}.TryParseExternal<{targetCs}>({rawExpr}, {pathExpr}, draft, __raw{p} => {parser.CSharpType}.Parse(__raw{p}{elemDelegates}), __raw{p} => {parser.CSharpType}.ParseInput(__raw{p}{elemDelegates}), out {targetCs} __ev{t}, out {EmittedFrameworkTypeNames.IReadOnlyList}<{EmittedTypeNames.ParseError}>? __ee{t})) {{ {assignTo} = __ev{t}; {okFlag} = true; }}");
                sb.AppendLine(redact
                    ? $"{bodyInd}else if (__ee{t} is not null) {{ foreach ({EmittedTypeNames.ParseError} __e{t} in __ee{t}) errors.Add({EmittedTypeNames.ParseSupportClass}.Redact(__e{t})); }}"
                    : $"{bodyInd}else if (__ee{t} is not null) {{ foreach ({EmittedTypeNames.ParseError} __e{t} in __ee{t}) errors.Add(__e{t}); }}");
            }
            else
            {
                sb.AppendLine($"{bodyInd}{EmittedTypeNames.ParseResult}<{targetCs}> __r{t} = __restoreToken is not null ? {parser.CSharpType}.__RestoreAt({rawExpr}, {pathExpr}, __restoreToken{elemDelegates}) : {parser.CSharpType}.ParseAt({rawExpr}, {pathExpr}, draft{elemDelegates});");
                EmitMerge(sb, bodyInd, $"__r{t}", assignTo, okFlag, redact, t);
            }
            if (acceptsExisting)
                sb.AppendLine($"{ind}}}");
            return;
        }

        // Built-in scalar.
        if (type.Type?.Identity is BoundTypeIdentity.BuiltIn
            && ParserSurface.TryScalarSupport(type.Head, out var tryMethod, out var scalarCs))
        {
            var failMeta = redact
                ? ""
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
        StringBuilder sb, string ind, string rawExpr, string pathExpr, BoundTypeRef elem,
        string assignTo, Registry registry, HashSet<string> typeParams, Func<BoundTypeRef, string> render,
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
        if (registry.IsOptionAlias(elem))
        {
            EmitParseValue(sb, ind + "        ", $"__list{t}[__i{t}]", $"__elemPath{t}", elem, $"__elem{t}", registry, typeParams, render, redact, $"__elemOk{t}", ctr);
        }
        else if (elem.Arity == 0 && typeParams.Contains(elem.Head))
        {
            sb.AppendLine($"{ind}        if ({NullExpr($"__list{t}[__i{t}]")} && !{EmittedTypeNames.TrulicJson}.AllowsNullArgument<{elemCs}>()) errors.Add(new {EmittedTypeNames.ParseError}(__elemPath{t}, \"MissingRequired\"));");
            sb.AppendLine($"{ind}        else");
            sb.AppendLine($"{ind}        {{");
            EmitParseValue(sb, ind + "            ", $"__list{t}[__i{t}]", $"__elemPath{t}", elem, $"__elem{t}", registry, typeParams, render, redact, $"__elemOk{t}", ctr);
            sb.AppendLine($"{ind}        }}");
        }
        else
        {
            sb.AppendLine($"{ind}        if ({NullExpr($"__list{t}[__i{t}]")}){NullElementBranch(elem, render, $"__elem{t}", $"__elemOk{t}", "__elemPath" + t)}");
            sb.AppendLine($"{ind}        else");
            sb.AppendLine($"{ind}        {{");
            EmitParseValue(sb, ind + "            ", $"__list{t}[__i{t}]", $"__elemPath{t}", elem, $"__elem{t}", registry, typeParams, render, redact, $"__elemOk{t}", ctr);
            sb.AppendLine($"{ind}        }}");
        }
        if (TypeContainsRecordOrUnion(elem.Type, registry.Analysis, includeTypeParameters: false))
        {
            sb.AppendLine($"{ind}        if (__elemOk{t}) {{ if (!draft) __acc{t}.Add(__elem{t}); }} else __listOk{t} = false;");
            sb.AppendLine($"{ind}    }}");
            sb.AppendLine($"{ind}    if (__listOk{t}) {{ if (!draft) {assignTo} = {EmittedTypeNames.TrulicList}.Of<{elemCs}>(__acc{t}.ToArray()); {okFlag} = true; }}");
        }
        else if (TypeContainsTypeParameter(elem.Type, typeParams))
        {
            sb.AppendLine($"{ind}        if (__elemOk{t}) {{ if (!draft || typeof({elemCs}).IsValueType || !object.ReferenceEquals(__elem{t}, null)) __acc{t}.Add(__elem{t}); else __listOk{t} = false; }} else __listOk{t} = false;");
            sb.AppendLine($"{ind}    }}");
            sb.AppendLine($"{ind}    if (__listOk{t}) {{ {assignTo} = {EmittedTypeNames.TrulicList}.Of<{elemCs}>(__acc{t}.ToArray()); {okFlag} = true; }}");
        }
        else
        {
            sb.AppendLine($"{ind}        if (__elemOk{t}) __acc{t}.Add(__elem{t}); else __listOk{t} = false;");
            sb.AppendLine($"{ind}    }}");
            sb.AppendLine($"{ind}    if (__listOk{t}) {{ {assignTo} = {EmittedTypeNames.TrulicList}.Of<{elemCs}>(__acc{t}.ToArray()); {okFlag} = true; }}");
        }
        sb.AppendLine($"{ind}}}");
    }

    private static bool StructuredKey(BoundTypeRef keyType, Registry registry) =>
        keyType.Type is { } bound
        && registry.Analysis.ResolveBaseType(bound)?.Base is { Identity: BoundTypeIdentity.Declared } resolved
        && registry.Analysis.DeclarationOf(resolved)?.Kind is TypeDeclarationKind.Shape or TypeDeclarationKind.Union or TypeDeclarationKind.Error;

    private static void EmitMapParse(
        StringBuilder sb, string ind, string rawExpr, string pathExpr, BoundTypeRef keyType, BoundTypeRef valType,
        string assignTo, Registry registry, HashSet<string> typeParams, Func<BoundTypeRef, string> render,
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
        sb.AppendLine($"{ind}    foreach (string __k{t} in {EmittedFrameworkTypeNames.LinqEnumerable}.OrderBy<string, string>(__srcMap{t}.Keys, (string __kk{t}) => __kk{t}, {CSharpSpelling.OrderingComparer("string")}))");
        sb.AppendLine($"{ind}    {{");
        var entryPathExpr = redact
            ? pathExpr
            : $"{EmittedTypeNames.ParseSupportClass}.Key({pathExpr}, __k{t})";
        sb.AppendLine($"{ind}        string __entryPath{t} = {entryPathExpr};");
        sb.AppendLine($"{ind}        {keyCs} __key{t} = default!;");
        sb.AppendLine($"{ind}        bool __keyOk{t} = false;");
        var keyRaw = StructuredKey(keyType, registry)
            ? $"{EmittedTypeNames.ParseSupportClass}.KeyValue(__k{t})"
            : $"(object?)__k{t}";
        EmitParseValue(sb, ind + "        ", keyRaw, $"__entryPath{t}", keyType, $"__key{t}", registry, typeParams, render, redact, $"__keyOk{t}", ctr);
        sb.AppendLine($"{ind}        {valCs} __val{t} = default!;");
        sb.AppendLine($"{ind}        bool __valOk{t} = false;");
        sb.AppendLine($"{ind}        object? __rawVal{t} = __srcMap{t}[__k{t}];");
        if (registry.IsOptionAlias(valType))
        {
            EmitParseValue(sb, ind + "        ", $"__rawVal{t}", $"__entryPath{t}", valType, $"__val{t}", registry, typeParams, render, redact, $"__valOk{t}", ctr);
        }
        else if (valType.Arity == 0 && typeParams.Contains(valType.Head))
        {
            sb.AppendLine($"{ind}        if ({NullExpr($"__rawVal{t}")} && !{EmittedTypeNames.TrulicJson}.AllowsNullArgument<{valCs}>()) errors.Add(new {EmittedTypeNames.ParseError}(__entryPath{t}, \"MissingRequired\"));");
            sb.AppendLine($"{ind}        else");
            sb.AppendLine($"{ind}        {{");
            EmitParseValue(sb, ind + "            ", $"__rawVal{t}", $"__entryPath{t}", valType, $"__val{t}", registry, typeParams, render, redact, $"__valOk{t}", ctr);
            sb.AppendLine($"{ind}        }}");
        }
        else
        {
            sb.AppendLine($"{ind}        if ({NullExpr($"__rawVal{t}")}){NullElementBranch(valType, render, $"__val{t}", $"__valOk{t}", "__entryPath" + t)}");
            sb.AppendLine($"{ind}        else");
            sb.AppendLine($"{ind}        {{");
            EmitParseValue(sb, ind + "            ", $"__rawVal{t}", $"__entryPath{t}", valType, $"__val{t}", registry, typeParams, render, redact, $"__valOk{t}", ctr);
            sb.AppendLine($"{ind}        }}");
        }
        if (TypeContainsRecordOrUnion(keyType.Type, registry.Analysis, includeTypeParameters: false)
            || TypeContainsRecordOrUnion(valType.Type, registry.Analysis, includeTypeParameters: false))
        {
            sb.AppendLine($"{ind}        if (__keyOk{t} && __valOk{t}) {{ if (!draft) __pairs{t}.Add(new {EmittedFrameworkTypeNames.KeyValuePair}<{keyCs}, {valCs}>(__key{t}, __val{t})); }} else __mapOk{t} = false;");
            sb.AppendLine($"{ind}    }}");
            sb.AppendLine($"{ind}    if (__mapOk{t}) {{ if (!draft) {{ {EmittedTypeNames.TrulicMap}<{keyCs}, {valCs}> __mb{t} = {EmittedTypeNames.TrulicMap}.Empty<{keyCs}, {valCs}>(); foreach ({EmittedFrameworkTypeNames.KeyValuePair}<{keyCs}, {valCs}> __p{t} in __pairs{t}) __mb{t} = __mb{t}.Set(__p{t}.Key, __p{t}.Value); {assignTo} = __mb{t}; }} {okFlag} = true; }}");
        }
        else if (TypeContainsTypeParameter(keyType.Type, typeParams) || TypeContainsTypeParameter(valType.Type, typeParams))
        {
            sb.AppendLine($"{ind}        if (__keyOk{t} && __valOk{t} && (!draft || ((typeof({keyCs}).IsValueType || !object.ReferenceEquals(__key{t}, null)) && (typeof({valCs}).IsValueType || !object.ReferenceEquals(__val{t}, null))))) __pairs{t}.Add(new {EmittedFrameworkTypeNames.KeyValuePair}<{keyCs}, {valCs}>(__key{t}, __val{t})); else __mapOk{t} = false;");
            sb.AppendLine($"{ind}    }}");
            sb.AppendLine($"{ind}    if (__mapOk{t}) {{ {EmittedTypeNames.TrulicMap}<{keyCs}, {valCs}> __mb{t} = {EmittedTypeNames.TrulicMap}.Empty<{keyCs}, {valCs}>(); foreach ({EmittedFrameworkTypeNames.KeyValuePair}<{keyCs}, {valCs}> __p{t} in __pairs{t}) __mb{t} = __mb{t}.Set(__p{t}.Key, __p{t}.Value); {assignTo} = __mb{t}; {okFlag} = true; }}");
        }
        else
        {
            sb.AppendLine($"{ind}        if (__keyOk{t} && __valOk{t}) __pairs{t}.Add(new {EmittedFrameworkTypeNames.KeyValuePair}<{keyCs}, {valCs}>(__key{t}, __val{t})); else __mapOk{t} = false;");
            sb.AppendLine($"{ind}    }}");
            sb.AppendLine($"{ind}    if (__mapOk{t}) {{ {EmittedTypeNames.TrulicMap}<{keyCs}, {valCs}> __mb{t} = {EmittedTypeNames.TrulicMap}.Empty<{keyCs}, {valCs}>(); foreach ({EmittedFrameworkTypeNames.KeyValuePair}<{keyCs}, {valCs}> __p{t} in __pairs{t}) __mb{t} = __mb{t}.Set(__p{t}.Key, __p{t}.Value); {assignTo} = __mb{t}; {okFlag} = true; }}");
        }
        sb.AppendLine($"{ind}}}");
    }

    private static bool TryBuildElementParsers(
        BoundTypeRef type, Registry registry, Func<BoundTypeRef, string> render, out string args,
        HashSet<string>? typeParams = null, Ctr? ctr = null)
    {
        ctr ??= new Ctr();
        var sb = new StringBuilder();
        foreach (var arg in type.Arguments)
        {
            if (!TryBuildElementParser(arg, registry, render, out var expr, typeParams, ctr))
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
        BoundTypeRef arg, Registry registry, Func<BoundTypeRef, string> render, out string expr,
        HashSet<string>? typeParams, Ctr ctr)
    {
        if (arg.Arity == 0 && typeParams is not null && typeParams.Contains(arg.Head))
        {
            expr = DelegateName(arg.Head);
            return true;
        }
        var cs = render(arg);
        if (registry.TryParser(arg, out var parser, render))
        {
            var nested = "";
            if (parser.Arity > 0 && arg.Arity > 0)
            {
                if (!TryBuildElementParsers(arg, registry, render, out nested, typeParams, ctr))
                {
                    expr = "";
                    return false;
                }
            }
            if (parser.IsExternal)
            {
                var p = ctr.Next();
                if (AcceptsExistingChild(arg, registry))
                {
                    expr = $"(object? __o{p}, string __p{p}, bool __d{p}) => {{ if (__o{p} is {cs} __ex{p}) {{ {EmittedTypeNames.EntryVerify}.Value(__ex{p}); return {EmittedTypeNames.ParseResult}.Success<{cs}>(__ex{p}); }} return __restoreToken is not null ? {parser.CSharpType}.__RestoreAt(__o{p}, __p{p}, __restoreToken{nested}) : {EmittedTypeNames.TrulicJson}.ParseExternal<{cs}>(__o{p}, __p{p}, __d{p}, __r{p} => {parser.CSharpType}.Parse(__r{p}{nested}), __r{p} => {parser.CSharpType}.ParseInput(__r{p}{nested})); }}";
                }
                else
                {
                    expr = $"(object? __o{p}, string __p{p}, bool __d{p}) => __restoreToken is not null ? {parser.CSharpType}.__RestoreAt(__o{p}, __p{p}, __restoreToken{nested}) : {EmittedTypeNames.TrulicJson}.ParseExternal<{cs}>(__o{p}, __p{p}, __d{p}, __r{p} => {parser.CSharpType}.Parse(__r{p}{nested}), __r{p} => {parser.CSharpType}.ParseInput(__r{p}{nested}))";
                }
                return true;
            }
            var q = ctr.Next();
            var callRestore = parser.Arity == 0 || arg.Arity == 0
                ? $"{parser.CSharpType}.__RestoreAt(__o{q}, __p{q}, __restoreToken)"
                : $"{parser.CSharpType}.__RestoreAt(__o{q}, __p{q}, __restoreToken{nested})";
            var callParse = parser.Arity == 0 || arg.Arity == 0
                ? $"{parser.CSharpType}.ParseAt(__o{q}, __p{q}, __d{q})"
                : $"{parser.CSharpType}.ParseAt(__o{q}, __p{q}, __d{q}{nested})";
            if (AcceptsExistingChild(arg, registry))
            {
                expr = $"(object? __o{q}, string __p{q}, bool __d{q}) => {{ if (__o{q} is {cs} __ex{q}) {{ {EmittedTypeNames.EntryVerify}.Value(__ex{q}); return {EmittedTypeNames.ParseResult}.Success<{cs}>(__ex{q}); }} return __restoreToken is not null ? {callRestore} : {callParse}; }}";
            }
            else
            {
                expr = $"(object? __o{q}, string __p{q}, bool __d{q}) => __restoreToken is not null ? {callRestore} : {callParse}";
            }
            return true;
        }
        if (arg.Type?.Identity is BoundTypeIdentity.BuiltIn
            && ParserSurface.TryScalarSupport(arg.Head, out var tryMethod, out var scalarCs))
        {
            var s = ctr.Next();
            expr = tryMethod == InstantTryMethod
                ? $"(object? __o{s}, string __p{s}, bool __d{s}) => {EmittedTypeNames.ParseSupportClass}.{tryMethod}(__o{s}, out {scalarCs} __sv{s}, out string __sc{s}) "
                    + $"? {EmittedTypeNames.ParseResult}.Success<{cs}>(__sv{s}) : {EmittedTypeNames.ParseResult}.Failure<{cs}>(new {EmittedTypeNames.ParseError}(__p{s}, __sc{s}))"
                : $"(object? __o{s}, string __p{s}, bool __d{s}) => {EmittedTypeNames.ParseSupportClass}.{tryMethod}(__o{s}, out {scalarCs} __sv{s}) "
                    + $"? {EmittedTypeNames.ParseResult}.Success<{cs}>(__sv{s}) : {EmittedTypeNames.ParseResult}.Failure<{cs}>(new {EmittedTypeNames.ParseError}(__p{s}, \"InvalidFormat\"))";
            return true;
        }
        expr = "";
        return false;
    }

    private const string CaseTag = "case";

    private const string CaseValue = "value";

    private static string EmitTypeUnion(BoundUnionDecl decl, Registry registry)
    {
        var name = decl.Name;
        var names = GenericParameterEmission.For(decl);
        var typeParams = GenericParameterEmission.EmittedNames(decl);
        var tpDecl = GenericParameterEmission.TypeParameterList(decl.TypeParameters, names);
        var resultType = $"{name}{tpDecl}";
        var tpSet = new HashSet<string>(decl.TypeParameters, StringComparer.Ordinal);
        var factoryOwner = FactoryOwner(registry, name, tpDecl);
        var delegateParams = string.Concat(decl.TypeParameters
            .Select(tp => $", {EmittedFrameworkTypeNames.Func}<object?, string, bool, {EmittedTypeNames.ParseResult}<{GenericParameterEmission.Emitted(names, tp)}>> {DelegateName(tp)}"));
        var delegateArgs = string.Concat(decl.TypeParameters.Select(tp => $", {DelegateName(tp)}"));
        var available = string.Join(", ", decl.TypeCases.Select(typeCase => typeCase.CaseName).Concat(decl.Variants.Select(v => v.Name)));
        var unknownTag = $"errors.Add(new {EmittedTypeNames.ParseError}(path, \"UnknownUnionTag\", null, new {EmittedFrameworkTypeNames.Dictionary}<string, string> {{ [\"availableTags\"] = {Quote(available)} }}));";

        var governed = decl.Transitions is not null;
        var initState = decl.Transitions?.InitState;
        var sb = new StringBuilder();
        EmitEntryPoints(sb, resultType, $"{EmittedFrameworkTypeNames.IReadOnlyDictionary}<string, object?>", delegateParams, delegateArgs, typeParams);
        sb.AppendLine();
        sb.AppendLine($"    internal static {EmittedTypeNames.ParseResult}<{resultType}> ParseAt(object? input, string path, bool draft{delegateParams}) => __ParseCore(input, path, draft, null{delegateArgs});");
        sb.AppendLine();
        sb.AppendLine($"    private static {EmittedTypeNames.ParseResult}<{resultType}> __ParseCore(object? input, string path, bool draft, {EmittedTypeNames.RestorationToken}? __restoreToken{delegateParams})");
        sb.AppendLine("    {");
        sb.AppendLine($"        {EmittedFrameworkTypeNames.List}<{EmittedTypeNames.ParseError}> errors = new {EmittedFrameworkTypeNames.List}<{EmittedTypeNames.ParseError}>();");
        if (governed && initState is null)
            sb.AppendLine($"        if (__restoreToken is null) {{ errors.Add(new {EmittedTypeNames.ParseError}(path, \"CreationNotAllowed\", {Quote($"'{name}' declares no initial state for creation")})); return {EmittedTypeNames.ParseResult}.Failure<{resultType}>(errors); }}");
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
            sb.AppendLine($"            case {Quote(typeCase.CaseName)}:");
            sb.AppendLine("            {");
            if (governed && initState is not null && !string.Equals(typeCase.CaseName, initState, StringComparison.Ordinal))
                sb.AppendLine($"                if (__restoreToken is null) {{ errors.Add(new {EmittedTypeNames.ParseError}(path, \"InvalidInitialState\", {Quote($"Expected initial state '{initState}'")})); return {EmittedTypeNames.ParseResult}.Failure<{resultType}>(errors); }}");
            sb.AppendLine($"                {caseType} __value = default!;");
            if (registry.IsOptionAlias(typeCase))
            {
                sb.AppendLine("                if (!__present && draft) { }");
                sb.AppendLine("                else");
                sb.AppendLine("                {");
                EmitParseValue(sb, "                    ", "(__present ? __raw : null)", "__vp", typeCase, "__value",
                    registry, tpSet, type => registry.Render(type), redact: false, "_", ctr);
                sb.AppendLine("                }");
            }
            else
            {
                sb.AppendLine(IsOption(typeCase)
                    ? $"                if ({NullExpr("__raw")}) {{ __value = {NoneOf(typeCase, registry)}; }}"
                    : $"                if ({NullExpr("__raw")}) {{ if (!draft || __present) errors.Add(new {EmittedTypeNames.ParseError}(__vp, \"MissingRequired\")); }}");
                sb.AppendLine("                else");
                sb.AppendLine("                {");
                EmitParseValue(sb, "                    ", "__raw", "__vp", typeCase, "__value",
                    registry, tpSet, type => registry.Render(type), redact: false, "_", ctr);
                sb.AppendLine("                }");
            }
            var safeTypeCase = EmittedTypeNames.SafeCaseMethodSuffix(typeCase.CaseName);
            var buildTypeCase = governed ? $"__New_{safeTypeCase}(__value)" : $"new {resultType}(__value)";
            sb.AppendLine($"                return errors.Count == 0 ? draft ? default : {EmittedTypeNames.ParseResult}.Success<{resultType}>({buildTypeCase}) : {EmittedTypeNames.ParseResult}.Failure<{resultType}>(errors);");
            sb.AppendLine("            }");
        }
        foreach (var variant in decl.Variants)
        {
            sb.AppendLine($"            case {Quote(variant.Name)}:");
            sb.AppendLine("            {");
            if (governed && initState is not null && !string.Equals(variant.Name, initState, StringComparison.Ordinal))
                sb.AppendLine($"                if (__restoreToken is null) {{ errors.Add(new {EmittedTypeNames.ParseError}(path, \"InvalidInitialState\", {Quote($"Expected initial state '{initState}'")})); return {EmittedTypeNames.ParseResult}.Failure<{resultType}>(errors); }}");
            if (variant.Fields.Length == 0)
            {
                var unitBuild = governed ? $"__New_{variant.Name}()" : $"{factoryOwner}.{variant.Name}";
                sb.AppendLine($"                return {EmittedTypeNames.ParseResult}.Success<{resultType}>({unitBuild});");
                sb.AppendLine("            }");
                continue;
            }
            sb.AppendLine($"                if (!{EmittedTypeNames.ParseSupportClass}.AsMap(__raw, out {EmittedFrameworkTypeNames.IReadOnlyDictionary}<string, object?> fields)) {{ errors.Add(new {EmittedTypeNames.ParseError}(__vp, \"InvalidFormat\")); return {EmittedTypeNames.ParseResult}.Failure<{resultType}>(errors); }}");
            EmitVariantFieldsParse(sb, variant, "fields", resultType, factoryOwner, registry, tpSet, ctr, governed);
            sb.AppendLine("            }");
        }
        sb.AppendLine("            default:");
        sb.AppendLine($"                {unknownTag}");
        sb.AppendLine($"                return {EmittedTypeNames.ParseResult}.Failure<{resultType}>(errors);");
        sb.AppendLine("        }");
        sb.AppendLine("    }");
        return sb.ToString();
    }

    private static void EmitVariantFieldsParse(
        StringBuilder sb, BoundVariant variant, string mapVar, string resultType, string factoryOwner,
        Registry registry, HashSet<string> tpSet, Ctr ctr, bool governed = false)
    {
        EmitVariantFieldsParseCore(
            sb, variant, mapVar, "__vp", resultType,
            ctorArgs => governed ? $"__New_{variant.Name}({ctorArgs})" : $"{factoryOwner}.{variant.Name}({ctorArgs})",
            registry, tpSet, type => registry.Render(type), ctr);
    }

    internal static string EmitCaseRecordParser(
        BoundVariant variant,
        string resultType,
        string ownerSelf,
        IReadOnlyList<string> typeParams,
        Registry registry,
        Func<string, string?>? substituteTypeParameter,
        bool governed = false,
        string? initState = null)
    {
        string Render(BoundTypeRef t) => registry.Render(t, substituteTypeParameter);
        var tpSet = new HashSet<string>(typeParams, StringComparer.Ordinal);
        var delegateParams = string.Concat(typeParams.Select(tp =>
            $", {EmittedFrameworkTypeNames.Func}<object?, string, bool, {EmittedTypeNames.ParseResult}<{substituteTypeParameter?.Invoke(tp) ?? tp}>> {DelegateName(tp)}"));
        var sb = new StringBuilder();
        sb.AppendLine($"    private static {EmittedTypeNames.ParseResult}<{resultType}> ParseCase(object? input, string path, bool draft, {EmittedTypeNames.RestorationToken}? __restoreToken{delegateParams})");
        sb.AppendLine("    {");
        sb.AppendLine($"        {EmittedFrameworkTypeNames.List}<{EmittedTypeNames.ParseError}> errors = new {EmittedFrameworkTypeNames.List}<{EmittedTypeNames.ParseError}>();");
        if (governed)
        {
            if (initState is null)
                sb.AppendLine($"        if (__restoreToken is null) {{ errors.Add(new {EmittedTypeNames.ParseError}(path, \"CreationNotAllowed\", {Quote($"'{ownerSelf}' declares no initial state for creation")})); return {EmittedTypeNames.ParseResult}.Failure<{resultType}>(errors); }}");
            else if (!string.Equals(variant.Name, initState, StringComparison.Ordinal))
                sb.AppendLine($"        if (__restoreToken is null) {{ errors.Add(new {EmittedTypeNames.ParseError}(path, \"InvalidInitialState\", {Quote($"Expected initial state '{initState}'")})); return {EmittedTypeNames.ParseResult}.Failure<{resultType}>(errors); }}");
        }
        sb.AppendLine($"        if ({NullExpr("input")}) {{ errors.Add(new {EmittedTypeNames.ParseError}(path, \"MissingRequired\")); return {EmittedTypeNames.ParseResult}.Failure<{resultType}>(errors); }}");
        sb.AppendLine($"        if (!{EmittedTypeNames.ParseSupportClass}.AsMap(input, out {EmittedFrameworkTypeNames.IReadOnlyDictionary}<string, object?> map)) {{ errors.Add(new {EmittedTypeNames.ParseError}(path, \"InvalidFormat\")); return {EmittedTypeNames.ParseResult}.Failure<{resultType}>(errors); }}");
        string BuildCase(string ctorArgs)
        {
            if (!governed)
                return $"new {resultType}({ctorArgs})";
            var restoreArgs = ctorArgs.Length == 0 ? "__restoreToken" : $"__restoreToken, {ctorArgs}";
            if (string.Equals(variant.Name, initState, StringComparison.Ordinal))
            {
                var publicCreate = variant.Fields.Length == 0
                    ? $"({resultType}){ownerSelf}.{variant.Name}"
                    : $"({resultType}){ownerSelf}.{variant.Name}({ctorArgs})";
                return $"(__restoreToken is not null ? {ownerSelf}.__RestoreVariant_{variant.Name}({restoreArgs}) : {publicCreate})";
            }
            return $"{ownerSelf}.__RestoreVariant_{variant.Name}({restoreArgs})";
        }
        if (variant.Fields.Length == 0)
        {
            sb.AppendLine($"        return {EmittedTypeNames.ParseResult}.Success<{resultType}>({BuildCase("")});");
        }
        else
        {
            EmitVariantFieldsParseCore(
                sb, variant, "map", "path", resultType,
                BuildCase,
                registry, tpSet, Render, new Ctr(), indent: "        ");
        }
        sb.AppendLine("    }");
        return sb.ToString();
    }

    private static void EmitVariantFieldsParseCore(
        StringBuilder sb,
        BoundVariant variant,
        string mapVar,
        string pathPrefixVar,
        string resultType,
        Func<string, string> buildResult,
        Registry registry,
        HashSet<string> tpSet,
        Func<BoundTypeRef, string> render,
        Ctr ctr,
        string indent = "                ")
    {
        foreach (var f in variant.Fields)
        {
            var fLocal = CSharpSpelling.EscapeCSharpIdentifier(f.Name);
            var wireName = registry.WireName(f.Name);
            var fPath = $"{EmittedTypeNames.ParseSupportClass}.Combine({pathPrefixVar}, {Quote(wireName)})";
            var redact = registry.ShouldRedact(f.Tags);
            var fieldCs = render(f.Type);
            sb.AppendLine($"{indent}{fieldCs} {fLocal} = default!;");
            if (IsOption(f.Type))
            {
                sb.AppendLine($"{indent}{mapVar}.TryGetValue({Quote(wireName)}, out object? __raw_{f.Name});");
                sb.AppendLine($"{indent}if ({NullExpr($"__raw_{f.Name}")}) {{ {fLocal} = {EmittedTypeNames.Option}.None<{render(f.Type.Arguments[0])}>(); }}");
                sb.AppendLine($"{indent}else if ({EmittedTypeNames.TrulicJson}.TryUnwrapHostValue<{fieldCs}>(__raw_{f.Name}, out {fieldCs} __hv_{f.Name})) {{ {fLocal} = __hv_{f.Name}; }}");
                sb.AppendLine($"{indent}else");
                sb.AppendLine($"{indent}{{");
                EmitParseValue(sb, indent + "    ", $"__raw_{f.Name}", fPath, f.Type, fLocal,
                    registry, tpSet, render, redact, "_", ctr);
                sb.AppendLine($"{indent}}}");
            }
            else if (registry.IsOptionAlias(f.Type))
            {
                sb.AppendLine($"{indent}bool __present_{f.Name} = {mapVar}.TryGetValue({Quote(wireName)}, out object? __raw_{f.Name});");
                sb.AppendLine($"{indent}if (!__present_{f.Name} && draft) {{ }}");
                sb.AppendLine($"{indent}else if (__present_{f.Name} && {EmittedTypeNames.TrulicJson}.TryUnwrapHostValue<{fieldCs}>(__raw_{f.Name}, out {fieldCs} __hv_{f.Name})) {{ {fLocal} = __hv_{f.Name}; }}");
                sb.AppendLine($"{indent}else");
                sb.AppendLine($"{indent}{{");
                EmitParseValue(sb, indent + "    ", $"(__present_{f.Name} ? __raw_{f.Name} : null)", fPath, f.Type, fLocal,
                    registry, tpSet, render, redact, "_", ctr);
                sb.AppendLine($"{indent}}}");
            }
            else if (f.Type.Arity == 0 && tpSet.Contains(f.Type.Head))
            {
                sb.AppendLine($"{indent}bool __present_{f.Name} = {mapVar}.TryGetValue({Quote(wireName)}, out object? __raw_{f.Name});");
                sb.AppendLine($"{indent}if ({NullExpr($"__raw_{f.Name}")})");
                sb.AppendLine($"{indent}{{");
                sb.AppendLine($"{indent}    if ({EmittedTypeNames.TrulicJson}.AllowsNullArgument<{fieldCs}>())");
                sb.AppendLine($"{indent}    {{");
                sb.AppendLine($"{indent}        if (!draft || __present_{f.Name})");
                sb.AppendLine($"{indent}        {{");
                EmitParseValue(sb, indent + "            ", $"(__present_{f.Name} ? __raw_{f.Name} : null)", fPath, f.Type, fLocal,
                    registry, tpSet, render, redact, "_", ctr);
                sb.AppendLine($"{indent}        }}");
                sb.AppendLine($"{indent}    }}");
                sb.AppendLine($"{indent}    else if (!draft || __present_{f.Name}) errors.Add(new {EmittedTypeNames.ParseError}({fPath}, \"MissingRequired\"));");
                sb.AppendLine($"{indent}}}");
                sb.AppendLine($"{indent}else if ({EmittedTypeNames.TrulicJson}.TryUnwrapHostValue<{fieldCs}>(__raw_{f.Name}, out {fieldCs} __hv_{f.Name})) {{ {fLocal} = __hv_{f.Name}; }}");
                sb.AppendLine($"{indent}else");
                sb.AppendLine($"{indent}{{");
                EmitParseValue(sb, indent + "    ", $"__raw_{f.Name}", fPath, f.Type, fLocal,
                    registry, tpSet, render, redact, "_", ctr);
                sb.AppendLine($"{indent}}}");
            }
            else
            {
                sb.AppendLine($"{indent}bool __present_{f.Name} = {mapVar}.TryGetValue({Quote(wireName)}, out object? __raw_{f.Name});");
                sb.AppendLine($"{indent}if ({NullExpr($"__raw_{f.Name}")}) {{ if (!draft || __present_{f.Name}) errors.Add(new {EmittedTypeNames.ParseError}({fPath}, \"MissingRequired\")); }}");
                sb.AppendLine($"{indent}else if ({EmittedTypeNames.TrulicJson}.TryUnwrapHostValue<{fieldCs}>(__raw_{f.Name}, out {fieldCs} __hv_{f.Name})) {{ {fLocal} = __hv_{f.Name}; }}");
                sb.AppendLine($"{indent}else");
                sb.AppendLine($"{indent}{{");
                EmitParseValue(sb, indent + "    ", $"__raw_{f.Name}", fPath, f.Type, fLocal,
                    registry, tpSet, render, redact, "_", ctr);
                sb.AppendLine($"{indent}}}");
            }
        }
        var ctorArgs = string.Join(", ", variant.Fields.Select(f => CSharpSpelling.EscapeCSharpIdentifier(f.Name)));
        sb.AppendLine($"{indent}return errors.Count == 0 ? draft ? default : {EmittedTypeNames.ParseResult}.Success<{resultType}>({buildResult(ctorArgs)}) : {EmittedTypeNames.ParseResult}.Failure<{resultType}>(errors);");
    }

    private static bool TypeContainsRecordOrUnion(BoundType? type, ModuleAnalysis analysis, bool includeTypeParameters = true, HashSet<string>? visited = null)
    {
        if (type is null)
            return false;
        if (type.Identity is BoundTypeIdentity.TypeParameter)
            return includeTypeParameters;
        if (type.Identity is BoundTypeIdentity.Declared)
        {
            var resolved = analysis.ResolveBaseType(type)?.Base ?? type;
            var key = resolved.ToString();
            visited ??= new HashSet<string>(StringComparer.Ordinal);
            if (!visited.Add(key))
                return false;
            var decl = analysis.DeclarationOf(resolved);
            if (decl?.Kind is TypeDeclarationKind.Shape or TypeDeclarationKind.Entity or TypeDeclarationKind.Union or TypeDeclarationKind.Error)
                return true;
            foreach (var arg in resolved.TypeArguments)
                if (TypeContainsRecordOrUnion(arg, analysis, includeTypeParameters, visited))
                    return true;
            return false;
        }
        foreach (var arg in type.TypeArguments)
            if (TypeContainsRecordOrUnion(arg, analysis, includeTypeParameters, visited))
                return true;
        return false;
    }

    private static bool TypeContainsTypeParameter(BoundType? type, HashSet<string> typeParams)
    {
        if (type is null || typeParams.Count == 0)
            return false;
        if (type.Identity is BoundTypeIdentity.TypeParameter)
            return true;
        foreach (var arg in type.TypeArguments)
            if (TypeContainsTypeParameter(arg, typeParams))
                return true;
        return false;
    }

    private static bool AcceptsExistingChild(BoundTypeRef type, Registry registry) =>
        type.Type is { } bound
        && registry.Analysis.DeclarationOf(bound)?.Kind is TypeDeclarationKind.Shape or TypeDeclarationKind.Entity or TypeDeclarationKind.Union or TypeDeclarationKind.Error;

    private static bool IsOption(BoundTypeRef type) =>
        type.Arity == 1 && Registry.IsBuiltIn(type, "Option");

    private static string NoneOf(BoundTypeRef option, Registry registry) =>
        $"{EmittedTypeNames.Option}.None<{registry.Render(option.Arguments[0])}>()";

    private static string FactoryOwner(Registry registry, string name, string typeParameters) =>
        registry.Session.Expressions.QualifiedInEmittingModule(name) + typeParameters;

    private static string EmitUnion(BoundUnionDecl decl, Registry registry)
    {
        if (decl.TypeCases.Length > 0)
            return EmitTypeUnion(decl, registry);
        var name = decl.Name;
        var names = GenericParameterEmission.For(decl);
        var typeParams = GenericParameterEmission.EmittedNames(decl);
        var tpDecl = GenericParameterEmission.TypeParameterList(decl.TypeParameters, names);
        var resultType = $"{name}{tpDecl}";
        var tpSet = new HashSet<string>(decl.TypeParameters, StringComparer.Ordinal);
        var factoryOwner = FactoryOwner(registry, name, tpDecl);

        var delegateParams = string.Concat(decl.TypeParameters
            .Select(tp => $", {EmittedFrameworkTypeNames.Func}<object?, string, bool, {EmittedTypeNames.ParseResult}<{GenericParameterEmission.Emitted(names, tp)}>> {DelegateName(tp)}"));
        var delegateArgs = string.Concat(decl.TypeParameters.Select(tp => $", {DelegateName(tp)}"));
        var available = string.Join(", ", decl.Variants.Select(v => v.Name));

        var governed = decl.Transitions is not null;
        var initState = decl.Transitions?.InitState;
        var allUnit = decl.TypeParameters.Length == 0 && decl.Variants.Length > 0 && decl.Variants.All(v => v.Fields.Length == 0);
        var sb = new StringBuilder();
        EmitEntryPoints(sb, resultType, $"{EmittedFrameworkTypeNames.IReadOnlyDictionary}<string, object?>", delegateParams, delegateArgs, typeParams);
        sb.AppendLine();
        sb.AppendLine($"    internal static {EmittedTypeNames.ParseResult}<{resultType}> ParseAt(object? input, string path, bool draft{delegateParams}) => __ParseCore(input, path, draft, null{delegateArgs});");
        sb.AppendLine();
        sb.AppendLine($"    private static {EmittedTypeNames.ParseResult}<{resultType}> __ParseCore(object? input, string path, bool draft, {EmittedTypeNames.RestorationToken}? __restoreToken{delegateParams})");
        sb.AppendLine("    {");
        sb.AppendLine($"        {EmittedFrameworkTypeNames.List}<{EmittedTypeNames.ParseError}> errors = new {EmittedFrameworkTypeNames.List}<{EmittedTypeNames.ParseError}>();");
        if (governed && initState is null)
            sb.AppendLine($"        if (__restoreToken is null) {{ errors.Add(new {EmittedTypeNames.ParseError}(path, \"CreationNotAllowed\", {Quote($"'{name}' declares no initial state for creation")})); return {EmittedTypeNames.ParseResult}.Failure<{resultType}>(errors); }}");
        if (governed && allUnit)
        {
            sb.AppendLine($"        if (__restoreToken is not null && {EmittedTypeNames.ParseSupportClass}.TryString(input, out string __statusTag))");
            sb.AppendLine("        {");
            sb.AppendLine("            switch (__statusTag)");
            sb.AppendLine("            {");
            foreach (var variant in decl.Variants)
                sb.AppendLine($"                case {Quote(variant.Name)}: return {EmittedTypeNames.ParseResult}.Success<{resultType}>(__New_{variant.Name}());");
            sb.AppendLine($"                default: errors.Add(new {EmittedTypeNames.ParseError}(path, \"UnknownUnionTag\", null, new {EmittedFrameworkTypeNames.Dictionary}<string, string> {{ [\"availableTags\"] = {Quote(available)} }})); return {EmittedTypeNames.ParseResult}.Failure<{resultType}>(errors);");
            sb.AppendLine("            }");
            sb.AppendLine("        }");
        }
        sb.AppendLine($"        if (!{EmittedTypeNames.ParseSupportClass}.AsMap(input, out {EmittedFrameworkTypeNames.IReadOnlyDictionary}<string, object?> map)) {{ errors.Add(new {EmittedTypeNames.ParseError}(path, \"InvalidFormat\")); return {EmittedTypeNames.ParseResult}.Failure<{resultType}>(errors); }}");
        sb.AppendLine($"        if (!map.TryGetValue({Quote(UnionTag)}, out object? __tagObj) || {EmittedTypeNames.ParseSupportClass}.Unwrap(__tagObj) is not string __tag)");
        sb.AppendLine($"        {{ errors.Add(new {EmittedTypeNames.ParseError}(path, \"UnknownUnionTag\", null, new {EmittedFrameworkTypeNames.Dictionary}<string, string> {{ [\"availableTags\"] = {Quote(available)} }})); return {EmittedTypeNames.ParseResult}.Failure<{resultType}>(errors); }}");
        sb.AppendLine("        switch (__tag)");
        sb.AppendLine("        {");
        foreach (var variant in decl.Variants)
        {
            sb.AppendLine($"            case {Quote(variant.Name)}:");
            sb.AppendLine("            {");
            if (governed && initState is not null && !string.Equals(variant.Name, initState, StringComparison.Ordinal))
                sb.AppendLine($"                if (__restoreToken is null) {{ errors.Add(new {EmittedTypeNames.ParseError}(path, \"InvalidInitialState\", {Quote($"Expected initial state '{initState}'")})); return {EmittedTypeNames.ParseResult}.Failure<{resultType}>(errors); }}");
            if (variant.Fields.Length == 0)
            {
                var unitBuild = governed ? $"__New_{variant.Name}()" : $"{factoryOwner}.{variant.Name}";
                sb.AppendLine($"                return {EmittedTypeNames.ParseResult}.Success<{resultType}>({unitBuild});");
            }
            else
            {
                sb.AppendLine($"                string __vp = {EmittedTypeNames.ParseSupportClass}.Combine(path, {Quote(variant.Name)});");
                EmitVariantFieldsParse(sb, variant, "map", resultType, factoryOwner, registry, tpSet, new Ctr(), governed);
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

    private static string EmitEnum(BoundEnumDecl decl, Registry registry)
    {
        var name = EnumEmitter.SelfInBoundary(decl.Name, registry.Session);
        var available = string.Join(", ", decl.Members
            .SelectMany(m => m.Alias is null || string.Equals(m.Alias, m.Name, StringComparison.Ordinal)
                ? new[] { m.Name }
                : new[] { m.Name, m.Alias }));
        var unknown = $"errors.Add(new {EmittedTypeNames.ParseError}(path, \"UnknownEnumValue\", null, new {EmittedFrameworkTypeNames.Dictionary}<string, string> {{ [\"availableValues\"] = {Quote(available)} }})); return {EmittedTypeNames.ParseResult}.Failure<{name}>(errors);";

        var sb = new StringBuilder();
        EmitEntryPoints(sb, name, "object?");
        sb.AppendLine();
        sb.AppendLine($"    internal static {EmittedTypeNames.ParseResult}<{name}> ParseAt(object? input, string path, bool draft) => __ParseCore(input, path, draft, null);");
        sb.AppendLine();
        sb.AppendLine($"    private static {EmittedTypeNames.ParseResult}<{name}> __ParseCore(object? input, string path, bool draft, {EmittedTypeNames.RestorationToken}? __restoreToken)");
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
        foreach (var member in decl.Members)
        {
            sb.AppendLine($"                case {member.Value.ToString(System.Globalization.CultureInfo.InvariantCulture)}:");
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

    internal const string SupportHint = EmittedTypeNames.ParseSupportClass + ".g.cs";
    internal const string CivilTimeHint = EmittedTypeNames.ParseSupportClass + ".CivilTime.g.cs";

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

            internal static {{EmittedTypeNames.ParseResult}}<__TArgument> ReadArgument<__TArgument>(object? raw, string path, {{EmittedFrameworkTypeNames.JsonSerializerOptions}} options) =>
                {{EmittedTypeNames.TrulicJson}}.ReadArgument<__TArgument>(raw, path, options, ReadCivilTime);

        """;
    }

    /// <summary>The checks that read one field, by that field, and the checks that read none or several.</summary>
    private static (Dictionary<string, List<OwnedCheck>> Single, List<OwnedCheck> Cross) ClassifyChecks(
        IReadOnlyList<OwnedCheck> checks)
    {
        var single = new Dictionary<string, List<OwnedCheck>>(StringComparer.Ordinal);
        var cross = new List<OwnedCheck>();
        foreach (var check in checks)
        {
            if (check.Reads.Count == 1)
            {
                var f = check.Reads.First();
                if (!single.TryGetValue(f, out var list)) single[f] = list = new List<OwnedCheck>();
                list.Add(check);
            }
            else
            {
                cross.Add(check);
            }
        }
        return (single, cross);
    }

    private static void EmitScalarCoercion(
        StringBuilder sb, string ind, string rawExpr, string assignTo, BoundTypeRef baseType,
        Registry registry, string resultTypeName, Func<string, string> onFail)
    {
        if (registry.TryParser(baseType, out var parser))
        {
            var callTarget = parser.CSharpType;
            var baseCs = registry.Render(baseType);
            var ctr = new Ctr();
            var elemArgs = "";
            if (parser.Arity > 0 && baseType.Arity > 0)
            {
                if (!TryBuildElementParsers(baseType, registry, type => registry.Render(type), out elemArgs, ctr: ctr))
                {
                    sb.AppendLine($"#error Trulic: cannot generate a parser for generic alias base '{baseType.Head}' with an unsupported type argument");
                    sb.AppendLine($"{ind}{onFail(Quote("InvalidFormat"))}");
                    return;
                }
            }
            var p = ctr.Next();
            var acceptsExisting = AcceptsExistingChild(baseType, registry);
            sb.AppendLine($"{ind}{EmittedTypeNames.ParseResult}<{baseCs}> __bv;");
            if (acceptsExisting)
                sb.AppendLine($"{ind}if ({rawExpr} is {baseCs} __exb) {{ {EmittedTypeNames.EntryVerify}.Value(__exb); __bv = {EmittedTypeNames.ParseResult}.Success<{baseCs}>(__exb); }}");
            sb.AppendLine(parser.IsExternal
                ? $"{ind}{(acceptsExisting ? "else " : "")}__bv = __restoreToken is not null ? {callTarget}.__RestoreAt({rawExpr}, path, __restoreToken{elemArgs}) : {EmittedTypeNames.TrulicJson}.ParseExternal<{baseCs}>({rawExpr}, path, draft, __r{p} => {callTarget}.Parse(__r{p}{elemArgs}), __r{p} => {callTarget}.ParseInput(__r{p}{elemArgs}));"
                : $"{ind}{(acceptsExisting ? "else " : "")}__bv = __restoreToken is not null ? {callTarget}.__RestoreAt({rawExpr}, path, __restoreToken{elemArgs}) : {callTarget}.ParseAt({rawExpr}, path, draft{elemArgs});");
            sb.AppendLine($"{ind}if (draft && !__bv.IsSuccess && __bv.Errors.Count == 0) return default;");
            sb.AppendLine($"{ind}if (!__bv.IsSuccess) {{ foreach ({EmittedTypeNames.ParseError} __e in __bv.Errors) errors.Add(__e); return {EmittedTypeNames.ParseResult}.Failure<{resultTypeName}>(errors); }}");
            sb.AppendLine($"{ind}{baseCs} {assignTo} = __bv.Value;");
            return;
        }
        if (baseType.Type?.Identity is BoundTypeIdentity.BuiltIn
            && ParserSurface.TryScalarSupport(baseType.Head, out var tryMethod, out var scalarCs))
        {
            if (tryMethod == InstantTryMethod)
            {
                sb.AppendLine($"{ind}if (!{EmittedTypeNames.ParseSupportClass}.{tryMethod}({rawExpr}, out {scalarCs} {assignTo}, out string __code)) {{ {onFail("__code")} }}");
                return;
            }
            sb.AppendLine($"{ind}if (!{EmittedTypeNames.ParseSupportClass}.{tryMethod}({rawExpr}, out {scalarCs} {assignTo})) {{ {onFail(Quote("InvalidFormat"))} }}");
            return;
        }
        if ((Registry.IsBuiltIn(baseType, "List") || Registry.IsBuiltIn(baseType, "Map")
             || Registry.IsBuiltIn(baseType, MapEntry.TypeName))
            && baseType.Arity > 0)
        {
            var containerCs = registry.Render(baseType);
            sb.AppendLine($"{ind}{containerCs} {assignTo} = default!;");
            sb.AppendLine($"{ind}bool __covok = false;");
            EmitParseValue(sb, ind, rawExpr, "path", baseType, assignTo,
                registry, new HashSet<string>(StringComparer.Ordinal), type => registry.Render(type),
                redact: false, "__covok", new Ctr());
            // EmitParseValue already accumulated the specific element/format errors.
            sb.AppendLine($"{ind}if (draft && !__covok && errors.Count == 0) return default;");
            sb.AppendLine($"{ind}if (!__covok) return {EmittedTypeNames.ParseResult}.Failure<{resultTypeName}>(errors);");
            return;
        }
        var ct = registry.Render(baseType);
        sb.AppendLine($"{ind}if ({rawExpr} is not {ct} {assignTo}) {{ {onFail(Quote("InvalidFormat"))} }}");
    }

    private static string NullElementBranch(
        BoundTypeRef elem,
        Func<BoundTypeRef, string> render,
        string assignTo,
        string okFlag,
        string pathVar)
    {
        if (IsOption(elem))
        {
            var innerCs = render(elem.Arguments[0]);
            return $" {{ {assignTo} = {EmittedTypeNames.Option}.None<{innerCs}>(); {okFlag} = true; }}";
        }
        return $" errors.Add(new {EmittedTypeNames.ParseError}({pathVar}, \"MissingRequired\"));";
    }

    internal static string DelegateName(string typeParam) => "__parse_" + typeParam;

    private static string OkVar(string fieldName) => "__ok_" + fieldName;

    private static string NullExpr(string raw) => $"{EmittedTypeNames.ParseSupportClass}.IsNull({raw})";

    private static string CombineExpr(string pathVar, string segment) =>
        $"{EmittedTypeNames.ParseSupportClass}.Combine({pathVar}, {Quote(segment)})";

    private static string Quote(string s) => "\"" + CSharpSpelling.EscapeStringLiteral(s) + "\"";

    private static readonly string SupportClassBody = $$"""
        [{{EmittedFrameworkTypeNames.ExcludeFromCodeCoverageAttribute}}]
        internal static class __TrulicParseSupport
        {
            internal static string Combine(string path, string seg) => global::Trulic.Runtime.Internal.TrulicParseSupport.Combine(path, seg);
            internal static string Index(string path, int i) => global::Trulic.Runtime.Internal.TrulicParseSupport.Index(path, i);
            internal static string Key(string path, string key) => global::Trulic.Runtime.Internal.TrulicParseSupport.Key(path, key);
            internal static {{EmittedTypeNames.ParseError}} Redact({{EmittedTypeNames.ParseError}} e) => global::Trulic.Runtime.Internal.TrulicParseSupport.Redact(e);
            internal static {{EmittedFrameworkTypeNames.IReadOnlyDictionary}}<string, string> MetaActual(object? raw) => global::Trulic.Runtime.Internal.TrulicParseSupport.MetaActual(raw);
            internal static object? KeyValue(string key) => global::Trulic.Runtime.Internal.TrulicParseSupport.KeyValue(key);
            internal static bool IsNull(object? raw) => global::Trulic.Runtime.Internal.TrulicParseSupport.IsNull(raw);
            internal static bool AsMap(object? raw, out {{EmittedFrameworkTypeNames.IReadOnlyDictionary}}<string, object?> map) => global::Trulic.Runtime.Internal.TrulicParseSupport.AsMap(raw, out map);
            internal static object? Unwrap(object? raw) => global::Trulic.Runtime.Internal.TrulicParseSupport.Unwrap(raw);
            internal static bool AsList(object? raw, out {{EmittedFrameworkTypeNames.IReadOnlyList}}<object?> list) => global::Trulic.Runtime.Internal.TrulicParseSupport.AsList(raw, out list);
            internal static bool TryString(object? raw, out string value) => global::Trulic.Runtime.Internal.TrulicParseSupport.TryString(raw, out value);
            internal static bool TryLong(object? raw, out long value) => global::Trulic.Runtime.Internal.TrulicParseSupport.TryLong(raw, out value);
            internal static bool TryRational(object? raw, out global::Trulic.Runtime.Rational value) => global::Trulic.Runtime.Internal.TrulicParseSupport.TryRational(raw, out value);
            internal static bool TryDecimal(object? raw, out decimal value) => global::Trulic.Runtime.Internal.TrulicParseSupport.TryDecimal(raw, out value);
            internal static bool TryBool(object? raw, out bool value) => global::Trulic.Runtime.Internal.TrulicParseSupport.TryBool(raw, out value);
            internal static bool TryDuration(object? raw, out {{EmittedFrameworkTypeNames.TimeSpan}} value) => global::Trulic.Runtime.Internal.TrulicParseSupport.TryDuration(raw, out value);
            internal static bool TryGuid(object? raw, out {{EmittedFrameworkTypeNames.Guid}} value) => global::Trulic.Runtime.Internal.TrulicParseSupport.TryGuid(raw, out value);
            internal static bool TryDateTimeOffset(object? raw, out {{EmittedFrameworkTypeNames.DateTimeOffset}} value, out string code) => global::Trulic.Runtime.Internal.TrulicParseSupport.TryDateTimeOffset(raw, out value, out code);
            internal static bool TryDateTime(object? raw, out {{EmittedFrameworkTypeNames.DateTime}} value) => global::Trulic.Runtime.Internal.TrulicParseSupport.TryDateTime(raw, out value);
            internal static bool TryBytes(object? raw, out {{EmittedTypeNames.TrulicBytes}} value) => global::Trulic.Runtime.Internal.TrulicParseSupport.TryBytes(raw, out value);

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
