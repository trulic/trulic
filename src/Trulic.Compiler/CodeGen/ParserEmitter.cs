using System.Text;
using Trulic.Compiler.Ast;

namespace Trulic.Compiler.CodeGen;

/// <summary>
/// Emits accumulating boundary parsers (<c>Parse</c> / <c>ParseDraft</c>) for
/// each constrained alias, shape, entity, and union, conforming to the contract
/// locked in <c>docs/spec/parse-result.schema.json</c> (#269): structural
/// dot-and-indexer paths, the standard error-code vocabulary, deterministic
/// accumulation order, deferred cross-field checks, draft-mode semantics, and
/// <c>@PII</c> value redaction.
/// <para>
/// Each parser is emitted as a static <c>{Name}Parser</c> class taking
/// framework-agnostic untyped input: <c>IReadOnlyDictionary&lt;string,
/// object?&gt;</c> for a shape/entity/union, <c>object?</c> for a scalar alias,
/// <c>IReadOnlyList&lt;object?&gt;</c> for a list field. The coercion routines
/// the parsers call live in a once-per-module <c>__TrulicParseSupport</c> class.
/// </para>
/// </summary>
public static class ParserEmitter
{
    /// <summary>Standard error codes that are not the <c>Invalid&lt;TypeName&gt;</c> family.</summary>
    private static readonly HashSet<string> StandardCodes = new(StringComparer.Ordinal)
    {
        "MissingRequired", "InvalidFormat", "OutOfRange", "InvalidLength",
        "EmptyList", "UnknownUnionTag", "InvalidEnum",
    };

    /// <summary>
    /// Classifies the declared top-level types across the visible modules so a
    /// field reference resolves to the right parser (alias vs nested shape vs
    /// union) at emission time.
    /// </summary>
    public sealed class Registry
    {
        private readonly Dictionary<string, TypeAliasDecl> _aliases = new(StringComparer.Ordinal);
        private readonly Dictionary<string, ShapeDecl> _shapes = new(StringComparer.Ordinal);
        private readonly Dictionary<string, EntityDecl> _entities = new(StringComparer.Ordinal);
        private readonly Dictionary<string, UnionDecl> _unions = new(StringComparer.Ordinal);

        public static Registry Build(IReadOnlyList<ModuleDecl> modules)
        {
            var r = new Registry();
            foreach (var m in modules)
                foreach (var d in m.Declarations)
                {
                    switch (d)
                    {
                        case TypeAliasDecl a: r._aliases[a.Name] = a; break;
                        case ShapeDecl s: r._shapes[s.Name] = s; break;
                        case EntityDecl e: r._entities[e.Name] = e; break;
                        case UnionDecl u: r._unions[u.Name] = u; break;
                    }
                }
            return r;
        }

        public bool IsParseable(string name) =>
            _aliases.ContainsKey(name) || _shapes.ContainsKey(name)
            || _entities.ContainsKey(name) || _unions.ContainsKey(name);
    }

    /// <summary>
    /// Emits the <c>{Name}Parser</c> class body for one declaration, or null
    /// when the declaration is not a parseable type.
    /// </summary>
    public static string? EmitFor(
        AstNode decl,
        Registry registry,
        IReadOnlyDictionary<string, TagDecl>? tagDecls) => decl switch
    {
        TypeAliasDecl a => EmitAlias(a, registry),
        ShapeDecl s => EmitShapeLike(s.Name, s.TypeParams, s.Fields, s.Checks, registry, tagDecls),
        EntityDecl e => EmitShapeLike(e.Name, e.TypeParams, e.Fields, e.Checks, registry, tagDecls),
        UnionDecl u => EmitUnion(u, registry),
        _ => null,
    };

    // -------------------------------------------------------------------------
    // Constrained aliases
    // -------------------------------------------------------------------------

