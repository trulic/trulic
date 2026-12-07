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

    /// <summary>
    /// Emits transition methods for an entity's transitions block.
    /// </summary>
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

    /// <summary>Whether the type whose block is being emitted carries a
    /// <c>__Verify</c>: an entry then re-checks the state a host hands it
    /// (§3.6, Q1 = B).</summary>
    [ThreadStatic] private static bool _ownerVerifies;

    private static bool OwnerVerifies(AstNode owner) =>
        ExpressionEmitter.EmittingModuleName is { } module && ExpressionEmitter.DeclarationVerifies(module, owner);

    /// <summary>Whether the record whose block is being emitted has checks:
    /// its arrows' <c>with</c> then re-runs them (§3.6).</summary>
    [ThreadStatic] private static bool _ownerChecked;

    /// <summary>
    /// Emits transition methods for a union's own block: each entry takes the
    /// union value and returns the next one.
    /// </summary>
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

    /// <summary>
    /// The entry re-check of a block (§3.6, Q1 = B): the state a host hands
    /// an entry, <c>Apply</c> or <c>Replay</c> is walked once, and each
    /// entry's, command's or fact's own arguments once each. Where nothing
    /// the block reads can hold a record with checks, it is null and the
    /// block emits as it did.
    /// </summary>
    private sealed record EntryChecks(int TypeParameterCount, bool State, bool Commands)
    {
        /// <summary>The statement that walks <paramref name="value"/>, a
        /// state of <paramref name="selfType"/>, or nothing. A generic
        /// owner's state walks itself, so the records its type argument holds
        /// are walked as the host's instantiation has them (Codex P2 on
        /// #1286).</summary>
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

    /// <summary>The arguments of an entry whose values can hold checks,
    /// each with whether its walk needs the type at run time: a
    /// type parameter of the owner (<c>v: T</c>, <c>xs: List&lt;T&gt;</c>)
    /// is the host's instantiation (Codex P2 on #1286).</summary>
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

    /// <summary>The walk of an entry's own arguments.</summary>
    private static string ParamChecks(IReadOnlyList<ParamDecl> parameters, string indent) =>
        string.Concat(CheckedParams(parameters).Select(entry =>
            entry.AtRunTime
                ? ExpressionEmitter.RuntimeEntryWalk(CommonEmitter.EscapeCSharpIdentifier(entry.Param.Name), indent)
                : ExpressionEmitter.EntryWalk(entry.Type, CommonEmitter.EscapeCSharpIdentifier(entry.Param.Name), indent)));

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
    /// its arrows reject, never with a member added, or <c>NoRejection</c>
    /// for a block that rejects nothing. A name the module does not see as
    /// that declaration, such as an error a field's value has, is spelled
    /// from its module.
    /// </summary>
    internal static string AuthorErrorOf(TransitionsBlock transitions)
    {
        var analysis = EmittingAnalysis();
        return TransitionRejections.BlockError(transitions, analysis) is { } error
            ? ErrorTypeName(error, analysis)
            : EmittedTypeNames.NoRejection;
    }

    /// <summary>
    /// The C# error type of a group of facts (#744), the error its first
    /// check rejects with (<see cref="TransitionRejections.FactError"/>), or
    /// null for a group that rejects nothing.
    /// </summary>
    internal static string? FactErrorOf(HandlesGroup group)
    {
        var analysis = EmittingAnalysis();
        return TransitionRejections.FactError(group, analysis) is { } error ? ErrorTypeName(error, analysis) : null;
    }

    /// <summary>A declared error as C# names it, spelled from its module
    /// where the module that emits does not see that declaration by its
    /// name.</summary>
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

    /// <summary>
    /// A rejection payload as the channel's error. A value of an alias of
    /// the error reads down the alias chain (<c>.Value</c> per alias), since
    /// C# applies at most one user-defined conversion.
    /// </summary>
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
        var outerChecks = _entryChecks;
        var outerLends = _unionLends;
        _entryChecks = EntryChecksOf(typeParams, trans);
        // A decorating block passes on the union's rejection as it is where
        // the block's error is the declaration the union lends.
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

    /// <summary>
    /// What a block emits beside its entries and their <c>Can</c> questions
    /// (#744). <see cref="EmitBlock"/> emits from it, and TRULIC2104 reads
    /// <see cref="EmittedBlockMembers"/> built from it, so each condition is
    /// written once.
    /// </summary>
    /// <param name="IsTerminal">A whole record is one state, with no final one to ask about.</param>
    /// <param name="InitialRecord">The block seeds a record, <c>Initial</c>.</param>
    /// <param name="SeedState">The block's declared <c>init</c> state seeds <c>Replay</c>; a field
    /// machine's <c>init State</c> is its start node only.</param>
    /// <param name="Commands">The block generates its <c>Command</c> union, <c>Apply</c> and
    /// <c>Replay</c>: not for a generic owner, whose type arguments are the host's to name per call,
    /// nor for entries that overload a name, which have no one command each (probe 839).</param>
    /// <param name="CommandReplay"><c>Replay(commands)</c>: from a seed, or from a creation entry.</param>
    /// <param name="Facts">Each group of facts emits <c>Apply(state, fact)</c> and
    /// <c>Replay(state, facts)</c>, whether or not the block generates commands.</param>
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

    /// <summary>
    /// The members a block emits beside its entries, each with what it is: the
    /// class its entries sit in, <c>IsTerminal</c>, <c>Initial</c>, the
    /// facts' and the commands' <c>Apply</c> and <c>Replay</c>, <c>Command</c>,
    /// and each entry's <c>Can</c> question (<see cref="PlanOf"/>). A
    /// transition may not take one of these names (TRULIC2104).
    /// </summary>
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

    /// <summary>What one argument of the static method an entry emits is.</summary>
    internal enum EntryArgumentKind { State, Parameter, Capability }

    /// <summary>
    /// The arguments of the static method an entry emits, in order: the state
    /// it takes unless it creates one, its parameters, then the block's
    /// capabilities. <see cref="EmitTransitionMethod"/> and <see cref="EmitCan"/>
    /// build their parameter and argument lists from it, and
    /// <see cref="EmitsParameterlessMethod"/> reads it, so the list is stated once.
    /// </summary>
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

    /// <summary>An entry argument as a call passes it on.</summary>
    private static string EntryArgumentReference(
        TransitionEntry entry, IReadOnlyList<string> capabilities, (EntryArgumentKind Kind, int Index) argument) =>
        argument.Kind switch
        {
            EntryArgumentKind.State => StateParameterName,
            EntryArgumentKind.Parameter => CommonEmitter.EscapeCSharpIdentifier(entry.Params[argument.Index].Name),
            _ => CommonEmitter.CapabilityReference(capabilities[argument.Index]),
        };

    /// <summary>
    /// Whether the static method an entry emits takes no argument
    /// (<see cref="EntryArguments"/>) and no type parameter: the method
    /// carries the declaring type's parameters.
    /// </summary>
    internal static bool EmitsParameterlessMethod(
        TransitionEntry entry, IReadOnlyList<string> typeParams, TransitionsBlock block) =>
        typeParams.Count == 0 && !EntryArguments(entry, block.Capabilities).Any();

    /// <summary><c>Initial</c> (#744): the record a block's <c>init { … }</c> seeds.</summary>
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

    /// <summary>
    /// A <c>handles</c> group's host API (#744): <c>Apply(state, event)</c>,
    /// which takes each fact's first arrow whose source matches and whose
    /// guard holds and returns the state, or <c>Result&lt;State, E&gt;</c>
    /// under the group's <c>rejects</c>; <c>Replay(state, events)</c>; and,
    /// with a seed, <c>Replay(events)</c>. Both stop at the first rejection.
    /// A state is read as an entry reads it (<see cref="StatePattern"/>), so
    /// a union with type cases is read through the value it holds (#1241, D8).
    /// </summary>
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
            // A type case's member binds the value the union holds, a value
            // of its type (#1241, D8); a union with type cases is read
            // through its `Value`, as a match arm reads it.
            var backing = ExpressionEmitter.TypeCaseValueType(group.Union, variant)
                ?? CommonEmitter.VariantBackingType($"{eventType}.{variant}");
            var eventUnion = ExpressionEmitter.UnionDeclarationOf(group.Union);
            string FactPattern(string designation) =>
                eventUnion is null
                    ? $"{backing} {designation}"
                    : ExpressionEmitter.TypeUnionValuePattern(eventUnion, $"{backing} {designation}");
            // Each member is its own scope, so siblings may bind one name in
            // different shapes (Codex 4397022536): `Captured c` beside
            // `Captured(c)`, or beside a source `Hold(c)`. A whole binding
            // (D2 A) no arm's pattern declares is declared once for the case;
            // one an arm's pattern declares too is matched in its own arm.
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
            // A head that binds by position or by field (#744, #1241 D16),
            // and a whole binding an arm's pattern declares too, is matched
            // with the state, each arm declaring the names its own patterns
            // bind: the switch reads the state and the fact together.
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

        // A total fold has no rejection to stop at, so only a group with a
        // `rejects` contract says the first rejection is the result. A fold
        // from a given state needs no seed; one from the block's `init` does.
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

    /// <summary>A fact arrow's outcome (#744): its checks as a ternary chain
    /// into the group's own error union, then the new state.</summary>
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

    /// <summary>
    /// The nested <c>Command</c> union of a block (#744) — one record per
    /// transition, with its parameters — and the JSON converters of its
    /// records' time fields, which the file holds beside the type
    /// (<see cref="WireFormWriter.RecordConverters"/>). Empty when the block
    /// generates none (<see cref="TransitionOwnership.GeneratesCommands"/>).
    /// </summary>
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

    /// <summary>
    /// <c>Can&lt;Entry&gt;</c> (#744): whether the entry succeeds for the same
    /// arguments, so a check that rejects answers false as the entry does.
    /// </summary>
    private static void EmitCan(
        StringBuilder sb, TransitionEntry entry, string typeParamList, string paramStr,
        IReadOnlyList<string> capabilities)
    {
        var args = EntryArguments(entry, capabilities).Select(argument => EntryArgumentReference(entry, capabilities, argument));
        sb.AppendLine($"    public static bool {CanName(entry.Name)}{typeParamList}({paramStr}) => {entry.Name}{typeParamList}({string.Join(", ", args)}).IsOk;");
        sb.AppendLine();
    }

    private static string CanName(string entry) => TransitionOwnership.CanName(entry);

    /// <summary>The method that holds an entry's body where the block
    /// re-checks what a host hands it.</summary>
    private static string BodyName(string entry) => entry + "__Body";

    /// <summary>The members a block declares whatever its entries are named:
    /// <c>Apply</c> becomes the public check over <c>Apply__Body</c> when the
    /// block re-checks a record.</summary>
    private static readonly string[] BlockMemberNames =
        ["Initial", "Apply", "Apply__Body", "Replay", "IsTerminal", "__VerifyCommand", CommandUnion];

    /// <summary>The member names emitted for the entries handed to emission.
    /// <see cref="CodeGenPipeline"/> and the standalone <see cref="CSharpEmitter.Emit"/>
    /// overload expand governed blocks first.</summary>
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

    /// <summary>
    /// The names a shape, entity or union cannot take while its
    /// <c>transitions</c> block generates the nested command union
    /// (<see cref="TransitionOwnership.GeneratesCommands"/>), TRULIC2169: the
    /// nested type would share the type's name (CS0542).
    /// <c>HostMemberNameTests</c> compiles it against the emitted type.
    /// </summary>
    internal static readonly IReadOnlyCollection<string> ReservedCommandNames = [TransitionOwnership.CommandUnion];

    /// <summary>
    /// The property a command record carries for a transition parameter: the
    /// parameter's name in Pascal case, or as written when that would take
    /// the record's own name (CS0542).
    /// </summary>
    internal static string CommandField(TransitionEntry entry, ParamDecl parameter)
    {
        var pascal = CommonEmitter.ToPascalCase(parameter.Name);
        return string.Equals(pascal, entry.Name, StringComparison.Ordinal)
            ? CommonEmitter.EscapeCSharpIdentifier(parameter.Name)
            : pascal;
    }

    /// <summary>
    /// <c>Command</c> (#744): one record per transition that takes a state,
    /// carrying the transition's parameters, for a host that queues or
    /// stores commands and applies them later.
    /// </summary>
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
            // A field named after another transition's record would bind the
            // positional parameter to that inherited type (CS8866), so the
            // field declares its property and hides the type; that property
            // carries the field's attributes.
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

    /// <summary>
    /// <c>Apply(state, command)</c> (#744): runs the transition the command
    /// names, with its result, so a refused command is the entry's own
    /// rejection. A creation command meets a state that already exists, so it
    /// is not allowed there.
    /// </summary>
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
            // Each case is a declaration pattern (`X.Command.Go _`), which C#
            // binds as a type: a bare type pattern is read as an expression
            // first, where a type named after a member of `object` (`shape
            // GetType`) would be that method (CS0119).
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

    /// <summary>
    /// The walk of a command a host hands <c>Apply</c> or <c>Replay</c>: the
    /// arguments it carries for its transition (§3.6, Q1 = B).
    /// </summary>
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

    /// <summary>
    /// <c>Replay(commands)</c> (#744): applies the commands in order from the
    /// block's declared <c>init</c> state and stops at the first rejection.
    /// </summary>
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

    /// <summary>
    /// <c>Replay(commands)</c> on a union block whose entry is a creation
    /// transition (#744): the first command must be a creation command, which
    /// enters the first state, and the rest apply in order from it; the first
    /// rejection is the result. Before anything is created there is no state,
    /// so a first command that does not create, or an empty list, is
    /// <c>NotAllowed</c> with a null state, under the command's name or
    /// <c>init</c>.
    /// </summary>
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
        // A flag, not a null state: a union with type cases is a struct
        // (#1241), whose `T?` is Nullable<T> and passes to no `T` slot.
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
        // A command that does not create meets no state yet: not allowed,
        // under its own name, spelled per command as Apply spells it.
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

    /// <summary>The C# type of the state a block governs (#744): the union
    /// itself on a union block, the governed field's type on a shape or
    /// entity block.</summary>
    internal static string StateTypeOf(string selfType, IReadOnlyList<FieldDecl> fields, string? statusField) =>
        StateOf(selfType, fields, statusField).Type;

    /// <summary>The state an entry reads: the union value itself on a union
    /// block, the governed field on a shape or entity block.</summary>
    private readonly record struct StateAccess(string Type, string Read, string? Field);

    /// <summary>The block's owner as the transitions class names it in a
    /// state, a pattern and the seed: from <c>global::</c> where a member
    /// of the module's generated classes (that class's <c>Replay</c> among
    /// them) has its name.</summary>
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

    /// <summary>The pattern an arrow leaves <paramref name="variant"/> by:
    /// its source pattern where it binds (#744, #1241 D16), a <c>match</c>
    /// arm's pattern over the state, else the state's own.</summary>
    private static string SourcePattern(StateAccess state, TransitionArrow arrow, string variant, UnionDecl? stateUnion) =>
        TransitionPatterns.SourceFor(arrow, variant) is { } written && TransitionPatterns.Binds(written)
            ? ExpressionEmitter.EmitTransitionPattern(written)
            : StatePattern(state, variant, stateUnion);

    /// <summary>A fact's head where it binds by position or by field
    /// (#744, #1241 D16); a whole-value binding is declared from the case's
    /// value instead.</summary>
    private static AstNode? BindingHead(TransitionEntry fact) =>
        fact.HeadPattern is { } head && head is not BindingPattern && TransitionPatterns.Binds(head) ? head : null;

    /// <summary>The pattern that reads one state: the variant's record, read
    /// through the union value as a match arm reads a case
    /// (<see cref="ExpressionEmitter.TypeUnionValuePattern"/>), so a union
    /// with type cases reads it from its <c>Value</c> (#1241, D8; review S1).</summary>
    private static string StatePattern(StateAccess state, string variant, UnionDecl? stateUnion)
    {
        // A type case is a state named by its type (#744 with #1241, D8):
        // the union holds a value of that type.
        var record = stateUnion is { TypeCases.Count: > 0 }
            && ExpressionEmitter.TypeCaseValueType(TypeRef.Simple(stateUnion.Name), variant) is { } held
                ? held
                : CommonEmitter.VariantBackingType($"{state.Type}.{variant}");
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

    /// <summary>
    /// Marks in a verification run where a transition's body, or a
    /// <c>Replay</c>, begins (review B6): a transition row's subject is the
    /// transition it calls, which records no call of its own, so the calls
    /// its guards and updates make are those after the mark, and the calls
    /// that built the row's inputs are those before. A <c>Replay</c> pins the
    /// mark, so the transitions it runs are its own. Outside a run it reads
    /// one static flag.
    /// </summary>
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
        // A creation transition (`Start: init => X`, union blocks only) takes
        // no state: it enters its target from nothing.
        var creation = entry.IsCreation;

        // Build parameters from the entry's arguments: the current value (closed
        // over the declaring type's parameters), transition params, capabilities.
        var arguments = EntryArguments(entry, capabilities).ToList();
        string Parameter(ParamDecl p)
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

        // A decorated union's entries are internal (#744, Q5): the shape that
        // holds the data produces its states, and the union keeps the
        // questions, which read them, and its own verify rows.
        var access = decorated ? "internal" : "public";
        if (_entryChecks is { } checks)
        {
            // The entry re-checks what a host hands it, then runs the body,
            // which Apply and Replay reach directly (§3.6, Q1 = B).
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
        // The offset comes from the value, never from the machine (#724). An
        // entry method is a generated ingress, so its instant-bearing
        // parameters normalize before any guard or `with` update reads them.
        sb.Append(CommonEmitter.EmitInstantParameterNormalization(entry.Params, "        "));
        // ADR-0011: capabilities are required host-supplied parameters; the
        // `with` updates and guards reference them directly, no default injected.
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

        // A C# switch expression reads its arms top down and takes the first
        // whose pattern and `when` hold: the first-match rule of a guarded
        // chain (#744). The analyzer refuses an arm an earlier unguarded arm
        // of the same source shadows, which C# would reject (CS8510).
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

        // A listed source whose guards all fail takes `otherwise rejects`;
        // `NotAllowed` is only for a source the transition does not list.
        // A whole record's open chain (`_`) closes the switch on it.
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

    /// <summary>
    /// The body of a decorating block's entry (#744, Q5): the union's own
    /// entry moves the governed field, with the union's guards, checks and
    /// <c>otherwise</c> read where they were written, and passes on its
    /// rejection; then the shape's own checks, each arrow's alike, and the
    /// new state with the shape's own <c>with</c> updates. The block's
    /// channel is the union's when the union rejects (one error union per
    /// block), so a rejection passes through; otherwise the union can only
    /// say <c>NotAllowed</c>, which the shape says in its own channel.
    /// </summary>
    private static void EmitDecoratingEntry(
        StringBuilder sb, TransitionEntry entry, IReadOnlyList<FieldDecl> fields, StateAccess state,
        string selfType, string errorType, UnionDecl stateUnion, TransitionsBlock unionBlock)
    {
        // A generic union's entries are generic methods: the shape calls the
        // one at the instance its field holds (`BoxTransitions.Fill<long>`).
        var generic = state.Type.IndexOf('<');
        var unionTransitions = (generic < 0 ? state.Type : state.Type[..generic]) + "Transitions";
        var instance = generic < 0 ? "" : state.Type[generic..];
        var args = new List<string> { state.Read };
        args.AddRange(entry.Params.Take(TransitionDecoration.LentParameterCount(entry, stateUnion))
            .Select(p => CommonEmitter.EscapeCSharpIdentifier(p.Name)));
        args.AddRange(unionBlock.Capabilities.Select(CommonEmitter.CapabilityReference));
        // The union's channel is the one it lends the block, so a rejection
        // passes on as it is; a union that rejects nothing says only
        // NotAllowed, which the shape says in its own channel.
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

    /// <summary>
    /// A creation transition's chain (#744): it takes no state, so its guards
    /// read as a ternary chain, first match wins. The chain closes on an
    /// unguarded arrow or on <c>otherwise rejects</c>; the analyzer refuses
    /// one that closes on neither (TRULIC2097) and an arrow after the close.
    /// </summary>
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

    /// <summary>
    /// The value an arrow that passes its checks produces: the target state
    /// (the whole value on a union block, the governed field and the
    /// <c>with</c> updates on a shape block), or the current value for
    /// <c>unchanged</c>. <paramref name="movedTo"/> is the state a decorating
    /// entry's union already moved to.
    /// </summary>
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
            // Qualify the target variant with the union type so the generated
            // C# can resolve it (e.g. OrderStatus.Confirmed, not just Confirmed).
            // A value that enters a type case (#744 with #1241, D8) is
            // itself, which the union converts.
            // The union converts it, spelled at the state's slot where the
            // typed table reads the value's type.
            // A record literal of a case (#744, local review N5) is typed
            // at that slot too.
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

        // Paths that share a first field rebuild it once (#1353), as an
        // expression's `with` does.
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

    /// <summary>
    /// One arrow's outcome: each <c>check … rejects</c> clause as a
    /// right-associated ternary, so the first failing check wins and the
    /// success value is built only once every check holds. Each
    /// <c>because</c> note stays next to the condition it explains.
    /// </summary>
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

    /// <summary>The type of the slot an arrow's target fills: the governed
    /// field's, or the union of a union's own block; null where neither is
    /// known.</summary>
    private static TypeRef? StateSlot(StateAccess state, IReadOnlyList<FieldDecl> fields, UnionDecl? stateUnion) =>
        state.Field is { } field
            ? fields.FirstOrDefault(f => f.Name == field)?.Type
            // The typing pass reads a union block's slot as the union's own
            // type, unlocated, so the conversion it records is the one spelled.
            : stateUnion is { } union
                ? union.TypeParams.Count == 0
                    ? TypeRef.Simple(union.Name)
                    : new TypeRef(union.Name, [.. union.TypeParams.Select(p => TypeRef.Simple(p))], new SourceLocation(0, 0))
                : null;

    /// <summary>Whether <paramref name="target"/> names a value in the
    /// arrow's scope, a parameter of the entry or a name a pattern binds
    /// (<c>Park(h: Hold): Submitted =&gt; h</c>, #744 with #1241 D8). Such a
    /// target enters a type case as itself, which the union converts; this
    /// holds for a module emitted without the analysis that writes
    /// <see cref="TransitionArrow.EnteredCase"/>.</summary>
    private static bool NamesAValue(TransitionEntry? entry, TransitionArrow arrow, AstNode target) =>
        entry is not null
        && target is IdentifierExpr { Name: var name }
        && (entry.Params.Any(p => string.Equals(p.Name, name, StringComparison.Ordinal))
            || TransitionPatterns.BindersAt(entry, arrow).Any(b => string.Equals(b.Name, name, StringComparison.Ordinal)));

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
                $"{statusUnionType}.{id.Name}({ExpressionEmitter.EmitVariantArguments(call, $"{statusUnionType}.{id.Name}")})",
            // Already qualified (QualifiedIdentifierExpr, CallExpr on a qualified target,
            // MemberAccessExpr, etc.) — emit verbatim.
            _ => ExpressionEmitter.Emit(targetVariant)
        };
    }

}
