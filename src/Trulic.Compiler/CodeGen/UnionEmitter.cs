using System.Text;
using Trulic.Compiler.CoreIr;
using Trulic.Compiler.Hir;
using Trulic.Compiler.Naming;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.CodeGen;

/// <summary>Writes a union or an error as C# on an <see cref="IndentedCodeWriter"/>. Its cases, in order, come from the
/// declaration's <see cref="CoreUnion"/> or <see cref="CoreError"/>; field types, docs and attributes from the typed case
/// each one lowers from.</summary>
public static class UnionEmitter
{
    internal static string EmitUnion(
        BoundUnionDecl decl,
        bool isDomainEvent,
        ParserEmitter.Registry? parserRegistry,
        IReadOnlyDictionary<string, string>? docCrefs,
        Func<Hir.BoundTypeRef, bool>? isTrait,
        bool statusColumn,
        string? nestedMembers,
        CodeGenSession session)
    {
        var core = session.CoreDeclaration<CoreUnion>(decl.Name);
        var variants = Paired(decl.Name, core.Variants, decl.Variants);
        if (core.TypeCases.Length != decl.TypeCases.Length)
            throw new InvalidOperationException($"'{decl.Name}' declares {decl.TypeCases.Length} type cases and lowers {core.TypeCases.Length}");
        var parsers = parserRegistry is not null ? ParserEmitter.EmitMembers(decl, parserRegistry) : null;
        var declared = new List<string> { "Variants" };
        if (parserRegistry is not null)
            declared.AddRange(ReservedMemberNames.ParserMemberNames);
        if (decl.Transitions is { } block && block.GeneratesCommands(decl.TypeParameters))
            declared.AddRange(ReservedMemberNames.CommandReservedNames);
        var members = new List<string>();
        if (parsers is not null)
            members.Add(parsers);
        // The walk an entry point re-checks a host's value with.
        if (session.Expressions.EmittingModuleName is { } module)
        {
            var self = decl.Name + GenericParameterEmission.TypeParameterList(decl.TypeParameters, GenericParameterEmission.For(decl));
            var verify = new StringBuilder();
            session.Expressions.EmitDeclarationVerify(verify, module, decl, self, ownChecks: false);
            if (verify.Length > 0)
                members.Add(verify.ToString());
        }
        var governed = decl.Transitions is not null;
        var initState = decl.Transitions?.InitState;
        if (statusColumn)
            members.Add(StatusColumn(decl.Name, variants, governed, initState, emitParser: parserRegistry is not null));
        // A transitions block's command union and nested __Transitions live in the union.
        if (!string.IsNullOrEmpty(nestedMembers))
            members.Add(nestedMembers!.EndsWith("\n", StringComparison.Ordinal) ? nestedMembers : nestedMembers + Environment.NewLine);
        var extraMembers = members.Count == 0 ? null : string.Join("\n", members);
        var hasTypeCases = decl.TypeCases.Length > 0;
        var caseConverters = WireFormWriter.CaseRecordConverters(
            decl.Name, decl.TypeParameters, variants, parserRegistry, governed: !hasTypeCases && governed, initState);
        var isGeneric = decl.TypeParameters.Length > 0;
        var wireForm = !hasTypeCases || isGeneric ? WireFormWriter.UnionConverter(decl, parserRegistry) : null;
        var writer = new IndentedCodeWriter();
        if (hasTypeCases)
        {
            var write = parserRegistry is not null && !isGeneric ? WireFormWriter.EmitWrite(decl, parserRegistry) : null;
            WriteTypeUnion(session, writer, decl, variants, isDomainEvent, extraMembers, write, docCrefs, isTrait ?? (_ => false),
                caseConverters.Attributes, wireForm?.Attribute, emitConverter: !isGeneric && (decl.Visibility.EmitsPublic() || parserRegistry is not null));
        }
        else
        {
            WriteAbstractUnion(session, writer, decl.Name, GenericParameterEmission.EmittedNames(decl), variants, decl.Doc, isDomainEvent, extraMembers, docCrefs,
                declared, rechecked: session.Expressions.DeclarationVerifies(decl), visibility: decl.Visibility, declaredVariants: true,
                caseAttributes: caseConverters.Attributes, converterAttribute: wireForm?.Attribute,
                governed: governed, initState: initState, tree: session.Expressions.HasTreeChildren(decl));
        }
        if (wireForm is { } form)
            writer.WriteRendered(form.Class);
        writer.WriteRendered(caseConverters.Classes);
        return writer.ToString();
    }

    /// <summary>The typed cases of <paramref name="owner"/>, each paired with the case it lowers to; an error may carry
    /// cases its declaration does not write, which follow the written ones.</summary>
    private static IReadOnlyList<BoundVariant> Paired(
        string owner, System.Collections.Immutable.ImmutableArray<CoreVariant> core, IReadOnlyList<BoundVariant> written)
    {
        if (core.Length > written.Count)
            throw new InvalidOperationException($"'{owner}' declares {written.Count} cases and lowers {core.Length}");
        for (var i = 0; i < core.Length; i++)
        {
            if (!string.Equals(core[i].Name, written[i].Name, StringComparison.Ordinal)
                || !core[i].Fields.Select(field => field.Name).SequenceEqual(written[i].Fields.Select(field => field.Name), StringComparer.Ordinal))
                throw new InvalidOperationException($"the case '{written[i].Name}' of '{owner}' lowers to '{core[i].Name}'");
        }
        return written;
    }