    private static string EmitAlias(TypeAliasDecl decl, Registry registry)
    {
        var name = decl.Name;
        var cls = EmittedTypeNames.ForParser(name);
        var baseType = CommonEmitter.ResolveType(decl.BaseType);
        var sb = new StringBuilder();

        sb.AppendLine($"public static class {cls}");
        sb.AppendLine("{");
        sb.AppendLine($"    public static ParseResult<{name}> Parse(object? input) => ParseAt(input, \"\", false);");
        sb.AppendLine($"    public static ParseResult<{name}> ParseDraft(object? input) => ParseAt(input, \"\", true);");
        sb.AppendLine();
        sb.AppendLine($"    internal static ParseResult<{name}> ParseAt(object? input, string path, bool draft)");
        sb.AppendLine("    {");
        sb.AppendLine("        var errors = new List<ParseError>();");
        sb.AppendLine("        if (input is null) { errors.Add(new ParseError(path, \"MissingRequired\")); return ParseResult.Failure<" + name + ">(errors); }");

        // Coerce the underlying value into `value` (the name alias checks use).
        EmitScalarCoercion(sb, "        ", "input", "value", decl.BaseType, registry, name,
            onFail: $"errors.Add(new ParseError(path, \"InvalidFormat\")); return ParseResult.Failure<{name}>(errors);");

        foreach (var check in decl.Checks)
        {
            var condition = ExpressionEmitter.Emit(check.Condition);
            var code = ResolveCheckCode(check, aliasName: name);
            var message = CheckMessageLiteral(check);
            sb.AppendLine($"        if (!({condition})) errors.Add(new ParseError(path, {Quote(code)}{message}));");
        }

        sb.AppendLine($"        return errors.Count == 0 ? ParseResult.Success(new {name}(value)) : ParseResult.Failure<{name}>(errors);");
        sb.AppendLine("    }");
        sb.AppendLine("}");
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
        IReadOnlyDictionary<string, TagDecl>? tagDecls)
    {
        var cls = EmittedTypeNames.ForParser(name);
        var fieldNames = new HashSet<string>(fields.Select(f => f.Name), StringComparer.Ordinal);
        var (singleFieldChecks, crossFieldChecks) = ClassifyChecks(checks, fieldNames);

        var tpDecl = typeParams.Count > 0 ? $"<{string.Join(", ", typeParams)}>" : "";
        var resultType = $"{name}{tpDecl}";
        var tpSet = new HashSet<string>(typeParams, StringComparer.Ordinal);

        // Generic types thread an element parser per type parameter.
        var delegateParams = typeParams
            .Select(tp => $", System.Func<object?, string, bool, ParseResult<{tp}>> {DelegateName(tp)}")
            .ToList();
        var delegateArgs = string.Concat(typeParams.Select(tp => $", {DelegateName(tp)}"));
        var delegateSig = string.Concat(delegateParams);

        var sb = new StringBuilder();
        sb.AppendLine($"public static class {cls}");
        sb.AppendLine("{");
        sb.AppendLine($"    public static ParseResult<{resultType}> Parse{tpDecl}(System.Collections.Generic.IReadOnlyDictionary<string, object?> input{delegateSig}) => ParseAt{tpDecl}(input, \"\", false{delegateArgs});");
        sb.AppendLine($"    public static ParseResult<{resultType}> ParseDraft{tpDecl}(System.Collections.Generic.IReadOnlyDictionary<string, object?> input{delegateSig}) => ParseAt{tpDecl}(input, \"\", true{delegateArgs});");
        sb.AppendLine();
        sb.AppendLine($"    internal static ParseResult<{resultType}> ParseAt{tpDecl}(object? input, string path, bool draft{delegateSig})");
        sb.AppendLine("    {");
        sb.AppendLine("        var errors = new List<ParseError>();");
        sb.AppendLine("        System.Collections.Generic.IReadOnlyDictionary<string, object?> map;");
        sb.AppendLine("        if (input is null) map = System.Collections.Immutable.ImmutableDictionary<string, object?>.Empty;");
        sb.AppendLine($"        else if (!{EmittedTypeNames.ParseSupportClass}.AsMap(input, out map)) {{ errors.Add(new ParseError(path, \"InvalidFormat\")); return ParseResult.Failure<{resultType}>(errors); }}");

        foreach (var field in fields)
        {
            EmitFieldBinding(sb, field, registry, tagDecls, tpSet);
            // Single-field shape-level checks run right after their field binds,
            // on present, well-formed fields (enforced in draft too).
            if (singleFieldChecks.TryGetValue(field.Name, out var fchecks))
                foreach (var check in fchecks)
                {
                    var condition = ExpressionEmitter.Emit(check.Condition);
                    var code = ResolveCheckCode(check, aliasName: null);
                    var message = CheckMessageLiteral(check);
                    sb.AppendLine($"        if ({OkVar(field.Name)} && !({condition})) errors.Add(new ParseError({CombineExpr("path", field.Name)}, {Quote(code)}{message}));");
                }
        }

        // Cross-field checks: deferred until every per-field check passed,
        // skipped in draft mode, anchored to the shape root.
        if (crossFieldChecks.Count > 0)
        {
            sb.AppendLine("        if (!draft && errors.Count == 0)");
            sb.AppendLine("        {");
            foreach (var check in crossFieldChecks)
            {
                var condition = ExpressionEmitter.Emit(check.Condition);
                var code = ResolveCheckCode(check, aliasName: null);
                var message = CheckMessageLiteral(check);
                sb.AppendLine($"            if (!({condition})) errors.Add(new ParseError(path, {Quote(code)}{message}));");
            }
            sb.AppendLine("        }");
        }

        var ctorArgs = string.Join(", ", fields.Select(f => CommonEmitter.EscapeCSharpIdentifier(f.Name)));
        sb.AppendLine($"        return errors.Count == 0 ? ParseResult.Success(new {resultType}({ctorArgs})) : ParseResult.Failure<{resultType}>(errors);");
        sb.AppendLine("    }");
        sb.AppendLine("}");
        return sb.ToString();
    }

