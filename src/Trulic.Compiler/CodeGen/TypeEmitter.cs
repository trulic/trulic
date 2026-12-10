using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.CoreIr;
using Trulic.Compiler.Hir;
using Trulic.Compiler.Naming;

namespace Trulic.Compiler.CodeGen;

/// <summary>Writes a type alias as a C# record struct on an <see cref="IndentedCodeWriter"/>. Its checks come from the
/// alias's <see cref="CoreTypeAlias"/> through a <see cref="CheckOwnerEmitter"/>.</summary>
public static class TypeEmitter
{
    internal static IEnumerable<string> EmittedMemberNames(TypeAliasDecl decl) =>
        ReservedMemberNames.AliasReservedNames.Concat(ReservedMemberNames.RejectionMemberNames(decl.Name, decl.Checks));

    public static string Emit(
        TypeAliasDecl decl,
        ParserEmitter.Registry? parserRegistry = null,
        IReadOnlyDictionary<string, string>? docCrefs = null,
        IReadOnlyList<string>? chainConversionTypes = null,
        Func<AstNode, string?>? rejectionIdentity = null,
        bool boxValue = false)
    {
        var session = parserRegistry?.Session ?? new CodeGenSession();
        if (session.Core is null)
        {
            var module = new ModuleDecl(string.Empty, [], [decl], null, decl.Location);
            session.Core = CoreLowerer.Lower(HirBinder.Bind(module, [module]));
            session.Expressions.SetLocalNames(CoreLocalNames.Of(session.Core));
        }
        return Emit(decl, parserRegistry, docCrefs, chainConversionTypes, rejectionIdentity, boxValue, session);
    }

