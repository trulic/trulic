using Trulic.Compiler.Analysis;
using Trulic.Compiler.CoreIr;
using Trulic.Compiler.Hir;
using Trulic.Compiler.Lowering;
using Trulic.Compiler.Naming;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.CodeGen;

/// <summary>Writes the static class a <c>transitions</c> block lowers to. The block's <see cref="CoreStateMachine"/>
/// decides each operation's method: its kind, the arms its switch takes in order (an arm an earlier arm
/// shadows takes none), the sources its <c>otherwise</c> rejects, and the union transition a decorated operation
/// delegates to. Its fact dispatches decide the cases of each <c>Apply</c> and the arms each case takes. Each arm's
/// source test, guard, checks and next state, and each fact's head, are written from its core IR.</summary>
internal sealed class TransitionEmitSession
{
    private readonly CodeGenSession _session;
    private CommonEmitContext Common => _session.Common;
    private ExpressionEmitSession Expressions => _session.Expressions;
    private BranchTableSession Branches => _session.Branches;

    internal TransitionEmitSession(CodeGenSession session) => _session = session;

    internal string Emit(BoundRecordDecl record, EmitContext? context = null,
        IReadOnlyDictionary<string, IReadOnlyList<string>>? calleeCapabilities = null,
        IReadOnlyDictionary<string, string>? declarationTypeParameterNames = null,
        BoundTypeDeclaration? stateUnion = null)
    {
        var outer = _ownerChecked;
        var outerVerifies = _ownerVerifies;
        _ownerChecked = record.Checks.Length > 0;
        _ownerVerifies = OwnerVerifies(record);
        try
        {
            return EmitCore(record.Name, record.TypeParameters, record.Fields, record.Transitions, context,
                calleeCapabilities,
                declarationTypeParameterNames ?? GenericParameterEmission.For(record, emitsParsers: true),
                stateUnion);
        }
        finally
        {
            _ownerChecked = outer;
            _ownerVerifies = outerVerifies;
        }
    }

    internal (string NestedTransitions, string PublicForwarding) EmitPair(
        BoundRecordDecl record, EmitContext? context = null,
        IReadOnlyDictionary<string, IReadOnlyList<string>>? calleeCapabilities = null,
        IReadOnlyDictionary<string, string>? declarationTypeParameterNames = null,
        BoundTypeDeclaration? stateUnion = null)
    {
        var gp = declarationTypeParameterNames ?? GenericParameterEmission.For(record, emitsParsers: true);
        var nested = EmitNested(record.Name, record.TypeParameters, record.Fields, record.Transitions,
            record.Checks.Length > 0, OwnerVerifies(record), context, calleeCapabilities, gp, stateUnion);
        var forwarding = EmitForwarding(record.Name, record.TypeParameters, record.Fields, record.Transitions,
            context, gp, stateUnion);
        return (nested, forwarding);
    }

    internal (string NestedTransitions, string PublicForwarding) EmitPair(
        BoundUnionDecl union, EmitContext? context = null,
        IReadOnlyDictionary<string, IReadOnlyList<string>>? calleeCapabilities = null)
    {
        var gp = GenericParameterEmission.For(union);
        var stateUnion = _session.Core!.Source.TypeDeclarationOf(union);
        var nested = EmitNested(union.Name, union.TypeParameters, [], union.Transitions,
            ownerChecked: false, OwnerVerifies(union), context, calleeCapabilities, gp, stateUnion);
        var forwarding = EmitForwarding(union.Name, union.TypeParameters, [], union.Transitions,
            context, gp, stateUnion);
        return (nested, forwarding);
    }

    private string EmitNested(
        string declName,
        IReadOnlyList<string> typeParams,
        System.Collections.Immutable.ImmutableArray<BoundField> fields,
        BoundTransitions? transitions,
        bool ownerChecked,
        bool ownerVerifies,
        EmitContext? context,
        IReadOnlyDictionary<string, IReadOnlyList<string>>? calleeCapabilities,
        IReadOnlyDictionary<string, string> declarationTypeParameterNames,
        BoundTypeDeclaration? stateUnion)
    {
        if (transitions is null) return "";
        var outerChecked = _ownerChecked;
        var outerVerifies = _ownerVerifies;
        var outerInside = _emittingInsideOwner;
        _ownerChecked = ownerChecked;
        _ownerVerifies = ownerVerifies;
        _emittingInsideOwner = true;
        try
        {
            using var ownerScope = Expressions.InTransitionOwner(Expressions.EmittingModuleName, declName);
            var body = EmitCore(declName, typeParams, fields, transitions, context, calleeCapabilities,
                declarationTypeParameterNames, stateUnion, baseIndent: 2);
            var writer = new IndentedCodeWriter(level: 1);
            writer.WriteLine(CommonEmitter.CoverageExclusionAttribute);
            writer.WriteLine("[global::System.ComponentModel.EditorBrowsable(global::System.ComponentModel.EditorBrowsableState.Never)]");
            writer.WriteLine("internal static class __Transitions");
            using (writer.Block())
                writer.WriteRendered(body);
            return writer.ToString();
        }
        finally
        {
            _ownerChecked = outerChecked;
            _ownerVerifies = outerVerifies;
            _emittingInsideOwner = outerInside;
        }
    }

