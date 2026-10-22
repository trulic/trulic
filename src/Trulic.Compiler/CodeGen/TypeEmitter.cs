using System.Text;
using Trulic.Compiler.Ast;

namespace Trulic.Compiler.CodeGen;

/// <summary>
/// Emits constrained type aliases as readonly record structs with validation.
/// </summary>
public static class TypeEmitter
{
    /// <param name="docChecks">
    /// The declaration's <c>check</c> clauses as WRITTEN, used for the rendered
    /// <c>&lt;remarks&gt;</c> constraints. The <paramref name="decl"/> reaching
    /// an emitter has been through <c>UfcsRewriter</c>, which lowers
    /// <c>value.Positive()</c> to a qualified call into the module's functions
    /// class — correct for the emitted code, wrong for a doc comment, which must
    /// read like the source (and match the Markdown/JSON doc artifacts, rendered
    /// from the un-rewritten AST). Defaults to the declaration's own checks.
    /// </param>
    /// <param name="chainConversionTypes">
    /// Emitted C# type names of the alias's base CHAIN beyond the direct base
    /// (namespace-qualified where the declaring module has no using for them),
    /// deepest last. C# never chains two user-defined conversions, so
    /// <c>type Public: Mid</c> over <c>type Mid: Status</c> gets
    /// <c>Status → Mid</c> and <c>Mid → Public</c> for free but not
    /// <c>Status → Public</c> (#641) or <c>Public → Status</c> (#750); each
    /// entry here becomes one conversion each way, routed through the direct
    /// base, so every hop's validation still runs.
    /// </param>
    public static string Emit(
        TypeAliasDecl decl,
        ParserEmitter.Registry? parserRegistry = null,
        IReadOnlyList<CheckClause>? docChecks = null,
        IReadOnlyList<string>? chainConversionTypes = null,
        Func<AstNode, string?>? rejectionIdentity = null)
    {
        var sb = new StringBuilder();
        var baseType = CommonEmitter.ResolveType(decl.BaseType);
        var name = decl.Name;

        sb.Append(CommonEmitter.EmitXmlDocWithRemarks(decl.Doc, BuildRemarks(decl, docChecks)));
        sb.AppendLine(CommonEmitter.CoverageExclusionAttribute);
        sb.AppendLine($"public readonly record struct {name} : {EmittedFrameworkTypeNames.IComparable}<{name}>");
        sb.AppendLine("{");
        EmitValueMember(sb, decl, name, baseType);

        // Create factory method
        EmitCreateMethod(sb, decl, name, baseType, rejectionIdentity);

        // Validate method
        EmitValidateMethod(sb, decl, name, baseType);

        // Implicit conversion to the underlying type, and from it — the
        // latter lets an underlying-typed literal or expression (e.g. a
        // `decimal` total, a `string` code) flow into an alias-typed field,
        // parameter, or arithmetic result without an explicit wrap. The
        // from-base conversion *validates*: a constrained alias whose
        // invariant is violated must not be constructible through any public
        // path, or "valid by construction" is defeated at the host seam where
        // untrusted input enters (#371).
        sb.AppendLine($"    public static implicit operator {baseType}({name} self) => self.Value;");
        if (decl.RejectsType is null)
        {
            sb.AppendLine($"    public static implicit operator {name}({baseType} value) => Create(value);");
        }
        else
        {
            sb.AppendLine($"    public static implicit operator {name}({baseType} value) => new {name}(value);");
        }

        // One conversion pair per DEEPER chain type (#641, #750): C# applies
        // at most one user-defined conversion, so an alias-of-alias is neither
        // implicitly constructible from its chain's end nor convertible to it
        // without these. Each body routes through the direct base — a cast
        // pair is two SEPARATE user-defined conversions, each already emitted
        // on its own struct — so every hop's validation runs in declaration
        // order and "valid by construction" holds through the whole chain,
        // and a selector that returns the alias meets a `Func<T, decimal>`.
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

        // The wrapper is a record STRUCT, so `other` is never null and there
        // is no base record to consult. One member, one route.
        sb.AppendLine($"    public bool Equals({name} other) => {EmittedTypeNames.TrulicEquality}.AreEqual(this.Value, other.Value);");
        sb.AppendLine();
        sb.AppendLine($"    public override int GetHashCode() => {EmittedTypeNames.TrulicEquality}.HashOf(this.Value);");
        sb.AppendLine();

        // IComparable. One route for every base type: the runtime seam orders
        // text without a culture, and hands every other type to the host's
        // default order (#906).
        sb.AppendLine($"    public int CompareTo({name} other) => ");
        sb.AppendLine($"        {CommonEmitter.OrderingCall(baseType, "Value", "other.Value")};");
        sb.AppendLine();

        // Comparison operators
        sb.AppendLine($"    public static bool operator >({name} left, {name} right) => left.CompareTo(right) > 0;");
        sb.AppendLine($"    public static bool operator <({name} left, {name} right) => left.CompareTo(right) < 0;");
        sb.AppendLine($"    public static bool operator >=({name} left, {name} right) => left.CompareTo(right) >= 0;");
        sb.AppendLine($"    public static bool operator <=({name} left, {name} right) => left.CompareTo(right) <= 0;");
        sb.AppendLine();

        // ToString
        // A record struct's PrintMembers never runs once ToString is
        // overridden, so the rendering has to live here. It routes through the
        // one seam that renders every base type invariantly.
        sb.AppendLine($"    public override string ToString() => {EmittedTypeNames.TrulicRender}.Describe(this.Value) ?? \"\";");

        // Accumulating boundary parsers (#269/#270)
        if (parserRegistry is not null && ParserEmitter.EmitMembers(decl, parserRegistry) is { } parsers)
        {
            sb.AppendLine();
            sb.Append(parsers);
        }

        sb.AppendLine("}");
        return sb.ToString();
    }