    internal static string Emit(
        TypeAliasDecl decl,
        ParserEmitter.Registry? parserRegistry,
        IReadOnlyDictionary<string, string>? docCrefs,
        IReadOnlyList<string>? chainConversionTypes,
        Func<AstNode, string?>? rejectionIdentity,
        bool boxValue,
        CodeGenSession session)
    {
        var writer = new IndentedCodeWriter();
        var baseType = session.Common.ResolveType(decl.BaseType);
        var name = decl.Name;
        var owner = CheckOwnerEmitter.OfAlias(session, decl, baseType);

        writer.WriteRendered(CommonEmitter.EmitDocComment(decl.Doc, crefs: docCrefs));
        writer.WriteLine(CommonEmitter.CoverageExclusionAttribute);
        var parsers = parserRegistry is not null ? ParserEmitter.EmitMembers(decl, parserRegistry) : null;
        var converter = parsers is not null ? WireFormWriter.AliasConverter(decl, parserRegistry) : null;
        if (converter is { } wireForm)
            writer.WriteLine(wireForm.Attribute);
        var recheck = session.Expressions.EmitAliasRecheck(decl);
        var stringHops = session.Expressions.StringAliasHops(decl.BaseType);
        writer.WriteLine($"{decl.Visibility.CSharpAccessibility()} readonly record struct {name} : {EmittedFrameworkTypeNames.IComparable}<{name}>"
            + (recheck.Length > 0 ? $", {ExpressionEmitSession.RecheckedInterface}" : "")
            + (stringHops is not null ? $", {EmittedTypeNames.IStringAlias}" : ""));
        using (writer.Block())
        {
            owner.WriteMembers(writer);
            WriteValueMember(writer, decl, name, baseType, boxValue);
            if (stringHops is { } hops)
            {
                writer.WriteLine($"string {EmittedTypeNames.IStringAlias}.Text => this.Value{string.Concat(Enumerable.Repeat(".Value", hops))};");
                writer.WriteLine();
            }
            writer.WriteRendered(recheck);

            var createError = WriteRejectionTypes(session, writer, owner);
            WriteCreateMethod(session, writer, decl, owner, baseType, createError);
            WriteCheckedMethod(session, writer, decl, owner, baseType, rejectionIdentity);
            WriteValidateMethod(writer, decl, owner, baseType);

            writer.WriteLine($"public static implicit operator {baseType}({name} self) => self.Value;");
            writer.WriteLine($"public static implicit operator {name}({baseType} value) => {FactoryOf(decl)}(value);");

            if (chainConversionTypes is not null)
            {
                var seen = new HashSet<string>(StringComparer.Ordinal) { baseType, name };
                foreach (var chainType in chainConversionTypes)
                {
                    if (!seen.Add(chainType))
                        continue;
                    writer.WriteLine(
                        $"public static implicit operator {name}({chainType} value) => "
                        + $"({name})({baseType})value;");
                    writer.WriteLine(
                        $"public static implicit operator {chainType}({name} self) => "
                        + $"({chainType})self.Value;");
                }
            }
            writer.WriteLine();

            writer.WriteLine($"public bool Equals({name} other) => {EmittedTypeNames.TrulicEquality}.AreEqual<{baseType}>(this.Value, other.Value);");
            writer.WriteLine();
            writer.WriteLine($"public override int GetHashCode() => {EmittedTypeNames.TrulicEquality}.HashOf<{baseType}>(this.Value);");
            writer.WriteLine();

            writer.WriteLine($"public int CompareTo({name} other) => ");
            using (writer.Indent())
                writer.WriteLine($"{CSharpSpelling.OrderingCall(baseType, "Value", "other.Value")};");
            writer.WriteLine();

            writer.WriteLine($"public static bool operator >({name} left, {name} right) => left.CompareTo(right) > 0;");
            writer.WriteLine($"public static bool operator <({name} left, {name} right) => left.CompareTo(right) < 0;");
            writer.WriteLine($"public static bool operator >=({name} left, {name} right) => left.CompareTo(right) >= 0;");
            writer.WriteLine($"public static bool operator <=({name} left, {name} right) => left.CompareTo(right) <= 0;");
            writer.WriteLine();

            writer.WriteLine($"public override string ToString() => {EmittedTypeNames.TrulicRender}.Describe(this.Value) ?? \"\";");

            if (parsers is not null)
            {
                writer.WriteLine();
                writer.WriteRendered(parsers);
            }
        }
        if (converter is { } form)
            writer.WriteRendered(form.Class);
        return writer.ToString();
    }

    private static string FactoryOf(TypeAliasDecl decl) =>
        decl.Checks.Count == 0 ? "Create" : "Checked";

    internal static RejectionForm? NamedRejectionOf(CodeGenSession session, CheckClause check) =>
        RejectionForms.Resolve(check.RejectsExpr) is { } form
        && (form.Owner is null
            || session.Expressions.EmittingDomains is not { } index
            || RejectionForms.ErrorDomainFor(form.OwnerType!, index) is not null)
            ? form
            : null;

    internal static string RejectionValueOf(CodeGenSession session, CheckClause check, string name) =>
        check.RejectsExpr is not ConstructExpr && RejectionForms.Resolve(check.RejectsExpr) is { Owner: null } form
            ? $"{(session.Common.MemberHides(name) ? session.Expressions.QualifiedInEmittingModule(name) : name)}"
              + $".{CSharpSpelling.EscapeCSharpIdentifier(form.Variant)}"
            : session.Expressions.OwnedAliasRejectionWithMessage(check.RejectsExpr) ?? session.Expressions.Emit(check.RejectsExpr);

    private static string? WriteRejectionTypes(CodeGenSession session, IndentedCodeWriter writer, CheckOwnerEmitter owner)
    {
        if (owner.Checks.Count == 0)
            return null;

        var checks = owner.Checks.Select(check => check.Written).ToList();
        WriteInlineRejections(writer, owner.Name, checks);
        return WriteCreateRejection(session, writer, owner.Name, checks);
    }

    internal static string AsCreateError(string createError, string value) =>
        createError.EndsWith("CreateRejection", StringComparison.Ordinal) ? $"({createError}){value}" : value;

