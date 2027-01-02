using System.Collections.Immutable;
using System.Text;
using Trulic.Compiler.CoreIr;
using Trulic.Compiler.Hir;
using Trulic.Compiler.Naming;
using Trulic.Compiler.Docs;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.CodeGen;

/// <summary>Writes a shape or an entity as a C# record on an <see cref="IndentedCodeWriter"/>. Its checks and its
/// examples come from the record's <see cref="CoreRecordDecl"/>; field types, values and attributes from the typed
/// declaration.</summary>
internal static class ShapeEmitter
{
    internal static IEnumerable<string> EmittedMemberNames(BoundShapeDecl decl) =>
        RecordMemberNames(decl);

    internal static IEnumerable<string> RecordMemberNames(BoundRecordDecl decl) =>
        ReservedMemberNames.RecordReservedNames(decl)
            .Concat(decl.Examples.Select(example => example.Name))
            .Concat(ReservedMemberNames.RejectionMemberNames(decl.Name, decl.Checks))
            .Concat(decl.Fields
                .Where(field => !(field.Type.Arity == 0
                    && string.Equals(field.Type.Head, field.Name, StringComparison.Ordinal)))
                .Select(field => field.Name));

    internal static string Emit(BoundShapeDecl decl, ParserEmitter.Registry? parserRegistry, IReadOnlyDictionary<string, string>? docCrefs, EmitContext context, IReadOnlyDictionary<string, string>? genericParameterNames, string? nestedMembers, Func<BoundCheck, string?>? rejectionIdentity, CodeGenSession session) =>
        EmitRecord(
            decl, identityFields: null, parserRegistry, docCrefs, context, genericParameterNames,
            nestedMembers, rejectionIdentity, session);

