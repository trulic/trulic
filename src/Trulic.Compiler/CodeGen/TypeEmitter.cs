using Trulic.Compiler.Analysis;
using Trulic.Compiler.CoreIr;
using Trulic.Compiler.Hir;
using Trulic.Compiler.Lowering;
using Trulic.Compiler.Naming;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.CodeGen;

/// <summary>Writes a type alias as a C# record struct on an <see cref="IndentedCodeWriter"/>. Its checks come from the
/// alias's <see cref="CoreTypeAlias"/> through a <see cref="CheckOwnerEmitter"/>.</summary>
public static class TypeEmitter
{
    internal static IEnumerable<string> EmittedMemberNames(BoundTypeAliasDecl decl) =>
        ReservedMemberNames.AliasReservedNames.Concat(ReservedMemberNames.RejectionMemberNames(decl.Name, decl.Checks));

    internal static string Emit(
        BoundTypeAliasDecl decl,
        ParserEmitter.Registry? parserRegistry,
        IReadOnlyDictionary<string, string>? docCrefs,
        IReadOnlyList<string>? chainConversionTypes,
        Func<BoundCheck, string?>? rejectionIdentity,
        bool boxValue,
        CodeGenSession session,
        IReadOnlyCollection<string>? redactingTags = null)
    {
        var writer = new IndentedCodeWriter();
        var baseType = session.Common.ResolveType(decl.Base);
        var name = decl.Name;
        var owner = CheckOwnerEmitter.OfAlias(session, decl, baseType);
        var analysis = session.Expressions.TypeAnalysis;
        var classification = analysis is not null
            ? AliasDefaultClassifier.Classify(decl, analysis, session.Core?.Source)
            : AliasDefaultClassification.Valid;
        var aliasType = analysis?.BindTypeNamed(decl.Name, decl.Location);
        var chainHasChecks = aliasType is not null && analysis is not null
            && AliasDefaultClassifier.ChainHasChecks(aliasType, analysis);
        var isReferenceBase = analysis is not null && AliasDefaultClassifier.HasReferenceBase(decl, analysis);
        var nullBaseSuffix = analysis is not null && chainHasChecks
            ? AliasDefaultClassifier.UncheckedNullBaseSuffix(decl, analysis)
            : null;
        var structuralInvalidExpr = analysis is not null && chainHasChecks
            ? AliasDefaultClassifier.StructuralInvalidCondition(decl, analysis, session, "value")
            : null;
        var structuralInvalidReadExpr = analysis is not null && chainHasChecks
            ? AliasDefaultClassifier.StructuralInvalidCondition(decl, analysis, session, "__value")
            : null;
        var baseNeedsGuard = analysis is not null && AliasDefaultClassifier.ImmediateBaseNeedsGuard(decl, analysis);
        var guardDefault = classification != AliasDefaultClassification.Valid;
        var needsInitFlag = guardDefault && !boxValue && !isReferenceBase;
        var guardNullBase = nullBaseSuffix is not null;
        var needsInvalidDefaultHelper = (guardDefault && !isReferenceBase && (classification == AliasDefaultClassification.Invalid || structuralInvalidExpr is not null))
            || structuralInvalidExpr is not null;
        var isRedacted = aliasType is not null && analysis is not null && redactingTags is { Count: > 0 }
            && AliasDefaultClassifier.CarriesRedactedValue(aliasType, analysis, redactingTags);

        writer.WriteRendered(CommonEmitter.EmitDocText(decl.Doc, crefs: docCrefs));
        writer.WriteLine(CommonEmitter.CoverageExclusionAttribute);
        writer.WriteLine($"[{EmittedTypeNames.TrulicGeneratedAttribute}]");
        writer.WriteLine($"[{EmittedTypeNames.TrulicAliasDefaultAttribute}({EmittedTypeNames.TrulicAliasDefaultKind}.{classification})]");
        if (guardDefault)
            writer.WriteLine($"[{EmittedFrameworkTypeNames.DebuggerDisplayAttribute}(\"{{__DebugDisplay,nq}}\")]");
        var parsers = parserRegistry is not null ? ParserEmitter.EmitMembers(decl, parserRegistry) : null;
        var converter = parsers is not null ? WireFormWriter.AliasConverter(decl, parserRegistry) : null;
        if (converter is { } wireForm)
            writer.WriteLine(wireForm.Attribute);
        var recheck = session.Expressions.EmitAliasRecheck(decl);
        var hostCheck = session.Expressions.NeedsHostCheck(decl.Base.Type);
        var stringHops = session.Expressions.StringAliasHops(decl.Base);
        writer.WriteLine($"{decl.Visibility.CSharpAccessibility()} readonly record struct {name} : {EmittedFrameworkTypeNames.IComparable}<{name}>"
            + (hostCheck ? $", {EmittedTypeNames.IHostInput}" : "")
            + (recheck.Length > 0 ? $", {ExpressionEmitSession.RecheckedInterface}" : "")
            + (stringHops is not null ? $", {EmittedTypeNames.IStringAlias}" : ""));
        using (writer.Block())
        {
            owner.WriteMembers(writer);
            WriteValueMember(session, writer, decl, name, baseType, boxValue, classification, isReferenceBase, baseNeedsGuard, needsInitFlag, nullBaseSuffix, structuralInvalidExpr, structuralInvalidReadExpr);
            if (stringHops is { } hops)
            {
                writer.WriteLine($"string {EmittedTypeNames.IStringAlias}.Text => this.Value{string.Concat(Enumerable.Repeat(".Value", hops))};");
                writer.WriteLine();
            }
            if (hostCheck)
                writer.WriteLine($"void {EmittedTypeNames.IHostInput}.ValidateInput(string parameter) => {EmittedTypeNames.HostInput}.Require(Value, parameter);");
            writer.WriteRendered(recheck);

            var createError = WriteRejectionTypes(session, writer, owner);
            WriteCreateMethod(session, writer, decl, owner, baseType, createError, nullBaseSuffix, structuralInvalidExpr, baseNeedsGuard);
            WriteCheckedMethod(session, writer, decl, owner, baseType, rejectionIdentity, nullBaseSuffix, structuralInvalidExpr, baseNeedsGuard, isRedacted);
            WriteValidateMethod(session, writer, decl, owner, baseType, nullBaseSuffix, structuralInvalidExpr, baseNeedsGuard);
            if (guardNullBase)
                WriteNullBaseHelper(writer, name);
            if (needsInvalidDefaultHelper)
                WriteInvalidDefaultHelper(writer, name);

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

            WriteToString(writer, name, classification, isRedacted);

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

    private static string FactoryOf(BoundTypeAliasDecl decl) =>
        decl.Checks.Length == 0 ? "Create" : "Checked";

    internal static RejectionForm? NamedRejectionOf(CodeGenSession session, BoundCheck check) =>
        check.RejectionForm is { } form
        && (form.Owner is null
            || session.Expressions.EmittingDomains is not { } index
            || RejectionForms.ErrorDomainFor(form.OwnerType!, index) is not null)
            ? form
            : null;

    internal static string RejectionValueOf(CodeGenSession session, CheckOwnerEmitter owner, OwnedCheck check, string name) =>
        check.Declared.InlineVariant is { } variant
            ? $"{(session.Common.MemberHides(name) ? session.Expressions.QualifiedInEmittingModule(name) : name)}"
              + $".{CSharpSpelling.EscapeCSharpIdentifier(variant)}"
            : session.Expressions.OwnedAliasRejectionWithMessage(check.Declared) ?? owner.Rejection(check);

    private static string? WriteRejectionTypes(CodeGenSession session, IndentedCodeWriter writer, CheckOwnerEmitter owner)
    {
        if (owner.Checks.Count == 0)
            return null;

        var checks = owner.Checks.Select(check => check.Declared).ToList();
        WriteInlineRejections(writer, owner.Name, checks);
        return WriteCreateRejection(session, writer, owner.Name, checks);
    }

    internal static string AsCreateError(string createError, string value) =>
        createError.EndsWith("CreateRejection", StringComparison.Ordinal) ? $"({createError}){value}" : value;

    /// <summary>Writes the union of the rejections <paramref name="checks"/> name when they name more than one owner,
    /// and returns the error type <c>Create</c> returns.</summary>
    internal static string WriteCreateRejection(CodeGenSession session, IndentedCodeWriter writer, string owner, IReadOnlyList<BoundCheck> checks)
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

        RejectionUnionEmitter.Write(
            writer, ReservedMemberNames.CreateRejectionName, owners,
            $"The rejections {owner}'s checks name, of more than one owner.",
            qualifiedName: $"{session.Expressions.QualifiedInEmittingModule(owner)}.{ReservedMemberNames.CreateRejectionName}");
        writer.WriteLine();
        return ReservedMemberNames.CreateRejectionName;
    }

    /// <summary>Writes the rejection records the checks name inline, such as <c>rejects TooLong</c>.</summary>
    internal static void WriteInlineRejections(IndentedCodeWriter writer, string owner, IReadOnlyList<BoundCheck> checks)
    {
        if (BoundChecks.InlineRejections(owner, [.. checks]) is not { } inline)
            return;

        var messages = new Dictionary<string, string?>(StringComparer.Ordinal);
        foreach (var check in checks)
            if (check.RejectionForm is { Owner: null } form
                && !messages.ContainsKey(form.Variant))
                messages[form.Variant] = check.Message;

        var rejection = ReservedMemberNames.InlineRejectionType;
        writer.WriteLine($"/// <summary>The rejections {owner}'s checks name.</summary>");
        using (writer.Block($"public closed record {rejection} : {EmittedFrameworkTypeNames.IComparable}<{rejection}>"))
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
            using (writer.Block($"private static long RankOf({rejection} rejection) => {CommonEmitter.OpenSubject("rejection", inline.EffectiveVariants.Count)} switch", closingSuffix: ";"))
            {
                for (var i = 0; i < inline.EffectiveVariants.Count; i++)
                    writer.WriteLine($"{ReservedMemberNames.InlineVariantsHolder}.{CSharpSpelling.EscapeCSharpIdentifier(inline.EffectiveVariants[i].Name)} => {i},");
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
                using (writer.Block($"public sealed record {CSharpSpelling.EscapeCSharpIdentifier(variant.Name)}() : {rejection}"))
                {
                    writer.WriteLine($"public override string? {ReservedMemberNames.MessageMember} => {message};");
                    writer.WriteLine($"public override string ToString() => \"{variant.Name}\";");
                }
            }
        }
        writer.WriteLine();
        foreach (var name in inline.EffectiveVariants.Select(variant => CSharpSpelling.EscapeCSharpIdentifier(variant.Name)))
            writer.WriteLine($"public static readonly {rejection} {name} = new {ReservedMemberNames.InlineVariantsHolder}.{name}();");
        writer.WriteLine();
    }