    /// <summary>Writes the union of the rejections <paramref name="checks"/> name when they name more than one owner,
    /// and returns the error type <c>Create</c> returns.</summary>
    internal static string WriteCreateRejection(CodeGenSession session, IndentedCodeWriter writer, string owner, IReadOnlyList<CheckClause> checks)
    {
        var ownKey = session.Expressions.WrittenOwnerTypeName(new RejectionForm(string.Empty, owner, null, null));
        var (named, unnamed) = AliasRejectionKinds.CreateRejectionOwners(ownKey, checks,
            check => NamedRejectionOf(session, check) is { } form
                ? (form, form.Owner is null ? string.Empty : session.Expressions.WrittenOwnerTypeName(form))
                : null);
        if (unnamed)
            return named.Count == 0 ? "string" : "object";
        var owners = named
            .Select(entry => entry.Key.Length == 0
                ? new RejectionUnionEmitter.Group(owner, ReservedMemberNames.InlineRejectionType)
                : new RejectionUnionEmitter.Group(entry.Form.OwnerType!, entry.Key))
            .ToList();
        if (owners.Count == 1)
            return owners[0].Type;
        if (owners.Any(o => o.Variant == ReservedMemberNames.InlineRejectionType))
            owners = owners.Select(o => o.Type == ReservedMemberNames.InlineRejectionType
                ? o with { Type = $"{session.Expressions.QualifiedInEmittingModule(owner)}.{ReservedMemberNames.InlineRejectionType}" }
                : o).ToList();

        writer.WriteRendered(RejectionUnionEmitter.Emit(
            ReservedMemberNames.CreateRejectionName, owners,
            $"The rejections {owner}'s checks name, of more than one owner.", writer.CurrentIndent,
            qualifiedName: $"{session.Expressions.QualifiedInEmittingModule(owner)}.{ReservedMemberNames.CreateRejectionName}"));
        writer.WriteLine();
        return ReservedMemberNames.CreateRejectionName;
    }

    /// <summary>Writes the rejection records the checks name inline, such as <c>rejects TooLong</c>.</summary>
    internal static void WriteInlineRejections(IndentedCodeWriter writer, string owner, IReadOnlyList<CheckClause> checks)
    {
        if (ReservedMemberNames.InlineRejectionsOf(owner, checks) is not { } inline)
            return;

        var messages = new Dictionary<string, string?>(StringComparer.Ordinal);
        foreach (var check in checks)
            if (RejectionForms.Resolve(check.RejectsExpr) is { Owner: null } form
                && !messages.ContainsKey(form.Variant))
                messages[form.Variant] = AliasRejectionKinds.MessageOf(check);

        var rejection = ReservedMemberNames.InlineRejectionType;
        writer.WriteLine($"/// <summary>The rejections {owner}'s checks name.</summary>");
        using (writer.Block($"public abstract record {rejection} : {EmittedFrameworkTypeNames.IComparable}<{rejection}>"))
        {
            writer.WriteLine($"private protected {rejection}() {{ }}");
            writer.WriteLine();
            writer.WriteLine("/// <summary>The message the check states, or null.</summary>");
            writer.WriteLine($"public abstract string? {ReservedMemberNames.MessageMember} {{ get; }}");
            writer.WriteLine();
            writer.WriteLine($"int {EmittedFrameworkTypeNames.IComparable}<{rejection}>.CompareTo({rejection}? other) =>");
            using (writer.Indent())
                writer.WriteLine("other is null ? 1 : RankOf(this) == RankOf(other) ? 0 : RankOf(this) < RankOf(other) ? -1 : 1;");
            writer.WriteLine();
            using (writer.Block($"private static long RankOf({rejection} rejection) => rejection switch", closingSuffix: ";"))
            {
                for (var i = 0; i < inline.EffectiveVariants.Count; i++)
                    writer.WriteLine($"{ReservedMemberNames.InlineVariantsHolder}.{inline.EffectiveVariants[i].Name} => {i},");
                writer.WriteLine($"_ => throw new {EmittedFrameworkTypeNames.InvalidOperationException}(),");
            }
        }
        writer.WriteLine();
        writer.WriteLine("/// <summary>One record per rejection the checks name.</summary>");
        using (writer.Block($"public static class {ReservedMemberNames.InlineVariantsHolder}"))
        {
            foreach (var variant in inline.EffectiveVariants)
            {
                var message = messages[variant.Name] is { } text
                    ? $"\"{CSharpSpelling.EscapeStringLiteral(text)}\""
                    : "null";
                using (writer.Block($"public sealed record {variant.Name}() : {rejection}"))
                {
                    writer.WriteLine($"public override string? {ReservedMemberNames.MessageMember} => {message};");
                    writer.WriteLine($"public override string ToString() => \"{variant.Name}\";");
                }
            }
        }
        writer.WriteLine();
        foreach (var variant in inline.EffectiveVariants)
            writer.WriteLine($"public static readonly {rejection} {variant.Name} = new {ReservedMemberNames.InlineVariantsHolder}.{variant.Name}();");
        writer.WriteLine();
    }

