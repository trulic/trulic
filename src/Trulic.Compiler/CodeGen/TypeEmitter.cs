using System.Text;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;

namespace Trulic.Compiler.CodeGen;

public static class TypeEmitter
{
    internal static readonly IReadOnlyCollection<string> ReservedNames = new HashSet<string>(StringComparer.Ordinal)
    {
        "Value", "Create", "CompareTo", "Equals", "GetHashCode", "ToString", "PrintMembers", "Deconstruct",
        "Parse", "ParseDraft", "ParseAt", "Checked", "Validate",
    };

    internal static IEnumerable<string> EmittedMemberNames(TypeAliasDecl decl) =>
        ReservedNames.Concat(RejectionMemberNames(decl.Name, decl.Checks));

    internal static IEnumerable<string> RejectionMemberNames(string owner, IReadOnlyList<CheckClause> checks)
    {
        if (InlineRejectionsOf(owner, checks) is { } inline)
        {
            yield return InlineRejectionType;
            yield return InlineVariantsHolder;
            foreach (var variant in inline.EffectiveVariants)
                yield return variant.Name;
        }
        if (checks.Count > 0)
            yield return CreateRejectionName;
    }

    private const string InlineRejectionType = "Rejection";

    internal const string InlineVariantsHolder = "Variants";

    private const string CreateRejectionName = "CreateRejection";

    private const string MessageMember = "Message";

    internal static readonly IReadOnlyCollection<string> InlineRejectionRecordMembers =
        [MessageMember, .. CommonEmitter.RecordMembers];

    internal static IEnumerable<string> GeneratedTypeNames(
        string owner, string ownKey, IReadOnlyList<CheckClause> checks,
        Func<CheckClause, (RejectionForm Form, string Owner)?> read)
    {
        if (InlineRejectionsOf(owner, checks) is not null)
        {
            yield return InlineRejectionType;
            yield return InlineVariantsHolder;
        }
        if (AliasRejectionKinds.CreateRejectionOwners(ownKey, checks, read) is { Owners.Count: > 1, Unnamed: false })
            yield return CreateRejectionName;
    }

    private static VariantDomain? InlineRejectionsOf(string owner, IReadOnlyList<CheckClause> checks) =>
        AliasRejectionKinds.DomainOf(string.Empty, owner, checks);

    public static string Emit(
        TypeAliasDecl decl,
        ParserEmitter.Registry? parserRegistry = null,
        IReadOnlyDictionary<string, string>? docCrefs = null,
        IReadOnlyList<string>? chainConversionTypes = null,
        Func<AstNode, string?>? rejectionIdentity = null,
        bool boxValue = false) =>
        Emit(decl, parserRegistry, docCrefs, chainConversionTypes, rejectionIdentity, boxValue,
            parserRegistry?.Session ?? new CodeGenSession());