    /// <summary>Normalizes the parameter <c>value</c> as the struct stores it, so the checks see that value.</summary>
    private static void WriteValueNormalization(CodeGenSession session, IndentedCodeWriter writer, BoundTypeAliasDecl decl) =>
        writer.WriteRendered(CommonEmitter.EmitInstantParameterNormalization([("value", decl.Base)], session.Common.ResolveType, writer.CurrentIndent));

    private static void WriteCreateMethod(
        CodeGenSession session,
        IndentedCodeWriter writer,
        BoundTypeAliasDecl decl,
        CheckOwnerEmitter owner,
        string baseType,
        string? createError,
        string? nullBaseSuffix,
        string? structuralInvalidExpr,
        bool baseNeedsGuard)
    {
        var name = decl.Name;
        if (createError is null)
        {
            using (writer.Block($"public static {name} Create({baseType} value)"))
            {
                if (nullBaseSuffix is not null)
                    writer.WriteLine($"if (value{nullBaseSuffix} is null) throw __NullBase();");
                if (baseNeedsGuard)
                    writer.WriteLine("_ = value.Value;");
                if (structuralInvalidExpr is not null)
                    writer.WriteLine($"if ({structuralInvalidExpr}) throw __InvalidDefault();");
                session.Expressions.WriteHostCheck(writer, decl.Base.Type, "value", "nameof(value)", nullChecked: nullBaseSuffix is not null);
                WriteValueNormalization(session, writer, decl);
                writer.WriteLine($"return new {name}(value, __checked: true);");
            }
            writer.WriteLine();
            return;
        }

        var result = $"{EmittedTypeNames.Result}<{name}, {createError}>";
        writer.WriteLine($"/// <summary>The value as a {name}, or the rejection of the first check it fails.</summary>");
        using (writer.Block($"public static {result} Create({baseType} value)"))
        {
            if (nullBaseSuffix is not null)
                writer.WriteLine($"if (value{nullBaseSuffix} is null) throw __NullBase();");
            if (baseNeedsGuard)
                writer.WriteLine("_ = value.Value;");
            if (structuralInvalidExpr is not null)
                writer.WriteLine($"if ({structuralInvalidExpr}) throw __InvalidDefault();");
            session.Expressions.WriteHostCheck(writer, decl.Base.Type, "value", "nameof(value)", nullChecked: nullBaseSuffix is not null);
            WriteValueNormalization(session, writer, decl);
            foreach (var check in owner.Checks)
            {
                writer.WriteRenderedLine($"if (!({owner.Condition(check)}))");
                using (writer.Indent())
                    writer.WriteRenderedLine($"return {EmittedTypeNames.Result}.Error<{name}, {createError}>({AsCreateError(createError, RejectionValueOf(session, owner, check, name))});");
            }
            writer.WriteLine($"return {EmittedTypeNames.Result}.Ok<{name}, {createError}>(new {name}(value, __checked: true));");
        }
        writer.WriteLine();
    }