    /// <summary>Normalizes the parameter <c>value</c> as the struct stores it, so the checks see that value.</summary>
    private static void WriteValueNormalization(IndentedCodeWriter writer, TypeAliasDecl decl) =>
        writer.WriteRendered(CommonEmitter.EmitInstantParameterNormalization(
            [new ParamDecl("value", decl.BaseType, [], decl.Location)], writer.CurrentIndent));

    private static void WriteCreateMethod(
        CodeGenSession session,
        IndentedCodeWriter writer,
        TypeAliasDecl decl,
        CheckOwnerEmitter owner,
        string baseType,
        string? createError)
    {
        var name = decl.Name;
        if (createError is null)
        {
            using (writer.Block($"public static {name} Create({baseType} value)"))
            {
                WriteValueNormalization(writer, decl);
                writer.WriteLine($"return new {name}(value, __checked: true);");
            }
            writer.WriteLine();
            return;
        }

        var result = $"{EmittedTypeNames.Result}<{name}, {createError}>";
        writer.WriteLine($"/// <summary>The value as a {name}, or the rejection of the first check it fails.</summary>");
        using (writer.Block($"public static {result} Create({baseType} value)"))
        {
            WriteValueNormalization(writer, decl);
            foreach (var check in owner.Checks)
            {
                writer.WriteRenderedLine($"if (!({owner.Condition(check)}))");
                using (writer.Indent())
                    writer.WriteRenderedLine($"return {EmittedTypeNames.Result}.Error<{name}, {createError}>({AsCreateError(createError, RejectionValueOf(session, check.Written, name))});");
            }
            writer.WriteLine($"return {EmittedTypeNames.Result}.Ok<{name}, {createError}>(new {name}(value, __checked: true));");
        }
        writer.WriteLine();
    }