    /// <remarks>The fields of a trait the record implements, which may be another module's, come from
    /// <see cref="Analysis.ModuleAnalysis.TraitFieldTypes(BoundTypeRef)"/>: the trait the record's module sees under
    /// that name, never another module's trait of the same name.</remarks>
    internal static string EmitRecord(
        BoundRecordDecl decl,
        IReadOnlyList<string>? identityFields,
        ParserEmitter.Registry? parserRegistry,
        IReadOnlyDictionary<string, string>? docCrefs,
        EmitContext context,
        IReadOnlyDictionary<string, string>? genericParameterNames,
        string? nestedMembers,
        Func<BoundCheck, string?>? rejectionIdentity,
        CodeGenSession session)
    {
        var name = decl.Name;
        var visibility = decl.Visibility;
        var typeParams = decl.TypeParameters;
        var fields = decl.Fields;
        var checks = decl.Checks;
        var isEntity = identityFields is not null;
        var writer = new IndentedCodeWriter();
        genericParameterNames ??= GenericParameterEmission.For(decl, parserRegistry is not null);
        using var typeParameters = session.Common.EmittingTypeParameters(name, genericParameterNames);
        var typeParamStr = GenericParameterEmission.TypeParameterList(typeParams, genericParameterNames);
        string? SubstituteTypeParameter(string source) =>
            GenericParameterEmission.Substitute(genericParameterNames, source);

        var isGoverned = decl.Transitions is not null;
        var isClosedClass = checks.Length > 0 || isGoverned;

        var recordWireForm = WireFormWriter.RecordConverter(decl, parserRegistry);
        string PropertyAttributes(BoundField f) => session.Common.EmitFieldTagAttributes(f.Tags);
        var positionalAttrs = !isEntity || identityFields!.Count > 0;
        var selfType = name + typeParamStr;

        var baseTypes = decl.Traits.Select(t => session.Common.ResolveType(t, context)).ToList();
        if (isClosedClass)
            baseTypes.Add($"{EmittedFrameworkTypeNames.IEquatable}<{selfType}>");
        if (!isEntity)
            baseTypes.Add($"{EmittedFrameworkTypeNames.IComparable}<{selfType}>");
        var hostFields = session.Expressions.HostFields(fields);
        if (hostFields.Count > 0)
            baseTypes.Add(EmittedTypeNames.IHostInput);
        if (session.Expressions.DeclarationVerifies(decl))
            baseTypes.Add(ExpressionEmitSession.RecheckedInterface);
        var baseClause = baseTypes.Count > 0 ? $" : {string.Join(", ", baseTypes)}" : "";

        var members = fields
            .Select(f => (Name: f.Name, Type: session.Common.ResolveType(f.Type, context, SubstituteTypeParameter)))
            .ToList();
        var owner = CheckOwnerEmitter.OfRecord(session, name, checks, members);

        string? initTargetField = null;
        string? initStateExpr = null;
        if (decl.Transitions is { WholeRecord: false, InitRecord: null, InitState: { } initState, TargetField: { } targetField })
        {
            var targetBound = fields.FirstOrDefault(f => string.Equals(f.Name, targetField, StringComparison.Ordinal));
            if (targetBound is not null)
            {
                initTargetField = targetField;
                var targetCs = session.Common.ResolveType(targetBound.Type, context, SubstituteTypeParameter);
                initStateExpr = $"{targetCs}.{CSharpSpelling.EscapeCSharpIdentifier(initState)}";
            }
        }

        writer.WriteRendered(CommonEmitter.EmitDocText(decl.Doc, crefs: docCrefs));
        writer.WriteLine(CommonEmitter.CoverageExclusionAttribute);
        writer.WriteLine(CommonEmitter.GeneratedTypeAttribute);
        if (recordWireForm is { } wireFormAttr)
            writer.WriteLine(wireFormAttr.Attribute);
        if (!isClosedClass)
        {
            var paramList = string.Join(",\n    ",
                fields.Select(f =>
                    $"{(positionalAttrs ? CommonEmitter.PositionalPropertyAttributes(f, PropertyAttributes) : PropertyAttributes(f))}{session.Common.ResolveType(f.Type, context, SubstituteTypeParameter)} {f.Name}"));
            writer.WriteLine($"{visibility.CSharpAccessibility()} sealed record {selfType}(");
            using (writer.Indent())
                writer.WriteRenderedLine($"{paramList}){baseClause}");
        }
        else
        {
            writer.WriteLine($"{visibility.CSharpAccessibility()} sealed class {selfType}{baseClause}");
        }
        using (writer.Block())
        {
            if (hostFields.Count > 0)
            {
                session.Expressions.WriteHostFields(writer, hostFields, tree: session.Expressions.HasTreeChildren(decl));
                writer.WriteLine();
            }
            var fieldNames = fields.Select(f => f.Name).ToList();
            string Spelled(Hir.BoundTypeRef type) => session.Common.ResolveType(type, context, SubstituteTypeParameter);
            bool Hidden(string field) => session.Hides(decl.Tags) || session.Hides(fields, field);
            if (!isClosedClass)
            {
                if (!isEntity)
                {
                    WriteRendered(writer, sb => CommonEmitter.EmitInstantNormalization(sb, fields, Spelled, attributes: PropertyAttributes));
                    WriteRendered(writer, sb => CommonEmitter.EmitValueEquality(sb, selfType, members, derived: false));
                    WriteRendered(writer, sb => CommonEmitter.EmitValueRendering(sb, fieldNames, derived: false, Hidden));
                    WriteComparison(writer, selfType, members);
                    WriteAliasedTraitFields(session, writer, decl.Implementations, decl.Traits, context, SubstituteTypeParameter);
                }
                else
                {
                    WriteAliasedTraitFields(session, writer, decl.Implementations, decl.Traits, context, SubstituteTypeParameter);
                    if (identityFields!.Count > 0)
                    {
                        WriteRendered(writer, sb => CommonEmitter.EmitInstantNormalization(sb, fields, Spelled, attributes: PropertyAttributes));
                        var idMembers = identityFields
                            .Select(id => (id, session.Common.ResolveType(fields.First(f => f.Name == id).Type, context, SubstituteTypeParameter)))
                            .ToList();
                        WriteRendered(writer, sb => CommonEmitter.EmitValueEquality(sb, selfType, idMembers, derived: false));
                        WriteRendered(writer, sb => CommonEmitter.EmitValueRendering(sb, fieldNames, derived: false, Hidden));
                    }
                }
            }
            else
            {
                foreach (var f in fields)
                {
                    var fType = session.Common.ResolveType(f.Type, context, SubstituteTypeParameter);
                    var attrs = PropertyAttributes(f);
                    if (attrs.Length > 0)
                        writer.WriteLine(attrs.TrimEnd());
                    writer.WriteLine($"public {fType} {f.Name} {{ get; }}");
                }
                writer.WriteLine();

                var ctorParams = string.Join(", ", fields.Select(f =>
                    $"{session.Common.ResolveType(f.Type, context, SubstituteTypeParameter)} {CSharpSpelling.EscapeCSharpIdentifier(f.Name)}"));
                using (writer.Block($"private {name}({ctorParams})"))
                {
                    foreach (var f in fields)
                    {
                        var pName = CSharpSpelling.EscapeCSharpIdentifier(f.Name);
                        var assigned = CommonEmitter.NormalizeInstantExpr(f.Type, pName, Spelled) ?? pName;
                        writer.WriteLine($"this.{f.Name} = {assigned};");
                    }
                }
                writer.WriteLine();

                var eqMembers = isEntity && identityFields!.Count > 0
                    ? identityFields
                        .Select(id => (id, session.Common.ResolveType(fields.First(f => f.Name == id).Type, context, SubstituteTypeParameter)))
                        .ToList()
                    : members;
                WriteRendered(writer, sb => CommonEmitter.EmitClassValueMembers(sb, name, selfType, eqMembers, members, Hidden));
                if (!isEntity)
                    WriteComparison(writer, selfType, members);
                WriteAliasedTraitFields(session, writer, decl.Implementations, decl.Traits, context, SubstituteTypeParameter);
            }

            WriteGuard(session, writer, owner, hostFields, selfType, typeParams, rejectionIdentity, isGoverned, initTargetField, initStateExpr);

            if (isGoverned)
            {
                if (checks.Length == 0 && initTargetField is not null && initStateExpr is not null)
                {
                    var nonTarget = members.Where(m => !string.Equals(m.Name, initTargetField, StringComparison.Ordinal)).ToList();
                    var nonTargetParams = string.Join(", ", nonTarget.Select(m => $"{m.Type} {CSharpSpelling.EscapeCSharpIdentifier(m.Name)}"));
                    var allArgsWithInit = string.Join(", ", members.Select(m =>
                        string.Equals(m.Name, initTargetField, StringComparison.Ordinal)
                            ? initStateExpr
                            : CSharpSpelling.EscapeCSharpIdentifier(m.Name)));
                    writer.WriteLine();
                    writer.WriteLine("/// <summary>Creates a new value in its declared initial state (#1765).</summary>");
                    using (writer.Block($"public static {selfType} Create({nonTargetParams})"))
                    {
                        foreach (var field in hostFields.Where(f => f.Name != initTargetField))
                            session.Expressions.WriteHostCheck(writer, field.Type.Type, field.Name, $"nameof({field.Name})");
                        writer.WriteLine($"return new {selfType}({allArgsWithInit});");
                    }
                }

                var withParams = string.Join(", ", members.Select(m =>
                    $"{EmittedTypeNames.FieldUpdate}<{m.Type}> {CSharpSpelling.EscapeCSharpIdentifier(m.Name)} = default"));
                var appliedArgs = string.Join(", ", members.Select(m =>
                    $"{CSharpSpelling.EscapeCSharpIdentifier(m.Name)}.ApplyOr(this.{m.Name})"));
                writer.WriteLine();
                using (writer.Block($"private {selfType} __TransitionCopy({withParams})"))
                {
                    if (checks.Length > 0)
                        writer.WriteLine($"__Guard({appliedArgs});");
                    writer.WriteLine($"return new {selfType}({appliedArgs});");
                }

                if (session.EmitVerificationBridge)
                {
                    var allParams = string.Join(", ", members.Select(m => $"{m.Type} {CSharpSpelling.EscapeCSharpIdentifier(m.Name)}"));
                    var allArgs = string.Join(", ", members.Select(m => CSharpSpelling.EscapeCSharpIdentifier(m.Name)));
                    var verifyNewParams = allParams.Length == 0
                        ? $"{EmittedTypeNames.VerificationToken} __token"
                        : $"{EmittedTypeNames.VerificationToken} __token, {allParams}";
                    var verifyWithParams = withParams.Length == 0
                        ? $"{EmittedTypeNames.VerificationToken} __token"
                        : $"{EmittedTypeNames.VerificationToken} __token, {withParams}";
                    var verifyWithArgs = appliedArgs.Length == 0 ? "__token" : $"__token, {appliedArgs}";
                    writer.WriteLine();
                    writer.WriteLine("[global::System.ComponentModel.EditorBrowsable(global::System.ComponentModel.EditorBrowsableState.Never)]");
                    using (writer.Block($"public static {selfType} __VerifyNew({verifyNewParams})"))
                    {
                        writer.WriteLine("if (__token is null) throw new global::System.ArgumentNullException(nameof(__token));");
                        if (checks.Length > 0)
                            writer.WriteLine($"__Guard({allArgs});");
                        writer.WriteLine($"return new {selfType}({allArgs});");
                    }
                    writer.WriteLine();
                    writer.WriteLine("[global::System.ComponentModel.EditorBrowsable(global::System.ComponentModel.EditorBrowsableState.Never)]");
                    writer.WriteLine($"public {selfType} __VerifyWith({verifyWithParams}) => __VerifyNew({verifyWithArgs});");
                }
            }

            if (session.Expressions.EmittingModuleName is { } module)
                WriteRendered(writer, sb => session.Expressions.EmitDeclarationVerify(sb, module, decl, selfType, checks.Length > 0));

            if (parserRegistry is not null)
            {
                var parsers = ParserEmitter.EmitMembers(decl, parserRegistry, genericParameterNames);
                if (parsers is not null)
                {
                    writer.WriteLine();
                    writer.WriteRendered(parsers);
                }
            }

            if (!string.IsNullOrEmpty(nestedMembers))
            {
                writer.WriteLine();
                writer.WriteRendered(nestedMembers!);
            }
        }
        WriteRejectionCompanion(session, writer, name, visibility, typeParams, checks);
        if (recordWireForm is { } wireFormClass)
            writer.WriteRendered(wireFormClass.Class);
        return writer.ToString();
    }