    private static void WriteCheckedMethod(
        CodeGenSession session,
        IndentedCodeWriter writer,
        BoundTypeAliasDecl decl,
        CheckOwnerEmitter owner,
        string baseType,
        Func<BoundCheck, string?>? rejectionIdentity,
        string? nullBaseSuffix,
        string? structuralInvalidExpr,
        bool baseNeedsGuard,
        bool isRedacted)
    {
        if (owner.Checks.Count == 0)
            return;
        var name = decl.Name;
        writer.WriteLine($"private static {name} Checked({baseType} value) => new(__Check(value), __checked: true);");
        writer.WriteLine();
        using (writer.Block($"private static {baseType} __Check({baseType} value)"))
        {
            if (nullBaseSuffix is not null)
                writer.WriteLine($"if (value{nullBaseSuffix} is null) throw __NullBase();");
            if (baseNeedsGuard)
                writer.WriteLine("_ = value.Value;");
            if (structuralInvalidExpr is not null)
                writer.WriteLine($"if ({structuralInvalidExpr}) throw __InvalidDefault();");
            session.Expressions.WriteHostCheck(writer, decl.Base.Type, "value", "nameof(value)", nullChecked: nullBaseSuffix is not null);
            WriteValueNormalization(session, writer, decl);
            foreach (var check in owner.Checks)
            {
                var failure = check.Declared.Failure(
                    name, decl.Base, allowInference: true, rejectionIdentity is null ? null : _ => rejectionIdentity(check.Declared));
                var message = failure.Message is null
                    ? "null"
                    : $"\"{CSharpSpelling.EscapeStringLiteral(failure.Message)}\"";
                var label = failure.Label is null
                    ? "null"
                    : $"\"{CSharpSpelling.EscapeStringLiteral(failure.Label)}\"";
                var said = failure.Message is null ? string.Empty : ": " + CSharpSpelling.EscapeStringLiteral(failure.Message);
                var exceptionText = isRedacted
                    ? $"\"Not a valid {name}{said}\""
                    : $"\"Value '\" + {EmittedTypeNames.TrulicRender}.Describe(value) + \"' is not a valid {name}{said}\"";
                writer.WriteRenderedLine($"if (!({owner.Condition(check)}))");
                using (writer.Indent())
                {
                    writer.WriteLine($"throw new {EmittedTypeNames.AliasValidationException}(");
                    using (writer.Indent())
                    {
                        writer.WriteLine($"new {EmittedTypeNames.ValidationError}(\"value\", \"{CSharpSpelling.EscapeStringLiteral(failure.Code)}\", {message}),");
                        writer.WriteLine($"\"{CSharpSpelling.EscapeStringLiteral(failure.RejectionKind)}\", {label}, nameof(value),");
                        writer.WriteLine($"{exceptionText},");
                        writer.WriteRenderedLine($"rejection: {(check.Declared.RejectionForm is null ? "null" : RejectionValueOf(session, owner, check, name))});");
                    }
                }
            }
            writer.WriteLine("return value;");
        }
        writer.WriteLine();
    }