    private static void EmitFieldBinding(
        StringBuilder sb,
        FieldDecl field,
        Registry registry,
        IReadOnlyDictionary<string, TagDecl>? tagDecls,
        HashSet<string> typeParams)
    {
        const string ind = "        ";
        var ctr = new Ctr();
        var local = CommonEmitter.EscapeCSharpIdentifier(field.Name);
        var csType = CommonEmitter.ResolveType(field.Type);
        var rawVar = "__raw_" + field.Name;
        var ok = OkVar(field.Name);
        var pathExpr = CombineExpr("path", field.Name);
        var isPii = field.Tags.Any(t => string.Equals(t.Name, "PII", StringComparison.Ordinal));
        var isOptional = field.Type is { Name: "Option", TypeArgs.Count: 1 };

        sb.AppendLine($"{ind}// {field.Name}");
        sb.AppendLine($"{ind}{csType} {local} = default!;");
        sb.AppendLine($"{ind}bool {ok} = false;");
        sb.AppendLine($"{ind}var __has_{field.Name} = map.TryGetValue({Quote(field.Name)}, out var {rawVar}) && {rawVar} is not null;");

        if (isOptional)
        {
            var innerType = field.Type.TypeArgs[0];
            var innerCs = CommonEmitter.ResolveType(innerType);
            sb.AppendLine($"{ind}if (!__has_{field.Name}) {{ {local} = Option.None<{innerCs}>(); {ok} = true; }}");
            sb.AppendLine($"{ind}else");
            sb.AppendLine($"{ind}{{");
            sb.AppendLine($"{ind}    {innerCs} __opt_{field.Name} = default!;");
            EmitParseValue(sb, ind + "    ", rawVar!, pathExpr, innerType, $"__opt_{field.Name}",
                registry, typeParams, isPii, okFlag: ok, setOkOnSuccess: false, ctr);
            sb.AppendLine($"{ind}    if ({ok}) {local} = Option.Some(__opt_{field.Name});");
            sb.AppendLine($"{ind}}}");
            return;
        }

        sb.AppendLine($"{ind}if (!__has_{field.Name}) {{ if (!draft) errors.Add(new ParseError({pathExpr}, \"MissingRequired\")); }}");
        sb.AppendLine($"{ind}else");
        sb.AppendLine($"{ind}{{");
        EmitParseValue(sb, ind + "    ", rawVar!, pathExpr, field.Type, local,
            registry, typeParams, isPii, okFlag: ok, setOkOnSuccess: true, ctr);
        sb.AppendLine($"{ind}}}");
    }

    /// <summary>Generates fresh, collision-free local-variable suffixes.</summary>
    private sealed class Ctr
    {
        private int _n;
        public string Next() => "_" + _n++;
    }

