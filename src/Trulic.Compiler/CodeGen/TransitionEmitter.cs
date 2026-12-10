using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.CoreIr;
using Trulic.Compiler.Lowering;
using Trulic.Compiler.Naming;

namespace Trulic.Compiler.CodeGen;

/// <summary>Writes the static class a <c>transitions</c> block lowers to. The block's <see cref="CoreStateMachine"/>
/// decides each operation's method: its kind, the arms its switch takes in order (an arm an earlier arm
/// shadows takes none), the sources its <c>otherwise</c> rejects, and the union transition a decorated operation
/// delegates to. Its fact dispatches decide the cases of each <c>Apply</c> and the arms each case takes. The values of
/// guards, checks, next states and fact heads are written from the block's syntax.</summary>
internal sealed class TransitionEmitSession
{
    private readonly CodeGenSession _session;
    private CommonEmitContext Common => _session.Common;
    private ExpressionEmitSession Expressions => _session.Expressions;
    private BranchTableSession Branches => _session.Branches;

    internal TransitionEmitSession(CodeGenSession session) => _session = session;

    public string Emit(ShapeDecl shape, EmitContext? context = null,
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

    public string Emit(EntityDecl entity, EmitContext? context = null,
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

    private bool _ownerVerifies;

    private bool OwnerVerifies(AstNode owner) =>
        Expressions.EmittingModuleName is { } module && Expressions.DeclarationVerifies(module, owner);

    private bool _ownerChecked;

    public string Emit(UnionDecl union, EmitContext? context = null,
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
        public void WriteStateCheck(IndentedCodeWriter writer, ExpressionEmitSession expressions, string selfType, string value)
        {
            if (!State)
                return;
            if (TypeParameterCount > 0)
                writer.WriteRendered(ExpressionEmitSession.RuntimeEntryWalk(value, writer.CurrentIndent));
            else
                writer.WriteLine($"{expressions.QualifiedInEmittingModule(selfType)}.__Verify({value});");
        }
    }

    private EntryChecks? _entryChecks;

    private EntryChecks? EntryChecksOf(IReadOnlyList<string> typeParams, TransitionsBlock transitions)
    {
        var commands = transitions.Entries.Any(entry => CheckedParams(entry.Params).Count > 0);
        var facts = transitions.Handles.Any(group =>
            Expressions.TypeAnalysis?.BindType(group.Union) is { } union && Expressions.CarriesChecks(union));
        return _ownerVerifies || commands || facts
            ? new EntryChecks(typeParams.Count, _ownerVerifies, commands)
            : null;
    }

    private List<(ParamDecl Param, BoundType Type, bool AtRunTime)> CheckedParams(IReadOnlyList<ParamDecl> parameters)
    {
        var found = new List<(ParamDecl, BoundType, bool)>();
        if (Expressions.TypeAnalysis is not { } analysis)
            return found;
        foreach (var parameter in parameters)
        {
            if (analysis.BindType(parameter.Type) is not { } type)
                continue;
            if (Expressions.CarriesRuntimeChecks(type))
                found.Add((parameter, type, true));
            else if (Expressions.CarriesChecks(type))
                found.Add((parameter, type, false));
        }
        return found;
    }

    private void WriteParamChecks(IndentedCodeWriter writer, IReadOnlyList<ParamDecl> parameters) =>
        writer.WriteRendered(string.Concat(CheckedParams(parameters).Select(entry =>
            entry.AtRunTime
                ? ExpressionEmitSession.RuntimeEntryWalk(CSharpSpelling.EscapeCSharpIdentifier(entry.Param.Name), writer.CurrentIndent)
                : Expressions.EntryWalk(entry.Type, CSharpSpelling.EscapeCSharpIdentifier(entry.Param.Name), writer.CurrentIndent))));

    internal string AuthorErrorOf(TransitionsBlock transitions)
    {
        var analysis = EmittingAnalysis();
        return TransitionRejections.BlockError(transitions, analysis) is { } error
            ? ErrorTypeName(error, analysis)
            : EmittedTypeNames.NoRejection;
    }

    internal string? FactErrorOf(HandlesGroup group)
    {
        var analysis = EmittingAnalysis();
        return TransitionRejections.FactError(group, analysis) is { } error ? ErrorTypeName(error, analysis) : null;
    }

    internal string ErrorTypeName(VariantDomain error, ModuleAnalysis analysis)
    {
        var seen = RejectionForms.DeclaredErrorDomainFor(error.Name, analysis.RejectionDomains);
        return error.DeclaringModule is { } module && (seen is null || !seen.SameAs(error))
            ? Common.ResolveDeclaredTypeName(module, error.Name)
            : Common.ResolveTypeName(error.Name);
    }

    private ModuleAnalysis EmittingAnalysis() =>
        Common.TypeAnalysis
        ?? throw new InvalidOperationException("A transitions block's channel is emitted inside an emission, whose analysis types the block.");

    private string RejectionValue(AstNode payload)
    {
        var emitted = Expressions.Emit(payload);
        var analysis = EmittingAnalysis();
        if (!TransitionRejections.ReadsAValue(payload, analysis.Typed)
            || analysis.Typed.TypeOf(payload) is not { } type
            || analysis.ResolveBaseType(type) is not { AliasHops: > 0 } resolved)
            return emitted;
        for (var hop = 0; hop < resolved.AliasHops; hop++)
            emitted = $"({emitted}).Value";
        return emitted;
    }

    internal string ChannelTypeOf(TransitionsBlock transitions, string stateType) =>
        $"{EmittedTypeNames.TransitionRejection}<{stateType}, {AuthorErrorOf(transitions)}>";

    /// <summary>The core IR of the <c>transitions</c> block of <paramref name="owner"/>, from the module the session
    /// emits.</summary>
    private CoreStateMachine MachineOf(string owner) =>
        _session.Core?.Declarations
            .Select(declaration => declaration switch
            {
                CoreRecordDecl record => record.Transitions,
                CoreUnion union => union.Transitions,
                _ => null,
            })
            .FirstOrDefault(machine => machine is not null && string.Equals(machine.Owner, owner, StringComparison.Ordinal))
        ?? throw new InvalidOperationException($"the transitions of '{owner}' have no core IR in the module being emitted");

    /// <summary>Each operation of <paramref name="machine"/> with the entry of <paramref name="block"/> it lowers.</summary>
    private static List<(CoreOperation Operation, TransitionEntry Entry)> OperationsOf(CoreStateMachine machine, TransitionsBlock block)
    {
        if (machine.Operations.Length != block.Entries.Count)
            throw new InvalidOperationException(
                $"the transitions of '{machine.Owner}' lower to {machine.Operations.Length} operations for {block.Entries.Count} entries");
        var paired = new List<(CoreOperation, TransitionEntry)>(block.Entries.Count);
        for (var i = 0; i < block.Entries.Count; i++)
        {
            var operation = machine.Operations[i];
            var entry = block.Entries[i];
            if (!string.Equals(operation.Name, entry.Name, StringComparison.Ordinal))
                throw new InvalidOperationException(
                    $"the transitions of '{machine.Owner}' lower '{entry.Name}' to the operation '{operation.Name}'");
            paired.Add((operation, entry));
        }
        return paired;
    }

    private string EmitCore(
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

        var writer = new IndentedCodeWriter(level: 1);
        var machine = MachineOf(declName);
        var outerChecks = _entryChecks;
        var outerLends = _unionLends;
        _entryChecks = EntryChecksOf(typeParams, transitions);
        _unionLends = transitions.Decorating
            && TransitionRejections.LentError(transitions, EmittingAnalysis()) is { } lent
            && TransitionRejections.BlockError(transitions, EmittingAnalysis()) is { } own
            && own.SameAs(lent);
        try
        {
            EmitBlock(writer, machine, declName, typeParams, fields, transitions, context, calleeCapabilities,
                declarationTypeParameterNames, stateUnion);
        }
        finally
        {
            _entryChecks = outerChecks;
            _unionLends = outerLends;
        }
        return writer.ToString();
    }

    private bool _unionLends;
    private string? _coverageOwner;
    private bool _outerTracking;
    private TransitionArrow? _projectedArrow;
    private SourceLocation? _otherwiseLocation;
    private Dictionary<AstNode, int>? _outcomeIds;
    private Dictionary<AstNode, string>? _conditions;

    private string Guard(AstNode condition) => Condition(condition, check: false);
    private string Check(AstNode condition) => Condition(condition, check: true);
    private string Condition(AstNode condition, bool check)
    {
        if (_conditions!.TryGetValue(condition, out var emitted)) return emitted;
        var inner = check ? Expressions.EmitCheckCondition(condition) : Expressions.EmitTransitionGuard(condition);
        emitted = _session.IsProductionEmit
            ? inner
            : $"((__line = {condition.Location.Line}) >= 0 && ({inner}))";
        _conditions.Add(condition, emitted);
        return emitted;
    }

    private int OutcomeId(AstNode node, BranchSiteKind kind)
    {
        if (_outcomeIds!.TryGetValue(node, out var id)) return id;
        var source = kind == BranchSiteKind.Arrow && node is TransitionArrow { Inherited: true } && _projectedArrow is { } projection
            ? projection : kind == BranchSiteKind.Otherwise && _otherwiseLocation is { } otherwise
                ? node with { Location = otherwise } : node;
        id = Expressions.RecordTransitionOutcome(source, kind);
        _outcomeIds.Add(node, id);
        return id;
    }

    /// <summary>Writes <paramref name="body"/> inside the frame that records the call, outside a production
    /// emission; the body returns from a local function whose result the frame records.</summary>
    private void WriteFramed(
        IndentedCodeWriter writer, string result, IEnumerable<string> arguments, string? resultArguments, Action body)
    {
        if (_session.IsProductionEmit)
        {
            body();
            return;
        }
        var vc = EmittedTypeNames.VerificationContext;
        writer.WriteLine($"long __call = {vc}.IsActive ? {vc}.EnterCall(\"{CSharpSpelling.EscapeStringLiteral(_coverageOwner!)}\", 0, new object?[] {{ {string.Join(", ", arguments)} }}) : -1;");
        writer.WriteLine("long __line = 0;");
        using (writer.Block("try"))
        {
            writer.WriteLine($"{result} __result = __Run();");
            writer.WriteLine($"return {vc}.Exited<{resultArguments ?? result}>(__call, 0, __line, __result);");
            using (writer.Block($"{result} __Run()"))
                body();
        }
        writer.WriteLine($"catch (global::System.Exception __thrown) when ({vc}.Threw(__call, 0, __line, __thrown))");
        writer.WriteLine("{ throw; }");
    }

    private void BeginOwner(string target, TransitionsBlock? block = null, TransitionEntry? entry = null)
    {
        _coverageOwner = target;
        _projectedArrow = block is not null && entry is not null && entry.Arrows.Any(arrow => arrow.Inherited)
            ? TransitionOwners.ProjectedArrow(block, entry, entry.Arrows[0]) : null;
        _otherwiseLocation = entry?.OtherwiseLocation;
        _outcomeIds = new Dictionary<AstNode, int>();
        _conditions = new Dictionary<AstNode, string>();
        _outerTracking = Expressions.BranchTrackingEnabled;
        if (!_session.IsProductionEmit)
        {
            if (!Expressions.BranchIdSessionActive) Expressions.ResetBranchCounter();
            Expressions.SetBranchTrackingEnabled(true);
            Branches.BeginFunction();
        }
    }

    private void EndOwner(string target)
    {
        if (!_session.IsProductionEmit)
            Branches.EndFunction(target);
        Expressions.SetBranchTrackingEnabled(_outerTracking);
        _coverageOwner = null;
        _projectedArrow = null;
        _otherwiseLocation = null;
        _outcomeIds = null;
        _conditions = null;
    }

    private void EmitBlock(
        IndentedCodeWriter writer,
        CoreStateMachine machine,
        string declName,
        IReadOnlyList<string> typeParams,
        IReadOnlyList<FieldDecl> fields,
        TransitionsBlock trans,
        EmitContext? context,
        IReadOnlyDictionary<string, IReadOnlyList<string>>? calleeCapabilities,
        IReadOnlyDictionary<string, string> declarationTypeParameterNames,
        UnionDecl? stateUnion)
    {
        var statusField = trans.TargetField;
        var operations = OperationsOf(machine, trans);
        foreach (var (operation, entry) in operations)
        {
            var renames = RenamedTypeParams(
                typeParams, entry, trans.Capabilities, declarationTypeParameterNames);
            var typeParamList = TypeParameterList(typeParams, renames);
            var selfType = declName + typeParamList;
            var state = StateOf(selfType, fields, statusField);
            var errorType = ChannelTypeOf(trans, state.Type);
            Expressions.SetCapabilityContext(calleeCapabilities, trans.Capabilities);
            var target = TransitionOwners.CommandTarget((Expressions.EmittingModuleName ?? "") + "." + declName, trans, entry);
            BeginOwner(target, trans, entry);
            try
            {
                EmitTransitionMethod(
                    writer, operation, entry, selfType, typeParamList, fields, state, errorType,
                    trans.Capabilities, renames, context, trans.Decorated, stateUnion);
            }
            finally
            {
                EndOwner(target);
                Expressions.SetCapabilityContext(null, null);
            }
        }

        var plan = TransitionSurface.PlanOf(typeParams, trans);
        if (plan.IsTerminal)
            EmitIsTerminal(writer, declName, typeParams, declarationTypeParameterNames, fields, trans, stateUnion);

        string? seed = null;
        if (plan.InitialRecord && trans.InitRecord is { } record)
        {
            seed = "Initial";
            EmitInitial(writer, declName, fields, record);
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
            EmitApply(writer, declName, channel, commandType, operations, trans.Capabilities, state);
            if (seed is not null)
                EmitReplay(writer, declName, channel, commandType, seed, trans.Capabilities);
            else if (plan.CommandReplay)
                EmitReplayFromCreation(writer, declName, channel, commandType, operations, trans.Capabilities);
        }

        if (plan.Facts)
            foreach (var (dispatch, group) in FactsOf(machine, trans))
            {
                var target = TransitionOwners.FactTarget((Expressions.EmittingModuleName ?? "") + "." + declName, group);
                BeginOwner(target);
                try { EmitFacts(writer, declName, fields, StateOf(declName, fields, statusField), dispatch, group, seed, stateUnion); }
                finally { EndOwner(target); }
            }
    }

    /// <summary>Each fact dispatch of <paramref name="machine"/> with the <c>handles</c> group of
    /// <paramref name="block"/> it lowers.</summary>
    private static List<(CoreFactDispatch Dispatch, HandlesGroup Group)> FactsOf(CoreStateMachine machine, TransitionsBlock block)
    {
        if (machine.Facts.Length != block.Handles.Count)
            throw new InvalidOperationException(
                $"the transitions of '{machine.Owner}' lower to {machine.Facts.Length} fact dispatches for {block.Handles.Count} handles groups");
        return [.. machine.Facts.Zip(block.Handles, (dispatch, group) => (dispatch, group))];
    }

    /// <summary>The members of <paramref name="dispatch"/>, each with the fact of <paramref name="group"/> it lowers,
    /// grouped by the case they handle in the order the group first names each case.</summary>
    private static List<List<(CoreFactHandler Handler, TransitionEntry Fact)>> FactCasesOf(CoreFactDispatch dispatch, HandlesGroup group)
    {
        if (dispatch.Handlers.Length != group.Facts.Count)
            throw new InvalidOperationException(
                $"the handles group at {group.Location} lowers to {dispatch.Handlers.Length} handlers for {group.Facts.Count} facts");
        var members = dispatch.Handlers.Zip(group.Facts, (handler, fact) =>
            string.Equals(handler.Operation.Name, fact.Name, StringComparison.Ordinal)
                ? (handler, fact)
                : throw new InvalidOperationException($"the handles group at {group.Location} lowers '{fact.Name}' to '{handler.Operation.Name}'"));
        return [.. members.GroupBy(member => member.fact.Name, StringComparer.Ordinal).Select(@case => @case.ToList())];
    }

    private static string EntryArgumentReference(
        TransitionEntry entry, IReadOnlyList<string> capabilities, (TransitionSurface.EntryArgumentKind Kind, int Index) argument) =>
        argument.Kind switch
        {
            TransitionSurface.EntryArgumentKind.State => TransitionSurface.StateParameterName,
            TransitionSurface.EntryArgumentKind.Parameter => CSharpSpelling.EscapeCSharpIdentifier(entry.Params[argument.Index].Name),
            _ => CSharpSpelling.CapabilityReference(capabilities[argument.Index]),
        };

    private void EmitInitial(
        IndentedCodeWriter writer, string selfType, IReadOnlyList<FieldDecl> fields, IReadOnlyList<FieldAssignment> record)
    {
        var args = fields.Select(field =>
            record.FirstOrDefault(a => a.Path.Count == 1 && a.Path[0] == field.Name) is { } assignment
                ? $"{CSharpSpelling.EscapeCSharpIdentifier(field.Name)}: {Expressions.EmitCoerced(assignment.Value, field.Type)}"
                : null)
            .Where(arg => arg is not null);
        writer.WriteLine("/// <summary>The record the block's <c>init</c> seeds.</summary>");
        writer.WriteRenderedLine($"public static {selfType} Initial => new {selfType}({string.Join(", ", args)});");
        writer.WriteLine();
    }

    private void EmitFacts(
        IndentedCodeWriter writer, string selfType, IReadOnlyList<FieldDecl> fields, StateAccess state,
        CoreFactDispatch dispatch, HandlesGroup group, string? seed, UnionDecl? stateUnion)
    {
        var eventType = Expressions.ResolveBaseType(group.Union);
        var errorType = FactErrorOf(group);
        var stepType = errorType is null ? selfType : $"{EmittedTypeNames.Result}<{selfType}, {errorType}>";
        writer.WriteLine("/// <summary>Takes the fact <paramref name=\"event\"/> into <paramref name=\"self\"/>.</summary>");
        var checks = _entryChecks;
        var eventBound = Expressions.TypeAnalysis?.BindType(group.Union);
        void WriteEventCheck(string value)
        {
            if (eventBound is not null)
                writer.WriteRendered(Expressions.EntryWalk(eventBound, value, writer.CurrentIndent));
        }
        if (checks is not null)
        {
            using (writer.Block($"public static {stepType} Apply({selfType} self, {eventType} @event)"))
            {
                checks.WriteStateCheck(writer, Expressions, selfType, "self");
                WriteEventCheck("@event");
                writer.WriteLine("return Apply__Body(self, @event);");
            }
            writer.WriteLine();
        }
        using (writer.Block($"{(checks is null ? "public static" : "internal static")} {stepType} {(checks is null ? "Apply" : "Apply__Body")}({selfType} self, {eventType} @event)"))
        {
            EmitSubjectMark(writer, replay: false);
            WriteFramed(writer, stepType, ["self", "@event"], errorType is null ? null : $"{selfType}, {errorType}", () =>
            {
                using (writer.Block("switch (@event)"))
                {
                    foreach (var members in FactCasesOf(dispatch, group))
                        EmitFactCase(writer, selfType, fields, state, group, members, eventType, errorType, stateUnion);
                    writer.WriteLine("default:");
                    using (writer.Indent())
                        writer.WriteLine($"throw new {EmittedFrameworkTypeNames.ArgumentException}(\"not a fact of this block\", nameof(@event));");
                }
            });
        }
        writer.WriteLine();

        string stops = errorType is null ? "" : "; the first rejection is the result";
        writer.WriteLine($"/// <summary>Takes <paramref name=\"events\"/> in order into <paramref name=\"state\"/>{stops}.</summary>");
        using (writer.Block($"public static {stepType} Replay({selfType} state, {EmittedFrameworkTypeNames.IEnumerable}<{eventType}> events)"))
        {
            EmitSubjectMark(writer, replay: true);
            writer.WriteLine($"if (events is null) throw new {EmittedFrameworkTypeNames.ArgumentNullException}(nameof(events));");
            checks?.WriteStateCheck(writer, Expressions, selfType, "state");
            writer.WriteLine($"{selfType} __state = state;");
            var step = checks is null ? "Apply" : "Apply__Body";
            using (writer.Block($"foreach ({eventType} __event in events)"))
            {
                if (checks is not null)
                    WriteEventCheck("__event");
                if (errorType is null)
                {
                    writer.WriteLine($"__state = {step}(__state, __event);");
                }
                else
                {
                    writer.WriteLine($"{stepType} __step = {step}(__state, __event);");
                    writer.WriteLine("if (!__step.IsOk) return __step;");
                    writer.WriteLine("__state = __step.Value;");
                }
            }
            writer.WriteLine(errorType is null
                ? "return __state;"
                : $"return {EmittedTypeNames.Result}.Ok<{selfType}, {errorType}>(__state);");
        }
        writer.WriteLine();
        if (seed is null)
            return;
        writer.WriteLine($"/// <summary>Takes <paramref name=\"events\"/> in order from the block's <c>init</c>{stops}.</summary>");
        writer.WriteLine($"public static {stepType} Replay({EmittedFrameworkTypeNames.IEnumerable}<{eventType}> events) => Replay({seed}, events);");
        writer.WriteLine();
    }

    /// <summary>Writes the case of one fact: a switch over the state that takes the arms of each of its
    /// <paramref name="members"/> in order. An arm an earlier arrow shadows takes no state.</summary>
    private void EmitFactCase(
        IndentedCodeWriter writer, string selfType, IReadOnlyList<FieldDecl> fields, StateAccess state,
        HandlesGroup group, List<(CoreFactHandler Handler, TransitionEntry Fact)> members, string eventType,
        string? errorType, UnionDecl? stateUnion)
    {
        var variant = members[0].Fact.Name;
        var arrows = members.SelectMany(member => member.Fact.Arrows.Select(arrow => (member.Fact, Arrow: arrow))).ToList();
        var backing = Expressions.TypeCaseValueType(group.Union, variant)
            ?? CommonEmitter.VariantBackingType($"{eventType}.{variant}");
        var eventUnion = Expressions.UnionDeclarationOf(group.Union);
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
        writer.WriteLine($"case {FactPattern(hoisted.Count == 0 ? "_" : "__fact")}:");
        using var block = writer.Block();
        // Typed, as every local the emitter writes is: the host infers no type.
        foreach (var binding in hoisted)
            writer.WriteLine($"{backing} {CSharpSpelling.EscapeCSharpIdentifier(binding)} = __fact;");
        string? HeadOf(TransitionEntry fact) =>
            BindingHead(fact) is { } binds ? Expressions.EmitTransitionPattern(binds)
            : fact.Binding is { } whole && patternNames.Contains(whole) ? FactPattern(CSharpSpelling.EscapeCSharpIdentifier(whole))
            : null;
        var tupled = arrows.Any(pair => HeadOf(pair.Fact) is not null);
        writer.WriteLine(tupled
            ? $"return ({state.Read}, @event) switch"
            : $"return {state.Read} switch");
        using (writer.Block(closingSuffix: ";"))
        {
            var closedAll = false;
            var exhaustive = false;
            foreach (var (handler, fact) in members)
            {
                if (closedAll)
                    break;
                var head = HeadOf(fact) ?? "_";
                foreach (var arms in handler.Operation.Arms.GroupBy(arm => arm.ArrowIndex))
                {
                    if (closedAll)
                        break;
                    var arrow = fact.Arrows[arms.Key];
                    var guard = arrow.Guard is { } written ? $" when ({Guard(written)})" : "";
                    var position = -1;
                    foreach (var arm in arms)
                    {
                        position++;
                        if (arm.Shadowed || arm.SourceCase is null)
                            continue;
                        var any = arm.SourceCase == TransitionChains.Any;
                        var pattern = any ? "_" : ArmPattern(state, arm, arrow, position, stateUnion);
                        writer.WriteRenderedText($"{(tupled ? $"({pattern}, {head})" : pattern)}{guard} => ");
                        using (writer.Indent())
                            WriteFactOutcome(writer, arrow, Success(arrow, fields, state, selfType, entry: fact, stateUnion: stateUnion), selfType, errorType);
                        writer.WriteLine(",");
                        if (any && arm.Guard is null)
                        {
                            closedAll = true;
                            exhaustive = head == "_";
                        }
                    }
                }
            }
            if (!exhaustive)
                writer.WriteLine($"_ => throw new global::System.InvalidOperationException(\"the fact '{variant}' has no arrow from this state\"),");
        }
    }

    /// <summary>Writes the value a fact's arrow gives, continuing the current line; a line it breaks continues at the
    /// writer's level.</summary>
    private void WriteFactOutcome(
        IndentedCodeWriter writer, TransitionArrow arrow, string success, string selfType, string? errorType)
    {
        if (Expressions.IsProductionEmit)
        {
            WriteFactArrowValue(writer, arrow, success, selfType, errorType);
            return;
        }
        var arrowId = OutcomeId(arrow, BranchSiteKind.Arrow);
        var at = arrow.Inherited && _projectedArrow is { } projection ? projection.Location : arrow.Location;
        writer.Write($"(((__line = {at.Line}) >= 0 && {EmittedTypeNames.VerificationContext}.RecordBranchTaken({arrowId}, 0)) ? ");
        WriteFactArrowValue(writer, arrow, success, selfType, errorType);
        writer.Write(" : throw new global::System.InvalidOperationException())");
    }

    private void WriteFactArrowValue(IndentedCodeWriter writer, TransitionArrow arrow, string success, string selfType, string? errorType)
    {
        if (errorType is null)
        {
            writer.WriteRenderedText(success);
            return;
        }
        foreach (var check in arrow.Checks)
        {
            writer.WriteRenderedLine($"!({Check(check.Condition)})");
            using (writer.Indent())
            {
                writer.WriteRenderedLine($"? {EmittedTypeNames.Result}.Error<{selfType}, {errorType}>({RejectionValue(check.RejectsExpr)})");
                writer.WriteLine(":");
            }
        }
        writer.WriteRenderedText($"{EmittedTypeNames.Result}.Ok<{selfType}, {errorType}>({success})");
    }

    public (string Members, string Classes) EmitCommands(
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
                    .Select(p => new FieldDecl(TransitionSurface.CommandField(entry, p), p.Type, p.Tags, null, null, p.Location))
                    .ToList())),
            registry);
        var writer = new IndentedCodeWriter(level: 1);
        EmitCommandUnion(writer, transitions.Entries, context, (entry, field) => attributes(entry.Name, field));
        return (writer.ToString().TrimEnd() + "\n", classes);
    }

    private static void EmitCan(
        IndentedCodeWriter writer, TransitionEntry entry, string typeParamList, string paramStr,
        IReadOnlyList<string> capabilities)
    {
        var args = TransitionSurface.EntryArguments(entry, capabilities).Select(argument => EntryArgumentReference(entry, capabilities, argument));
        writer.WriteLine($"public static bool {CanName(entry.Name)}{typeParamList}({paramStr}) => {entry.Name}{typeParamList}({string.Join(", ", args)}).IsOk;");
        writer.WriteLine();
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

    private void EmitCommandUnion(
        IndentedCodeWriter writer, IReadOnlyList<TransitionEntry> commands, EmitContext? context,
        Func<TransitionEntry, string, string> attributes)
    {
        if (commands.Count == 0) return;
        writer.WriteLine("/// <summary>A command of this type's transitions block: one record per transition, with its parameters.</summary>");
        using (writer.Block($"public abstract record {CommandUnion}"))
        {
            writer.WriteLine($"private {CommandUnion}() {{ }}");
            foreach (var entry in commands)
            {
                var hiding = entry.Params
                    .Where(p => commands.Any(other => !ReferenceEquals(other, entry) && other.Name == TransitionSurface.CommandField(entry, p)))
                    .ToList();
                var fields = string.Join(", ", entry.Params.Select(p =>
                    $"{(hiding.Contains(p) ? "" : attributes(entry, TransitionSurface.CommandField(entry, p)))}{Common.ResolveType(p.Type, context)} {TransitionSurface.CommandField(entry, p)}"));
                writer.WriteLine();
                writer.WriteLine($"/// <summary>The <c>{entry.Name}</c> transition.</summary>");
                if (hiding.Count == 0)
                {
                    writer.WriteLine($"public sealed record {entry.Name}({fields}) : {CommandUnion};");
                    continue;
                }
                using (writer.Block($"public sealed record {entry.Name}({fields}) : {CommandUnion}"))
                {
                    foreach (var parameter in hiding)
                    {
                        var field = TransitionSurface.CommandField(entry, parameter);
                        writer.WriteLine($"{attributes(entry, field)}public new {Common.ResolveType(parameter.Type, context)} {field} {{ get; init; }} = {field};");
                    }
                }
            }
        }
        writer.WriteLine();
    }

    private void EmitApply(
        IndentedCodeWriter writer, string selfType, string channel, string commandType,
        List<(CoreOperation Operation, TransitionEntry Entry)> commands,
        IReadOnlyList<string> capabilities, StateAccess state)
    {
        if (commands.Count == 0) return;
        var parameters = new List<string> { $"{selfType} self", $"{commandType} command" };
        parameters.AddRange(capabilities.Select(CommonEmitter.CapabilityParameter));
        var capabilityArgs = capabilities.Select(CSharpSpelling.CapabilityReference).ToList();
        writer.WriteLine("/// <summary>Runs the transition <paramref name=\"command\"/> names on <paramref name=\"self\"/>.</summary>");
        var checks = _entryChecks;
        if (checks is not null)
        {
            var applyArgs = new List<string> { "self", "command" };
            applyArgs.AddRange(capabilityArgs);
            using (writer.Block($"public static {EmittedTypeNames.Result}<{selfType}, {channel}> Apply({string.Join(", ", parameters)})"))
            {
                checks.WriteStateCheck(writer, Expressions, selfType, "self");
                if (checks.Commands)
                    writer.WriteLine("__VerifyCommand(command);");
                writer.WriteLine($"return Apply__Body({string.Join(", ", applyArgs)});");
            }
            writer.WriteLine();
            if (checks.Commands)
                EmitVerifyCommand(writer, commandType, commands);
        }
        var applyName = checks is null ? "public static" : "internal static";
        var applyMethod = checks is null ? "Apply" : "Apply__Body";
        using (writer.Block($"{applyName} {EmittedTypeNames.Result}<{selfType}, {channel}> {applyMethod}({string.Join(", ", parameters)}) => command switch", closingSuffix: ";"))
        {
            foreach (var (operation, entry) in commands)
            {
                if (operation.Kind == CoreOperationKind.Creation)
                {
                    writer.WriteLine($"{commandType}.{entry.Name} _ => {EmittedTypeNames.Result}.Error<{selfType}, {channel}>(new {channel}.NotAllowed({state.Read}, \"{entry.Name}\")),");
                    continue;
                }
                var args = new List<string> { "self" };
                args.AddRange(entry.Params.Select(p => $"__command.{TransitionSurface.CommandField(entry, p)}"));
                args.AddRange(capabilityArgs);
                var binder = entry.Params.Count == 0 ? " _" : " __command";
                var target = checks is null ? entry.Name : BodyName(entry.Name);
                writer.WriteLine($"{commandType}.{entry.Name}{binder} => {target}({string.Join(", ", args)}),");
            }
            writer.WriteLine($"_ => throw new {EmittedFrameworkTypeNames.ArgumentException}(\"not a command of this block\", nameof(command)),");
        }
        writer.WriteLine();
    }

    private void EmitVerifyCommand(
        IndentedCodeWriter writer, string commandType, List<(CoreOperation Operation, TransitionEntry Entry)> commands)
    {
        using (writer.Block($"private static void __VerifyCommand({commandType} command)"))
        {
            for (var index = 0; index < commands.Count; index++)
            {
                var entry = commands[index].Entry;
                var command = $"__command{index}";
                var checkedParams = Expressions.EntryCheckedParams(entry.Params);
                if (checkedParams.Count == 0)
                    continue;
                using (writer.Block($"if (command is {commandType}.{entry.Name} {command})"))
                    writer.WriteRendered(string.Concat(checkedParams.Select(checkedParam =>
                        Expressions.EntryWalk(checkedParam.Type, $"{command}.{TransitionSurface.CommandField(entry, checkedParam.Param)}", writer.CurrentIndent))));
            }
        }
        writer.WriteLine();
    }

    private void EmitReplay(
        IndentedCodeWriter writer, string selfType, string channel, string commandType, string seed, IReadOnlyList<string> capabilities)
    {
        var parameters = new List<string> { $"{EmittedFrameworkTypeNames.IEnumerable}<{commandType}> commands" };
        parameters.AddRange(capabilities.Select(CommonEmitter.CapabilityParameter));
        var applyArgs = new List<string> { "__state", "__command" };
        applyArgs.AddRange(capabilities.Select(CSharpSpelling.CapabilityReference));
        var result = $"{EmittedTypeNames.Result}<{selfType}, {channel}>";
        writer.WriteLine("/// <summary>Applies <paramref name=\"commands\"/> in order from the block's <c>init</c>; the first rejection is the result.</summary>");
        using (writer.Block($"public static {result} Replay({string.Join(", ", parameters)})"))
        {
            EmitSubjectMark(writer, replay: true);
            writer.WriteLine($"{selfType} __state = {seed};");
            using (writer.Block($"foreach ({commandType} __command in commands)"))
            {
                if (_entryChecks is { Commands: true })
                    writer.WriteLine("__VerifyCommand(__command);");
                var apply = _entryChecks is null ? "Apply" : "Apply__Body";
                writer.WriteLine($"{result} __next = {apply}({string.Join(", ", applyArgs)});");
                writer.WriteLine("if (!__next.IsOk) return __next;");
                writer.WriteLine("__state = __next.Value;");
            }
            writer.WriteLine($"return {EmittedTypeNames.Result}.Ok<{selfType}, {channel}>(__state);");
        }
        writer.WriteLine();
    }

    private void EmitReplayFromCreation(
        IndentedCodeWriter writer, string selfType, string channel, string commandType,
        List<(CoreOperation Operation, TransitionEntry Entry)> commands, IReadOnlyList<string> capabilities)
    {
        var parameters = new List<string> { $"{EmittedFrameworkTypeNames.IEnumerable}<{commandType}> commands" };
        parameters.AddRange(capabilities.Select(CommonEmitter.CapabilityParameter));
        var capabilityArgs = capabilities.Select(CSharpSpelling.CapabilityReference).ToList();
        var applyArgs = new List<string> { "__state", "__command" };
        applyArgs.AddRange(capabilityArgs);
        var result = $"{EmittedTypeNames.Result}<{selfType}, {channel}>";
        string NotAllowed(string command) =>
            $"{EmittedTypeNames.Result}.Error<{selfType}, {channel}>(new {channel}.NotAllowed(default!, {command}))";
        writer.WriteLine("/// <summary>Applies <paramref name=\"commands\"/> in order, the first a creation command; the first rejection is the result.</summary>");
        using (writer.Block($"public static {result} Replay({string.Join(", ", parameters)})"))
        {
            EmitSubjectMark(writer, replay: true);
            writer.WriteLine($"{selfType} __state = default!;");
            writer.WriteLine("bool __created = false;");
            using (writer.Block($"foreach ({commandType} __command in commands)"))
            {
                if (_entryChecks is { Commands: true })
                    writer.WriteLine("__VerifyCommand(__command);");
                var apply = _entryChecks is null ? "Apply" : "Apply__Body";
                writer.WriteLine($"{result} __next = __created");
                using (writer.Indent())
                {
                    writer.WriteLine($"? {apply}({string.Join(", ", applyArgs)})");
                    writer.WriteLine(": __command switch");
                    using (writer.Block(closingSuffix: ";"))
                    {
                        foreach (var (_, entry) in commands.Where(command => command.Operation.Kind == CoreOperationKind.Creation))
                        {
                            var args = entry.Params.Select(p => $"__create.{TransitionSurface.CommandField(entry, p)}").Concat(capabilityArgs);
                            var binder = entry.Params.Count == 0 ? " _" : " __create";
                            var target = _entryChecks is null ? entry.Name : BodyName(entry.Name);
                            writer.WriteLine($"{commandType}.{entry.Name}{binder} => {target}({string.Join(", ", args)}),");
                        }
                        foreach (var (_, entry) in commands.Where(command => command.Operation.Kind != CoreOperationKind.Creation))
                            writer.WriteLine($"{commandType}.{entry.Name} _ => {NotAllowed($"\"{entry.Name}\"")},");
                        writer.WriteLine($"_ => throw new {EmittedFrameworkTypeNames.ArgumentException}(\"not a command of this block\", nameof(commands)),");
                    }
                }
                writer.WriteLine("if (!__next.IsOk) return __next;");
                writer.WriteLine("__state = __next.Value;");
                writer.WriteLine("__created = true;");
            }
            writer.WriteLine($"return __created ? {EmittedTypeNames.Result}.Ok<{selfType}, {channel}>(__state) : {NotAllowed("\"init\"")};");
        }
        writer.WriteLine();
    }

    internal string StateTypeOf(string selfType, IReadOnlyList<FieldDecl> fields, string? statusField) =>
        StateOf(selfType, fields, statusField).Type;

    private readonly record struct StateAccess(string Type, string Read, string? Field);

    private string OwnerSpelling(string selfType)
    {
        var generic = selfType.IndexOf('<');
        return Common.MemberHides(generic < 0 ? selfType : selfType[..generic])
            ? Expressions.QualifiedInEmittingModule(selfType)
            : selfType;
    }

    private StateAccess StateOf(string selfType, IReadOnlyList<FieldDecl> fields, string? statusField)
    {
        if (statusField is null)
            return new StateAccess(OwnerSpelling(selfType), "self", null);
        var type = fields.FirstOrDefault(f => f.Name == statusField)?.Type is { } statusType
            ? Common.ResolveType(statusType)
            : statusField;
        return new StateAccess(type, $"self.{statusField}", statusField);
    }

    /// <summary>The C# pattern of <paramref name="arm"/>, the <paramref name="position"/>th arm of
    /// <paramref name="arrow"/>: the written source pattern when the arm binds what it extracts, else the case it
    /// tests.</summary>
    private string ArmPattern(StateAccess state, CoreTransitionArm arm, TransitionArrow arrow, int position, UnionDecl? stateUnion) =>
        arm.Bindings.Length > 0 && TransitionPatterns.SourceAt(arrow, position) is { } written
            ? Expressions.EmitTransitionPattern(written)
            : StatePattern(state, arm.SourceCase!, stateUnion);

    private static AstNode? BindingHead(TransitionEntry fact) =>
        fact.HeadPattern is { } head && head is not BindingPattern && TransitionPatterns.Binds(head) ? head : null;

    private string StatePattern(StateAccess state, string variant, UnionDecl? stateUnion)
    {
        var record = stateUnion is { TypeCases.Count: > 0 }
            && Expressions.TypeCaseValueType(TypeRef.Simple(stateUnion.Name), variant) is { } held
                ? held
                : CommonEmitter.VariantBackingType($"{state.Type}.{variant}");
        return stateUnion is null ? record : ExpressionEmitter.TypeUnionValuePattern(stateUnion, record);
    }

    private void EmitIsTerminal(
        IndentedCodeWriter writer,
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
            using (writer.Block($"public static bool IsTerminal{typeParamList}({selfType} self)"))
            {
                checks.WriteStateCheck(writer, Expressions, selfType, "self");
                writer.WriteLine($"return {body};");
            }
        }
        else
        {
            writer.WriteLine($"public static bool IsTerminal{typeParamList}({selfType} self) => {body};");
        }
        writer.WriteLine();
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
        foreach (var cap in capabilities) locals.Add(CSharpSpelling.CapabilityReference(cap));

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

    private void EmitSubjectMark(IndentedCodeWriter writer, bool replay)
    {
        if (Expressions.IsProductionEmit) return;
        writer.WriteLine($"{EmittedTypeNames.VerificationContext}.{(replay ? "ReplayBegins" : "TransitionBegins")}();");
    }

    private void EmitTransitionMethod(
        IndentedCodeWriter writer,
        CoreOperation operation,
        TransitionEntry entry,
        string selfType,
        string typeParamList,
        IReadOnlyList<FieldDecl> fields,
        StateAccess state,
        string errorType,
        IReadOnlyList<string> capabilities,
        IReadOnlyDictionary<string, string> renames,
        EmitContext? context,
        bool decorated,
        UnionDecl? stateUnion)
    {
        var creation = operation.Kind == CoreOperationKind.Creation;

        var arguments = TransitionSurface.EntryArguments(entry, capabilities).ToList();
        string Parameter(ParamDecl p)
        {
            var tagAttrs = Common.EmitParameterTagAttributes(p.Tags, context?.TagDecls);
            var paramType = Common.ResolveType(p.Type, context, n => Respell(renames, n));
            return $"{tagAttrs}{paramType} {CSharpSpelling.EscapeCSharpIdentifier(p.Name)}";
        }
        var parameters = arguments.Select(argument => argument.Kind switch
        {
            TransitionSurface.EntryArgumentKind.State => $"{selfType} {TransitionSurface.StateParameterName}",
            TransitionSurface.EntryArgumentKind.Parameter => Parameter(entry.Params[argument.Index]),
            _ => CommonEmitter.CapabilityParameter(capabilities[argument.Index]),
        }).ToList();

        var paramStr = string.Join(", ", parameters);
        var result = $"{EmittedTypeNames.Result}<{selfType}, {errorType}>";

        var access = decorated ? "internal" : "public";
        if (_entryChecks is { } checks)
        {
            var args = arguments.Select(argument => EntryArgumentReference(entry, capabilities, argument));
            using (writer.Block($"{access} static {result} {entry.Name}{typeParamList}({paramStr})"))
            {
                if (!creation)
                    checks.WriteStateCheck(writer, Expressions, selfType, "self");
                WriteParamChecks(writer, entry.Params);
                writer.WriteLine($"return {BodyName(entry.Name)}{typeParamList}({string.Join(", ", args)});");
            }
            writer.WriteLine();
            access = "internal";
        }
        var methodName = _entryChecks is null ? entry.Name : BodyName(entry.Name);
        using (writer.Block($"{access} static {result} {methodName}{typeParamList}({paramStr})"))
        {
            writer.WriteRendered(CommonEmitter.EmitInstantParameterNormalization(entry.Params, writer.CurrentIndent));
            writer.WriteRendered(CommonEmitter.EmitCapabilityInstantNormalization(capabilities, writer.CurrentIndent));
            EmitSubjectMark(writer, replay: false);
            var recorded = Enumerable.Repeat("self", creation ? 0 : 1).Concat(entry.Params.Select(p => CSharpSpelling.EscapeCSharpIdentifier(p.Name)));
            WriteFramed(writer, result, recorded, $"{selfType}, {errorType}", () =>
            {
                if (creation)
                    EmitCreationChain(writer, operation, entry, fields, state, selfType, errorType, stateUnion);
                else if (operation.Delegation is { } delegation)
                    EmitDelegatingEntry(writer, operation, delegation, entry, fields, state, selfType, errorType, stateUnion);
                else
                    EmitArmSwitch(writer, operation, entry, fields, state, selfType, errorType, stateUnion);
            });
        }
        writer.WriteLine();
        EmitCan(writer, entry, typeParamList, paramStr, capabilities);
    }

    /// <summary>Writes the switch over the state that takes the operation's arms in order, then the sources its
    /// <c>otherwise</c> rejects, then refuses every other state.</summary>
    private void EmitArmSwitch(
        IndentedCodeWriter writer, CoreOperation operation, TransitionEntry entry, IReadOnlyList<FieldDecl> fields,
        StateAccess state, string selfType, string errorType, UnionDecl? stateUnion)
    {
        writer.WriteLine($"return {state.Read} switch");
        using var block = writer.Block(closingSuffix: ";");
        var closedAll = false;
        foreach (var arms in operation.Arms.GroupBy(arm => arm.ArrowIndex))
        {
            if (closedAll)
                break;
            var arrow = entry.Arrows[arms.Key];
            var success = Success(arrow, fields, state, selfType, entry: entry, stateUnion: stateUnion);
            var guard = arrow.Guard is { } written ? $" when ({Guard(written)})" : "";
            var position = -1;
            foreach (var arm in arms)
            {
                position++;
                if (arm.Shadowed || arm.SourceCase is null)
                    continue;
                // `_` (#744, a whole record's one state) leaves every state.
                var any = arm.SourceCase == TransitionChains.Any;
                var pattern = any ? "_" : ArmPattern(state, arm, arrow, position, stateUnion);
                if (arrow.Checks.Count > 0)
                {
                    writer.WriteRenderedLine($"{pattern}{guard} =>");
                    using (writer.Indent())
                        WriteOutcome(writer, arrow, success, selfType, errorType);
                }
                else
                {
                    writer.WriteRenderedText($"{pattern}{guard} => ");
                    WriteOutcome(writer, arrow, success, selfType, errorType);
                }
                writer.WriteLine(",");
                closedAll |= any && arrow.Guard is null;
            }
        }

        if (operation.OtherwiseRejects is not null && entry.OtherwiseRejects is { } otherwise)
            foreach (var source in operation.OtherwiseSources)
            {
                var any = source == TransitionChains.Any;
                writer.WriteRenderedLine($"{(any ? "_" : StatePattern(state, source, stateUnion))} => {Rejected(otherwise, selfType, errorType)},");
                closedAll |= any;
            }

        if (!closedAll)
            writer.WriteLine($"_ => {EmittedTypeNames.Result}.Error<{selfType}, {errorType}>(new {errorType}.NotAllowed({state.Read}, \"{entry.Name}\")),");
    }

    /// <summary>Writes a decorated transition: the union's transition moves the state field first, and a refusal or
    /// rejection there is the operation's.</summary>
    private void EmitDelegatingEntry(
        IndentedCodeWriter writer, CoreOperation operation, CoreDelegation delegation, TransitionEntry entry,
        IReadOnlyList<FieldDecl> fields, StateAccess state, string selfType, string errorType, UnionDecl? stateUnion)
    {
        var generic = state.Type.IndexOf('<');
        var unionTransitions = (generic < 0 ? state.Type : state.Type[..generic]) + "Transitions";
        var instance = generic < 0 ? "" : state.Type[generic..];
        var args = delegation.Call.Arguments.Select((argument, index) => index == 0
            ? state.Read
            : argument switch
            {
                CoreLocalRef { Local: var parameter } => CSharpSpelling.EscapeCSharpIdentifier(parameter.SourceName),
                CoreCapabilityRef { Name: var capability } => CSharpSpelling.CapabilityReference(capability),
                _ => throw new InvalidOperationException($"'{entry.Name}' delegates an argument that is neither a parameter nor a capability"),
            });
        var lends = _unionLends;
        var unionChannel = lends ? errorType : $"{EmittedTypeNames.TransitionRejection}<{state.Type}, {EmittedTypeNames.NoRejection}>";
        var passedOn = lends
            ? "__moved.Error"
            : $"new {errorType}.NotAllowed({state.Read}, \"{entry.Name}\")";
        writer.WriteLine($"{EmittedTypeNames.Result}<{state.Type}, {unionChannel}> __moved = {unionTransitions}.{delegation.Call.Name}{instance}({string.Join(", ", args)});");
        writer.WriteLine($"if (!__moved.IsOk) return {EmittedTypeNames.Result}.Error<{selfType}, {errorType}>({passedOn});");
        // Every arrow carries the shape's clauses alike.
        var own = entry.Arrows[operation.Arms[0].ArrowIndex];
        writer.Write("return ");
        WriteOutcome(writer, own, Success(own, fields, state, selfType, movedTo: "__moved.Value", entry: entry, stateUnion: stateUnion), selfType, errorType);
        writer.WriteLine(";");
    }

    /// <summary>Writes a creation: its arms are tried in order, and the first whose guard holds builds the state.</summary>
    private void EmitCreationChain(
        IndentedCodeWriter writer, CoreOperation operation, TransitionEntry entry, IReadOnlyList<FieldDecl> fields,
        StateAccess state, string selfType, string errorType, UnionDecl? stateUnion)
    {
        writer.Write("return ");
        foreach (var arm in operation.Arms)
        {
            var arrow = entry.Arrows[arm.ArrowIndex];
            var success = Success(arrow, fields, state, selfType, entry: entry, stateUnion: stateUnion);
            if (arm.Guard is null)
            {
                WriteOutcome(writer, arrow, success, selfType, errorType);
                writer.WriteLine(";");
                return;
            }
            writer.WriteRenderedLine($"({Guard(arrow.Guard!)})");
            using (writer.Indent())
            {
                writer.Write("? (");
                using (writer.Indent())
                    WriteOutcome(writer, arrow, success, selfType, errorType);
                writer.WriteLine(")");
                writer.Write(": ");
            }
        }
        writer.WriteRenderedLine(operation.OtherwiseRejects is not null && entry.OtherwiseRejects is { } otherwise
            ? $"{Rejected(otherwise, selfType, errorType)};"
            : $"throw new global::System.InvalidOperationException(\"transition '{entry.Name}' has no arrow whose guard holds\");");
    }

    private string Rejected(AstNode otherwise, string selfType, string errorType)
    {
        if (Expressions.IsProductionEmit)
            return $"{EmittedTypeNames.Result}.Error<{selfType}, {errorType}>(new {errorType}.Rejected({RejectionValue(otherwise)}))";
        var id = OutcomeId(otherwise, BranchSiteKind.Otherwise);
        return $"(((__line = {(_otherwiseLocation ?? otherwise.Location).Line}) >= 0 && {EmittedTypeNames.VerificationContext}.RecordBranchTaken({id}, 0)) ? {EmittedTypeNames.Result}.Error<{selfType}, {errorType}>(new {errorType}.Rejected({RejectionValue(otherwise)})) : throw new global::System.InvalidOperationException())";
    }

    private string LineValue(string value, SourceLocation at) =>
        Expressions.IsProductionEmit
            ? value
            : $"((__line = {at.Line}) >= 0 ? {value} : throw new global::System.InvalidOperationException())";

    private string Success(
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
                    ? Expressions.EmitAtCheckedSlot(targetVariant, slot)
                    : Expressions.Emit(targetVariant)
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
            List<ExpressionEmitSession.WithPath> paths = [.. group.Select(update => ExpressionEmitSession.PathOf(
                update, slot => LineValue(Expressions.EmitCoerced(update.Value, slot?.Type), update.Value.Location)))];
            if (paths.Count > 1 && ExpressionEmitSession.SharesAField(paths, 0))
            {
                updates.Add(Expressions.EmitSharedField("self", fields, paths));
                continue;
            }
            foreach (var update in group)
            {
                var fieldType = Expressions.ResolveFieldPathType(fields, update.Path);
                var value = LineValue(Expressions.EmitCoerced(update.Value, fieldType), update.Value.Location);
                updates.Add(update.Path.Count == 1
                    ? $"{update.Path[0]} = {value}"
                    : Expressions.BuildDeepWith("self", fields, update.Path, value));
            }
        }
        if (updates.Count == 0)
            return "self";
        // A C# `with` runs no check, so a checked record re-runs them (§3.6).
        var built = $"self with {{ {string.Join(", ", updates)} }}";
        return _ownerChecked ? $"({built}).__Rechecked()" : built;
    }

    /// <summary>Writes the value an arrow gives, continuing the current line; a line it breaks continues at the
    /// writer's level.</summary>
    private void WriteOutcome(
        IndentedCodeWriter writer, TransitionArrow arrow, string success, string selfType, string errorType)
    {
        if (Expressions.IsProductionEmit)
        {
            WriteArrowValue(writer, arrow, success, selfType, errorType);
            return;
        }
        var arrowId = OutcomeId(arrow, BranchSiteKind.Arrow);
        var at = arrow.Inherited && _projectedArrow is { } projection ? projection.Location : arrow.Location;
        writer.Write($"(((__line = {at.Line}) >= 0 && {EmittedTypeNames.VerificationContext}.RecordBranchTaken({arrowId}, 0)) ? ");
        WriteArrowValue(writer, arrow, success, selfType, errorType);
        writer.Write(" : throw new global::System.InvalidOperationException())");
    }

    private void WriteArrowValue(IndentedCodeWriter writer, TransitionArrow arrow, string success, string selfType, string errorType)
    {
        foreach (var check in arrow.Checks)
        {
            var condition = Check(check.Condition);
            var rejection = RejectionValue(check.RejectsExpr);

            if (check.Because is not null)
                writer.WriteLine($"// {SingleLineComment(check.Because)}");
            writer.WriteRenderedLine($"!({condition})");
            using (writer.Indent())
            {
                writer.WriteRenderedLine($"? {EmittedTypeNames.Result}.Error<{selfType}, {errorType}>(new {errorType}.Rejected({rejection}))");
                writer.WriteLine(":");
            }
        }
        writer.WriteRenderedText($"{EmittedTypeNames.Result}.Ok<{selfType}, {errorType}>({success})");
    }

    private static string SingleLineComment(string text) =>
        text.Replace("\r\n", " ").Replace('\r', ' ').Replace('\n', ' ').TrimEnd();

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

    private string QualifyTargetVariant(AstNode targetVariant, string statusUnionType)
    {
        return targetVariant switch
        {
            IdentifierExpr id => $"{statusUnionType}.{id.Name}",
            CallExpr { Target: IdentifierExpr id } call =>
                $"{statusUnionType}.{id.Name}({Expressions.EmitVariantArguments(call, $"{statusUnionType}.{id.Name}")})",
            _ => Expressions.Emit(targetVariant)
        };
    }

}