    private static string StatusColumn(string name, IReadOnlyList<BoundVariant> variants, bool governed, string? initState, bool emitParser)
    {
        var writer = new IndentedCodeWriter(level: 1);
        writer.WriteLine("/// <summary>The state's name, as a status column stores it.</summary>");
        writer.WriteLine($"public string Name => {CommonEmitter.OpenSubject("this", variants.Count)} switch");
        using (writer.Block(closingSuffix: ";"))
        {
            foreach (var variant in variants)
                writer.WriteLine($"Variants.{variant.Name} => \"{variant.Name}\",");
            writer.WriteLine($"_ => throw new {EmittedFrameworkTypeNames.InvalidOperationException}(),");
        }
        if (!emitParser) return writer.ToString();
        var available = string.Join(", ", variants.Select(v => v.Name));
        writer.WriteLine();
        writer.WriteLine("/// <summary>The state <paramref name=\"name\"/> names, as a status column stores it.</summary>");
        if (governed && initState is null)
        {
            writer.WriteLine($"public static {EmittedTypeNames.ParseResult}<{name}> Parse(string name) => {EmittedTypeNames.ParseResult}.Failure<{name}>(new {EmittedFrameworkTypeNames.List}<{EmittedTypeNames.ParseError}> {{ new {EmittedTypeNames.ParseError}(\"\", \"CreationNotAllowed\", \"'{name}' declares no initial state for creation\") }});");
        }
        else
        {
            writer.WriteLine($"public static {EmittedTypeNames.ParseResult}<{name}> Parse(string name) => name switch");
            using (writer.Block(closingSuffix: ";"))
            {
                foreach (var variant in variants)
                {
                    if (!governed || string.Equals(variant.Name, initState, StringComparison.Ordinal))
                        writer.WriteLine($"\"{variant.Name}\" => {EmittedTypeNames.ParseResult}.Success<{name}>({variant.Name}),");
                    else
                        writer.WriteLine($"\"{variant.Name}\" => {EmittedTypeNames.ParseResult}.Failure<{name}>(new {EmittedFrameworkTypeNames.List}<{EmittedTypeNames.ParseError}> {{ new {EmittedTypeNames.ParseError}(\"\", \"InvalidInitialState\", \"Expected initial state '{initState}'\") }}),");
                }
                writer.WriteLine($"_ => {EmittedTypeNames.ParseResult}.Failure<{name}>(new {EmittedFrameworkTypeNames.List}<{EmittedTypeNames.ParseError}> {{ new {EmittedTypeNames.ParseError}(\"\", \"UnknownUnionTag\", null, new {EmittedFrameworkTypeNames.Dictionary}<string, string> {{ [\"availableTags\"] = \"{available}\" }}) }}),");
            }
        }
        return writer.ToString();
    }

