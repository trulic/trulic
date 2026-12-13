using System.Text;
using Trulic.Compiler.Ast;
using Trulic.Compiler.CoreIr;
using Trulic.Compiler.Naming;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.CodeGen;

/// <summary>Writes a union or an error as C# on an <see cref="IndentedCodeWriter"/>. Its cases, in order, come from the
/// declaration's <see cref="CoreUnion"/> or <see cref="CoreError"/>; field types, docs and attributes from the syntax
/// each case lowers.</summary>
public static class UnionEmitter
{
    public static string EmitUnion(
        UnionDecl decl,
        bool isDomainEvent = false,
        ParserEmitter.Registry? parserRegistry = null,
        IReadOnlyDictionary<string, string>? docCrefs = null,
        Func<TypeRef, bool>? isTrait = null,
        bool statusColumn = false,
        string? nestedMembers = null) =>
        EmitUnion(decl, isDomainEvent, parserRegistry, docCrefs, isTrait, statusColumn, nestedMembers,
            CodeGenSession.ForDeclarations(parserRegistry?.Session, [decl]));

    internal static string EmitUnion(
        UnionDecl decl,
        bool isDomainEvent,
        ParserEmitter.Registry? parserRegistry,
        IReadOnlyDictionary<string, string>? docCrefs,
        Func<TypeRef, bool>? isTrait,
        bool statusColumn,
        string? nestedMembers,
        CodeGenSession session)
    {
        var core = session.CoreDeclaration<CoreUnion>(decl.Name);
        var variants = Paired(decl.Name, core.Variants, decl.Variants);
        if (core.TypeCases.Length != decl.TypeCases.Count)
            throw new InvalidOperationException($"'{decl.Name}' declares {decl.TypeCases.Count} type cases and lowers {core.TypeCases.Length}");
        var parsers = parserRegistry is not null ? ParserEmitter.EmitMembers(decl, parserRegistry) : null;
        var declared = new List<string> { "Variants" };
        if (parserRegistry is not null)
            declared.AddRange(ReservedMemberNames.ParserMemberNames);
        if (decl.Transitions is { } block && Analysis.TransitionOwnership.GeneratesCommands(block, decl.TypeParams))
            declared.AddRange(ReservedMemberNames.CommandReservedNames);
        var members = new List<string>();
        if (parsers is not null)
            members.Add(parsers);
        // The walk an entry point re-checks a host's value with.
        if (session.Expressions.EmittingModuleName is { } module)
        {
            var self = decl.TypeParams.Count > 0 ? $"{decl.Name}<{string.Join(", ", decl.TypeParams)}>" : decl.Name;
            var verify = new StringBuilder();
            session.Expressions.EmitDeclarationVerify(verify, module, decl, self, ownChecks: false);
            if (verify.Length > 0)
                members.Add(verify.ToString());
        }
        if (statusColumn)
            members.Add(StatusColumn(decl.Name, variants));
        // A transitions block's command union nests in the union.
        if (!string.IsNullOrEmpty(nestedMembers))
            members.Add(nestedMembers!.EndsWith("\n", StringComparison.Ordinal) ? nestedMembers : nestedMembers + Environment.NewLine);
        var extraMembers = members.Count == 0 ? null : string.Join("\n", members);
        var converters = WireFormWriter.RecordConverters(
            [decl.Name], decl.Name, decl.TypeParams, variants.Select(variant => (variant.Name, variant.Fields)), parserRegistry,
            unionCases: true);
        var hasTypeCases = decl.TypeCases.Count > 0;
        var isGeneric = decl.TypeParams.Count > 0;
        var wireForm = hasTypeCases == isGeneric ? WireFormWriter.UnionConverter(decl, parserRegistry) : null;
        var writer = new IndentedCodeWriter();
        if (hasTypeCases)
        {
            var write = parserRegistry is not null && !isGeneric ? WireFormWriter.EmitWrite(decl, parserRegistry) : null;
            WriteTypeUnion(session, writer, decl, variants, isDomainEvent, extraMembers, write, docCrefs, isTrait ?? (_ => false),
                converters.Attributes, wireForm?.Attribute);
        }
        else
        {
            WriteAbstractUnion(session, writer, decl.Name, decl.TypeParams, variants, decl.Doc, isDomainEvent, extraMembers, docCrefs,
                declared, rechecked: session.Expressions.DeclarationVerifies(decl), visibility: decl.Visibility, declaredVariants: true,
                fieldAttributes: converters.Attributes, converterAttribute: wireForm?.Attribute);
        }
        if (wireForm is { } form)
            writer.WriteRendered(form.Class);
        writer.WriteRendered(converters.Classes);
        return writer.ToString();
    }