    private static void EmitParseValue(
        StringBuilder sb, string ind, string rawExpr, string pathExpr, TypeRef type,
        string assignTo, Registry registry, HashSet<string> typeParams,
        bool isPii, string okFlag, bool setOkOnSuccess, Ctr ctr)
    {
        _ = setOkOnSuccess; // success is always signalled via okFlag
        var t = ctr.Next();

        // Type parameter (generic) — defer to the threaded element parser.
        if (typeParams.Contains(type.Name))
        {
            sb.AppendLine($"{ind}var __r{t} = {DelegateName(type.Name)}({rawExpr}, {pathExpr}, draft);");
            sb.AppendLine($"{ind}if (__r{t}.IsSuccess) {{ {assignTo} = __r{t}.Value; {okFlag} = true; }}");
            sb.AppendLine($"{ind}else foreach (var __e{t} in __r{t}.Errors) errors.Add(__e{t});");
            return;
        }

        switch (type.Name)
        {
            case "List" when type.TypeArgs.Count == 1:
                EmitListParse(sb, ind, rawExpr, pathExpr, type.TypeArgs[0], assignTo, registry, typeParams, okFlag, ctr);
                return;
            case "Map" when type.TypeArgs.Count == 2:
                EmitMapParse(sb, ind, rawExpr, pathExpr, type.TypeArgs[0], type.TypeArgs[1], assignTo, registry, typeParams, okFlag, ctr);
                return;
            case "Option" when type.TypeArgs.Count == 1:
                // A nested Option inside a list/map: None when the raw is null.
                var innerCs = CommonEmitter.ResolveType(type.TypeArgs[0]);
                sb.AppendLine($"{ind}{innerCs} __inopt{t} = default!;");
                sb.AppendLine($"{ind}bool __inok{t} = false;");
                EmitParseValue(sb, ind, rawExpr, pathExpr, type.TypeArgs[0], $"__inopt{t}", registry, typeParams, isPii, $"__inok{t}", false, ctr);
                sb.AppendLine($"{ind}if (__inok{t}) {{ {assignTo} = Option.Some(__inopt{t}); {okFlag} = true; }}");
                return;
        }

        // Named parseable type (alias / shape / entity / union).
        if (registry.IsParseable(type.Name))
        {
            var parserCls = ParserCallTarget(type);
            sb.AppendLine($"{ind}var __r{t} = {parserCls}({rawExpr}, {pathExpr}, draft);");
            sb.AppendLine($"{ind}if (__r{t}.IsSuccess) {{ {assignTo} = __r{t}.Value; {okFlag} = true; }}");
            sb.AppendLine($"{ind}else foreach (var __e{t} in __r{t}.Errors) errors.Add(__e{t});");
            return;
        }

        // Built-in scalar.
        if (TryScalarSupport(type.Name, out var tryMethod, out _))
        {
            var failMeta = isPii
                ? ""  // PII: never carry the offending value into the error.
                : $", null, {EmittedTypeNames.ParseSupportClass}.MetaActual({rawExpr})";
            sb.AppendLine($"{ind}if ({EmittedTypeNames.ParseSupportClass}.{tryMethod}({rawExpr}, out var __v{t})) {{ {assignTo} = __v{t}; {okFlag} = true; }}");
            sb.AppendLine($"{ind}else errors.Add(new ParseError({pathExpr}, \"InvalidFormat\"{failMeta}));");
            return;
        }

        // Opaque / trait-typed: accept a value already of the target CLR type.
        var ct = CommonEmitter.ResolveType(type);
        sb.AppendLine($"{ind}if ({rawExpr} is {ct} __cast{t}) {{ {assignTo} = __cast{t}; {okFlag} = true; }}");
        sb.AppendLine($"{ind}else errors.Add(new ParseError({pathExpr}, \"InvalidFormat\"));");
    }

    private static void EmitListParse(
        StringBuilder sb, string ind, string rawExpr, string pathExpr, TypeRef elem,
        string assignTo, Registry registry, HashSet<string> typeParams, string okFlag, Ctr ctr)
    {
        var t = ctr.Next();
        var elemCs = CommonEmitter.ResolveType(elem);
        sb.AppendLine($"{ind}if (!{EmittedTypeNames.ParseSupportClass}.AsList({rawExpr}, out var __list{t})) errors.Add(new ParseError({pathExpr}, \"InvalidFormat\"));");
        sb.AppendLine($"{ind}else");
        sb.AppendLine($"{ind}{{");
        sb.AppendLine($"{ind}    var __acc{t} = new List<{elemCs}>();");
        sb.AppendLine($"{ind}    bool __listOk{t} = true;");
        sb.AppendLine($"{ind}    for (int __i{t} = 0; __i{t} < __list{t}.Count; __i{t}++)");
        sb.AppendLine($"{ind}    {{");
        sb.AppendLine($"{ind}        var __elemPath{t} = {EmittedTypeNames.ParseSupportClass}.Index({pathExpr}, __i{t});");
        sb.AppendLine($"{ind}        {elemCs} __elem{t} = default!;");
        sb.AppendLine($"{ind}        bool __elemOk{t} = false;");
        sb.AppendLine($"{ind}        if (__list{t}[__i{t}] is null) errors.Add(new ParseError(__elemPath{t}, \"MissingRequired\"));");
        sb.AppendLine($"{ind}        else");
        sb.AppendLine($"{ind}        {{");
        EmitParseValue(sb, ind + "            ", $"__list{t}[__i{t}]", $"__elemPath{t}", elem, $"__elem{t}", registry, typeParams, false, $"__elemOk{t}", true, ctr);
        sb.AppendLine($"{ind}        }}");
        sb.AppendLine($"{ind}        if (__elemOk{t}) __acc{t}.Add(__elem{t}); else __listOk{t} = false;");
        sb.AppendLine($"{ind}    }}");
        sb.AppendLine($"{ind}    if (__listOk{t}) {{ {assignTo} = TrulicList.Of(__acc{t}.ToArray()); {okFlag} = true; }}");
        sb.AppendLine($"{ind}}}");
    }