    private static void WriteTypeUnion(
        CodeGenSession session,
        IndentedCodeWriter writer,
        BoundUnionDecl decl,
        IReadOnlyList<BoundVariant> variants,
        bool isDomainEvent,
        string? parsers,
        string? write,
        IReadOnlyDictionary<string, string>? docCrefs,
        Func<Hir.BoundTypeRef, bool> isTrait,
        Func<string, string?> caseAttributes,
        string? converterAttribute,
        bool emitConverter)
    {
        var name = decl.Name;
        var typeParams = GenericParameterEmission.TypeParameterList(decl.TypeParameters, GenericParameterEmission.For(decl));
        var self = name + typeParams;
        var cases = new List<(string Tag, string Type, bool Inline, BoundVariant? Variant)>();
        foreach (var typeCase in decl.TypeCases)
            cases.Add((typeCase.CaseName, session.Common.ResolveType(typeCase), false, null));
        foreach (var variant in variants)
            cases.Add((variant.Name, $"Variants.{variant.Name}", true, variant));

        writer.WriteRendered(CommonEmitter.EmitDocText(decl.Doc, crefs: docCrefs));
        var baseTypes = new List<string>();
        if (isDomainEvent) baseTypes.Add(EmittedTypeNames.IDomainEvent);
        baseTypes.Add($"{EmittedFrameworkTypeNames.IEquatable}<{self}>");
        baseTypes.Add($"{EmittedFrameworkTypeNames.IComparable}<{self}>");
        baseTypes.Add(EmittedTypeNames.IHostInput);
        if (session.Expressions.DeclarationVerifies(decl))
            baseTypes.Add(ExpressionEmitSession.RecheckedInterface);
        writer.WriteLine(CommonEmitter.CoverageExclusionAttribute);
        writer.WriteLine(CommonEmitter.GeneratedTypeAttribute);
        if (converterAttribute is not null)
            writer.WriteLine(converterAttribute);
        else if (emitConverter)
            writer.WriteLine($"[{EmittedFrameworkTypeNames.JsonConverterAttribute}(typeof({WireFormWriter.UnionConverterName(name)}))]");
        var governed = decl.Transitions is not null;
        var typeKind = governed ? "sealed class" : "readonly struct";
        writer.WriteLine($"{decl.Visibility.CSharpAccessibility()} {typeKind} {self} : {string.Join(", ", baseTypes)}");
        using (writer.Block())
        {
            writer.WriteLine("private readonly object? _value;");
            writer.WriteLine("private readonly int _case;");
            writer.WriteLine();
            using (writer.Block($"private {name}(int @case, object? value)"))
            {
                writer.WriteLine("_case = @case;");
                writer.WriteLine("_value = value;");
            }
            writer.WriteLine();
            writer.WriteLine("/// <summary>The value of the case this union holds.</summary>");
            writer.WriteLine("public object? Value => _value;");
            using (writer.Block($"void {EmittedTypeNames.IHostInput}.ValidateInput(string parameter)"))
            {
                writer.WriteLine($"{EmittedTypeNames.HostInput}.Require(_value, parameter);");
                // A host can implement two trait cases. A match can read either, regardless of the stored tag.
                for (var i = 0; i < decl.TypeCases.Length; i++)
                {
                    if (!isTrait(decl.TypeCases[i])) continue;
                    writer.WriteLine($"if (_value is not {EmittedTypeNames.IHostInput} && _value is {EmittedTypeNames.IHostInput}<{cases[i].Type}> __trait{i})");
                    using (writer.Indent())
                        writer.WriteLine($"__trait{i}.ValidateInput(parameter);");
                }
            }
            writer.WriteLine();
            writer.WriteLine("/// <summary>The case this union holds, as its declaration writes it.</summary>");
            writer.WriteLine("public string Case => _case switch");
            using (writer.Block(closingSuffix: ";"))
            {
                for (var i = 0; i < cases.Count; i++)
                    writer.WriteLine($"{i} => {Quote(cases[i].Tag)},");
                writer.WriteLine("_ => \"\",");
            }

            var initState = decl.Transitions?.InitState;
            for (var i = 0; i < cases.Count; i++)
            {
                var (tag, type, inline, variant) = cases[i];
                var allowPublic = !governed || string.Equals(tag, initState, StringComparison.Ordinal);
                writer.WriteLine();
                if (inline)
                {
                    if (variant!.Fields.Length > 0)
                    {
                        var paramList = string.Join(", ", variant.Fields.Select(f =>
                            $"{session.Common.ResolveType(f.Type)} {CSharpSpelling.EscapeCSharpIdentifier(CSharpSpelling.ToCamelCase(f.Name))}"));
                        var argList = string.Join(", ", variant.Fields.Select(f =>
                            CSharpSpelling.EscapeCSharpIdentifier(CSharpSpelling.ToCamelCase(f.Name))));
                        if (allowPublic)
                            writer.WriteLine($"public static {self} {variant.Name}({paramList}) => new {self}({i}, new Variants.{variant.Name}({argList}));");
                        if (governed)
                        {
                            var safeName = EmittedTypeNames.SafeCaseMethodSuffix(variant.Name);
                            writer.WriteLine($"private static {self} __New_{safeName}({paramList}) => new {self}({i}, new Variants.{variant.Name}({argList}));");
                            writer.WriteLine("[global::System.ComponentModel.EditorBrowsable(global::System.ComponentModel.EditorBrowsableState.Never)]");
                            writer.WriteLine($"internal static {self} __RestoreVariant_{safeName}({EmittedTypeNames.RestorationToken} __token, {paramList}) => __token is not null ? __New_{safeName}({argList}) : throw new global::System.ArgumentNullException(nameof(__token));");
                            if (session.EmitVerificationBridge)
                            {
                                writer.WriteLine("[global::System.ComponentModel.EditorBrowsable(global::System.ComponentModel.EditorBrowsableState.Never)]");
                                writer.WriteLine($"public static {self} __VerifyCase_{safeName}({EmittedTypeNames.VerificationToken} __token, {paramList}) => __token is not null ? __New_{safeName}({argList}) : throw new global::System.ArgumentNullException(nameof(__token));");
                            }
                        }
                    }
                    else
                    {
                        if (allowPublic)
                            writer.WriteLine($"public static readonly {self} {variant.Name} = new {self}({i}, new Variants.{variant.Name}());");
                        if (governed)
                        {
                            var safeName = EmittedTypeNames.SafeCaseMethodSuffix(variant.Name);
                            writer.WriteLine($"private static readonly {self} __v_{safeName} = new {self}({i}, new Variants.{variant.Name}());");
                            writer.WriteLine($"private static {self} __New_{safeName}() => __v_{safeName};");
                            writer.WriteLine("[global::System.ComponentModel.EditorBrowsable(global::System.ComponentModel.EditorBrowsableState.Never)]");
                            writer.WriteLine($"internal static {self} __RestoreVariant_{safeName}({EmittedTypeNames.RestorationToken} __token) => __token is not null ? __v_{safeName} : throw new global::System.ArgumentNullException(nameof(__token));");
                            if (session.EmitVerificationBridge)
                            {
                                writer.WriteLine("[global::System.ComponentModel.EditorBrowsable(global::System.ComponentModel.EditorBrowsableState.Never)]");
                                writer.WriteLine($"public static {self} __VerifyCase_{safeName}({EmittedTypeNames.VerificationToken} __token) => __token is not null ? __v_{safeName} : throw new global::System.ArgumentNullException(nameof(__token));");
                            }
                        }
                    }
                    if (allowPublic)
                        writer.WriteLine($"public static implicit operator {self}({type} value) => new {self}({i}, value);");
                }
                else
                {
                    if (allowPublic)
                    {
                        writer.WriteLine($"/// <summary>The union holding the case <c>{XmlEscape(tag)}</c>.</summary>");
                        using (writer.Block($"public {name}({type} value)"))
                        {
                            writer.WriteLine($"_case = {i};");
                            writer.WriteLine("_value = value;");
                        }
                        writer.WriteLine();
                        if (!isTrait(decl.TypeCases[i]))
                            writer.WriteLine($"public static implicit operator {self}({type} value) => new {self}(value);");
                        writer.WriteLine();
                    }
                    if (governed)
                    {
                        var safeTag = EmittedTypeNames.SafeCaseMethodSuffix(tag);
                        writer.WriteLine($"private static {self} __New_{safeTag}({type} value) => new {self}({i}, value);");
                        writer.WriteLine("[global::System.ComponentModel.EditorBrowsable(global::System.ComponentModel.EditorBrowsableState.Never)]");
                        writer.WriteLine($"internal static {self} __RestoreVariant_{safeTag}({EmittedTypeNames.RestorationToken} __token, {type} value) => __token is not null ? new {self}({i}, value) : throw new global::System.ArgumentNullException(nameof(__token));");
                        if (session.EmitVerificationBridge)
                        {
                            writer.WriteLine("[global::System.ComponentModel.EditorBrowsable(global::System.ComponentModel.EditorBrowsableState.Never)]");
                            writer.WriteLine($"public static {self} __VerifyCase_{safeTag}({EmittedTypeNames.VerificationToken} __token, {type} value) => __token is not null ? new {self}({i}, value) : throw new global::System.ArgumentNullException(nameof(__token));");
                        }
                    }
                }
                using (writer.Block($"public bool TryGet(out {type} value)"))
                {
                    writer.WriteLine($"if (_case == {i}) {{ value = ({type})_value!; return true; }}");
                    writer.WriteLine("value = default!;");
                    writer.WriteLine("return false;");
                }
            }

            if (variants.Count > 0)
            {
                writer.WriteLine();
                writer.WriteLine("/// <summary>The records of the inline cases.</summary>");
                writer.WriteLine("public static class Variants");
                using (writer.Block())
                {
                    foreach (var variant in variants)
                    {
                        writer.WriteRendered(CommonEmitter.EmitDocText(variant.Doc, writer.CurrentIndent, docCrefs));
                        if (caseAttributes(variant.Name) is { } caseAttr)
                            writer.WriteLine(caseAttr);
                        if (variant.Fields.Length == 0)
                        {
                            using (writer.Block($"public sealed record {variant.Name}() : {EmittedTypeNames.IDeclaredVariant}"))
                                WriteRendered(writer, (sb, indent) => CommonEmitter.EmitDeclaredVariantPayload(sb, [], _ => false, indent));
                            continue;
                        }
                        var fields = string.Join(", ", variant.Fields.Select(f =>
                            $"{session.Common.ResolveType(f.Type)} {f.Name}"));
                        var inputs = session.Expressions.HostFields(variant.Fields);
                        var contract = inputs.Count == 0 ? "" : $", {EmittedTypeNames.IHostInput}";
                        using (writer.Block($"public sealed record {variant.Name}({fields}) : {EmittedTypeNames.IDeclaredVariant}{contract}"))
                        {
                            session.Expressions.WriteHostFields(writer, inputs);
                            WriteRendered(writer, (sb, indent) =>
                                CommonEmitter.EmitInstantNormalization(sb, variant.Fields, session.Common.ResolveType, indent));
                            WriteRendered(writer, (sb, indent) => CommonEmitter.EmitValueEquality(
                                sb, variant.Name, variant.Fields.Select(f => (f.Name, session.Common.ResolveType(f.Type))).ToList(),
                                derived: false, indent: indent));
                            WriteRendered(writer, (sb, indent) =>
                                CommonEmitter.EmitValueRendering(sb, FieldNames(variant), derived: false, Hidden(session, variant), indent));
                            WriteRendered(writer, (sb, indent) => CommonEmitter.EmitDeclaredVariantPayload(sb, FieldNames(variant), Hidden(session, variant), indent));
                        }
                    }
                }
            }

            writer.WriteLine();
            if (governed)
                writer.WriteLine($"public bool Equals({self}? other) => other is not null && _case == other._case && _case switch");
            else
                writer.WriteLine($"public bool Equals({self} other) => _case == other._case && _case switch");
            using (writer.Block(closingSuffix: ";"))
            {
                for (var i = 0; i < cases.Count; i++)
                    writer.WriteLine($"{i} => {CommonEmitter.RuntimeEquality}.AreEqual<{cases[i].Type}>(({cases[i].Type})_value!, ({cases[i].Type})other._value!),");
                writer.WriteLine("_ => true,");
            }
            writer.WriteLine();
            writer.WriteLine($"public override bool Equals(object? obj) => obj is {self} other && Equals(other);");
            writer.WriteLine();
            writer.WriteLine($"public override int GetHashCode() => unchecked((_case * 31) + {CommonEmitter.RuntimeEquality}.HashOf<object>(_value));");
            writer.WriteLine();
            if (governed)
            {
                writer.WriteLine($"public static bool operator ==({self}? left, {self}? right) => left is null ? right is null : left.Equals(right);");
                writer.WriteLine();
                writer.WriteLine($"public static bool operator !=({self}? left, {self}? right) => !(left == right);");
            }
            else
            {
                writer.WriteLine($"public static bool operator ==({self} left, {self} right) => left.Equals(right);");
                writer.WriteLine();
                writer.WriteLine($"public static bool operator !=({self} left, {self} right) => !left.Equals(right);");
            }
            writer.WriteLine();
            var cmpParam = governed ? $"{self}? other" : $"{self} other";
            using (writer.Block($"int {EmittedFrameworkTypeNames.IComparable}<{self}>.CompareTo({cmpParam})"))
            {
                if (governed)
                    writer.WriteLine("if (other is null) return 1;");
                writer.WriteLine("if (_case != other._case) return _case < other._case ? -1 : 1;");
                writer.WriteLine("return _case switch");
                using (writer.Block(closingSuffix: ";"))
                {
                    for (var i = 0; i < cases.Count; i++)
                        writer.WriteLine($"{i} => {CSharpSpelling.OrderingCall(cases[i].Type, $"({cases[i].Type})_value!", $"({cases[i].Type})other._value!")},");
                    writer.WriteLine("_ => 0,");
                }
            }
            writer.WriteLine();
            writer.WriteLine($"public override string ToString() => {CommonEmitter.RuntimeRender}.DescribeNested(_value) ?? \"\";");

            if (parsers is not null)
            {
                writer.WriteLine();
                writer.WriteRendered(parsers);
            }
        }

        if (!emitConverter)
            return;
        writer.WriteLine();
        writer.WriteLine(CommonEmitter.CoverageExclusionAttribute);
        writer.WriteLine($"{decl.Visibility.CSharpAccessibility()} sealed class {WireFormWriter.UnionConverterName(name)}{typeParams} : {EmittedFrameworkTypeNames.JsonConverterOf}<{self}>");
        using (writer.Block())
        {
            if (governed)
                writer.WriteLine("public override bool HandleNull => true;");
            var read = $"public override {self} Read(ref {EmittedFrameworkTypeNames.Utf8JsonReader} reader, {EmittedFrameworkTypeNames.Type} typeToConvert, {EmittedFrameworkTypeNames.JsonSerializerOptions} options)";
            if (parsers is not null)
            {
                using (writer.Block(read))
                {
                    writer.WriteLine("int __depth = reader.CurrentDepth;");
                    writer.WriteLine($"using {EmittedFrameworkTypeNames.JsonDocument} document = {EmittedFrameworkTypeNames.JsonDocument}.ParseValue(ref reader);");
                    // The converter's members (`Read`, `Type`, …) hide a union of that name.
                    writer.WriteLine($"{EmittedTypeNames.ParseResult}<{self}> parsed = {EmittedTypeNames.TrulicJson}.GetRestorationToken(options) is {{ }} __rt ? {session.Common.ResolveTypeName(name)}.__RestoreAt(document.RootElement.Clone(), \"\", __rt) : {session.Common.ResolveTypeName(name)}.ParseAt(document.RootElement.Clone(), \"\", false);");
                    writer.WriteLine("if (parsed.IsSuccess) return parsed.Value;");
                    writer.WriteLine($"throw {EmittedTypeNames.TrulicJson}.ThrowParseFailure({Quote(name)}, parsed.Errors, __depth > 0);");
                }
            }
            else
            {
                writer.WriteLine(read + " =>");
                using (writer.Indent())
                    writer.WriteLine($"throw new {EmittedFrameworkTypeNames.JsonException}(\"{name} reads through its Parse members\");");
            }
            writer.WriteLine();
            if (write is not null)
            {
                writer.WriteRendered(write);
                return;
            }
            using (writer.Block($"public override void Write({EmittedFrameworkTypeNames.Utf8JsonWriter} writer, {self} value, {EmittedFrameworkTypeNames.JsonSerializerOptions} options)"))
            {
                writer.WriteLine("writer.WriteStartObject();");
                writer.WriteLine("writer.WriteString(\"case\", value.Case);");
                writer.WriteLine("writer.WritePropertyName(\"value\");");
                writer.WriteLine($"using {EmittedTypeNames.TrulicJson}.CivilTimeOperation __civilTime = {EmittedTypeNames.ParseSupportClass}.BeginJsonOperation();");
                writer.WriteLine($"{EmittedFrameworkTypeNames.JsonSerializer}.Serialize(writer, value.Value, value.Value?.GetType() ?? typeof(object), {EmittedTypeNames.ParseSupportClass}.OptionsFor(options, value.Value?.GetType() ?? typeof(object)));");
                writer.WriteLine("writer.WriteEndObject();");
            }
        }
    }

