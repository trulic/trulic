using System.Text;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;

namespace Trulic.Compiler.CodeGen;

/// <summary>
/// Emits transition methods for shapes with state machines.
/// V0.1: generates methods that check current state, apply updates, and return errors for invalid states.
/// </summary>
public static class TransitionEmitter
{
    /// <summary>
    /// Emits transition methods for a shape's transitions block.
    /// These are generated as static methods that take the shape and return a Result.
    /// </summary>
    public static string Emit(ShapeDecl shape, EmitContext? context = null,
        IReadOnlyDictionary<string, IReadOnlyList<string>>? calleeCapabilities = null,
        IReadOnlyDictionary<string, string>? declarationTypeParameterNames = null) =>
        EmitCore(shape.Name, shape.TypeParams, shape.Fields, shape.Transitions, context,
            calleeCapabilities,
            declarationTypeParameterNames ?? GenericParameterEmission.For(shape, emitsParsers: true));

    /// <summary>
    /// Emits transition methods for an entity's transitions block.
    /// </summary>
    public static string Emit(EntityDecl entity, EmitContext? context = null,
        IReadOnlyDictionary<string, IReadOnlyList<string>>? calleeCapabilities = null,
        IReadOnlyDictionary<string, string>? declarationTypeParameterNames = null) =>
        EmitCore(entity.Name, entity.TypeParams, entity.Fields, entity.Transitions, context,
            calleeCapabilities,
            declarationTypeParameterNames ?? GenericParameterEmission.For(entity, emitsParsers: true));

    /// <summary>The C# error type of a transitions block's entries.</summary>
    internal static string ErrorTypeOf(TransitionsBlock transitions)
    {
        var declaredErrorTypes = TransitionRejections.BlockErrorUnions(transitions);
        return declaredErrorTypes.Count == 0
            ? EmittedTypeNames.InvalidStateError
            : CommonEmitter.ResolveTypeName(declaredErrorTypes[0]);
    }

    private static string EmitCore(
        string declName,
        IReadOnlyList<string> typeParams,
        IReadOnlyList<FieldDecl> fields,
        TransitionsBlock? transitions,
        EmitContext? context,
        IReadOnlyDictionary<string, IReadOnlyList<string>>? calleeCapabilities,
        IReadOnlyDictionary<string, string> declarationTypeParameterNames)
    {
        if (transitions is null) return "";

        var sb = new StringBuilder();
        var trans = transitions;
        var statusField = trans.TargetField;

        // Derive the union type from the status field's declared type
        var statusFieldType = fields
            .FirstOrDefault(f => f.Name == statusField)?.Type is { } statusType
                ? CommonEmitter.ResolveType(statusType)
                : statusField;

        // #415: the typed error channel — the block's single rejected domain
        // union (with an InvalidState variant injected), or the runtime
        // InvalidStateError when the block rejects nothing. Never `object`.
        var errorType = ErrorTypeOf(trans);

        foreach (var entry in trans.Entries)
        {
            // #628: the entry METHOD carries the declaring type's parameters.
            // The `{Name}Transitions` class does not carry them. Each call
            // site therefore infers them from `self`. Each call site stays a
            // plain `{Name}Transitions.{Entry}(…)`. The verification manifest
            // holds one of those call sites.
            var renames = RenamedTypeParams(
                typeParams, entry, trans.Capabilities, declarationTypeParameterNames);
            var typeParamList = TypeParameterList(typeParams, renames);
            var selfType = declName + typeParamList;
            ExpressionEmitter.SetCapabilityContext(calleeCapabilities, trans.Capabilities);
            try
            {
                EmitTransitionMethod(
                    sb, selfType, typeParamList, fields, statusField, statusFieldType, errorType,
                    entry, trans.Capabilities, renames, context);
            }
            finally
            {
                ExpressionEmitter.SetCapabilityContext(null, null);
            }
        }

        return sb.ToString();
    }