    private static void WriteRendered(IndentedCodeWriter writer, Action<StringBuilder> render)
    {
        var sb = new StringBuilder();
        render(sb);
        writer.WriteRendered(sb.ToString());
    }

    private static void WriteRejectionCompanion(
        CodeGenSession session,
        IndentedCodeWriter writer, string name, Visibility visibility, IReadOnlyList<string> typeParams, ImmutableArray<BoundCheck> checks)
    {
        if (typeParams.Count == 0 || checks.Length == 0)
            return;
        var members = new IndentedCodeWriter(level: 1);
        TypeEmitter.WriteInlineRejections(members, name, checks);
        members.WriteRendered(RecordGuardEmitter.CreateErrorOf(session, name, checks, generic: true).Members);
        if (members.ToString().Length == 0)
            return;

        writer.WriteLine();
        writer.WriteLine($"/// <summary>The rejections the checks of the generic <c>{name}</c> name.</summary>");
        writer.WriteLine(CommonEmitter.CoverageExclusionAttribute);
        writer.WriteLine(CommonEmitter.GeneratedTypeAttribute);
        writer.WriteLine($"{visibility.CSharpAccessibility()} static partial class {name}");
        using (writer.Block())
            writer.WriteRendered(members.ToString());
    }

    private static void WriteGuard(
        CodeGenSession session,
        IndentedCodeWriter writer, CheckOwnerEmitter owner, IReadOnlyList<BoundField> hostFields, string type, IReadOnlyList<string> typeParams,
        Func<BoundCheck, string?>? rejectionIdentity, bool governed, string? initTargetField, string? initStateExpr)
    {
        if (owner.Checks.Count == 0)
            return;
        var checks = owner.Checks.Select(check => check.Declared).ToList();
        var generic = typeParams.Count > 0;
        var (createError, createMembers) = RecordGuardEmitter.CreateErrorOf(session, owner.Name, checks, generic);
        if (!generic)
        {
            writer.WriteLine();
            TypeEmitter.WriteInlineRejections(writer, owner.Name, checks);
            writer.WriteRendered(createMembers);
        }
        RecordGuardEmitter.Write(session, writer, owner, hostFields, type, createError, rejectionIdentity, governed, initTargetField, initStateExpr);
    }