    private static void WriteValueMember(
        CodeGenSession session,
        IndentedCodeWriter writer,
        BoundTypeAliasDecl decl,
        string name,
        string baseType,
        bool boxValue,
        AliasDefaultClassification classification,
        bool isReferenceBase,
        bool baseNeedsGuard,
        bool needsInitFlag,
        string? nullBaseSuffix,
        string? structuralInvalidExpr,
        string? structuralInvalidReadExpr)
    {
        var guardNullBase = nullBaseSuffix is not null;
        var normalized = CommonEmitter.NormalizeInstantExpr(decl.Base, "value", session.Common.ResolveType) ?? "value";
        var checkedValue = decl.Checks.Length == 0
            ? (guardNullBase || baseNeedsGuard || structuralInvalidExpr is not null ? "Create(value).__value" : normalized)
            : "Checked(value).__value";
        var guardDefault = classification != AliasDefaultClassification.Valid;
        var readExpr = guardDefault ? "__Read()" : "__value";

        if (boxValue)
        {
            var box = $"{EmittedFrameworkTypeNames.StrongBox}<{baseType}>";
            writer.WriteLine($"private readonly {box}? __boxed;");
            writer.WriteLine();
            writer.WriteLine($"private {baseType} __value => __boxed is null ? default! : __boxed.Value;");
            writer.WriteLine();
            if (guardDefault)
                WriteReadGuard(writer, decl, baseType, classification, isReferenceBase, baseNeedsGuard, nullBaseSuffix, structuralInvalidReadExpr, "__boxed is not null");
            using (writer.Block($"public {name}({baseType} Value)"))
            {
                writer.WriteLine("__boxed = null;");
                writer.WriteLine("this.Value = Value;");
            }
            writer.WriteLine();
            writer.WriteLine($"private {name}({baseType} value, bool __checked) => __boxed = new {box}({normalized});");
            writer.WriteLine();
            writer.WriteLine($"public {baseType} Value {{ get => {readExpr}; init => __boxed = new {box}({checkedValue}); }}");
            writer.WriteLine();
            writer.WriteLine($"public void Deconstruct(out {baseType} Value) => Value = {readExpr};");
            writer.WriteLine();
            return;
        }

        writer.WriteLine($"private readonly {baseType} __value;");
        if (needsInitFlag)
            writer.WriteLine("private readonly bool __initialized;");
        writer.WriteLine();
        if (guardDefault)
        {
            var initializedExpr = needsInitFlag ? "__initialized" : "__value is not null";
            WriteReadGuard(writer, decl, baseType, classification, isReferenceBase, baseNeedsGuard, nullBaseSuffix, structuralInvalidReadExpr, initializedExpr);
        }
        using (writer.Block($"public {name}({baseType} Value)"))
        {
            writer.WriteLine("__value = default!;");
            if (needsInitFlag)
                writer.WriteLine("__initialized = false;");
            writer.WriteLine("this.Value = Value;");
        }
        writer.WriteLine();
        if (needsInitFlag)
        {
            using (writer.Block($"private {name}({baseType} value, bool __checked)"))
            {
                writer.WriteLine($"__value = {normalized};");
                writer.WriteLine("__initialized = true;");
            }
        }
        else
        {
            writer.WriteLine($"private {name}({baseType} value, bool __checked) => __value = {normalized};");
        }
        writer.WriteLine();
        if (needsInitFlag)
        {
            using (writer.Block($"public {baseType} Value"))
            {
                writer.WriteLine($"get => {readExpr};");
                using (writer.Block("init"))
                {
                    writer.WriteLine($"__value = {checkedValue};");
                    writer.WriteLine("__initialized = true;");
                }
            }
        }
        else
        {
            writer.WriteLine($"public {baseType} Value {{ get => {readExpr}; init => __value = {checkedValue}; }}");
        }
        writer.WriteLine();
        writer.WriteLine($"public void Deconstruct(out {baseType} Value) => Value = {readExpr};");
        writer.WriteLine();
    }