    private static void EmitMapParse(
        StringBuilder sb, string ind, string rawExpr, string pathExpr, TypeRef keyType, TypeRef valType,
        string assignTo, Registry registry, HashSet<string> typeParams, string okFlag, Ctr ctr)
    {
        var t = ctr.Next();
        var keyCs = CommonEmitter.ResolveType(keyType);
        var valCs = CommonEmitter.ResolveType(valType);
        sb.AppendLine($"{ind}if (!{EmittedTypeNames.ParseSupportClass}.AsMap({rawExpr}, out var __srcMap{t})) errors.Add(new ParseError({pathExpr}, \"InvalidFormat\"));");
        sb.AppendLine($"{ind}else");
        sb.AppendLine($"{ind}{{");
        sb.AppendLine($"{ind}    var __pairs{t} = new List<System.Collections.Generic.KeyValuePair<{keyCs}, {valCs}>>();");
        sb.AppendLine($"{ind}    bool __mapOk{t} = true;");
        sb.AppendLine($"{ind}    foreach (var __k{t} in System.Linq.Enumerable.OrderBy(__srcMap{t}.Keys, __kk{t} => __kk{t}, System.StringComparer.Ordinal))");
        sb.AppendLine($"{ind}    {{");
        sb.AppendLine($"{ind}        var __entryPath{t} = {EmittedTypeNames.ParseSupportClass}.Key({pathExpr}, __k{t});");
        sb.AppendLine($"{ind}        {keyCs} __key{t} = default!;");
        sb.AppendLine($"{ind}        bool __keyOk{t} = false;");
        EmitParseValue(sb, ind + "        ", $"(object?)__k{t}", $"__entryPath{t}", keyType, $"__key{t}", registry, typeParams, false, $"__keyOk{t}", true, ctr);
        sb.AppendLine($"{ind}        {valCs} __val{t} = default!;");
        sb.AppendLine($"{ind}        bool __valOk{t} = false;");
        sb.AppendLine($"{ind}        if (__srcMap{t}[__k{t}] is null) errors.Add(new ParseError(__entryPath{t}, \"MissingRequired\"));");
        sb.AppendLine($"{ind}        else");
        sb.AppendLine($"{ind}        {{");
        EmitParseValue(sb, ind + "            ", $"__srcMap{t}[__k{t}]", $"__entryPath{t}", valType, $"__val{t}", registry, typeParams, false, $"__valOk{t}", true, ctr);
        sb.AppendLine($"{ind}        }}");
        sb.AppendLine($"{ind}        if (__keyOk{t} && __valOk{t}) __pairs{t}.Add(new System.Collections.Generic.KeyValuePair<{keyCs}, {valCs}>(__key{t}, __val{t})); else __mapOk{t} = false;");
        sb.AppendLine($"{ind}    }}");
        sb.AppendLine($"{ind}    if (__mapOk{t}) {{ var __mb{t} = TrulicMap.Empty<{keyCs}, {valCs}>(); foreach (var __p{t} in __pairs{t}) __mb{t} = __mb{t}.Set(__p{t}.Key, __p{t}.Value); {assignTo} = __mb{t}; {okFlag} = true; }}");
        sb.AppendLine($"{ind}}}");
    }

    // -------------------------------------------------------------------------
    // Unions
    // -------------------------------------------------------------------------