    internal static string Emit(
        TypeAliasDecl decl,
        ParserEmitter.Registry? parserRegistry,
        IReadOnlyDictionary<string, string>? docCrefs,
        IReadOnlyList<string>? chainConversionTypes,
        Func<AstNode, string?>? rejectionIdentity,
        bool boxValue,
        CodeGenSession session)
    {
        var sb = new StringBuilder();
        var baseType = session.Common.ResolveType(decl.BaseType);
        var name = decl.Name;

        sb.Append(CommonEmitter.EmitDocComment(decl.Doc, crefs: docCrefs));
        sb.AppendLine(CommonEmitter.CoverageExclusionAttribute);
        var parsers = parserRegistry is not null ? ParserEmitter.EmitMembers(decl, parserRegistry) : null;
        var converter = parsers is not null ? WireFormWriter.AliasConverter(decl, parserRegistry) : null;
        if (converter is { } wireForm)
            sb.AppendLine(wireForm.Attribute);
        var recheck = session.Expressions.EmitAliasRecheck(decl);
        var stringHops = session.Expressions.StringAliasHops(decl.BaseType);
        sb.AppendLine($"{decl.Visibility.CSharpAccessibility()} readonly record struct {name} : {EmittedFrameworkTypeNames.IComparable}<{name}>"
            + (recheck.Length > 0 ? $", {ExpressionEmitSession.RecheckedInterface}" : "")
            + (stringHops is not null ? $", {EmittedTypeNames.IStringAlias}" : ""));
        sb.AppendLine("{");
        CheckOwnerEmitter.Emit(session, sb, name, [("value", baseType)], decl.Checks);
        EmitValueMember(sb, decl, name, baseType, boxValue);
        if (stringHops is { } hops)
        {
            sb.AppendLine($"    string {EmittedTypeNames.IStringAlias}.Text => this.Value{string.Concat(Enumerable.Repeat(".Value", hops))};");
            sb.AppendLine();
        }
        sb.Append(recheck);

        var createError = EmitRejectionTypes(session, sb, decl);
        EmitCreateMethod(session, sb, decl, name, baseType, createError);
        EmitCheckedMethod(session, sb, decl, name, baseType, rejectionIdentity);

        // Validate method
        EmitValidateMethod(session, sb, decl, name, baseType);

        sb.AppendLine($"    public static implicit operator {baseType}({name} self) => self.Value;");
        sb.AppendLine($"    public static implicit operator {name}({baseType} value) => {FactoryOf(decl)}(value);");

        if (chainConversionTypes is not null)
        {
            var seen = new HashSet<string>(StringComparer.Ordinal) { baseType, name };
            foreach (var chainType in chainConversionTypes)
            {
                if (!seen.Add(chainType))
                    continue;
                sb.AppendLine(
                    $"    public static implicit operator {name}({chainType} value) => "
                    + $"({name})({baseType})value;");
                sb.AppendLine(
                    $"    public static implicit operator {chainType}({name} self) => "
                    + $"({chainType})self.Value;");
            }
        }
        sb.AppendLine();

        sb.AppendLine($"    public bool Equals({name} other) => {EmittedTypeNames.TrulicEquality}.AreEqual<{baseType}>(this.Value, other.Value);");
        sb.AppendLine();
        sb.AppendLine($"    public override int GetHashCode() => {EmittedTypeNames.TrulicEquality}.HashOf<{baseType}>(this.Value);");
        sb.AppendLine();

        sb.AppendLine($"    public int CompareTo({name} other) => ");
        sb.AppendLine($"        {CommonEmitter.OrderingCall(baseType, "Value", "other.Value")};");
        sb.AppendLine();

        // Comparison operators
        sb.AppendLine($"    public static bool operator >({name} left, {name} right) => left.CompareTo(right) > 0;");
        sb.AppendLine($"    public static bool operator <({name} left, {name} right) => left.CompareTo(right) < 0;");
        sb.AppendLine($"    public static bool operator >=({name} left, {name} right) => left.CompareTo(right) >= 0;");
        sb.AppendLine($"    public static bool operator <=({name} left, {name} right) => left.CompareTo(right) <= 0;");
        sb.AppendLine();

        sb.AppendLine($"    public override string ToString() => {EmittedTypeNames.TrulicRender}.Describe(this.Value) ?? \"\";");

        // Accumulating boundary parsers (#269/#270)
        if (parsers is not null)
        {
            sb.AppendLine();
            sb.Append(parsers);
        }

        sb.AppendLine("}");
        if (converter is { } form)
            sb.Append(form.Class);
        return sb.ToString();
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
              + $".{CommonEmitter.EscapeCSharpIdentifier(form.Variant)}"
            : session.Expressions.OwnedAliasRejectionWithMessage(check.RejectsExpr) ?? session.Expressions.Emit(check.RejectsExpr);

    private static string? EmitRejectionTypes(CodeGenSession session, StringBuilder sb, TypeAliasDecl decl)
    {
        if (decl.Checks.Count == 0)
            return null;

        EmitInlineRejections(sb, decl.Name, decl.Checks);
        return EmitCreateRejection(session, sb, decl.Name, decl.Checks);
    }

    internal static string AsCreateError(string createError, string value) =>
        createError.EndsWith("CreateRejection", StringComparison.Ordinal) ? $"({createError}){value}" : value;

    internal static string EmitCreateRejection(CodeGenSession session, StringBuilder sb, string owner, IReadOnlyList<CheckClause> checks)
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
                ? new RejectionUnionEmitter.Group(owner, InlineRejectionType)
                : new RejectionUnionEmitter.Group(entry.Form.OwnerType!, entry.Key))
            .ToList();
        if (owners.Count == 1)
            return owners[0].Type;
        if (owners.Any(o => o.Variant == InlineRejectionType))
            owners = owners.Select(o => o.Type == InlineRejectionType
                ? o with { Type = $"{session.Expressions.QualifiedInEmittingModule(owner)}.{InlineRejectionType}" }
                : o).ToList();