    /// <summary>Build the <c>&lt;remarks&gt;</c> sections for a type alias.
    /// Surfaces every <c>check ... rejects ... because ...</c> so the
    /// constraint and its rationale show up in IDE tooltips, not only in the
    /// documentation JSON.</summary>
    private static IReadOnlyList<RemarksSection> BuildRemarks(
        TypeAliasDecl decl, IReadOnlyList<CheckClause>? docChecks) =>
    [
        new RemarksBulletSection(
            "Constraints",
            [.. (docChecks ?? decl.Checks).Select(c => new RemarkBullet(null, CommonEmitter.FormatCheckClauseForDoc(c)))]),
    ];

    private static void EmitCreateMethod(
        StringBuilder sb,
        TypeAliasDecl decl,
        string name,
        string baseType,
        Func<AstNode, string?>? rejectionIdentity)
    {
        // The checks see the value the struct stores, as in Validate.
        var normalization = CommonEmitter.EmitInstantParameterNormalization(
            [new ParamDecl("value", decl.BaseType, [], decl.Location)], "        ");
        if (decl.RejectsType is not null)
        {
            var rejectsType = CommonEmitter.ResolveType(decl.RejectsType);
            sb.AppendLine($"    public static {EmittedTypeNames.Result}<{name}, {rejectsType}> Create({baseType} value)");
            sb.AppendLine("    {");
            sb.Append(normalization);
            foreach (var check in decl.Checks)
            {
                var condition = ExpressionEmitter.Emit(check.Condition);
                var rejection = ExpressionEmitter.Emit(check.RejectsExpr);
                sb.AppendLine($"        if (!({condition}))");
                sb.AppendLine($"            return {EmittedTypeNames.Result}.Error<{name}, {rejectsType}>({rejection});");
            }
            sb.AppendLine($"        return {EmittedTypeNames.Result}.Ok<{name}, {rejectsType}>(new {name}(value, __checked: true));");
            sb.AppendLine("    }");
        }
        else
        {
            sb.AppendLine($"    public static {name} Create({baseType} value)");
            sb.AppendLine("    {");
            sb.Append(normalization);
            foreach (var check in decl.Checks)
            {
                var condition = ExpressionEmitter.Emit(check.Condition);
                var failure = CheckFailureDescriptor.Of(
                    check, name, decl.BaseType, allowInference: true, rejectionIdentity);
                var message = failure.Message is null
                    ? "null"
                    : $"\"{CommonEmitter.EscapeStringLiteral(failure.Message)}\"";
                var label = failure.Label is null
                    ? "null"
                    : $"\"{CommonEmitter.EscapeStringLiteral(failure.Label)}\"";
                sb.AppendLine($"        if (!({condition}))");
                sb.AppendLine($"            throw new {EmittedTypeNames.AliasValidationException}(");
                sb.AppendLine($"                new {EmittedTypeNames.ValidationError}(\"value\", \"{CommonEmitter.EscapeStringLiteral(failure.Code)}\", {message}),");
                sb.AppendLine($"                \"{CommonEmitter.EscapeStringLiteral(failure.RejectionKind)}\", {label}, nameof(value),");
                sb.AppendLine($"                $\"Value '{{value}}' is not a valid {name}\");");
            }
            sb.AppendLine($"        return new {name}(value, __checked: true);");
            sb.AppendLine("    }");
        }
        sb.AppendLine();
    }

    /// <summary>
    /// Emits <c>Value</c> with a checking <c>init</c>, so the public
    /// constructor and a host <c>with</c> run the alias's checks (#974). The
    /// private constructor is for the members that have checked already.
    /// <c>default(T)</c> runs no code and stays unchecked (§3.3).
    /// </summary>
    private static void EmitValueMember(StringBuilder sb, TypeAliasDecl decl, string name, string baseType)
    {
        var normalized = CommonEmitter.NormalizeInstantExpr(decl.BaseType, "value") ?? "value";
        var checkedValue = decl.Checks.Count == 0
            ? normalized
            : decl.RejectsType is null
                ? "Create(value).__value"
                : $"Validate(value) ? {normalized} : throw new {EmittedFrameworkTypeNames.ArgumentException}("
                  + $"$\"Value '{{value}}' is not a valid {name}\", nameof(value))";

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

    private static void EmitValidateMethod(StringBuilder sb, TypeAliasDecl decl, string name, string baseType)
    {
        sb.AppendLine($"    public static bool Validate({baseType} value)");
        sb.AppendLine("    {");
        sb.Append(CommonEmitter.EmitInstantParameterNormalization(
            [new ParamDecl("value", decl.BaseType, [], decl.Location)], "        "));
        foreach (var check in decl.Checks)
        {
            var condition = ExpressionEmitter.Emit(check.Condition);
            sb.AppendLine($"        if (!({condition})) return false;");
        }
        sb.AppendLine("        return true;");
        sb.AppendLine("    }");
        sb.AppendLine();
    }
}