    private static void WriteComparison(
        IndentedCodeWriter writer, string typeName, List<(string Name, string Type)> fields)
    {
        writer.WriteLine();
        using (writer.Block($"int {EmittedFrameworkTypeNames.IComparable}<{typeName}>.CompareTo({typeName}? other)"))
        {
            writer.WriteLine("if (other is null) return 1;");
            for (var i = 0; i < fields.Count; i++)
            {
                var field = fields[i];
                var local = $"comparison{i}";
                writer.WriteLine(
                    $"int {local} = "
                    + $"{CSharpSpelling.OrderingCall(field.Type, $"this.{field.Name}", $"other.{field.Name}")};");
                writer.WriteLine($"if ({local} != 0) return {local};");
            }
            writer.WriteLine("return 0;");
        }
    }

    private static void WriteAliasedTraitFields(
        CodeGenSession session,
        IndentedCodeWriter writer, ImmutableArray<BoundImplementation> implementBlocks, ImmutableArray<BoundTypeRef> traitImpls,
        EmitContext context, Func<string, string?> substituteTypeParameter)
    {
        if (session.Common.TypeAnalysis is not { } analysis || implementBlocks.Length == 0)
            return;

        foreach (var impl in implementBlocks)
        {
            var traitType = traitImpls.FirstOrDefault(t =>
                string.Equals(t.Head, impl.Trait, StringComparison.Ordinal));
            var traitFields = traitType is null
                ? analysis.TraitFieldTypes(impl.Trait, impl.Location)
                : analysis.TraitFieldTypes(traitType);
            if (traitFields is not { } traitFieldTypes)
                continue;

            foreach (var mapping in impl.Mappings)
            {
                if (!traitFieldTypes.TryGetValue(mapping.TraitField, out var fieldType))
                    continue;

                var csharpType = session.Common.ResolveType(fieldType, context, substituteTypeParameter);
                var sourcePath = string.Join(".", mapping.Source);
                var traitName = traitType is null
                    ? EmittedTypeNames.ForTrait(impl.Trait)
                    : session.Common.ResolveType(traitType, context);
                writer.WriteLine($"{csharpType} {traitName}.{mapping.TraitField} => {sourcePath};");
            }
        }
    }
}