        sb.Append(RejectionUnionEmitter.Emit(
            CreateRejectionName, owners,
            $"The rejections {owner}'s checks name, of more than one owner.", "    ",
            qualifiedName: $"{session.Expressions.QualifiedInEmittingModule(owner)}.{CreateRejectionName}"));
        sb.AppendLine();
        return CreateRejectionName;
    }

    internal static void EmitInlineRejections(StringBuilder sb, string owner, IReadOnlyList<CheckClause> checks)
    {
        if (InlineRejectionsOf(owner, checks) is not { } inline)
            return;

        var messages = new Dictionary<string, string?>(StringComparer.Ordinal);
        foreach (var check in checks)
            if (RejectionForms.Resolve(check.RejectsExpr) is { Owner: null } form
                && !messages.ContainsKey(form.Variant))
                messages[form.Variant] = AliasRejectionKinds.MessageOf(check);

        sb.AppendLine($"    /// <summary>The rejections {owner}'s checks name.</summary>");
        sb.AppendLine($"    public abstract record {InlineRejectionType} : {EmittedFrameworkTypeNames.IComparable}<{InlineRejectionType}>");
        sb.AppendLine("    {");
        sb.AppendLine($"        private protected {InlineRejectionType}() {{ }}");
        sb.AppendLine();
        sb.AppendLine("        /// <summary>The message the check states, or null.</summary>");
        sb.AppendLine($"        public abstract string? {MessageMember} {{ get; }}");
        sb.AppendLine();
        sb.AppendLine($"        int {EmittedFrameworkTypeNames.IComparable}<{InlineRejectionType}>.CompareTo({InlineRejectionType}? other) =>");
        sb.AppendLine("            other is null ? 1 : RankOf(this) == RankOf(other) ? 0 : RankOf(this) < RankOf(other) ? -1 : 1;");
        sb.AppendLine();
        sb.AppendLine($"        private static long RankOf({InlineRejectionType} rejection) => rejection switch");
        sb.AppendLine("        {");
        for (var i = 0; i < inline.EffectiveVariants.Count; i++)
            sb.AppendLine($"            {InlineVariantsHolder}.{inline.EffectiveVariants[i].Name} => {i},");
        sb.AppendLine($"            _ => throw new {EmittedFrameworkTypeNames.InvalidOperationException}(),");
        sb.AppendLine("        };");
        sb.AppendLine("    }");
        sb.AppendLine();
        sb.AppendLine("    /// <summary>One record per rejection the checks name.</summary>");
        sb.AppendLine($"    public static class {InlineVariantsHolder}");
        sb.AppendLine("    {");
        foreach (var variant in inline.EffectiveVariants)
        {
            var message = messages[variant.Name] is { } text
                ? $"\"{CommonEmitter.EscapeStringLiteral(text)}\""
                : "null";
            sb.AppendLine($"        public sealed record {variant.Name}() : {InlineRejectionType}");
            sb.AppendLine("        {");
            sb.AppendLine($"            public override string? {MessageMember} => {message};");
            sb.AppendLine($"            public override string ToString() => \"{variant.Name}\";");
            sb.AppendLine("        }");
        }
        sb.AppendLine("    }");
        sb.AppendLine();
        foreach (var variant in inline.EffectiveVariants)
            sb.AppendLine($"    public static readonly {InlineRejectionType} {variant.Name} = new {InlineVariantsHolder}.{variant.Name}();");
        sb.AppendLine();
    }

    private static void EmitCreateMethod(
        CodeGenSession session,
        StringBuilder sb,
        TypeAliasDecl decl,
        string name,
        string baseType,
        string? createError)
    {
        // The checks see the value the struct stores, as in Validate.
        var normalization = CommonEmitter.EmitInstantParameterNormalization(
            [new ParamDecl("value", decl.BaseType, [], decl.Location)], "        ");
        if (createError is null)
        {
            sb.AppendLine($"    public static {name} Create({baseType} value)");
            sb.AppendLine("    {");
            sb.Append(normalization);
            sb.AppendLine($"        return new {name}(value, __checked: true);");
            sb.AppendLine("    }");
            sb.AppendLine();
            return;
        }

        var result = $"{EmittedTypeNames.Result}<{name}, {createError}>";
        sb.AppendLine($"    /// <summary>The value as a {name}, or the rejection of the first check it fails.</summary>");
        sb.AppendLine($"    public static {result} Create({baseType} value)");
        sb.AppendLine("    {");
        sb.Append(normalization);
        for (var clause = 0; clause < decl.Checks.Count; clause++)
        {
            var check = decl.Checks[clause];
            sb.AppendLine($"        if (!({CheckOwnerEmitter.Condition(session, check, clause, [("value", baseType)])}))");
            sb.AppendLine($"            return {EmittedTypeNames.Result}.Error<{name}, {createError}>({AsCreateError(createError, RejectionValueOf(session, check, name))});");
        }
        sb.AppendLine($"        return {EmittedTypeNames.Result}.Ok<{name}, {createError}>(new {name}(value, __checked: true));");
        sb.AppendLine("    }");
        sb.AppendLine();
    }

    private static void EmitCheckedMethod(
        CodeGenSession session,
        StringBuilder sb,
        TypeAliasDecl decl,
        string name,
        string baseType,
        Func<AstNode, string?>? rejectionIdentity)
    {
        if (decl.Checks.Count == 0)
            return;
        sb.AppendLine($"    private static {name} Checked({baseType} value) => new(__Check(value), __checked: true);");
        sb.AppendLine();
        sb.AppendLine($"    private static {baseType} __Check({baseType} value)");
        sb.AppendLine("    {");
        sb.Append(CommonEmitter.EmitInstantParameterNormalization(
            [new ParamDecl("value", decl.BaseType, [], decl.Location)], "        "));
        for (var clause = 0; clause < decl.Checks.Count; clause++)
        {
            var check = decl.Checks[clause];
            var condition = CheckOwnerEmitter.Condition(session, check, clause, [("value", baseType)]);
            var failure = CheckFailureDescriptor.Of(
                check, name, decl.BaseType, allowInference: true, rejectionIdentity);
            var message = failure.Message is null
                ? "null"
                : $"\"{CommonEmitter.EscapeStringLiteral(failure.Message)}\"";
            var label = failure.Label is null
                ? "null"
                : $"\"{CommonEmitter.EscapeStringLiteral(failure.Label)}\"";
            var said = failure.Message is null
                ? string.Empty
                : ": " + CommonEmitter.EscapeStringLiteral(failure.Message).Replace("{", "{{").Replace("}", "}}");
            sb.AppendLine($"        if (!({condition}))");
            sb.AppendLine($"            throw new {EmittedTypeNames.AliasValidationException}(");
            sb.AppendLine($"                new {EmittedTypeNames.ValidationError}(\"value\", \"{CommonEmitter.EscapeStringLiteral(failure.Code)}\", {message}),");
            sb.AppendLine($"                \"{CommonEmitter.EscapeStringLiteral(failure.RejectionKind)}\", {label}, nameof(value),");
            sb.AppendLine($"                $\"Value '{{value}}' is not a valid {name}{said}\",");
            sb.AppendLine($"                rejection: {(RejectionForms.Resolve(check.RejectsExpr) is null ? "null" : RejectionValueOf(session, check, name))});");
        }
        sb.AppendLine("        return value;");
        sb.AppendLine("    }");
        sb.AppendLine();
    }

    private static void EmitValueMember(StringBuilder sb, TypeAliasDecl decl, string name, string baseType, bool boxValue)
    {
        var normalized = CommonEmitter.NormalizeInstantExpr(decl.BaseType, "value") ?? "value";
        var checkedValue = decl.Checks.Count == 0
            ? normalized
            : "Checked(value).__value";

        if (boxValue)
        {
            var box = $"{EmittedFrameworkTypeNames.StrongBox}<{baseType}>";
            sb.AppendLine($"    private readonly {box}? __boxed;");
            sb.AppendLine();
            sb.AppendLine($"    private {baseType} __value => __boxed is null ? default! : __boxed.Value;");
            sb.AppendLine();
            sb.AppendLine($"    public {name}({baseType} Value)");
            sb.AppendLine("    {");
            sb.AppendLine("        __boxed = null;");
            sb.AppendLine("        this.Value = Value;");
            sb.AppendLine("    }");
            sb.AppendLine();
            sb.AppendLine($"    private {name}({baseType} value, bool __checked) => __boxed = new {box}({normalized});");
            sb.AppendLine();
            sb.AppendLine($"    public {baseType} Value {{ get => __value; init => __boxed = new {box}({checkedValue}); }}");
            sb.AppendLine();
            sb.AppendLine($"    public void Deconstruct(out {baseType} Value) => Value = __value;");
            sb.AppendLine();
            return;
        }

        sb.AppendLine($"    private readonly {baseType} __value;");
        sb.AppendLine();
        sb.AppendLine($"    public {name}({baseType} Value)");
        sb.AppendLine("    {");
        sb.AppendLine("        __value = default!;");
        sb.AppendLine("        this.Value = Value;");
        sb.AppendLine("    }");
        sb.AppendLine();
        sb.AppendLine($"    private {name}({baseType} value, bool __checked) => __value = {normalized};");
        sb.AppendLine();
        sb.AppendLine($"    public {baseType} Value {{ get => __value; init => __value = {checkedValue}; }}");
        sb.AppendLine();
        sb.AppendLine($"    public void Deconstruct(out {baseType} Value) => Value = __value;");
        sb.AppendLine();
    }

    private static void EmitValidateMethod(CodeGenSession session, StringBuilder sb, TypeAliasDecl decl, string name, string baseType)
    {
        sb.AppendLine($"    [{EmittedTypeNames.TrulicAliasValidatorAttribute}]");
        sb.AppendLine($"    public static bool Validate({baseType} value)");
        sb.AppendLine("    {");
        sb.Append(CommonEmitter.EmitInstantParameterNormalization(
            [new ParamDecl("value", decl.BaseType, [], decl.Location)], "        "));
        for (var clause = 0; clause < decl.Checks.Count; clause++)
        {
            var check = decl.Checks[clause];
            var condition = CheckOwnerEmitter.Condition(session, check, clause, [("value", baseType)]);
            sb.AppendLine($"        if (!({condition})) return false;");
        }
        sb.AppendLine("        return true;");
        sb.AppendLine("    }");
        sb.AppendLine();
    }
}
