using System.Text;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;

namespace Trulic.Compiler.CodeGen;

/// <summary>
/// Emits the <c>{Type}Transitions</c> class of a <c>transitions</c> block: one
/// method per entry, which matches the current state, runs the arrow's checks
/// and returns the next value or the block's rejection
/// (<c>TransitionRejection&lt;State, E&gt;</c>, #744), and <c>IsTerminal</c>.
/// </summary>
public static class TransitionEmitter
{
    /// <summary>
    /// Emits transition methods for a shape's transitions block.
    /// These are generated as static methods that take the shape and return a Result.
    /// <paramref name="stateUnion"/> is the union the governed field declares;
    /// without it <c>IsTerminal</c> knows no final state.
    /// </summary>
    public static string Emit(ShapeDecl shape, EmitContext? context = null,
        IReadOnlyDictionary<string, IReadOnlyList<string>>? calleeCapabilities = null,
        IReadOnlyDictionary<string, string>? declarationTypeParameterNames = null,
        UnionDecl? stateUnion = null) =>
        EmitCore(shape.Name, shape.TypeParams, shape.Fields, shape.Transitions, context,
            calleeCapabilities,
            declarationTypeParameterNames ?? GenericParameterEmission.For(shape, emitsParsers: true),
            stateUnion);

    /// <summary>
    /// Emits transition methods for an entity's transitions block.
    /// </summary>
    public static string Emit(EntityDecl entity, EmitContext? context = null,
        IReadOnlyDictionary<string, IReadOnlyList<string>>? calleeCapabilities = null,
        IReadOnlyDictionary<string, string>? declarationTypeParameterNames = null,
        UnionDecl? stateUnion = null) =>
        EmitCore(entity.Name, entity.TypeParams, entity.Fields, entity.Transitions, context,
            calleeCapabilities,
            declarationTypeParameterNames ?? GenericParameterEmission.For(entity, emitsParsers: true),
            stateUnion);

    /// <summary>
    /// Emits transition methods for a union's own block: each entry takes the
    /// union value and returns the next one.
    /// </summary>
    public static string Emit(UnionDecl union, EmitContext? context = null,
        IReadOnlyDictionary<string, IReadOnlyList<string>>? calleeCapabilities = null) =>
        EmitCore(union.Name, union.TypeParams, [], union.Transitions, context,
            calleeCapabilities,
            union.TypeParams.ToDictionary(p => p, p => p, StringComparer.Ordinal),
            union);

    /// <summary>
    /// The union a shape or entity block governs: the governed field's type,
    /// found by the variant-domain owner's visibility walk (this module, then
    /// its imports with their selective lists). Null when the block governs no
    /// field or the type is not a visible union. The generated
    /// <c>IsTerminal</c> and the docs' start and final states both read it, so
    /// a union imported from another module is the same union to each.
    /// </summary>
    internal static UnionDecl? GovernedUnion(
        IReadOnlyList<FieldDecl> fields,
        TransitionsBlock? transitions,
        ModuleDecl module,
        IReadOnlyDictionary<string, ModuleDecl> moduleLookup)
    {
        if (transitions?.TargetField is not { } field
            || fields.FirstOrDefault(f => f.Name == field)?.Type.Name is not { } typeName)
            return null;
        var simple = typeName.Contains('.') ? typeName.Substring(typeName.LastIndexOf('.') + 1) : typeName;
        return VariantDomains.TypeDeclaringModule(module, simple, moduleLookup)?.Declarations
            .FirstOrDefault(d => VariantDomains.DeclaredTypeName(d) == simple) as UnionDecl;
    }

    /// <summary>
    /// The author's error type inside a block's channel (#744): the one error
    /// union its arrows reject, never with a member added, or
    /// <c>NoRejection</c> for a block that rejects nothing.
    /// </summary>
    internal static string AuthorErrorOf(TransitionsBlock transitions)
    {
        var declaredErrorTypes = TransitionRejections.BlockErrorUnions(transitions);
        return declaredErrorTypes.Count == 0
            ? EmittedTypeNames.NoRejection
            : CommonEmitter.ResolveTypeName(declaredErrorTypes[0]);
    }