    private string EmitForwarding(
        string declName,
        IReadOnlyList<string> typeParams,
        System.Collections.Immutable.ImmutableArray<BoundField> fields,
        BoundTransitions? transitions,
        EmitContext? context,
        IReadOnlyDictionary<string, string> declarationTypeParameterNames,
        BoundTypeDeclaration? stateUnion)
    {
        if (transitions is null) return "";
        var writer = new IndentedCodeWriter(level: 1);
        var machine = MachineOf(declName);
        var statusField = transitions.TargetField;
        var capabilities = transitions.CapabilitiesInForce;
        var operations = OperationsOf(machine, transitions);
        var decorated = _session.FoldDecorations && transitions.Decorated;

        foreach (var (operation, entry) in operations)
        {
            var renames = RenamedTypeParams(typeParams, entry, capabilities, declarationTypeParameterNames);
            var typeParamList = TypeParameterList(typeParams, renames);
            var selfType = declName + typeParamList;
            var state = StateOf(selfType, fields, statusField);
            var errorType = ChannelTypeOf(transitions, state.Type);
            var arguments = TransitionSurface.EntryArguments(entry.IsCreation, entry.Parameters.Length, capabilities.Length).ToList();
            string Parameter(BoundParameter p)
            {
                var tagAttrs = Common.EmitParameterTagAttributes(p.Tags);
                var paramType = Common.ResolveType(p.Type, context, n => Respell(renames, n));
                return $"{tagAttrs}{paramType} {CSharpSpelling.EscapeCSharpIdentifier(p.Name)}";
            }
            var parameters = arguments.Select(argument => argument.Kind switch
            {
                TransitionSurface.EntryArgumentKind.State => $"{selfType} {TransitionSurface.StateParameterName}",
                TransitionSurface.EntryArgumentKind.Parameter => Parameter(entry.Parameters[argument.Index]),
                _ => CommonEmitter.CapabilityParameter(capabilities[argument.Index]),
            }).ToList();
            var callArgs = arguments.Select(argument => EntryArgumentReference(entry, capabilities, argument)).ToList();
            var paramStr = string.Join(", ", parameters);
            var callArgStr = string.Join(", ", callArgs);
            var successType = OutcomeType(selfType, entry.Emits);
            var result = $"{EmittedTypeNames.Result}<{successType}, {errorType}>";
            var access = decorated ? "internal" : "public";
            var target = $"{OwnerSpelling(selfType)}.__Transitions";
            var key = entry.GuideKey(transitions);
            _session.MarkRule(writer, declName, key);
            EmitRunWrapper(writer, entry, access, result, typeParamList, paramStr, callArgStr);
            using (writer.Block($"{(entry.Emits ? "internal" : access)} static {result} {RunName(entry)}{typeParamList}({WithEmitter(entry, paramStr, EmitParameter(selfType))})"))
            {
                if (!entry.IsCreation)
                    writer.WriteLine($"{EmittedTypeNames.HostInput}.Require(self, nameof(self));");
                Expressions.WriteHostArguments(writer, entry.Parameters, capabilities);
                writer.WriteLine($"return {target}.{RunName(entry)}({WithEmitter(entry, callArgStr, "__emit")});");
            }
            _session.MarkRule(writer, declName, key, question: true);
            EmitCan(writer, entry, typeParamList, paramStr, capabilities);
            writer.WriteLine();
        }

        var plan = TransitionSurface.PlanOf(typeParams, transitions);
        if (plan.IsTerminal)
        {
            var typeParamList = GenericParameterEmission.TypeParameterList(typeParams, declarationTypeParameterNames);
            var selfType = declName + typeParamList;
            using (writer.Block($"public static bool IsTerminal{typeParamList}({selfType} self)"))
            {
                writer.WriteLine($"{EmittedTypeNames.HostInput}.Require(self, nameof(self));");
                writer.WriteLine($"return {OwnerSpelling(selfType)}.__Transitions.IsTerminal(self);");
            }
            writer.WriteLine();
        }

        string? seed = null;
        if (plan.InitialRecord && machine.Init is { Record: CoreRecord })
        {
            seed = "Initial";
            writer.WriteLine("/// <summary>The record the block's <c>init</c> seeds.</summary>");
            writer.WriteLine($"public static {declName} Initial => {OwnerSpelling(declName)}.__Transitions.Initial;");
            writer.WriteLine();
        }
        else if (plan.SeedState && transitions.StartState is { } initState)
        {
            seed = $"{OwnerSpelling(declName)}.{initState}";
        }

        if (plan.Commands)
        {
            var state = StateOf(declName, fields, statusField);
            var channel = ChannelTypeOf(transitions, state.Type);
            var commandType = declName + "." + CommandUnion;
            var applyParams = new List<string> { $"{declName} self", $"{commandType} command" };
            applyParams.AddRange(capabilities.Select(CommonEmitter.CapabilityParameter));
            var applyArgs = new List<string> { "self", "command" };
            applyArgs.AddRange(capabilities.Select(CSharpSpelling.CapabilityReference));
            var target = $"{OwnerSpelling(declName)}.__Transitions";
            writer.WriteLine("/// <summary>Runs the transition <paramref name=\"command\"/> names on <paramref name=\"self\"/>.</summary>");
            using (writer.Block($"public static {EmittedTypeNames.Result}<{OutcomeType(declName, operations.Any(c => c.Entry.Emits))}, {channel}> Apply({string.Join(", ", applyParams)})"))
            {
                writer.WriteLine($"{EmittedTypeNames.HostInput}.Require(self, nameof(self));");
                writer.WriteLine($"{EmittedTypeNames.HostInput}.Require(command, nameof(command));");
                ExpressionEmitSession.WriteHostCapabilities(writer, capabilities);
                writer.WriteLine($"return {target}.Apply({string.Join(", ", applyArgs)});");
            }
            writer.WriteLine();
            if (seed is not null || plan.CommandReplay)
            {
                var replayParams = new List<string> { $"{EmittedFrameworkTypeNames.IEnumerable}<{commandType}> commands" };
                replayParams.AddRange(capabilities.Select(CommonEmitter.CapabilityParameter));
                var replayArgs = new List<string> { "commands" };
                replayArgs.AddRange(capabilities.Select(CSharpSpelling.CapabilityReference));
                writer.WriteLine($"public static {EmittedTypeNames.Result}<{declName}, {channel}> Replay({string.Join(", ", replayParams)}) => {target}.Replay({string.Join(", ", replayArgs)});");
                writer.WriteLine();
            }
        }

        if (plan.Facts)
        {
            var target = $"{OwnerSpelling(declName)}.__Transitions";
            foreach (var (_, group) in FactsOf(machine, transitions))
            {
                var eventType = Expressions.ResolveBaseType(group.Union);
                var errorType = FactErrorOf(group);
                var stepType = errorType is null ? declName : $"{EmittedTypeNames.Result}<{declName}, {errorType}>";
                var live = FactResultType(declName, group);
                var result = errorType is null ? live : $"{EmittedTypeNames.Result}<{live}, {errorType}>";
                writer.WriteLine("/// <summary>Takes the fact <paramref name=\"event\"/> into <paramref name=\"self\"/>.</summary>");
                using (writer.Block($"public static {result} Apply({declName}{(group.CanCreate ? "?" : "")} self, {eventType} @event)"))
                {
                    if (!group.CanCreate) writer.WriteLine($"{EmittedTypeNames.HostInput}.Require(self, nameof(self));");
                    writer.WriteLine($"{EmittedTypeNames.HostInput}.Require(@event, nameof(@event));");
                    writer.WriteLine($"return {target}.Apply(self, @event);");
                }
                using (writer.Block($"public static {stepType} Replay({declName} state, {EmittedFrameworkTypeNames.IEnumerable}<{eventType}> events)"))
                {
                    writer.WriteLine($"{EmittedTypeNames.HostInput}.Require(state, nameof(state));");
                    writer.WriteLine($"return {target}.Replay(state, events);");
                }
                if (seed is not null)
                    writer.WriteLine($"public static {stepType} Replay({EmittedFrameworkTypeNames.IEnumerable}<{eventType}> events) => {target}.Replay(events);");
                writer.WriteLine();
            }
        }

        return writer.ToString();
    }

    private bool _emittingInsideOwner;

    private bool _ownerVerifies;

    private bool OwnerVerifies(BoundDecl owner) =>
        Expressions.EmittingModuleName is not null && Expressions.DeclarationVerifies(owner);

    private bool _ownerChecked;