    private static string EmitUnion(UnionDecl decl, Registry registry)
    {
        var name = decl.Name;
        var cls = EmittedTypeNames.ForParser(name);
        var tpDecl = decl.TypeParams.Count > 0 ? $"<{string.Join(", ", decl.TypeParams)}>" : "";
        var resultType = $"{name}{tpDecl}";
        var tpSet = new HashSet<string>(decl.TypeParams, StringComparer.Ordinal);

        var delegateSig = string.Concat(decl.TypeParams
            .Select(tp => $", System.Func<object?, string, bool, ParseResult<{tp}>> {DelegateName(tp)}"));
        var delegateArgs = string.Concat(decl.TypeParams.Select(tp => $", {DelegateName(tp)}"));

        var available = string.Join(", ", decl.Variants.Select(v => "\"" + v.Name + "\""));

        var sb = new StringBuilder();
        sb.AppendLine($"public static class {cls}");
        sb.AppendLine("{");
        sb.AppendLine($"    public static ParseResult<{resultType}> Parse{tpDecl}(System.Collections.Generic.IReadOnlyDictionary<string, object?> input{delegateSig}) => ParseAt{tpDecl}(input, \"\", false{delegateArgs});");
        sb.AppendLine($"    public static ParseResult<{resultType}> ParseDraft{tpDecl}(System.Collections.Generic.IReadOnlyDictionary<string, object?> input{delegateSig}) => ParseAt{tpDecl}(input, \"\", true{delegateArgs});");
        sb.AppendLine();
        sb.AppendLine($"    internal static ParseResult<{resultType}> ParseAt{tpDecl}(object? input, string path, bool draft{delegateSig})");
        sb.AppendLine("    {");
        sb.AppendLine("        var errors = new List<ParseError>();");
        sb.AppendLine($"        if (!{EmittedTypeNames.ParseSupportClass}.AsMap(input, out var map) || map.Count != 1)");
        sb.AppendLine($"        {{ errors.Add(new ParseError(path, \"InvalidFormat\")); return ParseResult.Failure<{resultType}>(errors); }}");
        sb.AppendLine("        var __tag = System.Linq.Enumerable.First(map.Keys);");
        sb.AppendLine("        switch (__tag)");
        sb.AppendLine("        {");
        foreach (var variant in decl.Variants)
        {
            sb.AppendLine($"            case {Quote(variant.Name)}:");
            sb.AppendLine("            {");
            if (variant.Fields.Count == 0)
            {
                sb.AppendLine($"                return ParseResult.Success<{resultType}>({name}{tpDecl}.{variant.Name});");
            }
            else
            {
                sb.AppendLine($"                var __payloadPath = {EmittedTypeNames.ParseSupportClass}.Combine(path, {Quote(variant.Name)});");
                sb.AppendLine($"                {EmittedTypeNames.ParseSupportClass}.AsMap(map[{Quote(variant.Name)}], out var __payload);");
                var vctr = new Ctr();
                foreach (var f in variant.Fields)
                {
                    var fLocal = CommonEmitter.EscapeCSharpIdentifier(f.Name);
                    var fCs = CommonEmitter.ResolveType(f.Type);
                    var fPath = $"{EmittedTypeNames.ParseSupportClass}.Combine(__payloadPath, {Quote(f.Name)})";
                    var isPii = f.Tags.Any(t => string.Equals(t.Name, "PII", StringComparison.Ordinal));
                    sb.AppendLine($"                {fCs} {fLocal} = default!;");
                    sb.AppendLine($"                bool {OkVar(f.Name)} = false;");
                    sb.AppendLine($"                var __raw_{f.Name} = __payload.TryGetValue({Quote(f.Name)}, out var __pv_{f.Name}) ? __pv_{f.Name} : null;");
                    sb.AppendLine($"                if (__raw_{f.Name} is null) {{ if (!draft) errors.Add(new ParseError({fPath}, \"MissingRequired\")); }}");
                    sb.AppendLine("                else");
                    sb.AppendLine("                {");
                    EmitParseValue(sb, "                    ", $"__raw_{f.Name}", fPath, f.Type, fLocal, registry, tpSet, isPii, OkVar(f.Name), true, vctr);
                    sb.AppendLine("                }");
                }
                var ctorArgs = string.Join(", ", variant.Fields.Select(f => CommonEmitter.EscapeCSharpIdentifier(f.Name)));
                sb.AppendLine($"                return errors.Count == 0 ? ParseResult.Success<{resultType}>({name}{tpDecl}.{variant.Name}({ctorArgs})) : ParseResult.Failure<{resultType}>(errors);");
            }
            sb.AppendLine("            }");
        }
        sb.AppendLine("            default:");
        sb.AppendLine($"                errors.Add(new ParseError(path, \"UnknownUnionTag\", null, new System.Collections.Generic.Dictionary<string, string> {{ [\"availableTags\"] = {Quote(string.Join(", ", decl.Variants.Select(v => v.Name)))} }}));");
        sb.AppendLine($"                return ParseResult.Failure<{resultType}>(errors);");
        sb.AppendLine("        }");
        sb.AppendLine("    }");
        sb.AppendLine("}");
        return sb.ToString();
    }

    // -------------------------------------------------------------------------
    // Support class (once per module)
    // -------------------------------------------------------------------------

    /// <summary>The untyped-input coercion routines the parsers call.</summary>
    public static string EmitSupportClass() => SupportClassBody;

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
            var refs = new HashSet<string>(StringComparer.Ordinal);
            CollectIdentifiers(check.Condition, fieldNames, refs);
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

    private static void CollectIdentifiers(AstNode node, HashSet<string> fieldNames, HashSet<string> acc)
    {
        switch (node)
        {
            case IdentifierExpr id when fieldNames.Contains(id.Name): acc.Add(id.Name); break;
            case BinaryExpr b: CollectIdentifiers(b.Left, fieldNames, acc); CollectIdentifiers(b.Right, fieldNames, acc); break;
            case UnaryExpr u: CollectIdentifiers(u.Operand, fieldNames, acc); break;
            case MemberAccessExpr m: CollectIdentifiers(m.Object, fieldNames, acc); break;
            case IndexExpr ix: CollectIdentifiers(ix.Collection, fieldNames, acc); CollectIdentifiers(ix.Index, fieldNames, acc); break;
            case CallExpr c:
                CollectIdentifiers(c.Target, fieldNames, acc);
                foreach (var a in c.Arguments) CollectIdentifiers(a, fieldNames, acc);
                break;
            case IfExpr ife:
                CollectIdentifiers(ife.Condition, fieldNames, acc);
                CollectIdentifiers(ife.ThenBranch, fieldNames, acc);
                CollectIdentifiers(ife.ElseBranch, fieldNames, acc);
                break;
        }
    }