    /// <summary>
    /// The declaring type's parameters one entry method must re-spell, each
    /// mapped to its emitted name. A parameter no local claims stays out of
    /// the map, and keeps its source name.
    /// <para>
    /// An entry method is the one check host emitted as a GENERIC METHOD. C#
    /// refuses a local that shares a name with the method's own type
    /// parameter (CS0412). A claimed type parameter therefore moves behind
    /// the reserved <c>__</c> prefix, which the lexer refuses in a Trulic
    /// identifier. An arm binder cannot reach this set, because
    /// <c>MatchBindingShadowRenamer</c> claims the declaring type's
    /// parameters for a transition entry.
    /// </para>
    /// <para>
    /// Only an ENTRY PARAMETER can claim a name. The set below also holds
    /// <c>self</c> and the capability references, but a type parameter lexes
    /// as <c>TokenKind.TypeIdentifier</c> and starts with an upper-case
    /// letter, while both of those are lower-case. Those two members are
    /// unreachable, and are kept so the set stays the whole claim if a name
    /// ever changes case.
    /// </para>
    /// <para>
    /// The map is the one source for every mention of a type parameter. The
    /// entry method spells the DECLARING TYPE in four positions: the return
    /// type, the <c>self</c> parameter, each <c>Result.Ok</c> and each
    /// <c>Result.Error</c>. It also spells the type parameters in its own
    /// parameter list and in each entry parameter type.
    /// </para>
    /// <para>
    /// The two name spaces meet when ONE entry declares both.
    /// <c>CheckHostScopeTests.EntryParamCells</c> therefore crosses a
    /// parameter that takes a type parameter's NAME with a second parameter
    /// that the same type parameter TYPES. The emitted type parameter must
    /// move, and that second parameter's type must move with it.
    /// </para>
    /// <para>
    /// This map covers ONE direction: a value name claiming a type parameter.
    /// The body also spells two type names in MEMBER position — the state
    /// union and the error channel — which an entry parameter or a type
    /// parameter can capture instead. Nothing here can fix that, because
    /// neither claimant can be re-spelled; TRULIC2104 refuses it at analysis.
    /// </para>
    /// </summary>
    private static Dictionary<string, string> RenamedTypeParams(
        IReadOnlyList<string> typeParams,
        TransitionEntry entry,
        IReadOnlyList<string> capabilities,
        IReadOnlyDictionary<string, string> declarationTypeParameterNames)
    {
        var renames = new Dictionary<string, string>(StringComparer.Ordinal);
        if (typeParams.Count == 0) return renames;

        var locals = new HashSet<string>(StringComparer.Ordinal) { "self" };
        foreach (var p in entry.Params) locals.Add(p.Name);
        foreach (var cap in capabilities) locals.Add(CommonEmitter.CapabilityReference(cap));

        var claimed = new HashSet<string>(locals, StringComparer.Ordinal);
        claimed.UnionWith(typeParams.Select(typeParam =>
            GenericParameterEmission.Emitted(declarationTypeParameterNames, typeParam)));
        foreach (var typeParam in typeParams)
        {
            var emitted = GenericParameterEmission.Emitted(declarationTypeParameterNames, typeParam);
            if (locals.Contains(emitted))
            {
                var candidate = "__" + typeParam;
                var suffix = 2;
                while (!claimed.Add(candidate))
                    candidate = "__" + typeParam + suffix++;
                emitted = candidate;
            }
            if (!string.Equals(typeParam, emitted, StringComparison.Ordinal))
                renames[typeParam] = emitted;
        }

        return renames;
    }

    /// <summary>
    /// The entry method's own type parameter list, at its declaration site.
    /// The caller appends it to the declaring name to spell the constructed
    /// self type.
    /// </summary>
    private static string TypeParameterList(
        IReadOnlyList<string> typeParams, IReadOnlyDictionary<string, string> renames) =>
        typeParams.Count == 0
            ? ""
            : $"<{string.Join(", ", typeParams.Select(p => Respell(renames, p) ?? p))}>";

    private static string? Respell(IReadOnlyDictionary<string, string> renames, string name) =>
        renames.TryGetValue(name, out var renamed) ? renamed : null;