    /// <summary>The written cases of <paramref name="owner"/>, each paired with the case it lowers to; an error may carry
    /// cases its declaration does not write, which follow the written ones.</summary>
    private static IReadOnlyList<UnionVariant> Paired(
        string owner, System.Collections.Immutable.ImmutableArray<CoreVariant> core, IReadOnlyList<UnionVariant> written)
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

    private static string StatusColumn(string name, IReadOnlyList<UnionVariant> variants)
    {
        var available = string.Join(", ", variants.Select(v => v.Name));
        var writer = new IndentedCodeWriter(level: 1);
        writer.WriteLine("/// <summary>The state's name, as a status column stores it.</summary>");
        writer.WriteLine("public string Name => this switch");
        using (writer.Block(closingSuffix: ";"))
        {
            foreach (var variant in variants)
                writer.WriteLine($"Variants.{variant.Name} => \"{variant.Name}\",");
            writer.WriteLine($"_ => throw new {EmittedFrameworkTypeNames.InvalidOperationException}(),");
        }
        writer.WriteLine();
        writer.WriteLine("/// <summary>The state <paramref name=\"name\"/> names, as a status column stores it.</summary>");
        writer.WriteLine($"public static {EmittedTypeNames.ParseResult}<{name}> Parse(string name) => name switch");
        using (writer.Block(closingSuffix: ";"))
        {
            foreach (var variant in variants)
                writer.WriteLine($"\"{variant.Name}\" => {EmittedTypeNames.ParseResult}.Success<{name}>({variant.Name}),");
            writer.WriteLine($"_ => {EmittedTypeNames.ParseResult}.Failure<{name}>(new {EmittedFrameworkTypeNames.List}<{EmittedTypeNames.ParseError}> {{ new {EmittedTypeNames.ParseError}(\"\", \"UnknownUnionTag\", null, new {EmittedFrameworkTypeNames.Dictionary}<string, string> {{ [\"availableTags\"] = \"{available}\" }}) }}),");
        }
        return writer.ToString();
    }