    internal static IEnumerable<string> EmittedMemberNames(BoundUnionDecl decl, bool statusColumn) =>
        (decl.TypeCases.Length > 0 ? ReservedMemberNames.TypeUnionReservedNames.Concat(WireFormMemberNames) : ReservedMemberNames.UnionReservedNames)
            .Concat(statusColumn ? ReservedMemberNames.StatusColumnReservedNames : [])
            .Concat(decl.Variants.Select(variant => variant.Name));

    /// <summary>The members the error with the cases <paramref name="variants"/> declares.</summary>
    internal static IEnumerable<string> EmittedMemberNames(IEnumerable<BoundVariant> variants) =>
        ReservedMemberNames.ErrorReservedNames.Concat(variants.Select(variant => variant.Name));

    private static Func<string, bool> Hidden(CodeGenSession session, BoundVariant variant) =>
        field => session.Hides(variant.Fields, field);

    private static List<string> FieldNames(BoundVariant variant) => [.. variant.Fields.Select(field => field.Name)];

    private static readonly string[] WireFormMemberNames =
        ["Read", "Write", "CanConvert", "HandleNull", "Type", "ReadAsPropertyName", "WriteAsPropertyName"];

    internal static string Quote(string value) =>
        "\"" + value.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"";

    private static string XmlEscape(string value) =>
        value.Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;");

