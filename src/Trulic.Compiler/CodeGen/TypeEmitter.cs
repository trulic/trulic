using System.Text;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;

namespace Trulic.Compiler.CodeGen;

/// <summary>
/// Emits constrained type aliases as readonly record structs with validation.
/// </summary>
public static class TypeEmitter
{
    /// <summary>
    /// The names an alias cannot take (TRULIC2169): the members of the
    /// <c>readonly record struct</c> it emits as, each of which would sit
    /// beside the type's own name (CS0542): <c>Value</c>, <c>Create</c>,
    /// <c>CompareTo</c>, <c>Equals</c>, <c>GetHashCode</c>, <c>ToString</c>,
    /// <c>PrintMembers</c>, <c>Deconstruct</c>, the boundary parsers
    /// <c>Parse</c>, <c>ParseDraft</c> and <c>ParseAt</c>, <c>Validate</c>,
    /// and the throwing factory <c>Checked</c> (#751), which is held for an
    /// alias without a <c>check</c> too.
    /// <c>HostMemberNameTests</c> compiles each against the emitted struct.
    /// </summary>
    internal static readonly IReadOnlyCollection<string> ReservedNames = new HashSet<string>(StringComparer.Ordinal)
    {
        "Value", "Create", "CompareTo", "Equals", "GetHashCode", "ToString", "PrintMembers", "Deconstruct",
        "Parse", "ParseDraft", "ParseAt", "Checked", "Validate",
    };

    /// <summary>
    /// The member names the struct of <paramref name="decl"/> declares: the
    /// <see cref="ReservedNames"/> and what its checks generate
    /// (<see cref="RejectionMemberNames"/>). Inside the struct a type of one
    /// of these names means the member, so it is spelled from <c>global::</c>.
    /// </summary>
    internal static IEnumerable<string> EmittedMemberNames(TypeAliasDecl decl) =>
        ReservedNames.Concat(RejectionMemberNames(decl.Name, decl.Checks));

    /// <summary>
    /// The names the checks of <paramref name="owner"/> (an alias, a shape or
    /// an entity) add to its type: for rejections named inline, the
    /// <c>Rejection</c> record, the <c>Variants</c> holder and a member for
    /// each; and the <c>CreateRejection</c> union of several owners.
    /// </summary>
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

    /// <summary>The nested record the values of an owner's inline rejections share.</summary>
    private const string InlineRejectionType = "Rejection";

    /// <summary>The nested class that holds one record per inline rejection.</summary>
    internal const string InlineVariantsHolder = "Variants";

    /// <summary>The union <c>Create</c> rejects with for checks of several owners.</summary>
    private const string CreateRejectionName = "CreateRejection";

    /// <summary>The member each inline rejection's record overrides with the
    /// message its check states.</summary>
    private const string MessageMember = "Message";

    /// <summary>
    /// The members each inline rejection's record declares: its message and
    /// the members of a record. The record has no positional parameters, so
    /// it declares no <c>Deconstruct</c>. A rejection of one of these names
    /// cannot be its record's name (CS0542), so analysis refuses it
    /// (TRULIC2003).
    /// </summary>
    internal static readonly IReadOnlyCollection<string> InlineRejectionRecordMembers =
        [MessageMember, .. CommonEmitter.RecordMembers];

    /// <summary>
    /// The nested types the checks of <paramref name="owner"/> (an alias, a
    /// shape or an entity) generate in its type: <c>Rejection</c> and
    /// <c>Variants</c> for rejections named inline, and <c>CreateRejection</c>
    /// for checks of more than one owner. A type may not declare a member of
    /// its own name, so the owner may not take one of these (TRULIC2169).
    /// <paramref name="ownKey"/> is the identity <paramref name="read"/> gives
    /// the owner itself (<see cref="AliasRejectionKinds.CreateRejectionOwners"/>).
    /// </summary>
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

    /// <summary>The rejections the checks of <paramref name="owner"/> name inline, or null.</summary>
    private static VariantDomain? InlineRejectionsOf(string owner, IReadOnlyList<CheckClause> checks) =>
        AliasRejectionKinds.DomainOf(string.Empty, owner, checks);

