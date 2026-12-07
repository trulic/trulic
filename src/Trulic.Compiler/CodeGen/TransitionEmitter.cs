using System.Text;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;

namespace Trulic.Compiler.CodeGen;

public static class TransitionEmitter
{
    public static string Emit(ShapeDecl shape, EmitContext? context = null,
        IReadOnlyDictionary<string, IReadOnlyList<string>>? calleeCapabilities = null,
        IReadOnlyDictionary<string, string>? declarationTypeParameterNames = null,
        UnionDecl? stateUnion = null)
    {
        var outer = _ownerChecked;
        var outerVerifies = _ownerVerifies;
        _ownerChecked = shape.Checks.Count > 0;
        _ownerVerifies = OwnerVerifies(shape);
        try
        {
            return EmitCore(shape.Name, shape.TypeParams, shape.Fields, shape.Transitions, context,
                calleeCapabilities,
                declarationTypeParameterNames ?? GenericParameterEmission.For(shape, emitsParsers: true),
                stateUnion);
        }
        finally
        {
            _ownerChecked = outer;
            _ownerVerifies = outerVerifies;
        }
    }

    public static string Emit(EntityDecl entity, EmitContext? context = null,
        IReadOnlyDictionary<string, IReadOnlyList<string>>? calleeCapabilities = null,
        IReadOnlyDictionary<string, string>? declarationTypeParameterNames = null,
        UnionDecl? stateUnion = null)
    {
        var outer = _ownerChecked;
        var outerVerifies = _ownerVerifies;
        _ownerChecked = entity.Checks.Count > 0;
        _ownerVerifies = OwnerVerifies(entity);
        try
        {
            return EmitCore(entity.Name, entity.TypeParams, entity.Fields, entity.Transitions, context,
                calleeCapabilities,
                declarationTypeParameterNames ?? GenericParameterEmission.For(entity, emitsParsers: true),
                stateUnion);
        }
        finally
        {
            _ownerChecked = outer;
            _ownerVerifies = outerVerifies;
        }
    }

    [ThreadStatic] private static bool _ownerVerifies;

    private static bool OwnerVerifies(AstNode owner) =>
        ExpressionEmitter.EmittingModuleName is { } module && ExpressionEmitter.DeclarationVerifies(module, owner);

    [ThreadStatic] private static bool _ownerChecked;

    public static string Emit(UnionDecl union, EmitContext? context = null,
        IReadOnlyDictionary<string, IReadOnlyList<string>>? calleeCapabilities = null)
    {
        var outerVerifies = _ownerVerifies;
        _ownerVerifies = OwnerVerifies(union);
        try
        {
            return EmitCore(union.Name, union.TypeParams, [], union.Transitions, context,
                calleeCapabilities,
                union.TypeParams.ToDictionary(p => p, p => p, StringComparer.Ordinal),
                union);
        }
        finally
        {
            _ownerVerifies = outerVerifies;
        }
    }

    private sealed record EntryChecks(int TypeParameterCount, bool State, bool Commands)
    {
        public string StateCheck(string selfType, string value, string indent) =>
            !State ? ""
            : TypeParameterCount > 0 ? ExpressionEmitter.RuntimeEntryWalk(value, indent)
            : $"{indent}{ExpressionEmitter.QualifiedInEmittingModule(selfType)}.__Verify({value});\n";
    }

    [ThreadStatic] private static EntryChecks? _entryChecks;

    private static EntryChecks? EntryChecksOf(IReadOnlyList<string> typeParams, TransitionsBlock transitions)
    {
        var commands = transitions.Entries.Any(entry => CheckedParams(entry.Params).Count > 0);
        var facts = transitions.Handles.Any(group =>
            ExpressionEmitter.TypeAnalysis?.BindType(group.Union) is { } union && ExpressionEmitter.CarriesChecks(union));
        return _ownerVerifies || commands || facts
            ? new EntryChecks(typeParams.Count, _ownerVerifies, commands)
            : null;
    }

    private static List<(ParamDecl Param, BoundType Type, bool AtRunTime)> CheckedParams(IReadOnlyList<ParamDecl> parameters)
    {
        var found = new List<(ParamDecl, BoundType, bool)>();
        if (ExpressionEmitter.TypeAnalysis is not { } analysis)
            return found;
        foreach (var parameter in parameters)
        {
            if (analysis.BindType(parameter.Type) is not { } type)
                continue;
            if (ExpressionEmitter.CarriesRuntimeChecks(type))
                found.Add((parameter, type, true));
            else if (ExpressionEmitter.CarriesChecks(type))
                found.Add((parameter, type, false));
        }
        return found;
    }

    private static string ParamChecks(IReadOnlyList<ParamDecl> parameters, string indent) =>
        string.Concat(CheckedParams(parameters).Select(entry =>
            entry.AtRunTime
                ? ExpressionEmitter.RuntimeEntryWalk(CommonEmitter.EscapeCSharpIdentifier(entry.Param.Name), indent)
                : ExpressionEmitter.EntryWalk(entry.Type, CommonEmitter.EscapeCSharpIdentifier(entry.Param.Name), indent)));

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

    internal static string AuthorErrorOf(TransitionsBlock transitions)
    {
        var analysis = EmittingAnalysis();
        return TransitionRejections.BlockError(transitions, analysis) is { } error
            ? ErrorTypeName(error, analysis)
            : EmittedTypeNames.NoRejection;
    }

    internal static string? FactErrorOf(HandlesGroup group)
    {
        var analysis = EmittingAnalysis();
        return TransitionRejections.FactError(group, analysis) is { } error ? ErrorTypeName(error, analysis) : null;
    }

    internal static string ErrorTypeName(VariantDomain error, ModuleAnalysis analysis)
    {
        var seen = RejectionForms.DeclaredErrorDomainFor(error.Name, analysis.RejectionDomains);
        return error.DeclaringModule is { } module && (seen is null || !seen.SameAs(error))
            ? CommonEmitter.ResolveDeclaredTypeName(module, error.Name)
            : CommonEmitter.ResolveTypeName(error.Name);
    }

    private static ModuleAnalysis EmittingAnalysis() =>
        CommonEmitter.TypeAnalysis
        ?? throw new InvalidOperationException("A transitions block's channel is emitted inside an emission, whose analysis types the block.");