    /// <summary>Writes the error <paramref name="decl"/> with the cases <paramref name="effective"/>: the ones it
    /// declares and any the module adds, such as <c>Unexpected</c>.</summary>
    internal static string EmitError(
        BoundErrorDecl decl, IReadOnlyList<BoundVariant> effective, IReadOnlyDictionary<string, string>? docCrefs,
        ParserEmitter.Registry? parserRegistry, CodeGenSession session)
    {
        var variants = Paired(decl.Name, session.CoreDeclaration<CoreError>(decl.Name).Variants, effective);
        var caseConverters = WireFormWriter.CaseRecordConverters(
            decl.Name, [], variants, parserRegistry);
        var parsers = parserRegistry is not null ? ParserEmitter.EmitMembers(decl, parserRegistry) : null;
        var wireForm = WireFormWriter.UnionConverter(decl.AsUnion([.. effective]), parserRegistry);
        var writer = new IndentedCodeWriter();
        WriteAbstractUnion(
            session, writer, decl.Name, [], variants, decl.Doc, isDomainEvent: false, extraMembers: parsers, docCrefs,
            parsers is null ? ["Variants"] : ["Variants", .. ReservedMemberNames.ParserMemberNames],
            visibility: decl.Visibility, declaredVariants: true, caseAttributes: caseConverters.Attributes,
            converterAttribute: wireForm?.Attribute);
        if (wireForm is { } form)
            writer.WriteRendered(form.Class);
        writer.WriteRendered(caseConverters.Classes);
        return writer.ToString();
    }