    /// <summary>
    /// The C# error type of a block's entries (#744):
    /// <c>TransitionRejection&lt;State, E&gt;</c>, with <c>NotAllowed</c> beside
    /// the author's members.
    /// </summary>
    internal static string ChannelTypeOf(TransitionsBlock transitions, string stateType) =>
        $"{EmittedTypeNames.TransitionRejection}<{stateType}, {AuthorErrorOf(transitions)}>";

    private static string EmitCore(
        string declName,
        IReadOnlyList<string> typeParams,
        IReadOnlyList<FieldDecl> fields,
        TransitionsBlock? transitions,
        EmitContext? context,
        IReadOnlyDictionary<string, IReadOnlyList<string>>? calleeCapabilities,
        IReadOnlyDictionary<string, string> declarationTypeParameterNames,
        UnionDecl? stateUnion)
    {
        if (transitions is null) return "";

        var sb = new StringBuilder();
        var trans = transitions;
        var statusField = trans.TargetField;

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
            var state = StateOf(selfType, fields, statusField);
            var errorType = ChannelTypeOf(trans, state.Type);
            ExpressionEmitter.SetCapabilityContext(calleeCapabilities, trans.Capabilities);
            try
            {
                EmitTransitionMethod(
                    sb, selfType, typeParamList, fields, state, errorType,
                    entry, trans.Capabilities, renames, context, stateUnion);
            }
            finally
            {
                ExpressionEmitter.SetCapabilityContext(null, null);
            }
        }