    private static void WriteTypeUnion(
        CodeGenSession session,
        IndentedCodeWriter writer,
        UnionDecl decl,
        IReadOnlyList<UnionVariant> variants,
        bool isDomainEvent,
        string? parsers,
        string? write,
        IReadOnlyDictionary<string, string>? docCrefs,
        Func<TypeRef, bool> isTrait,
        Func<string, string, string> fieldAttributes,
        string? converterAttribute)
    {
        var name = decl.Name;
        var typeParams = decl.TypeParams.Count > 0 ? $"<{string.Join(", ", decl.TypeParams)}>" : "";
        var self = name + typeParams;
        var cases = new List<(string Tag, string Type, bool Inline, UnionVariant? Variant)>();
        foreach (var typeCase in decl.TypeCases)
            cases.Add((Analysis.UnionCases.NameOf(typeCase), session.Common.ResolveType(typeCase), false, null));
        foreach (var variant in variants)
            cases.Add((variant.Name, $"Variants.{variant.Name}", true, variant));

        writer.WriteRendered(CommonEmitter.EmitDocComment(decl.Doc, crefs: docCrefs));
        var baseTypes = new List<string>();
        if (isDomainEvent) baseTypes.Add(EmittedTypeNames.IDomainEvent);
        baseTypes.Add($"{EmittedFrameworkTypeNames.IEquatable}<{self}>");
        baseTypes.Add($"{EmittedFrameworkTypeNames.IComparable}<{self}>");
        if (session.Expressions.DeclarationVerifies(decl))
            baseTypes.Add(ExpressionEmitSession.RecheckedInterface);
        writer.WriteLine(CommonEmitter.CoverageExclusionAttribute);
        if (converterAttribute is not null)
            writer.WriteLine(converterAttribute);
        else if (decl.TypeParams.Count == 0)
            writer.WriteLine($"[{EmittedFrameworkTypeNames.JsonConverterAttribute}(typeof({name}WireForm))]");
        writer.WriteLine($"{decl.Visibility.CSharpAccessibility()} readonly struct {self} : {string.Join(", ", baseTypes)}");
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
            writer.WriteLine();
            writer.WriteLine("/// <summary>The case this union holds, as its declaration writes it.</summary>");
            writer.WriteLine("public string Case => _case switch");
            using (writer.Block(closingSuffix: ";"))
            {
                for (var i = 0; i < cases.Count; i++)
                    writer.WriteLine($"{i} => {Quote(cases[i].Tag)},");
                writer.WriteLine("_ => \"\",");
            }

            for (var i = 0; i < cases.Count; i++)
            {
                var (tag, type, inline, variant) = cases[i];
                writer.WriteLine();
                if (inline)
                {
                    if (variant!.Fields.Count > 0)
                    {
                        var paramList = string.Join(", ", variant.Fields.Select(f =>
                            $"{session.Common.ResolveType(f.Type)} {CSharpSpelling.EscapeCSharpIdentifier(CSharpSpelling.ToCamelCase(f.Name))}"));
                        var argList = string.Join(", ", variant.Fields.Select(f =>
                            CSharpSpelling.EscapeCSharpIdentifier(CSharpSpelling.ToCamelCase(f.Name))));
                        writer.WriteLine($"public static {self} {variant.Name}({paramList}) => new {self}({i}, new Variants.{variant.Name}({argList}));");
                    }
                    else
                    {
                        writer.WriteLine($"public static readonly {self} {variant.Name} = new {self}({i}, new Variants.{variant.Name}());");
                    }
                    writer.WriteLine($"public static implicit operator {self}({type} value) => new {self}({i}, value);");
                }
                else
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
                        writer.WriteRendered(CommonEmitter.EmitDocComment(variant.Doc, writer.CurrentIndent, docCrefs));
                        string Attributes(FieldDecl field) => fieldAttributes(variant.Name, field.Name);
                        if (variant.Fields.Count == 0)
                        {
                            using (writer.Block($"public sealed record {variant.Name}() : {EmittedTypeNames.IDeclaredVariant}"))
                                WriteRendered(writer, (sb, indent) => CommonEmitter.EmitDeclaredVariantPayload(sb, [], indent));
                            continue;
                        }
                        var fields = string.Join(", ", variant.Fields.Select(f =>
                            $"{CommonEmitter.PositionalPropertyAttributes(f, Attributes)}{session.Common.ResolveType(f.Type)} {f.Name}"));
                        using (writer.Block($"public sealed record {variant.Name}({fields}) : {EmittedTypeNames.IDeclaredVariant}"))
                        {
                            WriteRendered(writer, (sb, indent) =>
                                CommonEmitter.EmitInstantNormalization(sb, variant.Fields, indent: indent, attributes: Attributes));
                            WriteRendered(writer, (sb, indent) => CommonEmitter.EmitValueEquality(
                                sb, variant.Name, variant.Fields.Select(f => (f.Name, session.Common.ResolveType(f.Type))).ToList(),
                                derived: false, indent: indent));
                            WriteRendered(writer, (sb, indent) =>
                                CommonEmitter.EmitValueRendering(sb, variant.Fields.Select(f => f.Name).ToList(), derived: false, indent: indent));
                            WriteRendered(writer, (sb, indent) => CommonEmitter.EmitDeclaredVariantPayload(sb, variant.Fields, indent));
                        }
                    }
                }
            }

            writer.WriteLine();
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
            writer.WriteLine($"public static bool operator ==({self} left, {self} right) => left.Equals(right);");
            writer.WriteLine();
            writer.WriteLine($"public static bool operator !=({self} left, {self} right) => !left.Equals(right);");
            writer.WriteLine();
            using (writer.Block($"int {EmittedFrameworkTypeNames.IComparable}<{self}>.CompareTo({self} other)"))
            {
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
            writer.WriteLine($"public override string ToString() => {CommonEmitter.RuntimeRender}.DescribeCase(_value) ?? \"\";");

            if (parsers is not null)
            {
                writer.WriteLine();
                writer.WriteRendered(parsers);
            }
        }

        if (decl.TypeParams.Count > 0)
            return;
        writer.WriteLine();
        writer.WriteLine(CommonEmitter.CoverageExclusionAttribute);
        writer.WriteLine($"{decl.Visibility.CSharpAccessibility()} sealed class {name}WireForm{typeParams} : {EmittedFrameworkTypeNames.JsonConverterOf}<{self}>");
        using (writer.Block())
        {
            var read = $"public override {self} Read(ref {EmittedFrameworkTypeNames.Utf8JsonReader} reader, {EmittedFrameworkTypeNames.Type} typeToConvert, {EmittedFrameworkTypeNames.JsonSerializerOptions} options)";
            if (parsers is not null)
            {
                using (writer.Block(read))
                {
                    writer.WriteLine($"using {EmittedFrameworkTypeNames.JsonDocument} document = {EmittedFrameworkTypeNames.JsonDocument}.ParseValue(ref reader);");
                    // The converter's members (`Read`, `Type`, …) hide a union of that name.
                    writer.WriteLine($"{EmittedTypeNames.ParseResult}<{self}> parsed = {session.Common.ResolveTypeName(name)}.ParseAt(document.RootElement.Clone(), \"\", false);");
                    writer.WriteLine("if (parsed.IsSuccess) return parsed.Value;");
                    writer.WriteLine($"throw new {EmittedFrameworkTypeNames.JsonException}(\"not a {name}\");");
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

    internal static IEnumerable<string> EmittedMemberNames(UnionDecl decl, bool statusColumn) =>
        (decl.TypeCases.Count > 0 ? ReservedMemberNames.TypeUnionReservedNames.Concat(WireFormMemberNames) : ReservedMemberNames.UnionReservedNames)
            .Concat(statusColumn ? ReservedMemberNames.StatusColumnReservedNames : [])
            .Concat(decl.Variants.Select(variant => variant.Name));

    internal static IEnumerable<string> EmittedMemberNames(ErrorDecl decl) =>
        ReservedMemberNames.ErrorReservedNames.Concat(decl.Variants.Select(variant => variant.Name));

    private static readonly string[] WireFormMemberNames =
        ["Read", "Write", "CanConvert", "HandleNull", "Type", "ReadAsPropertyName", "WriteAsPropertyName"];

    internal static string Quote(string value) =>
        "\"" + value.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"";

    private static string XmlEscape(string value) =>
        value.Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;");

    public static string EmitError(
        ErrorDecl decl, IReadOnlyDictionary<string, string>? docCrefs = null, ParserEmitter.Registry? parserRegistry = null) =>
        EmitError(decl, docCrefs, parserRegistry, CodeGenSession.ForDeclarations(parserRegistry?.Session, [decl]));

    internal static string EmitError(
        ErrorDecl decl, IReadOnlyDictionary<string, string>? docCrefs, ParserEmitter.Registry? parserRegistry, CodeGenSession session)
    {
        var variants = Paired(decl.Name, session.CoreDeclaration<CoreError>(decl.Name).Variants, decl.Variants);
        var converters = WireFormWriter.RecordConverters(
            [decl.Name], decl.Name, [], variants.Select(variant => (variant.Name, variant.Fields)), parserRegistry);
        var writer = new IndentedCodeWriter();
        WriteAbstractUnion(
            session, writer, decl.Name, [], variants, decl.Doc, isDomainEvent: false, extraMembers: null, docCrefs,
            ["Variants"], visibility: decl.Visibility, declaredVariants: true, fieldAttributes: converters.Attributes);
        writer.WriteRendered(converters.Classes);
        return writer.ToString();
    }

    private static void WriteAbstractUnion(
        CodeGenSession session,
        IndentedCodeWriter writer,
        string name,
        IReadOnlyList<string> typeParams,
        IReadOnlyList<UnionVariant> variants,
        DocComment? doc,
        bool isDomainEvent,
        string? extraMembers,
        IReadOnlyDictionary<string, string>? docCrefs,
        IReadOnlyCollection<string> declared,
        bool rechecked = false,
        Visibility visibility = Visibility.Public,
        bool declaredVariants = false,
        Func<string, string, string>? fieldAttributes = null,
        string? converterAttribute = null)
    {
        var typeParamStr = typeParams.Count > 0
            ? $"<{string.Join(", ", typeParams)}>"
            : "";

        writer.WriteRendered(CommonEmitter.EmitDocComment(doc, crefs: docCrefs));
        var baseTypes = new List<string>();
        if (isDomainEvent) baseTypes.Add(EmittedTypeNames.IDomainEvent);
        baseTypes.Add($"{EmittedFrameworkTypeNames.IComparable}<{name}{typeParamStr}>");
        if (rechecked)
            baseTypes.Add(ExpressionEmitSession.RecheckedInterface);
        writer.WriteLine(CommonEmitter.CoverageExclusionAttribute);
        if (converterAttribute is not null)
            writer.WriteLine(converterAttribute);
        writer.WriteLine($"{visibility.CSharpAccessibility()} abstract record {name}{typeParamStr} : {string.Join(", ", baseTypes)}");
        using (writer.Block())
        {
            writer.WriteLine($"private {name}() {{ }}");
            writer.WriteLine();

            writer.WriteLine("/// <summary>");
            writer.WriteLine("/// Backing records for each variant. Nested so the public surface —");
            writer.WriteLine("/// factory members and <c>match</c> patterns — uses the declared");
            writer.WriteLine("/// variant name (<c>Name</c>), never a decorated codegen detail.");
            writer.WriteLine("/// </summary>");
            writer.WriteLine("public static class Variants");
            using (writer.Block())
            {
                foreach (var variant in variants)
                {
                    writer.WriteRendered(CommonEmitter.EmitDocComment(variant.Doc, writer.CurrentIndent, docCrefs));
                    var marker = declaredVariants ? $", {EmittedTypeNames.IDeclaredVariant}" : "";
                    if (variant.Fields.Count > 0)
                    {
                        bool Hides(string field) =>
                            declared.Contains(field) || variants.Any(other => !ReferenceEquals(other, variant) && other.Name == field);
                        string Attributes(FieldDecl field) => fieldAttributes?.Invoke(variant.Name, field.Name) ?? "";
                        var fields = string.Join(", ", variant.Fields.Select(f =>
                            $"{(Hides(f.Name) ? "" : CommonEmitter.PositionalPropertyAttributes(f, Attributes))}{session.Common.ResolveType(f.Type)} {f.Name}"));
                        using (writer.Block($"public sealed record {variant.Name}({fields}) : {name}{typeParamStr}{marker}"))
                        {
                            WriteRendered(writer, (sb, indent) =>
                                CommonEmitter.EmitInstantNormalization(sb, variant.Fields, indent: indent, hides: Hides, attributes: Attributes));
                            foreach (var field in variant.Fields.Where(f => Hides(f.Name)
                                         && CommonEmitter.NormalizeInstantExpr(f.Type, f.Name) is null))
                                writer.WriteLine($"{Attributes(field)}public new {session.Common.ResolveType(field.Type)} {field.Name} {{ get; init; }} = {field.Name};");
                            var variantFields = variant.Fields.Select(f => f.Name).ToList();
                            var members = variant.Fields.Select(f => (f.Name, session.Common.ResolveType(f.Type))).ToList();
                            WriteRendered(writer, (sb, indent) =>
                                CommonEmitter.EmitValueEquality(sb, variant.Name, members, derived: true, indent: indent));
                            WriteRendered(writer, (sb, indent) =>
                                CommonEmitter.EmitValueRendering(sb, variantFields, derived: true, indent: indent));
                            if (declaredVariants)
                                WriteRendered(writer, (sb, indent) => CommonEmitter.EmitDeclaredVariantPayload(sb, variant.Fields, indent));
                        }
                    }
                    else if (declaredVariants)
                    {
                        using (writer.Block($"public sealed record {variant.Name}() : {name}{typeParamStr}{marker}"))
                            WriteRendered(writer, (sb, indent) => CommonEmitter.EmitDeclaredVariantPayload(sb, [], indent));
                    }
                    else
                    {
                        writer.WriteLine($"public sealed record {variant.Name}() : {name}{typeParamStr};");
                    }
                }
            }

            writer.WriteLine();

            WriteComparison(session, writer, name + typeParamStr, variants);
            writer.WriteLine();

            foreach (var variant in variants)
            {
                if (variant.Fields.Count > 0)
                {
                    var paramList = string.Join(", ", variant.Fields.Select(f =>
                        $"{session.Common.ResolveType(f.Type)} {CSharpSpelling.EscapeCSharpIdentifier(CSharpSpelling.ToCamelCase(f.Name))}"));
                    var argList = string.Join(", ", variant.Fields.Select(f =>
                        CSharpSpelling.EscapeCSharpIdentifier(CSharpSpelling.ToCamelCase(f.Name))));
                    writer.WriteLine($"public static {name}{typeParamStr} {variant.Name}({paramList}) => new Variants.{variant.Name}({argList});");
                }
                else
                {
                    writer.WriteLine($"public static readonly {name}{typeParamStr} {variant.Name} = new Variants.{variant.Name}();");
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
        CodeGenSession session, IndentedCodeWriter writer, string typeName, IReadOnlyList<UnionVariant> variants)
    {
        writer.WriteLine();
        using (writer.Block($"int {EmittedFrameworkTypeNames.IComparable}<{typeName}>.CompareTo({typeName}? other)"))
        {
            writer.WriteLine("if (other is null) return 1;");
            foreach (var side in new[] { ("leftRank", "this"), ("rightRank", "other") })
            {
                writer.WriteLine($"int {side.Item1} = {side.Item2} switch");
                using (writer.Block(closingSuffix: ";"))
                {
                    for (var i = 0; i < variants.Count; i++)
                        writer.WriteLine($"Variants.{variants[i].Name} _ => {i},");
                    writer.WriteLine($"_ => throw new {EmittedFrameworkTypeNames.InvalidOperationException}()");
                }
            }
            writer.WriteLine("if (leftRank != rightRank) return leftRank < rightRank ? -1 : 1;");
            var withFields = variants.Select((v, i) => (Variant: v, Index: i)).Where(x => x.Variant.Fields.Count > 0).ToList();
            if (withFields.Count == 0)
            {
                writer.WriteLine("return 0;");
                return;
            }
            writer.WriteLine("return (this, other) switch");
            using (writer.Block(closingSuffix: ";"))
            {
                foreach (var (variant, i) in withFields)
                    writer.WriteLine($"(Variants.{variant.Name} left, Variants.{variant.Name} right) => CompareVariant{i}(left, right),");
                writer.WriteLine("_ => 0");
            }

            foreach (var (variant, variantIndex) in withFields)
            {
                writer.WriteLine();
                using (writer.Block($"static int CompareVariant{variantIndex}(Variants.{variant.Name} left, Variants.{variant.Name} right)"))
                {
                    for (var i = 0; i < variant.Fields.Count; i++)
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