    private static void WriteAbstractUnion(
        CodeGenSession session,
        IndentedCodeWriter writer,
        string name,
        IReadOnlyList<string> typeParams,
        IReadOnlyList<BoundVariant> variants,
        string? doc,
        bool isDomainEvent,
        string? extraMembers,
        IReadOnlyDictionary<string, string>? docCrefs,
        IReadOnlyCollection<string> declared,
        bool rechecked = false,
        Visibility visibility = Visibility.Public,
        bool declaredVariants = false,
        Func<string, string?>? caseAttributes = null,
        string? converterAttribute = null,
        bool governed = false,
        string? initState = null,
        bool tree = false)
    {
        var typeParamStr = typeParams.Count > 0
            ? $"<{string.Join(", ", typeParams)}>"
            : "";
        var self = name + typeParamStr;

        writer.WriteRendered(CommonEmitter.EmitDocText(doc, crefs: docCrefs));
        var baseTypes = new List<string>();
        if (isDomainEvent) baseTypes.Add(EmittedTypeNames.IDomainEvent);
        if (governed) baseTypes.Add($"{EmittedFrameworkTypeNames.IEquatable}<{self}>");
        baseTypes.Add($"{EmittedFrameworkTypeNames.IComparable}<{self}>");
        if (rechecked)
            baseTypes.Add(ExpressionEmitSession.RecheckedInterface);
        writer.WriteLine(CommonEmitter.CoverageExclusionAttribute);
        writer.WriteLine(CommonEmitter.GeneratedTypeAttribute);
        if (converterAttribute is not null)
            writer.WriteLine(converterAttribute);
        var typeKind = governed ? "closed class" : "closed record";
        writer.WriteLine($"{visibility.CSharpAccessibility()} {typeKind} {self} : {string.Join(", ", baseTypes)}");
        using (writer.Block())
        {
            writer.WriteLine($"private {name}() {{ }}");
            writer.WriteLine();

            if (governed)
            {
                writer.WriteLine($"public abstract bool Equals({self}? other);");
                writer.WriteLine($"public override bool Equals(object? obj) => obj is {self} other && Equals(other);");
                writer.WriteLine("public abstract override int GetHashCode();");
                writer.WriteLine($"public static bool operator ==({self}? left, {self}? right) => left is null ? right is null : left.Equals(right);");
                writer.WriteLine($"public static bool operator !=({self}? left, {self}? right) => !(left == right);");
                writer.WriteLine();

                foreach (var variant in variants)
                {
                    if (variant.Fields.Length == 0)
                    {
                        writer.WriteLine($"private static Variants.{variant.Name}? __v_{variant.Name};");
                    }
                    else
                    {
                        var fieldTypes = string.Join(", ", variant.Fields.Select(f => session.Common.ResolveType(f.Type)));
                        writer.WriteLine($"private delegate Variants.{variant.Name} __Maker_{variant.Name}({string.Join(", ", variant.Fields.Select(f => $"{session.Common.ResolveType(f.Type)} {CSharpSpelling.EscapeCSharpIdentifier(CSharpSpelling.ToCamelCase(f.Name))}"))});");
                        writer.WriteLine($"private static __Maker_{variant.Name}? __mk_{variant.Name};");
                    }
                }
                writer.WriteLine();
                using (writer.Block($"static {name}()"))
                {
                    foreach (var variant in variants)
                        writer.WriteLine($"Variants.{variant.Name}.__Register();");
                    if (initState is not null && variants.FirstOrDefault(v => string.Equals(v.Name, initState, StringComparison.Ordinal)) is { Fields.Length: 0 })
                        writer.WriteLine($"{initState} = __v_{initState}!;");
                }
                writer.WriteLine();
            }

            writer.WriteLine("/// <summary>");
            writer.WriteLine("/// Backing types for each variant. Nested so the public surface —");
            writer.WriteLine("/// factory members and <c>match</c> patterns — uses the declared");
            writer.WriteLine("/// variant name (<c>Name</c>), never a decorated codegen detail.");
            writer.WriteLine("/// </summary>");
            writer.WriteLine("public static class Variants");
            using (writer.Block())
            {
                foreach (var variant in variants)
                {
                    writer.WriteRendered(CommonEmitter.EmitDocText(variant.Doc, writer.CurrentIndent, docCrefs));
                    if (caseAttributes?.Invoke(variant.Name) is { } caseAttr)
                        writer.WriteLine(caseAttr);
                    var marker = declaredVariants ? $", {EmittedTypeNames.IDeclaredVariant}" : "";
                    var inputs = session.Expressions.HostFields(variant.Fields);
                    if (declaredVariants && inputs.Count > 0)
                        marker += $", {EmittedTypeNames.IHostInput}";
                    if (!governed)
                    {
                        if (variant.Fields.Length > 0)
                        {
                            bool Hides(string field) =>
                                declared.Contains(field) || variants.Any(other => !ReferenceEquals(other, variant) && other.Name == field);
                            var fields = string.Join(", ", variant.Fields.Select(f =>
                                $"{session.Common.ResolveType(f.Type)} {f.Name}"));
                            using (writer.Block($"public sealed record {variant.Name}({fields}) : {self}{marker}"))
                            {
                                WriteRendered(writer, (sb, indent) =>
                                    CommonEmitter.EmitInstantNormalization(sb, variant.Fields, session.Common.ResolveType, indent, Hides));
                                foreach (var field in variant.Fields.Where(f => Hides(f.Name)
                                             && !CommonEmitter.HoldsInstant(f.Type)))
                                    writer.WriteLine($"public new {session.Common.ResolveType(field.Type)} {field.Name} {{ get; init; }} = {field.Name};");
                                var variantFields = variant.Fields.Select(f => f.Name).ToList();
                                var members = variant.Fields.Select(f => (f.Name, session.Common.ResolveType(f.Type))).ToList();
                                WriteRendered(writer, (sb, indent) =>
                                    CommonEmitter.EmitValueEquality(sb, variant.Name, members, derived: true, indent: indent));
                                WriteRendered(writer, (sb, indent) =>
                                    CommonEmitter.EmitValueRendering(sb, variantFields, derived: true, Hidden(session, variant), indent));
                                if (declaredVariants)
                                {
                                    session.Expressions.WriteHostFields(writer, inputs, tree: tree);
                                    WriteRendered(writer, (sb, indent) => CommonEmitter.EmitDeclaredVariantPayload(sb, FieldNames(variant), Hidden(session, variant), indent));
                                }
                            }
                        }
                        else if (declaredVariants)
                        {
                            using (writer.Block($"public sealed record {variant.Name}() : {self}{marker}"))
                                WriteRendered(writer, (sb, indent) => CommonEmitter.EmitDeclaredVariantPayload(sb, [], _ => false, indent));
                        }
                        else
                        {
                            writer.WriteLine($"public sealed record {variant.Name}() : {self};");
                        }
                    }
                    else
                    {
                        bool Hides(string field) =>
                            declared.Contains(field) || variants.Any(other => !ReferenceEquals(other, variant) && other.Name == field);
                        var members = variant.Fields.Select(f => (Name: f.Name, Type: session.Common.ResolveType(f.Type))).ToList();
                        using (writer.Block($"public sealed class {variant.Name} : {self}, {EmittedFrameworkTypeNames.IEquatable}<{variant.Name}>{marker}"))
                        {
                            foreach (var field in variant.Fields)
                            {
                                var fType = session.Common.ResolveType(field.Type);
                                writer.WriteLine($"public {(Hides(field.Name) ? "new " : "")}{fType} {field.Name} {{ get; }}");
                            }
                            if (variant.Fields.Length == 0)
                            {
                                writer.WriteLine($"private {variant.Name}() {{ }}");
                                writer.WriteLine("[global::System.ComponentModel.EditorBrowsable(global::System.ComponentModel.EditorBrowsableState.Never)]");
                                writer.WriteLine($"internal static void __Register() => __v_{variant.Name} = new {variant.Name}();");
                                writer.WriteLine($"public override bool Equals({self}? other) => other is {variant.Name};");
                                writer.WriteLine($"public bool Equals({variant.Name}? other) => other is not null;");
                                writer.WriteLine($"public override bool Equals(object? obj) => obj is {variant.Name};");
                                writer.WriteLine($"public override int GetHashCode() => typeof({variant.Name}).GetHashCode();");
                                writer.WriteLine($"public override string ToString() => \"{CSharpSpelling.EscapeStringLiteral(variant.Name)} {{ }}\";");
                            }
                            else
                            {
                                var ctorParams = string.Join(", ", variant.Fields.Select(f =>
                                    $"{session.Common.ResolveType(f.Type)} {CSharpSpelling.EscapeCSharpIdentifier(f.Name)}"));
                                using (writer.Block($"private {variant.Name}({ctorParams})"))
                                {
                                    foreach (var f in variant.Fields)
                                    {
                                        var pName = CSharpSpelling.EscapeCSharpIdentifier(f.Name);
                                        var assigned = CommonEmitter.NormalizeInstantExpr(f.Type, pName, session.Common.ResolveType) ?? pName;
                                        writer.WriteLine($"this.{f.Name} = {assigned};");
                                    }
                                }
                                var lambdaParams = string.Join(", ", variant.Fields.Select(f =>
                                    $"{session.Common.ResolveType(f.Type)} {CSharpSpelling.EscapeCSharpIdentifier(CSharpSpelling.ToCamelCase(f.Name))}"));
                                var lambdaArgs = string.Join(", ", variant.Fields.Select(f =>
                                    CSharpSpelling.EscapeCSharpIdentifier(CSharpSpelling.ToCamelCase(f.Name))));
                                writer.WriteLine("[global::System.ComponentModel.EditorBrowsable(global::System.ComponentModel.EditorBrowsableState.Never)]");
                                writer.WriteLine($"internal static void __Register() => __mk_{variant.Name} = static ({lambdaParams}) => new {variant.Name}({lambdaArgs});");
                                writer.WriteLine($"public override bool Equals({self}? other) => other is {variant.Name} typed && Equals(typed);");
                                WriteRendered(writer, (sb, indent) =>
                                    CommonEmitter.EmitClassValueMembers(
                                        sb, variant.Name, variant.Name, members, members, Hidden(session, variant), indent: indent));
                            }
                            if (declaredVariants)
                            {
                                session.Expressions.WriteHostFields(writer, inputs, tree: tree);
                                WriteRendered(writer, (sb, indent) => CommonEmitter.EmitDeclaredVariantPayload(sb, FieldNames(variant), Hidden(session, variant), indent));
                            }
                        }
                    }
                }
            }

            writer.WriteLine();

            WriteComparison(session, writer, self, variants);
            writer.WriteLine();

            foreach (var variant in variants)
            {
                var allowPublic = !governed || string.Equals(variant.Name, initState, StringComparison.Ordinal);
                if (variant.Fields.Length > 0)
                {
                    var paramList = string.Join(", ", variant.Fields.Select(f =>
                        $"{session.Common.ResolveType(f.Type)} {CSharpSpelling.EscapeCSharpIdentifier(CSharpSpelling.ToCamelCase(f.Name))}"));
                    var argList = string.Join(", ", variant.Fields.Select(f =>
                        CSharpSpelling.EscapeCSharpIdentifier(CSharpSpelling.ToCamelCase(f.Name))));
                    if (!governed)
                    {
                        writer.WriteLine($"public static {self} {variant.Name}({paramList}) => new Variants.{variant.Name}({argList});");
                    }
                    else
                    {
                        if (allowPublic)
                            writer.WriteLine($"public static {self} {variant.Name}({paramList}) => __mk_{variant.Name}!({argList});");
                        writer.WriteLine($"private static {self} __New_{variant.Name}({paramList}) => __mk_{variant.Name}!({argList});");
                        writer.WriteLine("[global::System.ComponentModel.EditorBrowsable(global::System.ComponentModel.EditorBrowsableState.Never)]");
                        writer.WriteLine($"internal static Variants.{variant.Name} __RestoreVariant_{variant.Name}({EmittedTypeNames.RestorationToken} __token, {paramList}) => __token is not null ? __mk_{variant.Name}!({argList}) : throw new global::System.ArgumentNullException(nameof(__token));");
                        if (session.EmitVerificationBridge)
                        {
                            writer.WriteLine("[global::System.ComponentModel.EditorBrowsable(global::System.ComponentModel.EditorBrowsableState.Never)]");
                            writer.WriteLine($"public static {self} __VerifyCase_{variant.Name}({EmittedTypeNames.VerificationToken} __token, {paramList}) => __token is not null ? __mk_{variant.Name}!({argList}) : throw new global::System.ArgumentNullException(nameof(__token));");
                        }
                    }
                }
                else
                {
                    if (!governed)
                    {
                        writer.WriteLine($"public static readonly {self} {variant.Name} = new Variants.{variant.Name}();");
                    }
                    else
                    {
                        if (allowPublic)
                            writer.WriteLine($"public static readonly {self} {variant.Name};");
                        writer.WriteLine($"private static {self} __New_{variant.Name}() => __v_{variant.Name}!;");
                        writer.WriteLine("[global::System.ComponentModel.EditorBrowsable(global::System.ComponentModel.EditorBrowsableState.Never)]");
                        writer.WriteLine($"internal static Variants.{variant.Name} __RestoreVariant_{variant.Name}({EmittedTypeNames.RestorationToken} __token) => __token is not null ? __v_{variant.Name}! : throw new global::System.ArgumentNullException(nameof(__token));");
                        if (session.EmitVerificationBridge)
                        {
                            writer.WriteLine("[global::System.ComponentModel.EditorBrowsable(global::System.ComponentModel.EditorBrowsableState.Never)]");
                            writer.WriteLine($"public static {self} __VerifyCase_{variant.Name}({EmittedTypeNames.VerificationToken} __token) => __token is not null ? __v_{variant.Name}! : throw new global::System.ArgumentNullException(nameof(__token));");
                        }
                    }
                }
            }

            // The accumulating boundary parsers.
            if (extraMembers is not null)
            {
                writer.WriteLine();
                writer.WriteRendered(extraMembers);
            }
        }
    }