    private static void WriteCheckedMethod(
        CodeGenSession session,
        IndentedCodeWriter writer,
        TypeAliasDecl decl,
        CheckOwnerEmitter owner,
        string baseType,
        Func<AstNode, string?>? rejectionIdentity)
    {
        if (owner.Checks.Count == 0)
            return;
        var name = decl.Name;
        writer.WriteLine($"private static {name} Checked({baseType} value) => new(__Check(value), __checked: true);");
        writer.WriteLine();
        using (writer.Block($"private static {baseType} __Check({baseType} value)"))
        {
            WriteValueNormalization(writer, decl);
            foreach (var check in owner.Checks)
            {
                var failure = CheckFailureDescriptor.Of(
                    check.Written, name, decl.BaseType, allowInference: true, rejectionIdentity);
                var message = failure.Message is null
                    ? "null"
                    : $"\"{CSharpSpelling.EscapeStringLiteral(failure.Message)}\"";
                var label = failure.Label is null
                    ? "null"
                    : $"\"{CSharpSpelling.EscapeStringLiteral(failure.Label)}\"";
                var said = failure.Message is null
                    ? string.Empty
                    : ": " + CSharpSpelling.EscapeStringLiteral(failure.Message).Replace("{", "{{").Replace("}", "}}");
                writer.WriteRenderedLine($"if (!({owner.Condition(check)}))");
                using (writer.Indent())
                {
                    writer.WriteLine($"throw new {EmittedTypeNames.AliasValidationException}(");
                    using (writer.Indent())
                    {
                        writer.WriteLine($"new {EmittedTypeNames.ValidationError}(\"value\", \"{CSharpSpelling.EscapeStringLiteral(failure.Code)}\", {message}),");
                        writer.WriteLine($"\"{CSharpSpelling.EscapeStringLiteral(failure.RejectionKind)}\", {label}, nameof(value),");
                        writer.WriteLine($"$\"Value '{{value}}' is not a valid {name}{said}\",");
                        writer.WriteRenderedLine($"rejection: {(RejectionForms.Resolve(check.Written.RejectsExpr) is null ? "null" : RejectionValueOf(session, check.Written, name))});");
                    }
                }
            }
            writer.WriteLine("return value;");
        }
        writer.WriteLine();
    }

    private static void WriteValueMember(IndentedCodeWriter writer, TypeAliasDecl decl, string name, string baseType, bool boxValue)
    {
        var normalized = CommonEmitter.NormalizeInstantExpr(decl.BaseType, "value") ?? "value";
        var checkedValue = decl.Checks.Count == 0
            ? normalized
            : "Checked(value).__value";

        if (boxValue)
        {
            var box = $"{EmittedFrameworkTypeNames.StrongBox}<{baseType}>";
            writer.WriteLine($"private readonly {box}? __boxed;");
            writer.WriteLine();
            writer.WriteLine($"private {baseType} __value => __boxed is null ? default! : __boxed.Value;");
            writer.WriteLine();
            using (writer.Block($"public {name}({baseType} Value)"))
            {
                writer.WriteLine("__boxed = null;");
                writer.WriteLine("this.Value = Value;");
            }
            writer.WriteLine();
            writer.WriteLine($"private {name}({baseType} value, bool __checked) => __boxed = new {box}({normalized});");
            writer.WriteLine();
            writer.WriteLine($"public {baseType} Value {{ get => __value; init => __boxed = new {box}({checkedValue}); }}");
            writer.WriteLine();
            writer.WriteLine($"public void Deconstruct(out {baseType} Value) => Value = __value;");
            writer.WriteLine();
            return;
        }

        writer.WriteLine($"private readonly {baseType} __value;");
        writer.WriteLine();
        using (writer.Block($"public {name}({baseType} Value)"))
        {
            writer.WriteLine("__value = default!;");
            writer.WriteLine("this.Value = Value;");
        }
        writer.WriteLine();
        writer.WriteLine($"private {name}({baseType} value, bool __checked) => __value = {normalized};");
        writer.WriteLine();
        writer.WriteLine($"public {baseType} Value {{ get => __value; init => __value = {checkedValue}; }}");
        writer.WriteLine();
        writer.WriteLine($"public void Deconstruct(out {baseType} Value) => Value = __value;");
        writer.WriteLine();
    }

    private static void WriteValidateMethod(IndentedCodeWriter writer, TypeAliasDecl decl, CheckOwnerEmitter owner, string baseType)
    {
        writer.WriteLine($"[{EmittedTypeNames.TrulicAliasValidatorAttribute}]");
        using (writer.Block($"public static bool Validate({baseType} value)"))
        {
            WriteValueNormalization(writer, decl);
            foreach (var check in owner.Checks)
                writer.WriteRenderedLine($"if (!({owner.Condition(check)})) return false;");
            writer.WriteLine("return true;");
        }
        writer.WriteLine();
    }
}