    /// <summary>
    /// Deterministically maps a <c>check</c> rejection kind to a parse code:
    /// a fixed standard name, the <c>Invalid&lt;AliasName&gt;</c> family for an
    /// alias whose kind matches, otherwise a <c>Custom:</c>-prefixed kind.
    /// </summary>
    private static string ResolveCheckCode(CheckClause check, string? aliasName)
    {
        var kind = CommonEmitter.ResolveVariantName(check.RejectsExpr);
        if (StandardCodes.Contains(kind))
            return kind;
        if (aliasName is not null && string.Equals(kind, "Invalid" + aliasName, StringComparison.Ordinal))
            return kind;
        return "Custom:" + kind;
    }

    /// <summary>The optional <c>, "message"</c> argument fragment for a ParseError.</summary>
    private static string CheckMessageLiteral(CheckClause check)
    {
        // Prefer the `because` rationale; else a literal string argument of the
        // rejection (e.g. `rejects InvalidMoney("Money cannot be negative")`).
        var text = check.Because ?? FirstStringArg(check.RejectsExpr);
        return text is null ? "" : $", {Quote(text)}";
    }

    private static string? FirstStringArg(AstNode rejects) =>
        rejects is CallExpr { Arguments: { Count: > 0 } args } && args[0] is LiteralExpr { Kind: LiteralKind.String } lit
            ? lit.RawValue
            : null;

    private static void EmitScalarCoercion(
        StringBuilder sb, string ind, string rawExpr, string assignTo, TypeRef baseType,
        Registry registry, string resultTypeName, string onFail)
    {
        if (registry.IsParseable(baseType.Name))
        {
            // Alias-of-alias: coerce through the underlying alias parser.
            var parser = EmittedTypeNames.ForParser(baseType.Name);
            sb.AppendLine($"{ind}var __bv = {parser}.ParseAt({rawExpr}, path, draft);");
            sb.AppendLine($"{ind}if (!__bv.IsSuccess) {{ foreach (var __e in __bv.Errors) errors.Add(__e); return ParseResult.Failure<{resultTypeName}>(errors); }}");
            sb.AppendLine($"{ind}var {assignTo} = __bv.Value;");
            return;
        }
        if (TryScalarSupport(baseType.Name, out var tryMethod, out _))
        {
            sb.AppendLine($"{ind}if (!{EmittedTypeNames.ParseSupportClass}.{tryMethod}({rawExpr}, out var {assignTo})) {{ {onFail} }}");
            return;
        }
        // Fallback: opaque cast.
        var ct = CommonEmitter.ResolveType(baseType);
        sb.AppendLine($"{ind}if ({rawExpr} is not {ct} {assignTo}) {{ {onFail} }}");
    }

    private static bool TryScalarSupport(string trulicType, out string tryMethod, out string csType)
    {
        (tryMethod, csType) = trulicType switch
        {
            "Integer" => ("TryInt", "int"),
            "Decimal" => ("TryDecimal", "decimal"),
            "String" => ("TryString", "string"),
            "Boolean" => ("TryBool", "bool"),
            "Uuid" => ("TryGuid", "System.Guid"),
            "DateTime" => ("TryDateTimeOffset", "System.DateTimeOffset"),
            "Date" => ("TryDateOnly", "System.DateOnly"),
            "Time" => ("TryTimeOnly", "System.TimeOnly"),
            "Bytes" => ("TryBytes", "byte[]"),
            _ => ("", ""),
        };
        return tryMethod.Length > 0;
    }

    /// <summary>The qualified <c>{Type}Parser.ParseAt</c> call target for a named type.</summary>
    private static string ParserCallTarget(TypeRef type) =>
        $"{EmittedTypeNames.ForParser(type.Name)}.ParseAt";

    private static string DelegateName(string typeParam) => "__parse_" + typeParam;

    private static string OkVar(string fieldName) => "__ok_" + fieldName;

    private static string CombineExpr(string pathVar, string segment) =>
        $"{EmittedTypeNames.ParseSupportClass}.Combine({pathVar}, {Quote(segment)})";

    private static string Quote(string s) => "\"" + CommonEmitter.EscapeStringLiteral(s) + "\"";