    /// <summary>Writes what <paramref name="render"/> renders at the writer's indentation.</summary>
    private static void WriteRendered(IndentedCodeWriter writer, Action<StringBuilder, string> render)
    {
        var sb = new StringBuilder();
        render(sb, writer.CurrentIndent);
        writer.WriteRendered(sb.ToString());
    }

    private static void WriteComparison(
        CodeGenSession session, IndentedCodeWriter writer, string typeName, IReadOnlyList<BoundVariant> variants)
    {
        writer.WriteLine();
        using (writer.Block($"int {EmittedFrameworkTypeNames.IComparable}<{typeName}>.CompareTo({typeName}? other)"))
        {
            writer.WriteLine("if (other is null) return 1;");
            foreach (var side in new[] { ("leftRank", "this"), ("rightRank", "other") })
            {
                writer.WriteLine($"int {side.Item1} = {CommonEmitter.OpenSubject(side.Item2, variants.Count)} switch");
                using (writer.Block(closingSuffix: ";"))
                {
                    for (var i = 0; i < variants.Count; i++)
                        writer.WriteLine($"Variants.{variants[i].Name} _ => {i},");
                    writer.WriteLine($"_ => throw new {EmittedFrameworkTypeNames.InvalidOperationException}()");
                }
            }
            writer.WriteLine("if (leftRank != rightRank) return leftRank < rightRank ? -1 : 1;");
            var withFields = variants.Select((v, i) => (Variant: v, Index: i)).Where(x => x.Variant.Fields.Length > 0).ToList();
            if (withFields.Count == 0)
            {
                writer.WriteLine("return 0;");
                return;
            }
            writer.WriteLine("return leftRank switch");
            using (writer.Block(closingSuffix: ";"))
            {
                foreach (var (variant, i) in withFields)
                    writer.WriteLine($"{i} => CompareVariant{i}((Variants.{variant.Name})this, (Variants.{variant.Name})other),");
                writer.WriteLine("_ => 0");
            }

            foreach (var (variant, variantIndex) in withFields)
            {
                writer.WriteLine();
                using (writer.Block($"static int CompareVariant{variantIndex}(Variants.{variant.Name} left, Variants.{variant.Name} right)"))
                {
                    for (var i = 0; i < variant.Fields.Length; i++)
                    {
                        var field = variant.Fields[i];
                        var local = $"comparison{i}";
                        writer.WriteLine($"int {local} = {CSharpSpelling.OrderingCall(session.Common.ResolveType(field.Type), $"left.{field.Name}", $"right.{field.Name}")};");
                        writer.WriteLine($"if ({local} != 0) return {local};");
                    }
                    writer.WriteLine("return 0;");
                }
            }
        }
    }
}