    internal string Emit(BoundUnionDecl union, EmitContext? context = null,
        IReadOnlyDictionary<string, IReadOnlyList<string>>? calleeCapabilities = null)
    {
        var outerVerifies = _ownerVerifies;
        _ownerVerifies = OwnerVerifies(union);
        try
        {
            return EmitCore(union.Name, union.TypeParameters, [], union.Transitions, context,
                calleeCapabilities,
                GenericParameterEmission.For(union),
                _session.Core!.Source.TypeDeclarationOf(union));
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

    private sealed record CommandEntry(
        object Key,
        string Name,
        bool IsCreation,
        System.Collections.Immutable.ImmutableArray<BoundParameter> Parameters,
        System.Collections.Immutable.ImmutableArray<BoundTransitionArrow> Arrows,
        BoundExpr? OtherwiseRejects)
    {
        public string GuideKey(BoundTransitions block) => Key is BoundTransitionEntry entry
            ? block.CommandKey(entry) : block.CommandKey((BoundLentTransition)Key);

        public bool Emits => Key is BoundTransitionEntry { Emits: true } or BoundLentTransition { Emits: true };
        public bool UnionEmits => Key is BoundLentTransition { UnionEmits: true };
    }

    internal static string OutcomeType(string state, bool emits) =>
        emits ? $"{EmittedTypeNames.DomainOutcome}<{state}>" : state;

    private static string FactResultType(string state, BoundHandlesGroup group) =>
        OutcomeType(group.CanCreate ? state + "?" : state, group.ReturnsOutcome);

    private static string StateOnly(bool emits) => emits ? ".Map(static __outcome => __outcome.Result)" : "";

    private static string RunName(CommandEntry entry) => RunName(entry.Name, entry.Emits);

    private static string RunName(string name, bool emits) => emits ? "__Run" + name : name;

    private static string EmitParameter(string state) => $"global::System.Func<{state}, bool> __emit";

    private static string WithEmitter(CommandEntry entry, string args, string emitter = "static _ => true") =>
        !entry.Emits ? args : args.Length == 0 ? emitter : emitter + ", " + args;

    private string CommandCall(CommandEntry entry, IEnumerable<string> arguments)
    {
        var args = string.Join(", ", arguments);
        return _entryChecks is null
            ? $"{entry.Name}({args})"
            : $"{BodyName(entry.Name)}({WithEmitter(entry, args)})";
    }

    private static void EmitRunWrapper(IndentedCodeWriter writer, CommandEntry entry, string access, string result,
        string types, string parameters, string arguments)
    {
        if (entry.Emits)
            writer.WriteLine($"{access} static {result} {entry.Name}{types}({parameters}) => {RunName(entry)}{types}({WithEmitter(entry, arguments)});");
    }

    private string WithEvents(CommandEntry entry, CoreTransitionArm arm, string success, string result)
    {
        if (!entry.Emits) return success;
        var events = arm.Events.Select(value => LineValue(Expressions.EventValue(value), value.Origin.Location));
        if (entry.UnionEmits)
            return $"new {result}({success}, __includeEvents ? [{string.Join(", ", events.Prepend(".. __moved.Value.Intents"))}] : [])";
        return $"new {result}(__next = {success}, __emit(__next) ? [{string.Join(", ", events)}] : [])";
    }

    private static List<CommandEntry> CommandEntries(BoundTransitions block) => block.Decorating
        ? [.. block.Lent.Select(lent => new CommandEntry(lent, lent.Name, false, lent.BoundParameters, [], null))]
        : [.. block.Entries.Select(entry => new CommandEntry(entry, entry.Name, entry.IsCreation, entry.Parameters, entry.Arrows, entry.OtherwiseRejects))];

    private EntryChecks? EntryChecksOf(IReadOnlyList<string> typeParams, BoundTransitions transitions)
    {
        var commands = CommandEntries(transitions).Any(entry => CheckedParams(entry.Parameters).Count > 0);
        var facts = transitions.Handles.Any(group =>
            Expressions.TypeAnalysis is not null && group.Union.Type is { } union && Expressions.CarriesChecks(union));
        return _ownerVerifies || commands || facts
            ? new EntryChecks(typeParams.Count, _ownerVerifies, commands)
            : null;
    }

    private List<(BoundParameter Param, BoundType Type, bool AtRunTime)> CheckedParams(
        System.Collections.Immutable.ImmutableArray<BoundParameter> parameters)
    {
        var found = new List<(BoundParameter, BoundType, bool)>();
        if (Expressions.TypeAnalysis is null)
            return found;
        foreach (var parameter in parameters)
        {
            if (parameter.Type.Type is not { } type)
                continue;
            if (Expressions.CarriesRuntimeChecks(type))
                found.Add((parameter, type, true));
            else if (Expressions.CarriesChecks(type))
                found.Add((parameter, type, false));
        }
        return found;
    }

    private void WriteParamChecks(IndentedCodeWriter writer, System.Collections.Immutable.ImmutableArray<BoundParameter> parameters) =>
        writer.WriteRendered(string.Concat(CheckedParams(parameters).Select(entry =>
            entry.AtRunTime
                ? ExpressionEmitSession.RuntimeEntryWalk(CSharpSpelling.EscapeCSharpIdentifier(entry.Param.Name), writer.CurrentIndent)
                : Expressions.EntryWalk(entry.Type, CSharpSpelling.EscapeCSharpIdentifier(entry.Param.Name), writer.CurrentIndent))));

    internal string AuthorErrorOf(BoundTransitions transitions)
    {
        var analysis = EmittingAnalysis();
        return transitions.ErrorIn(analysis) is { } error
            ? ErrorTypeName(error, analysis)
            : EmittedTypeNames.NoRejection;
    }

    internal string? FactErrorOf(BoundHandlesGroup group)
    {
        var analysis = EmittingAnalysis();
        return group.ErrorIn(analysis) is { } error ? ErrorTypeName(error, analysis) : null;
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

    /// <summary>The value a check or an <c>otherwise</c> rejects with. The arms of one arrow share its checks, so each is
    /// written once.</summary>
    private string RejectionValue(CoreExpr payload)
    {
        if (_rejections is null)
            return Expressions.RejectionValue(payload);
        var key = (payload.Origin.Location, payload.Origin.End);
        if (!_rejections.TryGetValue(key, out var written))
            _rejections[key] = written = Expressions.RejectionValue(payload);
        return written;
    }

    private Dictionary<(SourceLocation, SourceLocation?), string>? _rejections;

    internal string ChannelTypeOf(BoundTransitions transitions, string stateType) =>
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
    private static List<(CoreOperation Operation, CommandEntry Entry)> OperationsOf(CoreStateMachine machine, BoundTransitions block)
    {
        var entries = CommandEntries(block);
        if (machine.Operations.Length != entries.Count)
            throw new InvalidOperationException(
                $"the transitions of '{machine.Owner}' lower to {machine.Operations.Length} operations for {entries.Count} entries");
        var paired = new List<(CoreOperation, CommandEntry)>(entries.Count);
        for (var i = 0; i < entries.Count; i++)
        {
            var operation = machine.Operations[i];
            var entry = entries[i];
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
        System.Collections.Immutable.ImmutableArray<BoundField> fields,
        BoundTransitions? transitions,
        EmitContext? context,
        IReadOnlyDictionary<string, IReadOnlyList<string>>? calleeCapabilities,
        IReadOnlyDictionary<string, string> declarationTypeParameterNames,
        BoundTypeDeclaration? stateUnion,
        int baseIndent = 1)
    {
        if (transitions is null) return "";

        var writer = new IndentedCodeWriter(level: baseIndent);
        var machine = MachineOf(declName);
        var outerChecks = _entryChecks;
        var outerLends = _unionLends;
        _entryChecks = EntryChecksOf(typeParams, transitions);
        _unionLends = transitions.Decorating
            && transitions.LentErrorIn(EmittingAnalysis()) is { } lent
            && transitions.ErrorIn(EmittingAnalysis()) is { } own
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
    private string[] _reserved = [];
    private EmitContext? _context;

    /// <summary>The context one operation's values are written in: its locals named, its state read as
    /// <c>self</c>.</summary>
    private Both OperationBody(IndentedCodeWriter writer, CoreOperation operation, CoreNode root, IEnumerable<string>? reserved = null)
    {
        var body = Expressions.InBody(CoreLocalNames.ForOperation(
            new CoreEmitContext(_session.Core!, writer, _context), operation.Locals, [root], reserved ?? _reserved));
        var state = operation.State is { } local
            ? Expressions.ReadingLocals([new KeyValuePair<CoreLocal, string>(local, TransitionSurface.StateParameterName)])
            : null;
        return new Both(body, state);
    }

    private sealed class Both(IDisposable first, IDisposable? second) : IDisposable
    {
        public void Dispose()
        {
            second?.Dispose();
            first.Dispose();
        }
    }
    private string? _coverageOwner;
    private bool _outerTracking;
    private Dictionary<object, int>? _outcomeIds;
    private Dictionary<(SourceLocation, SourceLocation?, bool), string>? _conditions;

    private string Guard(CoreExpr condition) => Condition(condition, check: false);
    private string Check(CoreExpr condition) => Condition(condition, check: true);

    /// <summary>A guard or a check's condition. The arms of one arrow share its guard and its checks, so each is
    /// written, and its branch site recorded, once.</summary>
    private string Condition(CoreExpr condition, bool check)
    {
        var key = (condition.Origin.Location, condition.Origin.End, check);
        if (_conditions!.TryGetValue(key, out var emitted)) return emitted;
        var inner = Expressions.CoreGuard(condition, check ? BranchSiteKind.Check : BranchSiteKind.Guard);
        emitted = _session.IsProductionEmit
            ? inner
            : $"((__line = {condition.Origin.Location.Line}) >= 0 && ({inner}))";
        _conditions.Add(key, emitted);
        return emitted;
    }

    /// <summary>The branch id of the arrow or <c>otherwise</c> <paramref name="node"/>, recorded once per owner at
    /// <paramref name="site"/>.</summary>
    private int OutcomeId(object node, CoreOrigin site, BranchSiteKind kind)
    {
        if (_outcomeIds!.TryGetValue(node, out var id)) return id;
        id = Expressions.RecordTransitionOutcome(site.Location, site.End, kind);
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

    private void BeginOwner(string target, CoreStateMachine machine)
    {
        _coverageOwner = target;
        _machine = machine;
        _outcomeIds = new Dictionary<object, int>(CoreIr.Evaluation.CoreInterpreter.ReferenceComparer<object>.Instance);
        _conditions = new Dictionary<(SourceLocation, SourceLocation?, bool), string>();
        _rejections = [];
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
        _machine = null;
        _outcomeIds = null;
        _conditions = null;
        _rejections = null;
    }

    private CoreStateMachine? _machine;

    private void EmitBlock(
        IndentedCodeWriter writer,
        CoreStateMachine machine,
        string declName,
        IReadOnlyList<string> typeParams,
        System.Collections.Immutable.ImmutableArray<BoundField> fields,
        BoundTransitions trans,
        EmitContext? context,
        IReadOnlyDictionary<string, IReadOnlyList<string>>? calleeCapabilities,
        IReadOnlyDictionary<string, string> declarationTypeParameterNames,
        BoundTypeDeclaration? stateUnion)
    {
        var statusField = trans.TargetField;
        var capabilities = trans.CapabilitiesInForce;
        var operations = OperationsOf(machine, trans);
        _reserved = CoreLocalNames.MachineReserved(machine, typeParams);
        _context = context;
        foreach (var (operation, entry) in operations)
        {
            var renames = _emittingInsideOwner
                ? declarationTypeParameterNames
                : RenamedTypeParams(typeParams, entry, capabilities, declarationTypeParameterNames);
            var enclosingTypeParamList = TypeParameterList(typeParams, renames);
            var methodTypeParamList = _emittingInsideOwner ? "" : enclosingTypeParamList;
            var selfType = declName + enclosingTypeParamList;
            var state = StateOf(selfType, fields, statusField);
            var errorType = ChannelTypeOf(trans, state.Type);
            var target = CoreStateMachine.TargetOf(machine, operation);
            BeginOwner(target, machine);
            try
            {
                EmitTransitionMethod(
                    writer, operation, entry, machine.Owner, entry.GuideKey(trans), selfType, methodTypeParamList, fields, state, errorType,
                    capabilities, renames, context, _session.FoldDecorations && trans.Decorated, stateUnion);
            }
            finally
            {
                EndOwner(target);
            }
        }

        var plan = TransitionSurface.PlanOf(typeParams, trans);
        if (plan.IsTerminal)
            EmitIsTerminal(writer, declName, typeParams, declarationTypeParameterNames, fields, trans, stateUnion);

        string? seed = null;
        if (plan.InitialRecord && machine.Init is { Record: CoreRecord record } init)
        {
            seed = "Initial";
            EmitInitial(writer, declName, record, init.Locals, context);
        }
        else if (plan.SeedState && trans.StartState is { } initState)
        {
            seed = $"{OwnerSpelling(declName)}.{initState}";
        }

        if (plan.Commands)
        {
            var state = StateOf(declName, fields, statusField);
            var channel = ChannelTypeOf(trans, state.Type);
            var commandType = declName + "." + CommandUnion;
            EmitApply(writer, declName, channel, commandType, operations, capabilities, state);
            if (seed is not null)
                EmitReplay(writer, declName, channel, commandType, seed, capabilities, operations.Any(c => c.Entry.Emits));
            else if (plan.CommandReplay)
                EmitReplayFromCreation(writer, declName, channel, commandType, operations, capabilities);
        }

        if (plan.Facts)
            foreach (var (dispatch, group) in FactsOf(machine, trans))
            {
                var target = CoreStateMachine.TargetOf(machine, dispatch);
                BeginOwner(target, machine);
                try { EmitFacts(writer, declName, fields, StateOf(declName, fields, statusField), dispatch, group, seed, stateUnion); }
                finally { EndOwner(target); }
            }
    }

    /// <summary>Each fact dispatch of <paramref name="machine"/> with the <c>handles</c> group of
    /// <paramref name="block"/> it lowers.</summary>
    private static List<(CoreFactDispatch Dispatch, BoundHandlesGroup Group)> FactsOf(CoreStateMachine machine, BoundTransitions block)
    {
        if (machine.Facts.Length != block.Handles.Length)
            throw new InvalidOperationException(
                $"the transitions of '{machine.Owner}' lower to {machine.Facts.Length} fact dispatches for {block.Handles.Length} handles groups");
        return [.. machine.Facts.Zip(block.Handles, (dispatch, group) => (dispatch, group))];
    }

    /// <summary>The members of <paramref name="dispatch"/>, each with the fact of <paramref name="group"/> it lowers,
    /// grouped by the case they handle in the order the group first names each case.</summary>
    private static List<List<(CoreFactHandler Handler, BoundTransitionEntry Fact)>> FactCasesOf(CoreFactDispatch dispatch, BoundHandlesGroup group)
    {
        if (dispatch.Handlers.Length != group.Facts.Length)
            throw new InvalidOperationException(
                $"the handles group at {group.Location} lowers to {dispatch.Handlers.Length} handlers for {group.Facts.Length} facts");
        var members = dispatch.Handlers.Zip(group.Facts, (handler, fact) =>
            string.Equals(handler.Operation.Name, fact.Name, StringComparison.Ordinal)
                ? (handler, fact)
                : throw new InvalidOperationException($"the handles group at {group.Location} lowers '{fact.Name}' to '{handler.Operation.Name}'"));
        return [.. members.GroupBy(member => member.fact.Name, StringComparer.Ordinal).Select(@case => @case.ToList())];
    }

    private static string EntryArgumentReference(
        CommandEntry entry, IReadOnlyList<string> capabilities, (TransitionSurface.EntryArgumentKind Kind, int Index) argument) =>
        argument.Kind switch
        {
            TransitionSurface.EntryArgumentKind.State => TransitionSurface.StateParameterName,
            TransitionSurface.EntryArgumentKind.Parameter => CSharpSpelling.EscapeCSharpIdentifier(entry.Parameters[argument.Index].Name),
            _ => CSharpSpelling.CapabilityReference(capabilities[argument.Index]),
        };

    private void EmitInitial(
        IndentedCodeWriter writer, string selfType, CoreRecord record, System.Collections.Immutable.ImmutableArray<CoreLocal> locals,
        EmitContext? context)
    {
        using var body = Expressions.InBody(CoreLocalNames.ForOperation(new CoreEmitContext(_session.Core!, writer, context), locals, [record], []));
        var args = record.Fields.Select(field => $"{CSharpSpelling.EscapeCSharpIdentifier(field.Field!)}: {Expressions.Value(field.Value)}");
        var built = $"new {selfType}({string.Join(", ", args)})";
        if (_ownerChecked)
            built = $"({built}).__Rechecked()";
        writer.WriteLine("/// <summary>The record the block's <c>init</c> seeds.</summary>");
        writer.WriteRenderedLine($"public static {selfType} Initial => {built};");
        writer.WriteLine();
    }

    private void EmitFacts(
        IndentedCodeWriter writer, string selfType, System.Collections.Immutable.ImmutableArray<BoundField> fields, StateAccess state,
        CoreFactDispatch dispatch, BoundHandlesGroup group, string? seed, BoundTypeDeclaration? stateUnion)
    {
        var eventType = Expressions.ResolveBaseType(group.Union);
        var errorType = FactErrorOf(group);
        var stepType = errorType is null ? selfType : $"{EmittedTypeNames.Result}<{selfType}, {errorType}>";
        var live = FactResultType(selfType, group);
        var result = errorType is null ? live : $"{EmittedTypeNames.Result}<{live}, {errorType}>";
        var body = group.ReturnsOutcome || _entryChecks is not null;
        writer.WriteLine("/// <summary>Takes the fact <paramref name=\"event\"/> into <paramref name=\"self\"/>.</summary>");
        var checks = _entryChecks;
        var eventBound = Expressions.TypeAnalysis is null ? null : group.Union.Type;
        void WriteEventCheck(string value)
        {
            if (eventBound is not null)
                writer.WriteRendered(Expressions.EntryWalk(eventBound, value, writer.CurrentIndent));
        }
        if (body)
        {
            using (writer.Block($"public static {result} Apply({selfType}{(group.CanCreate ? "?" : "")} self, {eventType} @event)"))
            {
                if (group.CanCreate && checks is not null)
                {
                    using (writer.Block("if (self is not null)"))
                        checks.WriteStateCheck(writer, Expressions, selfType, "self");
                }
                else checks?.WriteStateCheck(writer, Expressions, selfType, "self");
                WriteEventCheck("@event");
                writer.WriteLine(group.ReturnsOutcome ? "return Apply__Body(self!, @event, true);" : "return Apply__Body(self, @event);");
            }
            writer.WriteLine();
        }
        using (writer.Block($"{(!body ? "public static" : (_emittingInsideOwner ? "private static" : "internal static"))} {result} {(!body ? "Apply" : "Apply__Body")}({selfType} self, {eventType} @event{(group.ReturnsOutcome ? ", bool __live" : "")})"))
        {
            EmitSubjectMark(writer, replay: false);
            WriteFramed(writer, result, ["self", "@event"], errorType is null ? null : $"{live}, {errorType}", () =>
            {
                using (writer.Block($"switch ({Subject("@event", Expressions.UnionDeclarationOf(group.Union))})"))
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
            var step = body ? "Apply__Body" : "Apply";
            var call = group.ReturnsOutcome
                ? $"{step}(__state, __event, false)" + (errorType is null ? ".Result!" : ".Map(static __outcome => __outcome.Result!)")
                : $"{step}(__state, __event)";
            using (writer.Block($"foreach ({eventType} __event in events)"))
            {
                writer.WriteLine($"{EmittedTypeNames.HostInput}.Require(__event, nameof(events));");
                if (checks is not null)
                    WriteEventCheck("__event");
                if (errorType is null)
                {
                    writer.WriteLine($"__state = {call};");
                }
                else
                {
                    writer.WriteLine($"{stepType} __step = {call};");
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
    /// <paramref name="members"/> in order, each testing the fact's head and the state's source. An arm an earlier arrow
    /// shadows takes no state.</summary>
    private void EmitFactCase(
        IndentedCodeWriter writer, string selfType, System.Collections.Immutable.ImmutableArray<BoundField> fields, StateAccess state,
        BoundHandlesGroup group, List<(CoreFactHandler Handler, BoundTransitionEntry Fact)> members, string eventType,
        string? errorType, BoundTypeDeclaration? stateUnion)
    {
        var variant = members[0].Fact.Name;
        var backing = Expressions.TypeCaseValueType(group.Union, variant)
            ?? CommonEmitter.VariantBackingType($"{eventType}.{variant}");
        var eventUnion = Expressions.UnionDeclarationOf(group.Union);
        var pattern = eventUnion is null
            ? $"{backing} __fact"
            : ExpressionEmitSession.TypeUnionValuePattern(eventUnion, $"{backing} __fact");
        writer.WriteLine($"case {pattern}:");
        using var block = writer.Block();
        writer.WriteLine($"return {Subject(group.CanCreate ? "self" : state.Read, group.CanCreate ? null : stateUnion)} switch");
        using (writer.Block(closingSuffix: ";"))
        {
            var closedAll = false;
            var exhaustive = false;
            foreach (var (handler, fact) in members)
            {
                if (closedAll && !group.CanCreate)
                    break;
                using var body = OperationBody(writer, handler.Operation, handler, [.. _reserved, "event"]);
                var narrowed = handler.Bindings
                    .Select(binding => binding.Value)
                    .OfType<CoreNarrowed>()
                    .Where(read => read.Value is CoreLocalRef { Local: var local } && local == handler.Fact)
                    .Select(read => (read.Value, read.Type, "__fact"))
                    .ToList();
                var scrutinees = new Dictionary<CoreLocal, (string Code, BoundType? Type)>
                {
                    [handler.Fact] = ("@event", handler.Fact.Type),
                };
                if (handler.Operation.State is { } stateLocal)
                    scrutinees[stateLocal] = (TransitionSurface.StateParameterName, stateLocal.Type);
                var head = new ExpressionEmitSession.ArmTest(handler.Head, handler.Bindings);
                var headTests = head.Test is CoreTrue && head.Bindings.All(binding => binding.Local.SourceName == "_" || narrowed.Count > 0 && binding.Value is CoreNarrowed)
                    && head.Bindings.Length == 0;
                foreach (var arms in handler.Operation.Arms.GroupBy(arm => arm.ArrowIndex))
                {
                    if (closedAll && !group.CanCreate)
                        break;
                    var arrow = fact.Arrows[arms.Key];
                    string? shared = null;
                    foreach (var arm in arms)
                    {
                        if (arm.Shadowed || (!arrow.FromInit && (closedAll || arm.SourceCase is null)))
                            continue;
                        var any = arm.SourceCase == TransitionChains.Any;
                        var guard = arm.Guard is { } written ? $"({Guard(written)})" : null;
                        var condition = Expressions.ArmCondition(
                            scrutinees, narrowed, [head, new ExpressionEmitSession.ArmTest(arm.Source, arm.Bindings)], guard);
                        if (group.CanCreate)
                        {
                            var absence = arrow.FromInit ? "global::System.Object.ReferenceEquals(self, null)" : "!global::System.Object.ReferenceEquals(self, null)";
                            condition = condition is null ? absence : $"{absence} && ({condition})";
                        }
                        writer.WriteRenderedText($"{(condition is null ? "_" : $"_ when ({condition})")} => ");
                        using (writer.Indent())
                            WriteFactOutcome(writer, arrow, arm, shared ??= FactSuccess(arrow, arm, handler.Operation.State),
                                FactResultType(selfType, group), errorType);
                        writer.WriteLine(",");
                        if (any && arm.Guard is null)
                        {
                            closedAll = true;
                            exhaustive = condition is null;
                        }
                    }
                }
            }
            if (group.CanCreate)
                writer.WriteLine($"_ when global::System.Object.ReferenceEquals(self, null) => throw new global::{_session.FlowNamespace}.Flow.MissingRecipientException(),");
            if (!exhaustive)
                writer.WriteLine($"_ => throw new global::System.InvalidOperationException(\"the fact '{variant}' has no arrow from this state\"),");
        }

        string FactSuccess(BoundTransitionArrow arrow, CoreTransitionArm arm, CoreLocal? local)
        {
            string value;
            if (arrow.FromInit && arm.NextState is CoreRecordUpdate update)
            {
                var values = update.Updates.Select(field =>
                    $"{field.Field}: {LineValue(Expressions.Value(field.Value), field.Value.Origin.Location)}").ToList();
                for (var i = 0; i < group.Identity.Length; i++)
                    if (!update.Updates.Any(field => field.Field == group.Identity[i]))
                        values.Add($"{group.Identity[i]}: __fact.{group.Key[i]}");
                value = $"new {selfType}({string.Join(", ", values)})";
                if (_ownerChecked) value = $"({value}).__Rechecked()";
            }
            else value = Success(arm, local);
            if (!group.ReturnsOutcome) return value;
            var events = arm.Events.Select(e => LineValue(Expressions.EventValue(e), e.Origin.Location));
            return $"new {FactResultType(selfType, group)}({value}, __live ? [{string.Join(", ", events)}] : [])";
        }
    }

    /// <summary>Writes the value a fact's arrow gives, continuing the current line; a line it breaks continues at the
    /// writer's level.</summary>
    private void WriteFactOutcome(
        IndentedCodeWriter writer, BoundTransitionArrow arrow, CoreTransitionArm arm, string success, string selfType, string? errorType)
    {
        if (Expressions.IsProductionEmit)
        {
            WriteFactArrowValue(writer, arm, success, selfType, errorType);
            return;
        }
        var site = CoreStateMachine.ArrowSiteOf(_machine!, arm);
        var arrowId = OutcomeId(arrow, site, BranchSiteKind.Arrow);
        var at = site.Location;
        writer.Write($"(((__line = {at.Line}) >= 0 && {EmittedTypeNames.VerificationContext}.RecordBranchTaken({arrowId}, 0)) ? ");
        WriteFactArrowValue(writer, arm, success, selfType, errorType);
        writer.Write(" : throw new global::System.InvalidOperationException())");
    }

    private void WriteFactArrowValue(IndentedCodeWriter writer, CoreTransitionArm arm, string success, string selfType, string? errorType)
    {
        if (errorType is null)
        {
            writer.WriteRenderedText(success);
            return;
        }
        foreach (var check in arm.Checks)
        {
            writer.WriteRenderedLine($"!({Check(check.Condition)})");
            using (writer.Indent())
            {
                writer.WriteRenderedLine($"? {EmittedTypeNames.Result}.Error<{selfType}, {errorType}>({RejectionValue(check.Rejects)})");
                writer.WriteLine(":");
            }
        }
        writer.WriteRenderedText($"{EmittedTypeNames.Result}.Ok<{selfType}, {errorType}>({success})");
    }

    internal (string Members, string Classes) EmitCommands(
        IReadOnlyList<string> typeParams, BoundTransitions? transitions, EmitContext? context,
        string owner, ParserEmitter.Registry? registry)
    {
        if (transitions is null || !transitions.GeneratesCommands(typeParams))
            return ("", "");
        var commands = CommandEntries(transitions);
        var (attributes, classes) = WireFormWriter.RecordConverters(
            [owner, CommandUnion], $"{owner}.{CommandUnion}", typeParams,
            commands.Select(entry => (
                entry.Name,
                (IReadOnlyList<WireFormWriter.WireField>)[.. entry.Parameters
                    .Select(p => new WireFormWriter.WireField(TransitionSurface.CommandField(entry.Name, p.Name), p.Type, p.Tags))])),
            registry);
        var writer = new IndentedCodeWriter(level: 1);
        EmitCommandUnion(writer, commands, context, (entry, field) => attributes(entry.Name, field));
        return (writer.ToString().TrimEnd() + "\n", classes);
    }

    private static void EmitCan(
        IndentedCodeWriter writer, CommandEntry entry, string typeParamList, string paramStr,
        IReadOnlyList<string> capabilities)
    {
        var args = TransitionSurface.EntryArguments(entry.IsCreation, entry.Parameters.Length, capabilities.Count)
            .Select(argument => EntryArgumentReference(entry, capabilities, argument));
        writer.WriteLine($"public static bool {CanName(entry.Name)}{typeParamList}({paramStr}) => {RunName(entry)}{typeParamList}({WithEmitter(entry, string.Join(", ", args), "static _ => false")}).IsOk;");
        writer.WriteLine();
    }

    private static string CanName(string entry) => TransitionOwnership.CanName(entry);

    private static string BodyName(string entry) => entry + "__Body";

    private static readonly string[] BlockMemberNames =
        ["Initial", "Apply", "Apply__Body", "Replay", "IsTerminal", "__VerifyCommand", CommandUnion];

    internal static IEnumerable<string> EmittedMemberNames(BoundModule module)
    {
        foreach (var declaration in module.Declarations)
        {
            var block = declaration switch
            {
                BoundUnionDecl union => union.Transitions,
                BoundRecordDecl record => record.Transitions,
                _ => null,
            };
            if (block is null)
                continue;
            foreach (var member in BlockMemberNames)
                yield return member;
            if (block.Decorating)
            {
                foreach (var lent in block.Lent)
                {
                    yield return lent.Name;
                    yield return CanName(lent.Name);
                    yield return BodyName(lent.Name);
                }
            }
            else
            {
                foreach (var entry in block.Entries)
                {
                    yield return entry.Name;
                    yield return CanName(entry.Name);
                    yield return BodyName(entry.Name);
                }
            }
        }
    }

    private const string CommandUnion = TransitionOwnership.CommandUnion;

    private void EmitCommandUnion(
        IndentedCodeWriter writer, List<CommandEntry> commands, EmitContext? context,
        Func<CommandEntry, string, string> attributes)
    {
        if (commands.Count == 0) return;
        writer.WriteLine("/// <summary>A command of this type's transitions block: one record per transition, with its parameters.</summary>");
        using (writer.Block($"public closed record {CommandUnion}"))
        {
            writer.WriteLine($"private {CommandUnion}() {{ }}");
            foreach (var entry in commands)
            {
                var hiding = entry.Parameters
                    .Where(p => commands.Any(other => !ReferenceEquals(other, entry) && other.Name == TransitionSurface.CommandField(entry.Name, p.Name)))
                    .ToList();
                var fields = string.Join(", ", entry.Parameters.Select(p =>
                    $"{(hiding.Contains(p) ? "" : attributes(entry, TransitionSurface.CommandField(entry.Name, p.Name)))}{Common.ResolveType(p.Type, context)} {TransitionSurface.CommandField(entry.Name, p.Name)}"));
                writer.WriteLine();
                writer.WriteLine($"/// <summary>The <c>{entry.Name}</c> transition.</summary>");
                var inputs = entry.Parameters.Where(p => Expressions.NeedsHostCheck(p.Type.Type)).ToList();
                var redacted = entry.Parameters.Where(p => _session.Hides(p.Tags))
                    .Select(p => TransitionSurface.CommandField(entry.Name, p.Name)).ToList();
                if (hiding.Count == 0 && inputs.Count == 0 && redacted.Count == 0)
                {
                    writer.WriteLine($"public sealed record {entry.Name}({fields}) : {CommandUnion};");
                    continue;
                }
                using (writer.Block($"public sealed record {entry.Name}({fields}) : {CommandUnion}, {EmittedTypeNames.IHostInput}"))
                {
                    if (redacted.Count > 0)
                    {
                        var rendering = new System.Text.StringBuilder();
                        CommonEmitter.EmitValueRendering(
                            rendering, [.. entry.Parameters.Select(p => TransitionSurface.CommandField(entry.Name, p.Name))],
                            derived: true, redacted.Contains, writer.CurrentIndent);
                        writer.WriteRendered(rendering.ToString());
                    }
                    using (writer.Block($"void {EmittedTypeNames.IHostInput}.ValidateInput(string parameter)"))
                        foreach (var input in inputs)
                            Expressions.WriteHostCheck(writer, input.Type.Type, $"this.{TransitionSurface.CommandField(entry.Name, input.Name)}", "parameter");
                    foreach (var parameter in hiding)
                    {
                        var field = TransitionSurface.CommandField(entry.Name, parameter.Name);
                        writer.WriteLine($"{attributes(entry, field)}public new {Common.ResolveType(parameter.Type, context)} {field} {{ get; init; }} = {field};");
                    }
                }
            }
        }
        writer.WriteLine();
    }

    private void EmitApply(
        IndentedCodeWriter writer, string selfType, string channel, string commandType,
        List<(CoreOperation Operation, CommandEntry Entry)> commands,
        IReadOnlyList<string> capabilities, StateAccess state)
    {
        if (commands.Count == 0) return;
        var parameters = new List<string> { $"{selfType} self", $"{commandType} command" };
        parameters.AddRange(capabilities.Select(CommonEmitter.CapabilityParameter));
        var emits = commands.Any(c => c.Entry.Emits);
        var success = OutcomeType(selfType, emits);
        var capabilityArgs = capabilities.Select(CSharpSpelling.CapabilityReference).ToList();
        writer.WriteLine("/// <summary>Runs the transition <paramref name=\"command\"/> names on <paramref name=\"self\"/>.</summary>");
        var checks = _entryChecks;
        if (checks is not null)
        {
            var applyArgs = new List<string> { "self", "command" };
            applyArgs.AddRange(capabilityArgs);
            using (writer.Block($"public static {EmittedTypeNames.Result}<{success}, {channel}> Apply({string.Join(", ", parameters)})"))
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
        var applyName = checks is null ? "public static" : (_emittingInsideOwner ? "private static" : "internal static");
        var applyMethod = checks is null ? "Apply" : "Apply__Body";
        using (writer.Block($"{applyName} {EmittedTypeNames.Result}<{success}, {channel}> {applyMethod}({string.Join(", ", parameters)}) => {CommonEmitter.OpenSubject("command", commands.Count)} switch", closingSuffix: ";"))
        {
            foreach (var (operation, entry) in commands)
            {
                if (operation.Kind == CoreOperationKind.Creation)
                {
                    writer.WriteLine($"{commandType}.{entry.Name} _ => {EmittedTypeNames.Result}.Error<{success}, {channel}>(new {channel}.NotAllowed({state.Read}, \"{entry.Name}\")),");
                    continue;
                }
                var args = new List<string> { "self" };
                args.AddRange(entry.Parameters.Select(p => $"__command.{TransitionSurface.CommandField(entry.Name, p.Name)}"));
                args.AddRange(capabilityArgs);
                var binder = entry.Parameters.Length == 0 ? " _" : " __command";
                var wrap = emits && !entry.Emits ? $".Map(static __state => new {success}(__state, []))" : "";
                writer.WriteLine($"{commandType}.{entry.Name}{binder} => {CommandCall(entry, args)}{wrap},");
            }
            writer.WriteLine($"_ => throw new {EmittedFrameworkTypeNames.ArgumentException}(\"not a command of this block\", nameof(command)),");
        }
        writer.WriteLine();
    }

    private void EmitVerifyCommand(
        IndentedCodeWriter writer, string commandType, List<(CoreOperation Operation, CommandEntry Entry)> commands)
    {
        using (writer.Block($"private static void __VerifyCommand({commandType} command)"))
        {
            for (var index = 0; index < commands.Count; index++)
            {
                var entry = commands[index].Entry;
                var command = $"__command{index}";
                var checkedParams = Expressions.EntryCheckedParams(entry.Parameters);
                if (checkedParams.Count == 0)
                    continue;
                using (writer.Block($"if (command is {commandType}.{entry.Name} {command})"))
                    writer.WriteRendered(string.Concat(checkedParams.Select(checkedParam =>
                        Expressions.EntryWalk(checkedParam.Type, $"{command}.{TransitionSurface.CommandField(entry.Name, checkedParam.Param.Name)}", writer.CurrentIndent))));
            }
        }
        writer.WriteLine();
    }

    private void EmitReplay(
        IndentedCodeWriter writer, string selfType, string channel, string commandType, string seed, IReadOnlyList<string> capabilities, bool emits)
    {
        var parameters = new List<string> { $"{EmittedFrameworkTypeNames.IEnumerable}<{commandType}> commands" };
        parameters.AddRange(capabilities.Select(CommonEmitter.CapabilityParameter));
        var applyArgs = new List<string> { "__state", "__command" };
        applyArgs.AddRange(capabilities.Select(CSharpSpelling.CapabilityReference));
        var result = $"{EmittedTypeNames.Result}<{selfType}, {channel}>";
        writer.WriteLine("/// <summary>Applies <paramref name=\"commands\"/> in order from the block's <c>init</c>; the first rejection is the result.</summary>");
        using (writer.Block($"public static {result} Replay({string.Join(", ", parameters)})"))
        {
            writer.WriteLine($"if (commands is null) throw new {EmittedFrameworkTypeNames.ArgumentNullException}(nameof(commands));");
            ExpressionEmitSession.WriteHostCapabilities(writer, capabilities);
            EmitSubjectMark(writer, replay: true);
            writer.WriteLine($"{selfType} __state = {seed};");
            using (writer.Block($"foreach ({commandType} __command in commands)"))
            {
                writer.WriteLine($"{EmittedTypeNames.HostInput}.Require(__command, nameof(commands));");
                if (_entryChecks is { Commands: true })
                    writer.WriteLine("__VerifyCommand(__command);");
                var apply = _entryChecks is null ? "Apply" : "Apply__Body";
                writer.WriteLine($"{result} __next = {apply}({string.Join(", ", applyArgs)}){StateOnly(emits)};");
                writer.WriteLine("if (!__next.IsOk) return __next;");
                writer.WriteLine("__state = __next.Value;");
            }
            writer.WriteLine($"return {EmittedTypeNames.Result}.Ok<{selfType}, {channel}>(__state);");
        }
        writer.WriteLine();
    }

    private void EmitReplayFromCreation(
        IndentedCodeWriter writer, string selfType, string channel, string commandType,
        List<(CoreOperation Operation, CommandEntry Entry)> commands, IReadOnlyList<string> capabilities)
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
            writer.WriteLine($"if (commands is null) throw new {EmittedFrameworkTypeNames.ArgumentNullException}(nameof(commands));");
            ExpressionEmitSession.WriteHostCapabilities(writer, capabilities);
            EmitSubjectMark(writer, replay: true);
            writer.WriteLine($"{selfType} __state = default!;");
            writer.WriteLine("bool __created = false;");
            using (writer.Block($"foreach ({commandType} __command in commands)"))
            {
                writer.WriteLine($"{EmittedTypeNames.HostInput}.Require(__command, nameof(commands));");
                if (_entryChecks is { Commands: true })
                    writer.WriteLine("__VerifyCommand(__command);");
                var apply = _entryChecks is null ? "Apply" : "Apply__Body";
                writer.WriteLine($"{result} __next = __created");
                using (writer.Indent())
                {
                    writer.WriteLine($"? {apply}({string.Join(", ", applyArgs)}){StateOnly(commands.Any(c => c.Entry.Emits))}");
                    writer.WriteLine($": {CommonEmitter.OpenSubject("__command", commands.Count)} switch");
                    using (writer.Block(closingSuffix: ";"))
                    {
                        foreach (var (_, entry) in commands.Where(command => command.Operation.Kind == CoreOperationKind.Creation))
                        {
                            var args = entry.Parameters.Select(p => $"__create.{TransitionSurface.CommandField(entry.Name, p.Name)}").Concat(capabilityArgs);
                            var binder = entry.Parameters.Length == 0 ? " _" : " __create";
                            writer.WriteLine($"{commandType}.{entry.Name}{binder} => {CommandCall(entry, args)}{StateOnly(entry.Emits)},");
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

    internal string StateTypeOf(string selfType, IReadOnlyList<BoundField> fields, string? statusField) =>
        StateOf(selfType, fields, statusField).Type;

    private readonly record struct StateAccess(string Type, string Read, string? Field);

    private string OwnerSpelling(string selfType)
    {
        var generic = selfType.IndexOf('<');
        return Common.MemberHides(generic < 0 ? selfType : selfType[..generic])
            ? Expressions.QualifiedInEmittingModule(selfType)
            : selfType;
    }

    private StateAccess StateOf(string selfType, IReadOnlyList<BoundField> fields, string? statusField)
    {
        if (statusField is null)
            return new StateAccess(OwnerSpelling(selfType), "self", null);
        var type = fields.FirstOrDefault(f => f.Name == statusField)?.Type is { } statusType
            ? Common.ResolveType(statusType)
            : statusField;
        return new StateAccess(type, $"self.{statusField}", statusField);
    }

    /// <summary>The subject of a switch over the cases of a union. A union of types is a struct that its
    /// patterns read through a property, so it stays as it is.</summary>
    private static string Subject(string read, BoundTypeDeclaration? union) =>
        union is { Declaration: Syntax.Views.UnionDeclarationSyntax, TypeCaseCount: 0 } ? CommonEmitter.OpenSubject(read, union.CaseNames.Count) : read;

    /// <summary>The C# pattern of <paramref name="arm"/> with its guard: the case it tests when that is all its source
    /// test does, else a condition that runs the source test and binds what it extracts.</summary>
    private string ArmPattern(StateAccess state, CoreOperation operation, CoreTransitionArm arm, BoundTypeDeclaration? stateUnion)
    {
        var guard = arm.Guard is { } written ? $"({Guard(written)})" : null;
        if (arm.SourceCase == TransitionChains.Any && arm.Bindings.IsEmpty && arm.Source is CoreTrue)
            return guard is null ? "_" : $"_ when {guard}";
        if (arm.Bindings.IsEmpty && arm.Source is CoreCaseTest or CoreEnumTest)
            return guard is null ? StatePattern(state, arm.SourceCase!, stateUnion) : $"{StatePattern(state, arm.SourceCase!, stateUnion)} when {guard}";
        var scrutinees = new Dictionary<CoreLocal, (string Code, BoundType? Type)>();
        if (operation.State is { } local)
            scrutinees[local] = (TransitionSurface.StateParameterName, local.Type);
        var condition = Expressions.ArmCondition(scrutinees, [], [new ExpressionEmitSession.ArmTest(arm.Source, arm.Bindings)], guard);
        return condition is null ? "_" : $"_ when ({condition})";
    }

    private string StatePattern(StateAccess state, string variant, BoundTypeDeclaration? stateUnion)
    {
        var record = stateUnion is { TypeCaseCount: > 0 }
            && Expressions.TypeCaseValueType(stateUnion.Name, variant) is { } held
                ? held
                : CommonEmitter.VariantBackingType($"{state.Type}.{variant}");
        return stateUnion is null ? record : ExpressionEmitSession.TypeUnionValuePattern(stateUnion, record);
    }

    private void EmitIsTerminal(
        IndentedCodeWriter writer,
        string declName,
        IReadOnlyList<string> typeParams,
        IReadOnlyDictionary<string, string> declarationTypeParameterNames,
        System.Collections.Immutable.ImmutableArray<BoundField> fields,
        BoundTransitions transitions,
        BoundTypeDeclaration? stateUnion)
    {
        var finals = stateUnion is null ? [] : transitions.FinalStatesOf(stateUnion, EmittingAnalysis());
        var typeParamList = GenericParameterEmission.TypeParameterList(typeParams, declarationTypeParameterNames);
        var methodTypeParamList = _emittingInsideOwner ? "" : typeParamList;
        var selfType = declName + typeParamList;
        var state = StateOf(selfType, fields, transitions.TargetField);
        var body = finals.Count == 0
            ? "false"
            : $"{state.Read} is " + string.Join(" or ",
                finals.Select(f => StatePattern(state, f, stateUnion)));
        if (_entryChecks is { State: true } checks)
        {
            using (writer.Block($"public static bool IsTerminal{methodTypeParamList}({selfType} self)"))
            {
                checks.WriteStateCheck(writer, Expressions, selfType, "self");
                writer.WriteLine($"return {body};");
            }
        }
        else
        {
            writer.WriteLine($"public static bool IsTerminal{methodTypeParamList}({selfType} self) => {body};");
        }
        writer.WriteLine();
    }

    private static Dictionary<string, string> RenamedTypeParams(
        IReadOnlyList<string> typeParams,
        CommandEntry entry,
        IReadOnlyList<string> capabilities,
        IReadOnlyDictionary<string, string> declarationTypeParameterNames)
    {
        var renames = new Dictionary<string, string>(StringComparer.Ordinal);
        if (typeParams.Count == 0) return renames;

        var locals = new HashSet<string>(StringComparer.Ordinal) { "self" };
        foreach (var p in entry.Parameters) locals.Add(p.Name);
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
        CommandEntry entry,
        string owner,
        string key,
        string selfType,
        string typeParamList,
        System.Collections.Immutable.ImmutableArray<BoundField> fields,
        StateAccess state,
        string errorType,
        IReadOnlyList<string> capabilities,
        IReadOnlyDictionary<string, string> renames,
        EmitContext? context,
        bool decorated,
        BoundTypeDeclaration? stateUnion)
    {
        var creation = operation.Kind == CoreOperationKind.Creation;

        var arguments = TransitionSurface.EntryArguments(entry.IsCreation, entry.Parameters.Length, capabilities.Count).ToList();
        string Parameter(BoundParameter p)
        {
            var tagAttrs = Common.EmitParameterTagAttributes(p.Tags);
            var paramType = Common.ResolveType(p.Type, context, n => Respell(renames, n));
            return $"{tagAttrs}{paramType} {CSharpSpelling.EscapeCSharpIdentifier(p.Name)}";
        }
        var parameters = arguments.Select(argument => argument.Kind switch
        {
            TransitionSurface.EntryArgumentKind.State => $"{selfType} {TransitionSurface.StateParameterName}",
            TransitionSurface.EntryArgumentKind.Parameter => Parameter(entry.Parameters[argument.Index]),
            _ => CommonEmitter.CapabilityParameter(capabilities[argument.Index]),
        }).ToList();

        var paramStr = string.Join(", ", parameters);
        var successType = OutcomeType(selfType, entry.Emits);
        var result = $"{EmittedTypeNames.Result}<{successType}, {errorType}>";

        var access = decorated ? "internal" : "public";
        var callArgs = string.Join(", ", arguments.Select(argument => EntryArgumentReference(entry, capabilities, argument)));
        EmitRunWrapper(writer, entry, access, result, typeParamList, paramStr, callArgs);
        var runParams = WithEmitter(entry, paramStr, EmitParameter(selfType));
        if (entry.Emits) access = "internal";
        if (_entryChecks is { } checks)
        {
            using (writer.Block($"{access} static {result} {RunName(entry)}{typeParamList}({runParams})"))
            {
                if (!creation)
                    checks.WriteStateCheck(writer, Expressions, selfType, "self");
                WriteParamChecks(writer, entry.Parameters);
                writer.WriteLine($"return {BodyName(entry.Name)}{typeParamList}({WithEmitter(entry, callArgs, "__emit")});");
            }
            writer.WriteLine();
            access = _emittingInsideOwner ? "private" : "internal";
        }
        _session.MarkRule(writer, owner, key);
        var methodName = _entryChecks is null ? RunName(entry) : BodyName(entry.Name);
        using (writer.Block($"{access} static {result} {methodName}{typeParamList}({runParams})"))
        {
            writer.WriteRendered(CommonEmitter.EmitInstantParameterNormalization(
                entry.Parameters, type => Common.ResolveType(type, context, name => Respell(renames, name)), writer.CurrentIndent));
            writer.WriteRendered(CommonEmitter.EmitCapabilityInstantNormalization(capabilities, writer.CurrentIndent));
            EmitSubjectMark(writer, replay: false);
            var recorded = Enumerable.Repeat("self", creation ? 0 : 1).Concat(entry.Parameters.Select(p => CSharpSpelling.EscapeCSharpIdentifier(p.Name)));
            WriteFramed(writer, result, recorded, $"{successType}, {errorType}", () =>
            {
                using var body = OperationBody(writer, operation, operation);
                if (entry.Emits && !entry.UnionEmits)
                    writer.WriteLine($"{selfType} __next;");
                if (creation)
                    EmitCreationChain(writer, operation, entry, fields, state, successType, errorType, stateUnion);
                else if (operation.Delegation is { } delegation)
                    EmitDelegatingEntry(writer, operation, delegation, entry, state, selfType, successType, errorType);
                else
                    EmitArmSwitch(writer, operation, entry, fields, state, successType, errorType, stateUnion);
            });
        }
        writer.WriteLine();
        _session.MarkRule(writer, owner, key, question: true);
        EmitCan(writer, entry, typeParamList, paramStr, capabilities);
    }

    /// <summary>Writes the switch over the state that takes the operation's arms in order, then the sources its
    /// <c>otherwise</c> rejects, then refuses every other state.</summary>
    private void EmitArmSwitch(
        IndentedCodeWriter writer, CoreOperation operation, CommandEntry entry, System.Collections.Immutable.ImmutableArray<BoundField> fields,
        StateAccess state, string selfType, string errorType, BoundTypeDeclaration? stateUnion)
    {
        writer.WriteLine($"return {Subject(state.Read, stateUnion)} switch");
        using var block = writer.Block(closingSuffix: ";");
        var closedAll = false;
        foreach (var arms in operation.Arms.GroupBy(arm => arm.ArrowIndex))
        {
            if (closedAll)
                break;
            var arrow = entry.Arrows[arms.Key];
            // The arms of one arrow share its next state, written once: writing a value records its branch sites.
            string? shared = null;
            foreach (var arm in arms)
            {
                if (arm.Shadowed || arm.SourceCase is null)
                    continue;
                // `_` (#744, a whole record's one state) leaves every state.
                var any = arm.SourceCase == TransitionChains.Any;
                var pattern = ArmPattern(state, operation, arm, stateUnion);
                var success = shared ??= WithEvents(entry, arm, Success(arm, operation.State), selfType);
                if (arm.Checks.Length > 0)
                {
                    writer.WriteRenderedLine($"{pattern} =>");
                    using (writer.Indent())
                        WriteOutcome(writer, arrow, arm, success, selfType, errorType);
                }
                else
                {
                    writer.WriteRenderedText($"{pattern} => ");
                    WriteOutcome(writer, arrow, arm, success, selfType, errorType);
                }
                writer.WriteLine(",");
                closedAll |= any && arm.Guard is null && arm.Bindings.IsEmpty && arm.Source is CoreTrue;
            }
        }

        if (operation.OtherwiseRejects is { } rejects && entry.OtherwiseRejects is not null)
            foreach (var source in operation.OtherwiseSources)
            {
                var any = source == TransitionChains.Any;
                writer.WriteRenderedLine($"{(any ? "_" : StatePattern(state, source, stateUnion))} => {Rejected(entry, operation, rejects, selfType, errorType)},");
                closedAll |= any;
            }

        if (!closedAll)
            writer.WriteLine($"_ => {EmittedTypeNames.Result}.Error<{selfType}, {errorType}>(new {errorType}.NotAllowed({state.Read}, \"{entry.Name}\")),");
    }

    /// <summary>Writes a decorated transition: the union's transition moves the state field first, and a refusal or
    /// rejection there is the operation's.</summary>
    private void EmitDelegatingEntry(
        IndentedCodeWriter writer, CoreOperation operation, CoreDelegation delegation, CommandEntry entry,
        StateAccess state, string ownerType, string selfType, string errorType)
    {
        var generic = state.Type.IndexOf('<');
        var unionTransitions = Expressions.TransitionsClassOf(delegation.Call);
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
        var run = RunName(delegation.Call.Name, entry.UnionEmits);
        if (entry.UnionEmits)
        {
            // Finish the shape before the union evaluates events, within the union's call span.
            writer.WriteLine($"{EmittedTypeNames.Result}<{ownerType}, {errorType}> __accepted = default;");
            writer.WriteLine("bool __includeEvents = false;");
            using (writer.Block($"bool __accept({state.Type} __target)"))
            {
                using var target = Expressions.ReadingLocals([new KeyValuePair<CoreLocal, string>(delegation.Moved, "__target")]);
                writer.Write("__accepted = ");
                WriteOutcome(writer, operation.Arms[0], operation.Arms[0], Success(operation.Arms[0], operation.State), ownerType, errorType);
                writer.WriteLine(";");
                writer.WriteLine("return __includeEvents = __accepted.IsOk && __emit(__accepted.Value);");
            }
            args = args.Prepend("__accept");
        }
        writer.WriteLine($"{EmittedTypeNames.Result}<{OutcomeType(state.Type, entry.UnionEmits)}, {unionChannel}> __moved = {unionTransitions}.{run}{instance}({string.Join(", ", args)});");
        writer.WriteLine($"if (!__moved.IsOk) return {EmittedTypeNames.Result}.Error<{selfType}, {errorType}>({passedOn});");
        if (entry.UnionEmits)
        {
            var accepted = WithEvents(entry, operation.Arms[0], "__accepted.Value", selfType);
            writer.WriteLine($"if (!__accepted.IsOk) return {EmittedTypeNames.Result}.Error<{selfType}, {errorType}>(__accepted.Error);");
            writer.WriteRenderedLine($"return {EmittedTypeNames.Result}.Ok<{selfType}, {errorType}>({accepted});");
            return;
        }
        using var moved = Expressions.ReadingLocals([new KeyValuePair<CoreLocal, string>(delegation.Moved, "__moved.Value")]);
        var success = WithEvents(entry, operation.Arms[0], Success(operation.Arms[0], operation.State), selfType);
        writer.Write("return ");
        WriteOutcome(writer, operation.Arms[0], operation.Arms[0], success, selfType, errorType);
        writer.WriteLine(";");
    }

    /// <summary>Writes a creation: its arms are tried in order, and the first whose guard holds builds the state.</summary>
    private void EmitCreationChain(
        IndentedCodeWriter writer, CoreOperation operation, CommandEntry entry, System.Collections.Immutable.ImmutableArray<BoundField> fields,
        StateAccess state, string selfType, string errorType, BoundTypeDeclaration? stateUnion)
    {
        writer.Write("return ");
        foreach (var arm in operation.Arms)
        {
            var arrow = entry.Arrows[arm.ArrowIndex];
            var success = WithEvents(entry, arm, Success(arm, operation.State), selfType);
            if (arm.Guard is null)
            {
                WriteOutcome(writer, arrow, arm, success, selfType, errorType);
                writer.WriteLine(";");
                return;
            }
            writer.WriteRenderedLine($"({Guard(arm.Guard)})");
            using (writer.Indent())
            {
                writer.Write("? (");
                using (writer.Indent())
                    WriteOutcome(writer, arrow, arm, success, selfType, errorType);
                writer.WriteLine(")");
                writer.Write(": ");
            }
        }
        writer.WriteRenderedLine(operation.OtherwiseRejects is { } rejects && entry.OtherwiseRejects is not null
            ? $"{Rejected(entry, operation, rejects, selfType, errorType)};"
            : $"throw new global::System.InvalidOperationException(\"transition '{entry.Name}' has no arrow whose guard holds\");");
    }

    /// <summary>The rejection the <c>otherwise</c> of <paramref name="entry"/> gives, recorded at the site of
    /// <paramref name="operation"/>'s <c>otherwise</c>.</summary>
    private string Rejected(CommandEntry entry, CoreOperation operation, CoreExpr rejects, string selfType, string errorType)
    {
        if (Expressions.IsProductionEmit)
            return $"{EmittedTypeNames.Result}.Error<{selfType}, {errorType}>(new {errorType}.Rejected({RejectionValue(rejects)}))";
        var site = operation.OtherwiseSite ?? throw CoreStateMachine.Unsited(_machine!);
        var id = OutcomeId(entry.Key, site, BranchSiteKind.Otherwise);
        return $"(((__line = {site.Location.Line}) >= 0 && {EmittedTypeNames.VerificationContext}.RecordBranchTaken({id}, 0)) ? {EmittedTypeNames.Result}.Error<{selfType}, {errorType}>(new {errorType}.Rejected({RejectionValue(rejects)})) : throw new global::System.InvalidOperationException())";
    }

    private string LineValue(string value, SourceLocation at) =>
        Expressions.IsProductionEmit
            ? value
            : $"((__line = {at.Line}) >= 0 ? {value} : throw new global::System.InvalidOperationException())";

    /// <summary>The state an arm moves to, from its core IR: the state itself, the target the state becomes, or the
    /// state with its fields moved and updated, re-checked when the owner checks its fields. Each value a target or an
    /// update writes records its line.</summary>
    private string Success(CoreTransitionArm arm, CoreLocal? stateLocal)
    {
        var next = arm.NextState;
        if (next is CoreSelf || (next is CoreLocalRef { Local: var local } && stateLocal is not null && local == stateLocal))
            return "self";
        if (next is not CoreRecordUpdate update)
            return LineValue(Expressions.Value(next), next.Origin.Location);
        return Expressions.InWrittenOrder(update, value => LineValue(Expressions.Value(value), value.Origin.Location), () => Updated(update));
    }

    private string Updated(CoreRecordUpdate update)
    {
        var scope = ExpressionEmitSession.UpdateScope.ForCore((value, _) => LineValue(Expressions.Value(value), value.Origin.Location));
        if (_emittingInsideOwner)
        {
            var args = Expressions.EmitUpdatedFieldArguments(update, "self", scope, update.Type);
            if (args.Count == 0)
                return "self";
            return $"self.__TransitionCopy({string.Join(", ", args)})";
        }
        var fields = Expressions.EmitUpdatedFields(update, "self", scope, update.Type);
        if (fields.Count == 0)
            return "self";
        // A C# `with` runs no check, so a checked record re-runs them (§3.6).
        var built = $"self with {{ {string.Join(", ", fields)} }}";
        return update.Recheck.Failure != CoreCheckFailure.None ? $"({built}).__Rechecked()" : built;
    }

    /// <summary>Writes the value an arrow gives, continuing the current line; a line it breaks continues at the
    /// writer's level.</summary>
    private void WriteOutcome(
        IndentedCodeWriter writer, object arrowKey, CoreTransitionArm arm, string success, string selfType, string errorType)
    {
        if (Expressions.IsProductionEmit)
        {
            WriteArrowValue(writer, arm, success, selfType, errorType);
            return;
        }
        var site = CoreStateMachine.ArrowSiteOf(_machine!, arm);
        var arrowId = OutcomeId(arrowKey, site, BranchSiteKind.Arrow);
        var at = site.Location;
        writer.Write($"(((__line = {at.Line}) >= 0 && {EmittedTypeNames.VerificationContext}.RecordBranchTaken({arrowId}, 0)) ? ");
        WriteArrowValue(writer, arm, success, selfType, errorType);
        writer.Write(" : throw new global::System.InvalidOperationException())");
    }

    private void WriteArrowValue(IndentedCodeWriter writer, CoreTransitionArm arm, string success, string selfType, string errorType)
    {
        foreach (var check in arm.Checks)
        {
            var condition = Check(check.Condition);
            var rejection = RejectionValue(check.Rejects);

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
}