    /// <param name="docCrefs">
    /// The names a backticked span in the <c>///</c> comment links to
    /// (<see cref="XmlDocMarkdown.CrefsOf"/>); null links nothing.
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
    /// <param name="boxValue">
    /// Whether the alias holds its value behind a reference
    /// (<see cref="RecursiveValueLayoutAnalyzer.HoldsItselfInline"/>), so the
    /// CLR can load it.
    /// </param>
    public static string Emit(
        TypeAliasDecl decl,
        ParserEmitter.Registry? parserRegistry = null,
        IReadOnlyDictionary<string, string>? docCrefs = null,
        IReadOnlyList<string>? chainConversionTypes = null,
        Func<AstNode, string?>? rejectionIdentity = null,
        bool boxValue = false)
    {
        var sb = new StringBuilder();
        var baseType = CommonEmitter.ResolveType(decl.BaseType);
        var name = decl.Name;

        sb.Append(CommonEmitter.EmitDocComment(decl.Doc, crefs: docCrefs));
        sb.AppendLine(CommonEmitter.CoverageExclusionAttribute);
        // An alias that holds a time value is written and read in the form
        // its parser reads, by the parser's text rule.
        var parsers = parserRegistry is not null ? ParserEmitter.EmitMembers(decl, parserRegistry) : null;
        var converter = parsers is not null ? WireFormWriter.AliasConverter(decl, parserRegistry) : null;
        if (converter is { } wireForm)
            sb.AppendLine(wireForm.Attribute);
        var recheck = ExpressionEmitter.EmitAliasRecheck(decl);
        // An alias whose chain ends at String hands the runtime its string, so
        // a variant's field renders it as a literal at any instantiation (#825).
        var stringHops = ExpressionEmitter.StringAliasHops(decl.BaseType);
        sb.AppendLine($"{decl.Visibility.CSharpAccessibility()} readonly record struct {name} : {EmittedFrameworkTypeNames.IComparable}<{name}>"
            + (recheck.Length > 0 ? $", {ExpressionEmitter.RecheckedInterface}" : "")
            + (stringHops is not null ? $", {EmittedTypeNames.IStringAlias}" : ""));
        sb.AppendLine("{");
        CheckOwnerEmitter.Emit(sb, name, [("value", baseType)], decl.Checks);
        EmitValueMember(sb, decl, name, baseType, boxValue);
        if (stringHops is { } hops)
        {
            sb.AppendLine($"    string {EmittedTypeNames.IStringAlias}.Text => this.Value{string.Concat(Enumerable.Repeat(".Value", hops))};");
            sb.AppendLine();
        }
        sb.Append(recheck);

        // The alias's own rejections (#751), the type its Create rejects
        // with, and the two factories: Create returns the failure, and the
        // conversions and the constructor throw it.
        var createError = EmitRejectionTypes(sb, decl);
        EmitCreateMethod(sb, decl, name, baseType, createError);
        EmitCheckedMethod(sb, decl, name, baseType, rejectionIdentity);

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
        sb.AppendLine($"    public static implicit operator {name}({baseType} value) => {FactoryOf(decl)}(value);");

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
        sb.AppendLine($"    public bool Equals({name} other) => {EmittedTypeNames.TrulicEquality}.AreEqual<{baseType}>(this.Value, other.Value);");
        sb.AppendLine();
        sb.AppendLine($"    public override int GetHashCode() => {EmittedTypeNames.TrulicEquality}.HashOf<{baseType}>(this.Value);");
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

    /// <summary>The factory the conversions and the constructor call: the
    /// throwing one when the alias checks anything.</summary>
    private static string FactoryOf(TypeAliasDecl decl) =>
        decl.Checks.Count == 0 ? "Create" : "Checked";

    /// <summary>The rejection form a check names whose owner is the type
    /// itself or a declared one, or null: a text, or a form whose owner
    /// nothing in scope declares, names no kind. Outside a module emission
    /// every owner is taken as declared.</summary>
    internal static RejectionForm? NamedRejectionOf(CheckClause check) =>
        RejectionForms.Resolve(check.RejectsExpr) is { } form
        && (form.Owner is null
            || ExpressionEmitter.EmittingDomains is not { } index
            || RejectionForms.ErrorDomainFor(form.OwnerType!, index) is not null)
            ? form
            : null;

    /// <summary>The rejection a check names, as a C# value: the alias's own
    /// member for an inline name, the declared member otherwise. A braced
    /// head is never spelled without its fields (TRULIC2172 refuses it).</summary>
    internal static string RejectionValueOf(CheckClause check, string name) =>
        check.RejectsExpr is not ConstructExpr && RejectionForms.Resolve(check.RejectsExpr) is { Owner: null } form
            ? $"{(CommonEmitter.MemberHides(name) ? ExpressionEmitter.QualifiedInEmittingModule(name) : name)}"
              + $".{CommonEmitter.EscapeCSharpIdentifier(form.Variant)}"
            : ExpressionEmitter.OwnedAliasRejectionWithMessage(check.RejectsExpr) ?? ExpressionEmitter.Emit(check.RejectsExpr);

    /// <summary>
    /// Emits the alias's own rejections, when a check names one inline (#751):
    /// <c>Rejection</c>, the type of their values, a <c>Variants</c> record
    /// for each with the message the check states, and a static member for
    /// each, so <c>WireId.OutOfRange</c> is the same value in C# as in Trulic.
    /// Also emits the union Create rejects with when the checks name more than
    /// one owner. Returns the C# type Create rejects with, or null for an
    /// alias without checks.
    /// </summary>
    private static string? EmitRejectionTypes(StringBuilder sb, TypeAliasDecl decl)
    {
        if (decl.Checks.Count == 0)
            return null;

        EmitInlineRejections(sb, decl.Name, decl.Checks);
        return EmitCreateRejection(sb, decl.Name, decl.Checks);
    }

    /// <summary>A check's rejection as the value <c>Create</c> rejects with:
    /// an owner's rejection is cast to the <c>CreateRejection</c> union, so
    /// the conversion is written, not left to the host to infer.</summary>
    internal static string AsCreateError(string createError, string value) =>
        createError.EndsWith("CreateRejection", StringComparison.Ordinal) ? $"({createError}){value}" : value;

    /// <summary>
    /// The C# type <c>Create</c> rejects with for the checks of
    /// <paramref name="owner"/> (an alias, a shape or an entity), spelled in
    /// the type that holds the owner's own <c>Rejection</c>: that type for one
    /// owner, the generated <c>CreateRejection</c> union, emitted here, for
    /// several, and the text (or <c>object</c>) where a check names a text.
    /// </summary>
    internal static string EmitCreateRejection(StringBuilder sb, string owner, IReadOnlyList<CheckClause> checks)
    {
        // A bare text rejection names no kind: Create returns its text. So
        // does a form whose owner nothing declares (a record's check may name
        // one, `rejects AdHoc.Bad("…")`). A foreign owner is the type its head
        // writes (ExpressionEmitter.WrittenOwnerTypeName), so two owners are
        // two types, and the owner's own rejections are the type its own name
        // writes, however a check spells it.
        var ownKey = ExpressionEmitter.WrittenOwnerTypeName(new RejectionForm(string.Empty, owner, null, null));
        var (named, unnamed) = AliasRejectionKinds.CreateRejectionOwners(ownKey, checks,
            check => NamedRejectionOf(check) is { } form
                ? (form, form.Owner is null ? string.Empty : ExpressionEmitter.WrittenOwnerTypeName(form))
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
        // An error named `Rejection` is a variant record beside the owner's
        // own one in `Variants`, where it hides the owner's `Rejection`.
        if (owners.Any(o => o.Variant == InlineRejectionType))
            owners = owners.Select(o => o.Type == InlineRejectionType
                ? o with { Type = $"{ExpressionEmitter.QualifiedInEmittingModule(owner)}.{InlineRejectionType}" }
                : o).ToList();

        sb.Append(RejectionUnionEmitter.Emit(
            CreateRejectionName, owners,
            $"The rejections {owner}'s checks name, of more than one owner.", "    ",
            qualifiedName: $"{ExpressionEmitter.QualifiedInEmittingModule(owner)}.{CreateRejectionName}"));
        sb.AppendLine();
        return CreateRejectionName;
    }

    /// <summary>
    /// Emits the rejections the checks of <paramref name="owner"/> (an alias,
    /// a shape or an entity) name inline (#751): <c>Rejection</c>, the type of
    /// their values, a <c>Variants</c> record for each with the message the
    /// check states, and a static member for each, so
    /// <c>WireId.OutOfRange</c> and <c>Account.Negative</c> are the same
    /// values in C# as in Trulic. Emits nothing when no check names one.
    /// </summary>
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

    /// <summary>
    /// <c>Create</c>: the checked value, or the rejection the first failed
    /// check names (#751). An alias without checks has nothing to reject, so
    /// its Create returns the value.
    /// </summary>
    private static void EmitCreateMethod(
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
            sb.AppendLine($"        if (!({CheckOwnerEmitter.Condition(check, clause, [("value", baseType)])}))");
            sb.AppendLine($"            return {EmittedTypeNames.Result}.Error<{name}, {createError}>({AsCreateError(createError, RejectionValueOf(check, name))});");
        }
        sb.AppendLine($"        return {EmittedTypeNames.Result}.Ok<{name}, {createError}>(new {name}(value, __checked: true));");
        sb.AppendLine("    }");
        sb.AppendLine();
    }

    /// <summary>
    /// The throwing factory the conversions, the constructor and a host
    /// <c>with</c> run (#974). The first failed check throws
    /// <c>AliasValidationException</c>, carrying the typed rejection and the
    /// message the check states (#751).
    /// </summary>
    private static void EmitCheckedMethod(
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
            var condition = CheckOwnerEmitter.Condition(check, clause, [("value", baseType)]);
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
            sb.AppendLine($"                rejection: {(RejectionForms.Resolve(check.RejectsExpr) is null ? "null" : RejectionValueOf(check, name))});");
        }
        sb.AppendLine("        return value;");
        sb.AppendLine("    }");
        sb.AppendLine();
    }