    private static void EmitTransitionMethod(
        StringBuilder sb,
        string selfType,
        string typeParamList,
        IReadOnlyList<FieldDecl> fields,
        string statusField,
        string statusUnionType,
        string errorType,
        TransitionEntry entry,
        IReadOnlyList<string> capabilities,
        IReadOnlyDictionary<string, string> renames,
        EmitContext? context)
    {
        // Build parameters: first is the shape (closed over the declaring
        // type's parameters), then transition params, then capabilities
        var parameters = new List<string> { $"{selfType} self" };
        foreach (var p in entry.Params)
        {
            // #417: governance tags on the parameter emit the same attribute(s)
            // as the equivalent field tags, so parameter-level governance is as
            // introspectable as field-level governance.
            var tagAttrs = CommonEmitter.EmitParameterTagAttributes(p.Tags, context?.TagDecls);
            // #465: source spelling, keyword-escaped — matches how the guard /
            // with-update bodies reference the parameter (EmitIdentifier).
            // The EmitContext is threaded into ResolveType so a trait-typed
            // parameter resolves to its emitted interface (`Billable` →
            // `IBillable`), exactly as FunctionEmitter does — a raw trait name
            // is not a real C# type and would not compile.
            var paramType = CommonEmitter.ResolveType(p.Type, context, n => Respell(renames, n));
            parameters.Add($"{tagAttrs}{paramType} {CommonEmitter.EscapeCSharpIdentifier(p.Name)}");
        }
        foreach (var cap in capabilities)
            parameters.Add(CommonEmitter.CapabilityParameter(cap));

        var paramStr = string.Join(", ", parameters);

        sb.AppendLine($"    public static {EmittedTypeNames.Result}<{selfType}, {errorType}> {entry.Name}{typeParamList}({paramStr})");
        sb.AppendLine("    {");
        // The offset comes from the value, never from the machine (#724). An
        // entry method is a generated ingress, so its instant-bearing
        // parameters normalize before any guard or `with` update reads them.
        sb.Append(CommonEmitter.EmitInstantParameterNormalization(entry.Params, "        "));
        // ADR-0011: capabilities are required host-supplied parameters; the
        // `with` updates and guards reference them directly, no default injected.
        sb.Append(CommonEmitter.EmitCapabilityInstantNormalization(capabilities, "        "));
        sb.AppendLine($"        return self.{statusField} switch");
        sb.AppendLine("        {");

        foreach (var arrow in entry.Arrows)
        {
            // Qualify the target variant with the union type so the generated
            // C# can resolve it (e.g. OrderStatus.Confirmed, not just Confirmed).
            // If the target is already qualified (QualifiedIdentifierExpr) or is a call
            // on a qualified target, emit it as-is to avoid producing invalid names like
            // OrderStatus.OrderStatus.Confirmed.
            var target = QualifyTargetVariant(arrow.TargetVariant, statusUnionType);

            // Build with-expression updates
            var updates = new List<string> { $"{statusField} = {target}" };
            foreach (var update in arrow.WithUpdates)
            {
                var fieldType = ExpressionEmitter.ResolveFieldPathType(fields, update.Path);
                var value = ExpressionEmitter.EmitCoerced(update.Value, fieldType);
                if (update.Path.Count == 1)
                {
                    updates.Add($"{update.Path[0]} = {value}");
                }
                else
                {
                    updates.Add(ExpressionEmitter.BuildDeepWith(
                        "self", fields, update.Path, value));
                }
            }
            var updatesStr = string.Join(", ", updates);

            foreach (var sourceVariant in arrow.SourceVariants)
            {
                if (arrow.Checks.Count > 0)
                {
                    // Emit one guard per `check ... rejects ...` clause as a
                    // right-associated ternary chain: the first failing check
                    // wins, and the update only runs once every check holds.
                    // Each `because` note stays next to the condition it explains.
                    sb.AppendLine($"            {CommonEmitter.VariantBackingType($"{statusUnionType}.{sourceVariant}")} =>");
                    foreach (var check in arrow.Checks)
                    {
                        var condition = ExpressionEmitter.Emit(check.Condition);
                        var rejection = ExpressionEmitter.Emit(check.RejectsExpr);

                        if (check.Because is not null)
                            sb.AppendLine($"                // {check.Because}");
                        sb.AppendLine($"                !({condition})");
                        sb.AppendLine($"                    ? {EmittedTypeNames.Result}.Error<{selfType}, {errorType}>({rejection})");
                        sb.AppendLine("                    :");
                    }
                    sb.AppendLine($"                {EmittedTypeNames.Result}.Ok<{selfType}, {errorType}>(self with {{ {updatesStr} }}),");
                }
                else
                {
                    sb.AppendLine($"            {CommonEmitter.VariantBackingType($"{statusUnionType}.{sourceVariant}")} => {EmittedTypeNames.Result}.Ok<{selfType}, {errorType}>(self with {{ {updatesStr} }}),");
                }
            }
        }

        sb.AppendLine($"            _ => {EmittedTypeNames.Result}.Error<{selfType}, {errorType}>({errorType}.InvalidState),");
        sb.AppendLine("        };");
        sb.AppendLine("    }");
        sb.AppendLine();
    }

    /// <summary>
    /// Qualifies a transition target variant with its union type only when needed.
    /// Plain identifiers (<c>Confirmed</c>) become <c>OrderStatus.Confirmed</c>. Call expressions
    /// with a plain identifier target (<c>Cancelled(reason)</c>) become
    /// <c>OrderStatus.Cancelled(reason)</c>. Already-qualified expressions
    /// (<c>OrderStatus.Confirmed</c>, <c>OrderStatus.Cancelled(reason)</c>) are emitted as-is.
    /// </summary>
    private static string QualifyTargetVariant(AstNode targetVariant, string statusUnionType)
    {
        return targetVariant switch
        {
            IdentifierExpr id => $"{statusUnionType}.{id.Name}",
            CallExpr { Target: IdentifierExpr id } call =>
                $"{statusUnionType}.{id.Name}({string.Join(", ", call.Arguments.Select(ExpressionEmitter.Emit))})",
            // Already qualified (QualifiedIdentifierExpr, CallExpr on a qualified target,
            // MemberAccessExpr, etc.) — emit verbatim.
            _ => ExpressionEmitter.Emit(targetVariant)
        };
    }

}