    private static string RejectionValue(AstNode payload)
    {
        var emitted = ExpressionEmitter.Emit(payload);
        var analysis = EmittingAnalysis();
        if (!TransitionRejections.ReadsAValue(payload, analysis.Typed)
            || analysis.Typed.TypeOf(payload) is not { } type
            || analysis.ResolveBaseType(type) is not { AliasHops: > 0 } resolved)
            return emitted;
        for (var hop = 0; hop < resolved.AliasHops; hop++)
            emitted = $"({emitted}).Value";
        return emitted;
    }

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
        var outerChecks = _entryChecks;
        var outerLends = _unionLends;
        _entryChecks = EntryChecksOf(typeParams, trans);
        _unionLends = trans.Decorating
            && TransitionRejections.LentError(trans, EmittingAnalysis()) is { } lent
            && TransitionRejections.BlockError(trans, EmittingAnalysis()) is { } own
            && own.SameAs(lent);
        try
        {
            EmitBlock(sb, declName, typeParams, fields, trans, context, calleeCapabilities,
                declarationTypeParameterNames, stateUnion, statusField);
        }
        finally
        {
            _entryChecks = outerChecks;
            _unionLends = outerLends;
        }
        return sb.ToString();
    }

    [ThreadStatic] private static bool _unionLends;

    [ThreadStatic] private static string? _coverageOwner;
    [ThreadStatic] private static bool _outerTracking;
    [ThreadStatic] private static TransitionArrow? _projectedArrow;
    [ThreadStatic] private static SourceLocation? _otherwiseLocation;
    [ThreadStatic] private static Dictionary<AstNode, int>? _outcomeIds;
    [ThreadStatic] private static Dictionary<AstNode, string>? _conditions;

    private static string Guard(AstNode condition) => Condition(condition, check: false);
    private static string Check(AstNode condition) => Condition(condition, check: true);
    private static string Condition(AstNode condition, bool check)
    {
        if (_conditions!.TryGetValue(condition, out var emitted)) return emitted;
        var inner = check ? ExpressionEmitter.EmitCheckCondition(condition) : ExpressionEmitter.EmitTransitionGuard(condition);
        emitted = ExpressionEmitter.IsProductionEmit
            ? inner
            : $"((__line = {condition.Location.Line}) >= 0 && ({inner}))";
        _conditions.Add(condition, emitted);
        return emitted;
    }

    private static int OutcomeId(AstNode node, BranchSiteKind kind)
    {
        if (_outcomeIds!.TryGetValue(node, out var id)) return id;
        var source = kind == BranchSiteKind.Arrow && node is TransitionArrow { Inherited: true } && _projectedArrow is { } projection
            ? projection : kind == BranchSiteKind.Otherwise && _otherwiseLocation is { } otherwise
                ? node with { Location = otherwise } : node;
        id = ExpressionEmitter.RecordTransitionOutcome(source, kind);
        _outcomeIds.Add(node, id);
        return id;
    }

    private static void OpenFrame(StringBuilder sb, string result, IEnumerable<string> arguments, string? resultArguments = null)
    {
        if (ExpressionEmitter.IsProductionEmit) return;
        var vc = EmittedTypeNames.VerificationContext;
        sb.AppendLine($"        long __call = {vc}.IsActive ? {vc}.EnterCall(\"{CommonEmitter.EscapeStringLiteral(_coverageOwner!)}\", 0, new object?[] {{ {string.Join(", ", arguments)} }}) : -1;");
        sb.AppendLine("        long __line = 0;");
        sb.AppendLine("        try");
        sb.AppendLine("        {");
        sb.AppendLine($"            {result} __result = __Run();");
        sb.AppendLine($"            return {vc}.Exited<{resultArguments ?? result}>(__call, 0, __line, __result);");
        sb.AppendLine($"            {result} __Run()");
        sb.AppendLine("            {");
    }

    private static void CloseFrame(StringBuilder sb)
    {
        if (ExpressionEmitter.IsProductionEmit) return;
        var vc = EmittedTypeNames.VerificationContext;
        sb.AppendLine("            }");
        sb.AppendLine("        }");
        sb.AppendLine($"        catch (global::System.Exception __thrown) when ({vc}.Threw(__call, 0, __line, __thrown))");
        sb.AppendLine("        { throw; }");
    }

    private static void BeginOwner(string target, TransitionsBlock? block = null, TransitionEntry? entry = null)
    {
        _coverageOwner = target;
        _projectedArrow = block is not null && entry is not null && entry.Arrows.Any(arrow => arrow.Inherited)
            ? TransitionOwners.ProjectedArrow(block, entry, entry.Arrows[0]) : null;
        _otherwiseLocation = entry?.OtherwiseLocation;
        _outcomeIds = new Dictionary<AstNode, int>();
        _conditions = new Dictionary<AstNode, string>();
        _outerTracking = ExpressionEmitter.BranchTrackingEnabled;
        if (!ExpressionEmitter.IsProductionEmit)
        {
            if (!ExpressionEmitter.BranchIdSessionActive) ExpressionEmitter.ResetBranchCounter();
            ExpressionEmitter.SetBranchTrackingEnabled(true);
            BranchTableCollector.BeginFunction();
        }
    }

    private static void EndOwner(string target)
    {
        if (!ExpressionEmitter.IsProductionEmit)
            BranchTableCollector.EndFunction(target);
        ExpressionEmitter.SetBranchTrackingEnabled(_outerTracking);
        _coverageOwner = null;
        _projectedArrow = null;
        _otherwiseLocation = null;
        _outcomeIds = null;
        _conditions = null;
    }

    private static void EmitBlock(
        StringBuilder sb,
        string declName,
        IReadOnlyList<string> typeParams,
        IReadOnlyList<FieldDecl> fields,
        TransitionsBlock trans,
        EmitContext? context,
        IReadOnlyDictionary<string, IReadOnlyList<string>>? calleeCapabilities,
        IReadOnlyDictionary<string, string> declarationTypeParameterNames,
        UnionDecl? stateUnion,
        string? statusField)
    {

        foreach (var entry in trans.Entries)
        {
            var renames = RenamedTypeParams(
                typeParams, entry, trans.Capabilities, declarationTypeParameterNames);
            var typeParamList = TypeParameterList(typeParams, renames);
            var selfType = declName + typeParamList;
            var state = StateOf(selfType, fields, statusField);
            var errorType = ChannelTypeOf(trans, state.Type);
            ExpressionEmitter.SetCapabilityContext(calleeCapabilities, trans.Capabilities);
            var target = TransitionOwners.CommandTarget((ExpressionEmitter.EmittingModuleName ?? "") + "." + declName, trans, entry);
            BeginOwner(target, trans, entry);
            try
            {
                EmitTransitionMethod(
                    sb, selfType, typeParamList, fields, state, errorType,
                    entry, trans.Capabilities, renames, context, trans.Decorated, stateUnion);
            }
            finally
            {
                EndOwner(target);
                ExpressionEmitter.SetCapabilityContext(null, null);
            }
        }

        var plan = PlanOf(typeParams, trans);
        if (plan.IsTerminal)
            EmitIsTerminal(sb, declName, typeParams, declarationTypeParameterNames, fields, trans, stateUnion);

        string? seed = null;
        if (plan.InitialRecord && trans.InitRecord is { } record)
        {
            seed = "Initial";
            EmitInitial(sb, declName, fields, record);
        }
        else if (plan.SeedState && trans.InitState is { } initState)
        {
            seed = $"{OwnerSpelling(declName)}.{initState}";
        }

        if (plan.Commands)
        {
            var state = StateOf(declName, fields, statusField);
            var channel = ChannelTypeOf(trans, state.Type);
            var commandType = declName + "." + CommandUnion;
            var commands = trans.Entries.ToList();
            EmitApply(sb, declName, channel, commandType, commands, trans.Capabilities, state);
            if (seed is not null)
                EmitReplay(sb, declName, channel, commandType, seed, trans.Capabilities);
            else if (plan.CommandReplay)
                EmitReplayFromCreation(sb, declName, channel, commandType, commands, trans.Capabilities);
        }

        if (plan.Facts)
            foreach (var group in trans.Handles)
            {
                var target = TransitionOwners.FactTarget((ExpressionEmitter.EmittingModuleName ?? "") + "." + declName, group);
                BeginOwner(target);
                try { EmitFacts(sb, declName, fields, StateOf(declName, fields, statusField), group, seed, stateUnion); }
                finally { EndOwner(target); }
            }
    }

    internal sealed record BlockPlan(
        bool IsTerminal, bool InitialRecord, bool SeedState, bool Commands, bool CommandReplay, bool Facts);

    internal static BlockPlan PlanOf(IReadOnlyList<string> typeParams, TransitionsBlock block)
    {
        var initialRecord = TransitionOwnership.GeneratesInitial(block, typeParams) && block.InitRecord is not null;
        var seedState = !initialRecord && block.TargetField is null && block.InitState is not null;
        var commands = TransitionOwnership.GeneratesCommands(block, typeParams);
        return new BlockPlan(
            IsTerminal: !block.WholeRecord,
            InitialRecord: initialRecord,
            SeedState: seedState,
            Commands: commands,
            CommandReplay: commands
                && (initialRecord || seedState || (block.TargetField is null && block.Entries.Any(e => e.IsCreation))),
            Facts: typeParams.Count == 0 && block.Handles.Count > 0);
    }

    internal static IReadOnlyDictionary<string, string> EmittedBlockMembers(
        string declName, IReadOnlyList<string> typeParams, TransitionsBlock block)
    {
        var plan = PlanOf(typeParams, block);
        var members = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            // A method named as its class is CS0542 (#1241).
            [declName + "Transitions"] = $"the generated class `{declName}Transitions` its entries sit in",
        };
        if (plan.IsTerminal)
            members["IsTerminal"] = "`IsTerminal(state)`";
        if (plan.InitialRecord)
            members["Initial"] = "`Initial`, the record its `init` seeds";
        if (plan.Facts)
        {
            members["Apply"] = "`Apply(state, fact)`";
            members["Replay"] = "`Replay(state, facts)`";
        }
        if (plan.Commands)
        {
            members["Apply"] = "`Apply(state, command)`";
            members[CommandUnion] = "the nested `Command` union";
        }
        if (plan.CommandReplay)
            members["Replay"] = "`Replay(commands)`";
        foreach (var entry in block.Entries)
        {
            var question = CanName(entry.Name);
            if (!members.ContainsKey(question))
                members[question] = $"`{question}`, the question of `{entry.Name}`";
        }
        return members;
    }

    internal const string StateParameterName = "self";

    internal enum EntryArgumentKind { State, Parameter, Capability }

    internal static IEnumerable<(EntryArgumentKind Kind, int Index)> EntryArguments(
        TransitionEntry entry, IReadOnlyList<string> capabilities)
    {
        if (!entry.IsCreation)
            yield return (EntryArgumentKind.State, 0);
        for (var i = 0; i < entry.Params.Count; i++)
            yield return (EntryArgumentKind.Parameter, i);
        for (var i = 0; i < capabilities.Count; i++)
            yield return (EntryArgumentKind.Capability, i);
    }

    private static string EntryArgumentReference(
        TransitionEntry entry, IReadOnlyList<string> capabilities, (EntryArgumentKind Kind, int Index) argument) =>
        argument.Kind switch
        {
            EntryArgumentKind.State => StateParameterName,
            EntryArgumentKind.Parameter => CommonEmitter.EscapeCSharpIdentifier(entry.Params[argument.Index].Name),
            _ => CommonEmitter.CapabilityReference(capabilities[argument.Index]),
        };

    internal static bool EmitsParameterlessMethod(
        TransitionEntry entry, IReadOnlyList<string> typeParams, TransitionsBlock block) =>
        typeParams.Count == 0 && !EntryArguments(entry, block.Capabilities).Any();

    private static void EmitInitial(
        StringBuilder sb, string selfType, IReadOnlyList<FieldDecl> fields, IReadOnlyList<FieldAssignment> record)
    {
        var args = fields.Select(field =>
            record.FirstOrDefault(a => a.Path.Count == 1 && a.Path[0] == field.Name) is { } assignment
                ? $"{CommonEmitter.EscapeCSharpIdentifier(field.Name)}: {ExpressionEmitter.EmitCoerced(assignment.Value, field.Type)}"
                : null)
            .Where(arg => arg is not null);
        sb.AppendLine("    /// <summary>The record the block's <c>init</c> seeds.</summary>");
        sb.AppendLine($"    public static {selfType} Initial => new {selfType}({string.Join(", ", args)});");
        sb.AppendLine();
    }

    private static void EmitFacts(
        StringBuilder sb, string selfType, IReadOnlyList<FieldDecl> fields, StateAccess state,
        HandlesGroup group, string? seed, UnionDecl? stateUnion)
    {
        var eventType = ExpressionEmitter.ResolveBaseType(group.Union);
        var errorType = FactErrorOf(group);
        var stepType = errorType is null ? selfType : $"{EmittedTypeNames.Result}<{selfType}, {errorType}>";
        sb.AppendLine($"    /// <summary>Takes the fact <paramref name=\"event\"/> into <paramref name=\"self\"/>.</summary>");
        var checks = _entryChecks;
        var eventBound = ExpressionEmitter.TypeAnalysis?.BindType(group.Union);
        string EventCheck(string value, string indent) =>
            eventBound is null ? "" : ExpressionEmitter.EntryWalk(eventBound, value, indent);
        if (checks is not null)
        {
            sb.AppendLine($"    public static {stepType} Apply({selfType} self, {eventType} @event)");
            sb.AppendLine("    {");
            sb.Append(checks.StateCheck(selfType, "self", "        "));
            sb.Append(EventCheck("@event", "        "));
            sb.AppendLine("        return Apply__Body(self, @event);");
            sb.AppendLine("    }");
            sb.AppendLine();
        }
        sb.AppendLine($"    {(checks is null ? "public static" : "internal static")} {stepType} {(checks is null ? "Apply" : "Apply__Body")}({selfType} self, {eventType} @event)");
        sb.AppendLine("    {");
        EmitSubjectMark(sb, replay: false);
        OpenFrame(sb, stepType, ["self", "@event"], errorType is null ? null : $"{selfType}, {errorType}");
        sb.AppendLine("        switch (@event)");
        sb.AppendLine("        {");
        foreach (var variant in TransitionFacts.VariantsNamed(group))
        {
            var arrows = TransitionFacts.ArrowsOf(group, variant);
            var backing = ExpressionEmitter.TypeCaseValueType(group.Union, variant)
                ?? CommonEmitter.VariantBackingType($"{eventType}.{variant}");
            var eventUnion = ExpressionEmitter.UnionDeclarationOf(group.Union);
            string FactPattern(string designation) =>
                eventUnion is null
                    ? $"{backing} {designation}"
                    : ExpressionEmitter.TypeUnionValuePattern(eventUnion, $"{backing} {designation}");
            var patternNames = new HashSet<string>(
                arrows.SelectMany(pair => TransitionPatterns.Binders(BindingHead(pair.Fact))
                        .Concat((pair.Arrow.SourcePatterns ?? []).SelectMany(TransitionPatterns.Binders)))
                    .Select(binder => binder.Name),
                StringComparer.Ordinal);
            var hoisted = arrows.Select(a => a.Fact.Binding).OfType<string>()
                .Where(name => !patternNames.Contains(name))
                .Distinct(StringComparer.Ordinal).ToList();
            sb.AppendLine($"            case {FactPattern(hoisted.Count == 0 ? "_" : "__fact")}:");
            sb.AppendLine("            {");
            // Typed, as every local the emitter writes is: the host infers no type.
            foreach (var binding in hoisted)
                sb.AppendLine($"                {backing} {CommonEmitter.EscapeCSharpIdentifier(binding)} = __fact;");
            string? HeadOf(TransitionEntry fact) =>
                BindingHead(fact) is { } binds ? ExpressionEmitter.EmitTransitionPattern(binds)
                : fact.Binding is { } whole && patternNames.Contains(whole) ? FactPattern(CommonEmitter.EscapeCSharpIdentifier(whole))
                : null;
            var tupled = arrows.Any(pair => HeadOf(pair.Fact) is not null);
            sb.AppendLine(tupled
                ? $"                return ({state.Read}, @event) switch"
                : $"                return {state.Read} switch");
            sb.AppendLine("                {");
            var closed = new HashSet<string>(StringComparer.Ordinal);
            var closedAll = false;
            var exhaustive = false;
            foreach (var (fact, arrow) in arrows)
            {
                if (closedAll)
                    break;
                var guard = arrow.Guard is { } written ? $" when ({Guard(written)})" : "";
                var patterns = arrow.FromAny
                    ? ["_"]
                    : arrow.SourceVariants.Where(source => !closed.Contains(source))
                        .Select(source => SourcePattern(state, arrow, source, stateUnion)).ToList();
                var head = HeadOf(fact) ?? "_";
                foreach (var pattern in patterns)
                {
                    var arm = tupled ? $"({pattern}, {head})" : pattern;
                    sb.Append($"                    {arm}{guard} => ");
                    EmitFactOutcome(sb, arrow, Success(arrow, fields, state, selfType, entry: fact, stateUnion: stateUnion), selfType, errorType, "                        ");
                    sb.AppendLine(",");
                }
                if (arrow.Guard is null)
                {
                    if (arrow.FromAny)
                    {
                        closedAll = true;
                        exhaustive = head == "_";
                    }
                    else closed.UnionWith(arrow.SourceVariants);
                }
            }
            if (!exhaustive)
                sb.AppendLine($"                    _ => throw new global::System.InvalidOperationException(\"the fact '{variant}' has no arrow from this state\"),");
            sb.AppendLine("                };");
            sb.AppendLine("            }");
        }
        sb.AppendLine("            default:");
        sb.AppendLine($"                throw new {EmittedFrameworkTypeNames.ArgumentException}(\"not a fact of this block\", nameof(@event));");
        sb.AppendLine("        }");
        CloseFrame(sb);
        sb.AppendLine("    }");
        sb.AppendLine();

        string stops = errorType is null ? "" : "; the first rejection is the result";
        sb.AppendLine($"    /// <summary>Takes <paramref name=\"events\"/> in order into <paramref name=\"state\"/>{stops}.</summary>");
        sb.AppendLine($"    public static {stepType} Replay({selfType} state, {EmittedFrameworkTypeNames.IEnumerable}<{eventType}> events)");
        sb.AppendLine("    {");
        EmitSubjectMark(sb, replay: true);
        sb.AppendLine($"        if (events is null) throw new {EmittedFrameworkTypeNames.ArgumentNullException}(nameof(events));");
        if (checks is not null)
            sb.Append(checks.StateCheck(selfType, "state", "        "));
        sb.AppendLine($"        {selfType} __state = state;");
        sb.AppendLine($"        foreach ({eventType} __event in events)");
        sb.AppendLine("        {");
        var step = checks is null ? "Apply" : "Apply__Body";
        if (checks is not null)
            sb.Append(EventCheck("__event", "            "));
        if (errorType is null)
        {
            sb.AppendLine($"            __state = {step}(__state, __event);");
            sb.AppendLine("        }");
            sb.AppendLine("        return __state;");
        }
        else
        {
            sb.AppendLine($"            {stepType} __step = {step}(__state, __event);");
            sb.AppendLine("            if (!__step.IsOk) return __step;");
            sb.AppendLine("            __state = __step.Value;");
            sb.AppendLine("        }");
            sb.AppendLine($"        return {EmittedTypeNames.Result}.Ok<{selfType}, {errorType}>(__state);");
        }
        sb.AppendLine("    }");
        sb.AppendLine();
        if (seed is null)
            return;
        sb.AppendLine($"    /// <summary>Takes <paramref name=\"events\"/> in order from the block's <c>init</c>{stops}.</summary>");
        sb.AppendLine($"    public static {stepType} Replay({EmittedFrameworkTypeNames.IEnumerable}<{eventType}> events) => Replay({seed}, events);");
        sb.AppendLine();
    }

    private static void EmitFactOutcome(
        StringBuilder sb, TransitionArrow arrow, string success, string selfType, string? errorType, string indent)
    {
        if (ExpressionEmitter.IsProductionEmit)
        {
            EmitFactArrowValue(sb, arrow, success, selfType, errorType, indent);
            return;
        }
        var arrowId = OutcomeId(arrow, BranchSiteKind.Arrow);
        var at = arrow.Inherited && _projectedArrow is { } projection ? projection.Location : arrow.Location;
        sb.Append($"(((__line = {at.Line}) >= 0 && {EmittedTypeNames.VerificationContext}.RecordBranchTaken({arrowId}, 0)) ? ");
        var value = new StringBuilder();
        EmitFactArrowValue(value, arrow, success, selfType, errorType, indent);
        sb.Append(value).Append(" : throw new global::System.InvalidOperationException())");
    }

    private static void EmitFactArrowValue(StringBuilder sb, TransitionArrow arrow, string success, string selfType, string? errorType, string indent)
    {
        if (errorType is null)
        {
            sb.Append(success);
            return;
        }
        foreach (var check in arrow.Checks)
        {
            sb.AppendLine($"!({Check(check.Condition)})");
            sb.AppendLine($"{indent}    ? {EmittedTypeNames.Result}.Error<{selfType}, {errorType}>({RejectionValue(check.RejectsExpr)})");
            sb.AppendLine($"{indent}    :");
            sb.Append(indent);
        }
        sb.Append($"{EmittedTypeNames.Result}.Ok<{selfType}, {errorType}>({success})");
    }

    public static (string Members, string Classes) EmitCommands(
        IReadOnlyList<string> typeParams, TransitionsBlock? transitions, EmitContext? context,
        string owner, ParserEmitter.Registry? registry)
    {
        if (transitions is null || !TransitionOwnership.GeneratesCommands(transitions, typeParams))
            return ("", "");
        var (attributes, classes) = WireFormWriter.RecordConverters(
            [owner, CommandUnion], $"{owner}.{CommandUnion}", typeParams,
            transitions.Entries.Select(entry => (
                entry.Name,
                (IReadOnlyList<FieldDecl>)entry.Params
                    .Select(p => new FieldDecl(CommandField(entry, p), p.Type, p.Tags, null, null, p.Location))
                    .ToList())),
            registry);
        var sb = new StringBuilder();
        EmitCommandUnion(sb, transitions.Entries, context, (entry, field) => attributes(entry.Name, field));
        return (sb.ToString().TrimEnd() + "\n", classes);
    }

    private static void EmitCan(
        StringBuilder sb, TransitionEntry entry, string typeParamList, string paramStr,
        IReadOnlyList<string> capabilities)
    {
        var args = EntryArguments(entry, capabilities).Select(argument => EntryArgumentReference(entry, capabilities, argument));
        sb.AppendLine($"    public static bool {CanName(entry.Name)}{typeParamList}({paramStr}) => {entry.Name}{typeParamList}({string.Join(", ", args)}).IsOk;");
        sb.AppendLine();
    }

    private static string CanName(string entry) => TransitionOwnership.CanName(entry);

    private static string BodyName(string entry) => entry + "__Body";

    private static readonly string[] BlockMemberNames =
        ["Initial", "Apply", "Apply__Body", "Replay", "IsTerminal", "__VerifyCommand", CommandUnion];

    internal static IEnumerable<string> EmittedMemberNames(ModuleDecl module)
    {
        foreach (var declaration in module.Declarations)
        {
            var block = declaration switch
            {
                UnionDecl union => union.Transitions,
                ShapeDecl shape => shape.Transitions,
                EntityDecl entity => entity.Transitions,
                _ => null,
            };
            if (block is null)
                continue;
            foreach (var member in BlockMemberNames)
                yield return member;
            foreach (var entry in block.Entries)
            {
                yield return entry.Name;
                yield return CanName(entry.Name);
                yield return BodyName(entry.Name);
            }
        }
    }

    private const string CommandUnion = TransitionOwnership.CommandUnion;

    internal static readonly IReadOnlyCollection<string> ReservedCommandNames = [TransitionOwnership.CommandUnion];

    internal static string CommandField(TransitionEntry entry, ParamDecl parameter)
    {
        var pascal = CommonEmitter.ToPascalCase(parameter.Name);
        return string.Equals(pascal, entry.Name, StringComparison.Ordinal)
            ? CommonEmitter.EscapeCSharpIdentifier(parameter.Name)
            : pascal;
    }

    private static void EmitCommandUnion(
        StringBuilder sb, IReadOnlyList<TransitionEntry> commands, EmitContext? context,
        Func<TransitionEntry, string, string> attributes)
    {
        if (commands.Count == 0) return;
        sb.AppendLine("    /// <summary>A command of this type's transitions block: one record per transition, with its parameters.</summary>");
        sb.AppendLine($"    public abstract record {CommandUnion}");
        sb.AppendLine("    {");
        sb.AppendLine($"        private {CommandUnion}() {{ }}");
        foreach (var entry in commands)
        {
            var hiding = entry.Params
                .Where(p => commands.Any(other => !ReferenceEquals(other, entry) && other.Name == CommandField(entry, p)))
                .ToList();
            var fields = string.Join(", ", entry.Params.Select(p =>
                $"{(hiding.Contains(p) ? "" : attributes(entry, CommandField(entry, p)))}{CommonEmitter.ResolveType(p.Type, context)} {CommandField(entry, p)}"));
            sb.AppendLine();
            sb.AppendLine($"        /// <summary>The <c>{entry.Name}</c> transition.</summary>");
            if (hiding.Count == 0)
            {
                sb.AppendLine($"        public sealed record {entry.Name}({fields}) : {CommandUnion};");
                continue;
            }
            sb.AppendLine($"        public sealed record {entry.Name}({fields}) : {CommandUnion}");
            sb.AppendLine("        {");
            foreach (var parameter in hiding)
            {
                var field = CommandField(entry, parameter);
                sb.AppendLine($"            {attributes(entry, field)}public new {CommonEmitter.ResolveType(parameter.Type, context)} {field} {{ get; init; }} = {field};");
            }
            sb.AppendLine("        }");
        }
        sb.AppendLine("    }");
        sb.AppendLine();
    }

    private static void EmitApply(
        StringBuilder sb, string selfType, string channel, string commandType, List<TransitionEntry> commands,
        IReadOnlyList<string> capabilities, StateAccess state)
    {
        if (commands.Count == 0) return;
        var parameters = new List<string> { $"{selfType} self", $"{commandType} command" };
        parameters.AddRange(capabilities.Select(CommonEmitter.CapabilityParameter));
        var capabilityArgs = capabilities.Select(CommonEmitter.CapabilityReference).ToList();
        sb.AppendLine("    /// <summary>Runs the transition <paramref name=\"command\"/> names on <paramref name=\"self\"/>.</summary>");
        var checks = _entryChecks;
        if (checks is not null)
        {
            var applyArgs = new List<string> { "self", "command" };
            applyArgs.AddRange(capabilityArgs);
            sb.AppendLine($"    public static {EmittedTypeNames.Result}<{selfType}, {channel}> Apply({string.Join(", ", parameters)})");
            sb.AppendLine("    {");
            sb.Append(checks.StateCheck(selfType, "self", "        "));
            if (checks.Commands)
                sb.AppendLine("        __VerifyCommand(command);");
            sb.AppendLine($"        return Apply__Body({string.Join(", ", applyArgs)});");
            sb.AppendLine("    }");
            sb.AppendLine();
            if (checks.Commands)
                EmitVerifyCommand(sb, commandType, commands);
        }
        var applyName = checks is null ? "public static" : "internal static";
        var applyMethod = checks is null ? "Apply" : "Apply__Body";
        sb.AppendLine($"    {applyName} {EmittedTypeNames.Result}<{selfType}, {channel}> {applyMethod}({string.Join(", ", parameters)}) => command switch");
        sb.AppendLine("    {");
        foreach (var entry in commands)
        {
            if (entry.IsCreation)
            {
                sb.AppendLine($"        {commandType}.{entry.Name} _ => {EmittedTypeNames.Result}.Error<{selfType}, {channel}>(new {channel}.NotAllowed({state.Read}, \"{entry.Name}\")),");
                continue;
            }
            var args = new List<string> { "self" };
            args.AddRange(entry.Params.Select(p => $"__command.{CommandField(entry, p)}"));
            args.AddRange(capabilityArgs);
            var binder = entry.Params.Count == 0 ? " _" : " __command";
            var target = checks is null ? entry.Name : BodyName(entry.Name);
            sb.AppendLine($"        {commandType}.{entry.Name}{binder} => {target}({string.Join(", ", args)}),");
        }
        sb.AppendLine($"        _ => throw new {EmittedFrameworkTypeNames.ArgumentException}(\"not a command of this block\", nameof(command)),");
        sb.AppendLine("    };");
        sb.AppendLine();
    }

    private static void EmitVerifyCommand(StringBuilder sb, string commandType, List<TransitionEntry> commands)
    {
        sb.AppendLine($"    private static void __VerifyCommand({commandType} command)");
        sb.AppendLine("    {");
        for (var index = 0; index < commands.Count; index++)
        {
            var entry = commands[index];
            var command = $"__command{index}";
            var walks = string.Concat(ExpressionEmitter.EntryCheckedParams(entry.Params).Select(checkedParam =>
                ExpressionEmitter.EntryWalk(checkedParam.Type, $"{command}.{CommandField(entry, checkedParam.Param)}", "            ")));
            if (walks.Length == 0)
                continue;
            sb.AppendLine($"        if (command is {commandType}.{entry.Name} {command})");
            sb.AppendLine("        {");
            sb.Append(walks);
            sb.AppendLine("        }");
        }
        sb.AppendLine("    }");
        sb.AppendLine();
    }

    private static void EmitReplay(
        StringBuilder sb, string selfType, string channel, string commandType, string seed, IReadOnlyList<string> capabilities)
    {
        var parameters = new List<string> { $"{EmittedFrameworkTypeNames.IEnumerable}<{commandType}> commands" };
        parameters.AddRange(capabilities.Select(CommonEmitter.CapabilityParameter));
        var applyArgs = new List<string> { "__state", "__command" };
        applyArgs.AddRange(capabilities.Select(CommonEmitter.CapabilityReference));
        var result = $"{EmittedTypeNames.Result}<{selfType}, {channel}>";
        sb.AppendLine("    /// <summary>Applies <paramref name=\"commands\"/> in order from the block's <c>init</c>; the first rejection is the result.</summary>");
        sb.AppendLine($"    public static {result} Replay({string.Join(", ", parameters)})");
        sb.AppendLine("    {");
        EmitSubjectMark(sb, replay: true);
        sb.AppendLine($"        {selfType} __state = {seed};");
        sb.AppendLine($"        foreach ({commandType} __command in commands)");
        sb.AppendLine("        {");
        if (_entryChecks is { Commands: true })
            sb.AppendLine("            __VerifyCommand(__command);");
        var apply = _entryChecks is null ? "Apply" : "Apply__Body";
        sb.AppendLine($"            {result} __next = {apply}({string.Join(", ", applyArgs)});");
        sb.AppendLine("            if (!__next.IsOk) return __next;");
        sb.AppendLine("            __state = __next.Value;");
        sb.AppendLine("        }");
        sb.AppendLine($"        return {EmittedTypeNames.Result}.Ok<{selfType}, {channel}>(__state);");
        sb.AppendLine("    }");
        sb.AppendLine();
    }

    private static void EmitReplayFromCreation(
        StringBuilder sb, string selfType, string channel, string commandType,
        List<TransitionEntry> commands, IReadOnlyList<string> capabilities)
    {
        var parameters = new List<string> { $"{EmittedFrameworkTypeNames.IEnumerable}<{commandType}> commands" };
        parameters.AddRange(capabilities.Select(CommonEmitter.CapabilityParameter));
        var capabilityArgs = capabilities.Select(CommonEmitter.CapabilityReference).ToList();
        var applyArgs = new List<string> { "__state", "__command" };
        applyArgs.AddRange(capabilityArgs);
        var result = $"{EmittedTypeNames.Result}<{selfType}, {channel}>";
        string NotAllowed(string command) =>
            $"{EmittedTypeNames.Result}.Error<{selfType}, {channel}>(new {channel}.NotAllowed(default!, {command}))";
        sb.AppendLine("    /// <summary>Applies <paramref name=\"commands\"/> in order, the first a creation command; the first rejection is the result.</summary>");
        sb.AppendLine($"    public static {result} Replay({string.Join(", ", parameters)})");
        sb.AppendLine("    {");
        EmitSubjectMark(sb, replay: true);
        sb.AppendLine($"        {selfType} __state = default!;");
        sb.AppendLine("        bool __created = false;");
        sb.AppendLine($"        foreach ({commandType} __command in commands)");
        sb.AppendLine("        {");
        if (_entryChecks is { Commands: true })
            sb.AppendLine("            __VerifyCommand(__command);");
        var apply = _entryChecks is null ? "Apply" : "Apply__Body";
        sb.AppendLine($"            {result} __next = __created");
        sb.AppendLine($"                ? {apply}({string.Join(", ", applyArgs)})");
        sb.AppendLine("                : __command switch");
        sb.AppendLine("                {");
        foreach (var entry in commands.Where(e => e.IsCreation))
        {
            var args = entry.Params.Select(p => $"__create.{CommandField(entry, p)}").Concat(capabilityArgs);
            var binder = entry.Params.Count == 0 ? " _" : " __create";
            var target = _entryChecks is null ? entry.Name : BodyName(entry.Name);
            sb.AppendLine($"                    {commandType}.{entry.Name}{binder} => {target}({string.Join(", ", args)}),");
        }
        foreach (var entry in commands.Where(e => !e.IsCreation))
            sb.AppendLine($"                    {commandType}.{entry.Name} _ => {NotAllowed($"\"{entry.Name}\"")},");
        sb.AppendLine($"                    _ => throw new {EmittedFrameworkTypeNames.ArgumentException}(\"not a command of this block\", nameof(commands)),");
        sb.AppendLine("                };");
        sb.AppendLine("            if (!__next.IsOk) return __next;");
        sb.AppendLine("            __state = __next.Value;");
        sb.AppendLine("            __created = true;");
        sb.AppendLine("        }");
        sb.AppendLine($"        return __created ? {EmittedTypeNames.Result}.Ok<{selfType}, {channel}>(__state) : {NotAllowed("\"init\"")};");
        sb.AppendLine("    }");
        sb.AppendLine();
    }

    internal static string StateTypeOf(string selfType, IReadOnlyList<FieldDecl> fields, string? statusField) =>
        StateOf(selfType, fields, statusField).Type;

    private readonly record struct StateAccess(string Type, string Read, string? Field);

    private static string OwnerSpelling(string selfType)
    {
        var generic = selfType.IndexOf('<');
        return CommonEmitter.MemberHides(generic < 0 ? selfType : selfType[..generic])
            ? ExpressionEmitter.QualifiedInEmittingModule(selfType)
            : selfType;
    }

    private static StateAccess StateOf(string selfType, IReadOnlyList<FieldDecl> fields, string? statusField)
    {
        if (statusField is null)
            return new StateAccess(OwnerSpelling(selfType), "self", null);
        var type = fields.FirstOrDefault(f => f.Name == statusField)?.Type is { } statusType
            ? CommonEmitter.ResolveType(statusType)
            : statusField;
        return new StateAccess(type, $"self.{statusField}", statusField);
    }

    private static string SourcePattern(StateAccess state, TransitionArrow arrow, string variant, UnionDecl? stateUnion) =>
        TransitionPatterns.SourceFor(arrow, variant) is { } written && TransitionPatterns.Binds(written)
            ? ExpressionEmitter.EmitTransitionPattern(written)
            : StatePattern(state, variant, stateUnion);

    private static AstNode? BindingHead(TransitionEntry fact) =>
        fact.HeadPattern is { } head && head is not BindingPattern && TransitionPatterns.Binds(head) ? head : null;

    private static string StatePattern(StateAccess state, string variant, UnionDecl? stateUnion)
    {
        var record = stateUnion is { TypeCases.Count: > 0 }
            && ExpressionEmitter.TypeCaseValueType(TypeRef.Simple(stateUnion.Name), variant) is { } held
                ? held
                : CommonEmitter.VariantBackingType($"{state.Type}.{variant}");
        return stateUnion is null ? record : ExpressionEmitter.TypeUnionValuePattern(stateUnion, record);
    }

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
        if (_entryChecks is { State: true } checks)
        {
            sb.AppendLine($"    public static bool IsTerminal{typeParamList}({selfType} self)");
            sb.AppendLine("    {");
            sb.Append(checks.StateCheck(selfType, "self", "        "));
            sb.AppendLine($"        return {body};");
            sb.AppendLine("    }");
        }
        else
        {
            sb.AppendLine($"    public static bool IsTerminal{typeParamList}({selfType} self) => {body};");
        }
        sb.AppendLine();
    }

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

    private static string TypeParameterList(
        IReadOnlyList<string> typeParams, IReadOnlyDictionary<string, string> renames) =>
        typeParams.Count == 0
            ? ""
            : $"<{string.Join(", ", typeParams.Select(p => Respell(renames, p) ?? p))}>";

    private static string? Respell(IReadOnlyDictionary<string, string> renames, string name) =>
        renames.TryGetValue(name, out var renamed) ? renamed : null;

    private static void EmitSubjectMark(StringBuilder sb, bool replay)
    {
        if (ExpressionEmitter.IsProductionEmit) return;
        sb.AppendLine($"        {EmittedTypeNames.VerificationContext}.{(replay ? "ReplayBegins" : "TransitionBegins")}();");
    }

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
        bool decorated = false,
        UnionDecl? stateUnion = null)
    {
        var creation = entry.IsCreation;

        var arguments = EntryArguments(entry, capabilities).ToList();
        string Parameter(ParamDecl p)
        {
            var tagAttrs = CommonEmitter.EmitParameterTagAttributes(p.Tags, context?.TagDecls);
            var paramType = CommonEmitter.ResolveType(p.Type, context, n => Respell(renames, n));
            return $"{tagAttrs}{paramType} {CommonEmitter.EscapeCSharpIdentifier(p.Name)}";
        }
        var parameters = arguments.Select(argument => argument.Kind switch
        {
            EntryArgumentKind.State => $"{selfType} {StateParameterName}",
            EntryArgumentKind.Parameter => Parameter(entry.Params[argument.Index]),
            _ => CommonEmitter.CapabilityParameter(capabilities[argument.Index]),
        }).ToList();

        var paramStr = string.Join(", ", parameters);
        var result = $"{EmittedTypeNames.Result}<{selfType}, {errorType}>";

        var access = decorated ? "internal" : "public";
        if (_entryChecks is { } checks)
        {
            var args = arguments.Select(argument => EntryArgumentReference(entry, capabilities, argument));
            sb.AppendLine($"    {access} static {result} {entry.Name}{typeParamList}({paramStr})");
            sb.AppendLine("    {");
            if (!creation)
                sb.Append(checks.StateCheck(selfType, "self", "        "));
            sb.Append(ParamChecks(entry.Params, "        "));
            sb.AppendLine($"        return {BodyName(entry.Name)}{typeParamList}({string.Join(", ", args)});");
            sb.AppendLine("    }");
            sb.AppendLine();
            access = "internal";
        }
        var methodName = _entryChecks is null ? entry.Name : BodyName(entry.Name);
        sb.AppendLine($"    {access} static {result} {methodName}{typeParamList}({paramStr})");
        sb.AppendLine("    {");
        sb.Append(CommonEmitter.EmitInstantParameterNormalization(entry.Params, "        "));
        sb.Append(CommonEmitter.EmitCapabilityInstantNormalization(capabilities, "        "));
        EmitSubjectMark(sb, replay: false);
        OpenFrame(sb, result, Enumerable.Repeat("self", creation ? 0 : 1).Concat(entry.Params.Select(p => CommonEmitter.EscapeCSharpIdentifier(p.Name))), $"{selfType}, {errorType}");

        if (creation)
        {
            EmitCreationChain(sb, entry, fields, state, selfType, errorType, stateUnion);
            CloseFrame(sb);
            sb.AppendLine("    }");
            sb.AppendLine();
            EmitCan(sb, entry, typeParamList, paramStr, capabilities);
            return;
        }

        if (state.Field is not null && stateUnion?.Transitions is { } unionBlock
            && entry.Arrows.Any(arrow => arrow.Inherited))
        {
            EmitDecoratingEntry(sb, entry, fields, state, selfType, errorType, stateUnion, unionBlock);
            CloseFrame(sb);
            sb.AppendLine("    }");
            sb.AppendLine();
            EmitCan(sb, entry, typeParamList, paramStr, capabilities);
            return;
        }

        sb.AppendLine($"        return {state.Read} switch");
        sb.AppendLine("        {");

        var closedAll = false;
        foreach (var arrow in entry.Arrows)
        {
            if (closedAll)
                break;
            var success = Success(arrow, fields, state, selfType, entry: entry, stateUnion: stateUnion);
            var guard = arrow.Guard is { } written ? $" when ({Guard(written)})" : "";
            // `_` (#744, a whole record's one state) leaves every state.
            if (arrow.FromAny)
            {
                sb.Append($"            _{guard} =>");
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
                closedAll = arrow.Guard is null;
                continue;
            }
            foreach (var sourceVariant in arrow.SourceVariants)
            {
                if (TransitionChains.ArmShadowed(entry, arrow, sourceVariant))
                    continue;
                sb.Append($"            {SourcePattern(state, arrow, sourceVariant, stateUnion)}{guard} =>");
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

        if (entry.OtherwiseRejects is { } otherwise)
            foreach (var source in TransitionChains.OpenSources(entry))
            {
                var pattern = source == TransitionChains.Any
                    ? "_"
                    : StatePattern(state, source, stateUnion);
                sb.AppendLine($"            {pattern} => {Rejected(otherwise, selfType, errorType)},");
                closedAll |= source == TransitionChains.Any;
            }

        if (!closedAll)
            sb.AppendLine($"            _ => {EmittedTypeNames.Result}.Error<{selfType}, {errorType}>(new {errorType}.NotAllowed({state.Read}, \"{entry.Name}\")),");
        sb.AppendLine("        };");
        CloseFrame(sb);
        sb.AppendLine("    }");
        sb.AppendLine();
        EmitCan(sb, entry, typeParamList, paramStr, capabilities);
    }

    private static void EmitDecoratingEntry(
        StringBuilder sb, TransitionEntry entry, IReadOnlyList<FieldDecl> fields, StateAccess state,
        string selfType, string errorType, UnionDecl stateUnion, TransitionsBlock unionBlock)
    {
        var generic = state.Type.IndexOf('<');
        var unionTransitions = (generic < 0 ? state.Type : state.Type[..generic]) + "Transitions";
        var instance = generic < 0 ? "" : state.Type[generic..];
        var args = new List<string> { state.Read };
        args.AddRange(entry.Params.Take(TransitionDecoration.LentParameterCount(entry, stateUnion))
            .Select(p => CommonEmitter.EscapeCSharpIdentifier(p.Name)));
        args.AddRange(unionBlock.Capabilities.Select(CommonEmitter.CapabilityReference));
        var lends = _unionLends;
        var unionChannel = lends ? errorType : $"{EmittedTypeNames.TransitionRejection}<{state.Type}, {EmittedTypeNames.NoRejection}>";
        var passedOn = lends
            ? "__moved.Error"
            : $"new {errorType}.NotAllowed({state.Read}, \"{entry.Name}\")";
        sb.AppendLine($"        {EmittedTypeNames.Result}<{state.Type}, {unionChannel}> __moved = {unionTransitions}.{entry.Name}{instance}({string.Join(", ", args)});");
        sb.AppendLine($"        if (!__moved.IsOk) return {EmittedTypeNames.Result}.Error<{selfType}, {errorType}>({passedOn});");
        // Every arrow carries the shape's clauses alike.
        var own = entry.Arrows[0];
        sb.Append("        return ");
        EmitOutcome(sb, own, Success(own, fields, state, selfType, movedTo: "__moved.Value", entry: entry, stateUnion: stateUnion), selfType, errorType, "        ");
        sb.AppendLine(";");
    }

    private static void EmitCreationChain(
        StringBuilder sb, TransitionEntry entry, IReadOnlyList<FieldDecl> fields, StateAccess state,
        string selfType, string errorType, UnionDecl? stateUnion)
    {
        sb.Append("        return ");
        foreach (var arrow in entry.Arrows)
        {
            var success = Success(arrow, fields, state, selfType, entry: entry, stateUnion: stateUnion);
            if (arrow.Guard is not { } guard)
            {
                EmitOutcome(sb, arrow, success, selfType, errorType, "        ");
                sb.AppendLine(";");
                return;
            }
            sb.AppendLine($"({Guard(guard)})");
            sb.Append("            ? (");
            EmitOutcome(sb, arrow, success, selfType, errorType, "              ");
            sb.AppendLine(")");
            sb.Append("            : ");
        }
        sb.AppendLine(entry.OtherwiseRejects is { } otherwise
            ? $"{Rejected(otherwise, selfType, errorType)};"
            : $"throw new global::System.InvalidOperationException(\"transition '{entry.Name}' has no arrow whose guard holds\");");
    }

    private static string Rejected(AstNode otherwise, string selfType, string errorType)
    {
        if (ExpressionEmitter.IsProductionEmit)
            return $"{EmittedTypeNames.Result}.Error<{selfType}, {errorType}>(new {errorType}.Rejected({RejectionValue(otherwise)}))";
        var id = OutcomeId(otherwise, BranchSiteKind.Otherwise);
        return $"(((__line = {(_otherwiseLocation ?? otherwise.Location).Line}) >= 0 && {EmittedTypeNames.VerificationContext}.RecordBranchTaken({id}, 0)) ? {EmittedTypeNames.Result}.Error<{selfType}, {errorType}>(new {errorType}.Rejected({RejectionValue(otherwise)})) : throw new global::System.InvalidOperationException())";
    }

    private static string LineValue(string value, SourceLocation at) =>
        ExpressionEmitter.IsProductionEmit
            ? value
            : $"((__line = {at.Line}) >= 0 ? {value} : throw new global::System.InvalidOperationException())";

    private static string Success(
        TransitionArrow arrow, IReadOnlyList<FieldDecl> fields, StateAccess state, string selfType,
        string? movedTo = null, TransitionEntry? entry = null, UnionDecl? stateUnion = null)
    {
        var updates = new List<string>();
        if (movedTo is not null)
        {
            updates.Add($"{state.Field} = {movedTo}");
        }
        else if (arrow.TargetVariant is { } targetVariant)
        {
            var target = arrow.EnteredCase is not null || targetVariant is ConstructExpr
                    || NamesAValue(entry, arrow, targetVariant)
                ? StateSlot(state, fields, stateUnion) is { } slot
                    ? ExpressionEmitter.EmitAtCheckedSlot(targetVariant, slot)
                    : ExpressionEmitter.Emit(targetVariant)
                : QualifyTargetVariant(targetVariant, state.Type);
            target = LineValue(target, targetVariant.Location);
            if (state.Field is null)
                return target;
            updates.Add($"{state.Field} = {target}");
        }
        else if (state.Field is null && arrow.WithUpdates.Count == 0)
        {
            return "self";
        }

        foreach (var group in arrow.WithUpdates.GroupBy(update => update.Path[0]))
        {
            List<ExpressionEmitter.WithPath> paths = [.. group.Select(update => ExpressionEmitter.PathOf(
                update, slot => LineValue(ExpressionEmitter.EmitCoerced(update.Value, slot?.Type), update.Value.Location)))];
            if (paths.Count > 1 && ExpressionEmitter.SharesAField(paths, 0))
            {
                updates.Add(ExpressionEmitter.EmitSharedField("self", fields, paths));
                continue;
            }
            foreach (var update in group)
            {
                var fieldType = ExpressionEmitter.ResolveFieldPathType(fields, update.Path);
                var value = LineValue(ExpressionEmitter.EmitCoerced(update.Value, fieldType), update.Value.Location);
                updates.Add(update.Path.Count == 1
                    ? $"{update.Path[0]} = {value}"
                    : ExpressionEmitter.BuildDeepWith("self", fields, update.Path, value));
            }
        }
        if (updates.Count == 0)
            return "self";
        // A C# `with` runs no check, so a checked record re-runs them (§3.6).
        var built = $"self with {{ {string.Join(", ", updates)} }}";
        return _ownerChecked ? $"({built}).__Rechecked()" : built;
    }

    private static void EmitOutcome(
        StringBuilder sb, TransitionArrow arrow, string success, string selfType, string errorType, string indent)
    {
        if (ExpressionEmitter.IsProductionEmit)
        {
            EmitArrowValue(sb, arrow, success, selfType, errorType, indent);
            return;
        }
        var arrowId = OutcomeId(arrow, BranchSiteKind.Arrow);
        var at = arrow.Inherited && _projectedArrow is { } projection ? projection.Location : arrow.Location;
        sb.Append($"(((__line = {at.Line}) >= 0 && {EmittedTypeNames.VerificationContext}.RecordBranchTaken({arrowId}, 0)) ? ");
        var value = new StringBuilder();
        EmitArrowValue(value, arrow, success, selfType, errorType, indent);
        sb.Append(value).Append(" : throw new global::System.InvalidOperationException())");
    }

    private static void EmitArrowValue(StringBuilder sb, TransitionArrow arrow, string success, string selfType, string errorType, string indent)
    {
        foreach (var check in arrow.Checks)
        {
            var condition = Check(check.Condition);
            var rejection = RejectionValue(check.RejectsExpr);

            if (check.Because is not null)
                sb.AppendLine($"// {check.Because}").Append(indent);
            sb.AppendLine($"!({condition})");
            sb.AppendLine($"{indent}    ? {EmittedTypeNames.Result}.Error<{selfType}, {errorType}>(new {errorType}.Rejected({rejection}))");
            sb.AppendLine($"{indent}    :");
            sb.Append(indent);
        }
        sb.Append($"{EmittedTypeNames.Result}.Ok<{selfType}, {errorType}>({success})");
    }

    private static TypeRef? StateSlot(StateAccess state, IReadOnlyList<FieldDecl> fields, UnionDecl? stateUnion) =>
        state.Field is { } field
            ? fields.FirstOrDefault(f => f.Name == field)?.Type
            : stateUnion is { } union
                ? union.TypeParams.Count == 0
                    ? TypeRef.Simple(union.Name)
                    : new TypeRef(union.Name, [.. union.TypeParams.Select(p => TypeRef.Simple(p))], new SourceLocation(0, 0))
                : null;

    private static bool NamesAValue(TransitionEntry? entry, TransitionArrow arrow, AstNode target) =>
        entry is not null
        && target is IdentifierExpr { Name: var name }
        && (entry.Params.Any(p => string.Equals(p.Name, name, StringComparison.Ordinal))
            || TransitionPatterns.BindersAt(entry, arrow).Any(b => string.Equals(b.Name, name, StringComparison.Ordinal)));

    private static string QualifyTargetVariant(AstNode targetVariant, string statusUnionType)
    {
        return targetVariant switch
        {
            IdentifierExpr id => $"{statusUnionType}.{id.Name}",
            CallExpr { Target: IdentifierExpr id } call =>
                $"{statusUnionType}.{id.Name}({ExpressionEmitter.EmitVariantArguments(call, $"{statusUnionType}.{id.Name}")})",
            _ => ExpressionEmitter.Emit(targetVariant)
        };
    }

}