        EmitIsTerminal(sb, declName, typeParams, declarationTypeParameterNames, fields, trans, stateUnion);
        return sb.ToString();
    }

    /// <summary>The C# type of the state a block governs (#744): the union
    /// itself on a union block, the governed field's type on a shape or
    /// entity block.</summary>
    internal static string StateTypeOf(string selfType, IReadOnlyList<FieldDecl> fields, string? statusField) =>
        StateOf(selfType, fields, statusField).Type;

    /// <summary>The state an entry reads: the union value itself on a union
    /// block, the governed field on a shape or entity block.</summary>
    private readonly record struct StateAccess(string Type, string Read, string? Field);

    private static StateAccess StateOf(string selfType, IReadOnlyList<FieldDecl> fields, string? statusField)
    {
        if (statusField is null)
            return new StateAccess(selfType, "self", null);
        var type = fields.FirstOrDefault(f => f.Name == statusField)?.Type is { } statusType
            ? CommonEmitter.ResolveType(statusType)
            : statusField;
        return new StateAccess(type, $"self.{statusField}", statusField);
    }

    /// <summary>The pattern that reads one state: the variant's record, read
    /// through the union value as a match arm reads a case
    /// (<see cref="ExpressionEmitter.TypeUnionValuePattern"/>), so a union
    /// with type cases reads it from its <c>Value</c> (#1241, D8; review S1).</summary>
    private static string StatePattern(StateAccess state, string variant, UnionDecl? stateUnion)
    {
        var record = CommonEmitter.VariantBackingType($"{state.Type}.{variant}");
        return stateUnion is null ? record : ExpressionEmitter.TypeUnionValuePattern(stateUnion, record);
    }

    /// <summary>
    /// <c>IsTerminal(self)</c>: whether the state is final in the block's
    /// graph (<see cref="TransitionGraph.FinalStates"/>, #936).
    /// </summary>
    private static void EmitIsTerminal(
        StringBuilder sb,
        string declName,
        IReadOnlyList<string> typeParams,
        IReadOnlyDictionary<string, string> declarationTypeParameterNames,
        IReadOnlyList<FieldDecl> fields,
        TransitionsBlock transitions,
        UnionDecl? stateUnion)
    {
        var finals = stateUnion is null ? [] : TransitionGraph.Of(transitions, stateUnion).FinalStates;
        var typeParamList = GenericParameterEmission.TypeParameterList(typeParams, declarationTypeParameterNames);
        var selfType = declName + typeParamList;
        var state = StateOf(selfType, fields, transitions.TargetField);
        var body = finals.Count == 0
            ? "false"
            : $"{state.Read} is " + string.Join(" or ",
                finals.Select(f => StatePattern(state, f, stateUnion)));
        sb.AppendLine($"    public static bool IsTerminal{typeParamList}({selfType} self) => {body};");
        sb.AppendLine();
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
        StateAccess state,
        string errorType,
        TransitionEntry entry,
        IReadOnlyList<string> capabilities,
        IReadOnlyDictionary<string, string> renames,
        EmitContext? context,
        UnionDecl? stateUnion)
    {
        // A creation transition (`Start: init => X`, union blocks only) takes
        // no state: it enters its target from nothing.
        var creation = entry.IsCreation;

        // Build parameters: first the current value (closed over the declaring
        // type's parameters), then transition params, then capabilities
        var parameters = creation ? new List<string>() : new List<string> { $"{selfType} self" };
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
        var result = $"{EmittedTypeNames.Result}<{selfType}, {errorType}>";

        sb.AppendLine($"    public static {result} {entry.Name}{typeParamList}({paramStr})");
        sb.AppendLine("    {");
        // The offset comes from the value, never from the machine (#724). An
        // entry method is a generated ingress, so its instant-bearing
        // parameters normalize before any guard or `with` update reads them.
        sb.Append(CommonEmitter.EmitInstantParameterNormalization(entry.Params, "        "));
        // ADR-0011: capabilities are required host-supplied parameters; the
        // `with` updates and guards reference them directly, no default injected.
        sb.Append(CommonEmitter.EmitCapabilityInstantNormalization(capabilities, "        "));

        if (creation)
        {
            EmitCreationChain(sb, entry, fields, state, selfType, errorType);
            sb.AppendLine("    }");
            sb.AppendLine();
            return;
        }

        sb.AppendLine($"        return {state.Read} switch");
        sb.AppendLine("        {");

        // A C# switch expression reads its arms top down and takes the first
        // whose pattern and `when` hold: the first-match rule of a guarded
        // chain (#744). The analyzer refuses an arm an earlier unguarded arm
        // of the same source shadows, which C# would reject (CS8510).
        foreach (var arrow in entry.Arrows)
        {
            var success = Success(arrow, fields, state, selfType);
            var guard = arrow.Guard is { } written ? $" when ({ExpressionEmitter.Emit(written)})" : "";
            foreach (var sourceVariant in arrow.SourceVariants)
            {
                if (TransitionChains.ArmShadowed(entry, arrow, sourceVariant))
                    continue;
                sb.Append($"            {StatePattern(state, sourceVariant, stateUnion)}{guard} =>");
                if (arrow.Checks.Count > 0)
                {
                    sb.AppendLine();
                    sb.Append("                ");
                }
                else
                {
                    sb.Append(' ');
                }
                EmitOutcome(sb, arrow, success, selfType, errorType, "                ");
                sb.AppendLine(",");
            }
        }

        // A listed source whose guards all fail takes `otherwise rejects`;
        // `NotAllowed` is only for a source the transition does not list.
        if (entry.OtherwiseRejects is { } otherwise)
            foreach (var source in TransitionChains.OpenSources(entry))
                sb.AppendLine($"            {StatePattern(state, source, stateUnion)} => " +
                    $"{Rejected(otherwise, selfType, errorType)},");

        sb.AppendLine($"            _ => {EmittedTypeNames.Result}.Error<{selfType}, {errorType}>(new {errorType}.NotAllowed({state.Read}, \"{entry.Name}\")),");
        sb.AppendLine("        };");
        sb.AppendLine("    }");
        sb.AppendLine();
    }

    /// <summary>
    /// A creation transition's chain (#744): it takes no state, so its guards
    /// read as a ternary chain, first match wins. The chain closes on an
    /// unguarded arrow or on <c>otherwise rejects</c>; the analyzer refuses
    /// one that closes on neither (TRULIC2097) and an arrow after the close.
    /// </summary>
    private static void EmitCreationChain(
        StringBuilder sb, TransitionEntry entry, IReadOnlyList<FieldDecl> fields, StateAccess state,
        string selfType, string errorType)
    {
        sb.Append("        return ");
        foreach (var arrow in entry.Arrows)
        {
            var success = Success(arrow, fields, state, selfType);
            if (arrow.Guard is not { } guard)
            {
                EmitOutcome(sb, arrow, success, selfType, errorType, "        ");
                sb.AppendLine(";");
                return;
            }
            sb.AppendLine($"({ExpressionEmitter.Emit(guard)})");
            sb.Append("            ? (");
            EmitOutcome(sb, arrow, success, selfType, errorType, "              ");
            sb.AppendLine(")");
            sb.Append("            : ");
        }
        sb.AppendLine(entry.OtherwiseRejects is { } otherwise
            ? $"{Rejected(otherwise, selfType, errorType)};"
            : $"throw new global::System.InvalidOperationException(\"transition '{entry.Name}' has no arrow whose guard holds\");");
    }

    private static string Rejected(AstNode otherwise, string selfType, string errorType) =>
        $"{EmittedTypeNames.Result}.Error<{selfType}, {errorType}>(new {errorType}.Rejected({ExpressionEmitter.Emit(otherwise)}))";

    /// <summary>
    /// The value an arrow that passes its checks produces: the target state
    /// (the whole value on a union block, the governed field and the
    /// <c>with</c> updates on a shape block), or the current value for
    /// <c>unchanged</c>.
    /// </summary>
    private static string Success(
        TransitionArrow arrow, IReadOnlyList<FieldDecl> fields, StateAccess state, string selfType)
    {
        var updates = new List<string>();
        if (arrow.TargetVariant is { } targetVariant)
        {
            // Qualify the target variant with the union type so the generated
            // C# can resolve it (e.g. OrderStatus.Confirmed, not just Confirmed).
            var target = QualifyTargetVariant(targetVariant, state.Type);
            if (state.Field is null)
                return target;
            updates.Add($"{state.Field} = {target}");
        }
        else if (state.Field is null)
        {
            return "self";
        }

        foreach (var update in arrow.WithUpdates)
        {
            var fieldType = ExpressionEmitter.ResolveFieldPathType(fields, update.Path);
            var value = ExpressionEmitter.EmitCoerced(update.Value, fieldType);
            updates.Add(update.Path.Count == 1
                ? $"{update.Path[0]} = {value}"
                : ExpressionEmitter.BuildDeepWith("self", fields, update.Path, value));
        }
        return updates.Count == 0 ? "self" : $"self with {{ {string.Join(", ", updates)} }}";
    }

    /// <summary>
    /// One arrow's outcome: each <c>check … rejects</c> clause as a
    /// right-associated ternary, so the first failing check wins and the
    /// success value is built only once every check holds. Each
    /// <c>because</c> note stays next to the condition it explains.
    /// </summary>
    private static void EmitOutcome(
        StringBuilder sb, TransitionArrow arrow, string success, string selfType, string errorType, string indent)
    {
        foreach (var check in arrow.Checks)
        {
            var condition = ExpressionEmitter.Emit(check.Condition);
            var rejection = ExpressionEmitter.Emit(check.RejectsExpr);

            if (check.Because is not null)
                sb.AppendLine($"// {check.Because}").Append(indent);
            sb.AppendLine($"!({condition})");
            sb.AppendLine($"{indent}    ? {EmittedTypeNames.Result}.Error<{selfType}, {errorType}>(new {errorType}.Rejected({rejection}))");
            sb.AppendLine($"{indent}    :");
            sb.Append(indent);
        }
        sb.Append($"{EmittedTypeNames.Result}.Ok<{selfType}, {errorType}>({success})");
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