    private static void WriteReadGuard(
        IndentedCodeWriter writer,
        BoundTypeAliasDecl decl,
        string baseType,
        AliasDefaultClassification classification,
        bool isReferenceBase,
        bool baseNeedsGuard,
        string? nullBaseSuffix,
        string? structuralInvalidReadExpr,
        string initializedExpr)
    {
        writer.WriteLine($"private bool __IsInitialized => {initializedExpr};");
        writer.WriteLine();
        using (writer.Block($"private {baseType} __Read()"))
        {
            writer.WriteLine("if (__IsInitialized) return __value;");
            if (nullBaseSuffix is not null && nullBaseSuffix.Length == 0)
            {
                writer.WriteLine("throw __NullBase();");
            }
            else
            {
                if (nullBaseSuffix is not null)
                    writer.WriteLine($"if (__value{nullBaseSuffix} is null) throw __NullBase();");
                if (baseNeedsGuard)
                    writer.WriteLine("_ = __value.Value;");
                if (structuralInvalidReadExpr is not null)
                    writer.WriteLine($"if ({structuralInvalidReadExpr}) throw __InvalidDefault();");
                if (decl.Checks.Length > 0)
                {
                    if (classification == AliasDefaultClassification.Invalid)
                    {
                        writer.WriteLine("_ = __Check(__value);");
                        writer.WriteLine("throw __InvalidDefault();");
                    }
                    else
                    {
                        writer.WriteLine("return __Check(__value);");
                    }
                }
                else if (classification == AliasDefaultClassification.Invalid)
                {
                    writer.WriteLine("throw __InvalidDefault();");
                }
                else
                {
                    writer.WriteLine("return __value;");
                }
            }
        }
        writer.WriteLine();
    }