    private const string SupportClassBody = """
        internal static class __TrulicParseSupport
        {
            internal static string Combine(string path, string seg) => path.Length == 0 ? seg : path + "." + seg;
            internal static string Index(string path, int i) => path + "[" + i.ToString(System.Globalization.CultureInfo.InvariantCulture) + "]";
            internal static string Key(string path, string key) => path + "[\"" + key + "\"]";

            internal static System.Collections.Generic.IReadOnlyDictionary<string, string> MetaActual(object? raw) =>
                new System.Collections.Generic.Dictionary<string, string>
                {
                    ["actual"] = System.Convert.ToString(raw, System.Globalization.CultureInfo.InvariantCulture) ?? "null",
                };

            internal static bool AsMap(object? raw, out System.Collections.Generic.IReadOnlyDictionary<string, object?> map)
            {
                if (raw is System.Collections.Generic.IReadOnlyDictionary<string, object?> ro) { map = ro; return true; }
                if (raw is System.Collections.Generic.IDictionary<string, object?> d)
                {
                    var copy = new System.Collections.Generic.Dictionary<string, object?>();
                    foreach (var kv in d) copy[kv.Key] = kv.Value;
                    map = copy; return true;
                }
                map = System.Collections.Immutable.ImmutableDictionary<string, object?>.Empty; return false;
            }

            internal static bool AsList(object? raw, out System.Collections.Generic.IReadOnlyList<object?> list)
            {
                if (raw is System.Collections.Generic.IReadOnlyList<object?> rl) { list = rl; return true; }
                if (raw is string) { list = System.Array.Empty<object?>(); return false; }
                if (raw is System.Collections.IEnumerable e)
                {
                    var tmp = new System.Collections.Generic.List<object?>();
                    foreach (var x in e) tmp.Add(x);
                    list = tmp; return true;
                }
                list = System.Array.Empty<object?>(); return false;
            }

            internal static bool TryString(object? raw, out string value)
            {
                if (raw is string s) { value = s; return true; }
                value = ""; return false;
            }

            internal static bool TryInt(object? raw, out int value)
            {
                switch (raw)
                {
                    case int i: value = i; return true;
                    case long l when l >= int.MinValue && l <= int.MaxValue: value = (int)l; return true;
                    case short sh: value = sh; return true;
                    case byte b: value = b; return true;
                }
                if (raw is string s && int.TryParse(s, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out var p)) { value = p; return true; }
                value = 0; return false;
            }

            internal static bool TryDecimal(object? raw, out decimal value)
            {
                switch (raw)
                {
                    case decimal d: value = d; return true;
                    case int i: value = i; return true;
                    case long l: value = l; return true;
                    case double db: value = (decimal)db; return true;
                    case float f: value = (decimal)f; return true;
                }
                if (raw is string s && decimal.TryParse(s, System.Globalization.NumberStyles.Number, System.Globalization.CultureInfo.InvariantCulture, out var p)) { value = p; return true; }
                value = 0m; return false;
            }

            internal static bool TryBool(object? raw, out bool value)
            {
                if (raw is bool b) { value = b; return true; }
                if (raw is string s && bool.TryParse(s, out var p)) { value = p; return true; }
                value = false; return false;
            }

            internal static bool TryGuid(object? raw, out System.Guid value)
            {
                if (raw is System.Guid g) { value = g; return true; }
                if (raw is string s && System.Guid.TryParse(s, out var p)) { value = p; return true; }
                value = default; return false;
            }

            internal static bool TryDateTimeOffset(object? raw, out System.DateTimeOffset value)
            {
                if (raw is System.DateTimeOffset d) { value = d; return true; }
                if (raw is string s && System.DateTimeOffset.TryParse(s, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var p)) { value = p; return true; }
                value = default; return false;
            }

            internal static bool TryDateOnly(object? raw, out System.DateOnly value)
            {
                if (raw is System.DateOnly d) { value = d; return true; }
                if (raw is string s && System.DateOnly.TryParse(s, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var p)) { value = p; return true; }
                value = default; return false;
            }

            internal static bool TryTimeOnly(object? raw, out System.TimeOnly value)
            {
                if (raw is System.TimeOnly t) { value = t; return true; }
                if (raw is string s && System.TimeOnly.TryParse(s, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var p)) { value = p; return true; }
                value = default; return false;
            }

            internal static bool TryBytes(object? raw, out byte[] value)
            {
                if (raw is byte[] b) { value = b; return true; }
                if (raw is string s)
                {
                    try { value = System.Convert.FromBase64String(s); return true; }
                    catch (System.FormatException) { }
                }
                value = System.Array.Empty<byte>(); return false;
            }
        }
        """;
}