    /// <summary>
    /// Emits <c>Value</c> with a checking <c>init</c>, so the public
    /// constructor and a host <c>with</c> run the alias's checks (#974). The
    /// private constructor is for the members that have checked already.
    /// <c>default(T)</c> runs no code and stays unchecked (§3.3).
    /// </summary>
    private static void EmitValueMember(StringBuilder sb, TypeAliasDecl decl, string name, string baseType, bool boxValue)
    {
        var normalized = CommonEmitter.NormalizeInstantExpr(decl.BaseType, "value") ?? "value";
        var checkedValue = decl.Checks.Count == 0
            ? normalized
            : "Checked(value).__value";

        if (boxValue)
        {
            // The value sits behind a reference (RecursiveValueLayoutAnalyzer.
            // HoldsItselfInline): the
            // struct's one field is a class, so loading it needs no layout of
            // the base, and `default` reads the base's own default.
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

    private static void EmitValidateMethod(StringBuilder sb, TypeAliasDecl decl, string name, string baseType)
    {
        sb.AppendLine($"    [{EmittedTypeNames.TrulicAliasValidatorAttribute}]");
        sb.AppendLine($"    public static bool Validate({baseType} value)");
        sb.AppendLine("    {");
        sb.Append(CommonEmitter.EmitInstantParameterNormalization(
            [new ParamDecl("value", decl.BaseType, [], decl.Location)], "        "));
        for (var clause = 0; clause < decl.Checks.Count; clause++)
        {
            var check = decl.Checks[clause];
            var condition = CheckOwnerEmitter.Condition(check, clause, [("value", baseType)]);
            sb.AppendLine($"        if (!({condition})) return false;");
        }
        sb.AppendLine("        return true;");
        sb.AppendLine("    }");
        sb.AppendLine();
    }
}