    private static void WriteNullBaseHelper(IndentedCodeWriter writer, string name)
    {
        writer.WriteLine($"private static {EmittedTypeNames.AliasValidationException} __NullBase() =>");
        using (writer.Indent())
        {
            writer.WriteLine($"new {EmittedTypeNames.AliasValidationException}(");
            using (writer.Indent())
            {
                writer.WriteLine($"new {EmittedTypeNames.ValidationError}(\"value\", \"MissingRequired\", \"Value for {name} must not be null.\"),");
                writer.WriteLine($"\"MissingRequired\", null, \"value\", \"Null value is not a valid {name}\", rejection: null);");
            }
        }
        writer.WriteLine();
    }

    private static void WriteInvalidDefaultHelper(IndentedCodeWriter writer, string name)
    {
        writer.WriteLine($"private static {EmittedTypeNames.AliasValidationException} __InvalidDefault() =>");
        using (writer.Indent())
        {
            writer.WriteLine($"new {EmittedTypeNames.AliasValidationException}(");
            using (writer.Indent())
            {
                writer.WriteLine($"new {EmittedTypeNames.ValidationError}(\"value\", \"InvalidFormat\", \"Default value is not a valid {name}.\"),");
                writer.WriteLine($"\"InvalidFormat\", null, \"value\", \"Default value is not a valid {name}\", rejection: null);");
            }
        }
        writer.WriteLine();
    }

    private static void WriteToString(
        IndentedCodeWriter writer,
        string name,
        AliasDefaultClassification classification,
        bool isRedacted)
    {
        var validText = isRedacted
            ? $"\"<redacted {name}>\""
            : $"({EmittedTypeNames.TrulicRender}.Describe(this.__value) ?? \"\")";
        var invalidText = $"\"<invalid {name}>\"";

        if (classification == AliasDefaultClassification.Valid)
        {
            writer.WriteLine($"public override string ToString() => {(isRedacted ? validText : $"{EmittedTypeNames.TrulicRender}.Describe(this.Value) ?? \"\"")};");
            return;
        }

        if (classification == AliasDefaultClassification.Invalid)
        {
            writer.WriteLine($"public override string ToString() => __IsInitialized ? {validText} : {invalidText};");
            writer.WriteLine("private string __DebugDisplay => ToString();");
            return;
        }

        using (writer.Block("public override string ToString()"))
        {
            writer.WriteLine($"if (__IsInitialized) return {validText};");
            writer.WriteLine($"try {{ return Validate(this.__value) ? {validText} : {invalidText}; }}");
            writer.WriteLine($"catch {{ return {invalidText}; }}");
        }
        writer.WriteLine("private string __DebugDisplay => ToString();");
    }

    private static void WriteValidateMethod(
        CodeGenSession session,
        IndentedCodeWriter writer,
        BoundTypeAliasDecl decl,
        CheckOwnerEmitter owner,
        string baseType,
        string? nullBaseSuffix,
        string? structuralInvalidExpr,
        bool baseNeedsGuard)
    {
        writer.WriteLine($"[{EmittedTypeNames.TrulicAliasValidatorAttribute}]");
        using (writer.Block($"public static bool Validate({baseType} value)"))
        {
            if (nullBaseSuffix is not null)
                writer.WriteLine($"if (value{nullBaseSuffix} is null) return false;");
            if (baseNeedsGuard)
            {
                writer.WriteLine($"try {{ _ = value.Value; }} catch ({EmittedTypeNames.AliasValidationException}) {{ return false; }}");
            }
            if (structuralInvalidExpr is not null)
                writer.WriteLine($"if ({structuralInvalidExpr}) return false;");
            session.Expressions.WriteHostCheck(writer, decl.Base.Type, "value", "nameof(value)", nullChecked: nullBaseSuffix is not null);
            WriteValueNormalization(session, writer, decl);
            foreach (var check in owner.Checks)
                writer.WriteRenderedLine($"if (!({owner.Condition(check)})) return false;");
            writer.WriteLine("return true;");
        }
        writer.WriteLine();
    }
}
