using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Naming;

namespace Trulic.Compiler.Lowering;

/// <summary>The members a <c>transitions</c> block lowers to, which the analysis rules that guard their names
/// and the emitter that writes them both read.</summary>
internal static class TransitionSurface
{
    internal enum EntryArgumentKind { State, Parameter, Capability }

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

    /// <summary>The union the field a block of <paramref name="owner"/> moves holds, declared in
    /// <paramref name="module"/> or a module it sees; null when the block moves the whole record or the field holds no
    /// union.</summary>
    internal static BoundTypeDeclaration? GovernedUnion(
        Hir.BoundRecordDecl owner, ModuleDecl module, IReadOnlyDictionary<string, ModuleDecl> moduleLookup)
    {
        if (owner.Transitions?.TargetField is not { } field
            || owner.Fields.FirstOrDefault(f => f.Name == field)?.Type.Head is not { } typeName)
            return null;
        var simple = typeName.Contains('.') ? typeName.Substring(typeName.LastIndexOf('.') + 1) : typeName;
        return VariantDomains.UnionNamed(module, simple, moduleLookup);
    }

    internal sealed record BlockPlan(
        bool IsTerminal, bool InitialRecord, bool SeedState, bool Commands, bool CommandReplay, bool Facts);

    internal static BlockPlan PlanOf(IReadOnlyList<string> typeParams, Hir.BoundTransitions block)
    {
        var initialRecord = block.GeneratesInitial(typeParams) && block.InitRecord is not null;
        var seedState = !initialRecord && block.TargetField is null && block.InitState is not null;
        var commands = block.GeneratesCommands(typeParams);
        return new BlockPlan(
            IsTerminal: !block.WholeRecord,
            InitialRecord: initialRecord,
            SeedState: seedState,
            Commands: commands,
            CommandReplay: commands
                && (initialRecord || seedState || (block.TargetField is null && block.Entries.Any(e => e.IsCreation))),
            Facts: typeParams.Count == 0 && block.Handles.Length > 0);
    }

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
        string declName, IReadOnlyList<string> typeParams, Hir.BoundTransitions block) =>
        EmittedBlockMembers(declName, PlanOf(typeParams, block), block.Entries.Select(entry => entry.Name));

    internal static IReadOnlyDictionary<string, string> EmittedBlockMembers(
        string declName, IReadOnlyList<string> typeParams, TransitionsBlock block) =>
        EmittedBlockMembers(declName, PlanOf(typeParams, block), block.Entries.Select(entry => entry.Name));

    private static Dictionary<string, string> EmittedBlockMembers(
        string declName, BlockPlan plan, IEnumerable<string> entryNames)
    {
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
            members[TransitionOwnership.CommandUnion] = "the nested `Command` union";
        }
        if (plan.CommandReplay)
            members["Replay"] = "`Replay(commands)`";
        foreach (var entryName in entryNames)
        {
            var question = TransitionOwnership.CanName(entryName);
            if (!members.ContainsKey(question))
                members[question] = $"`{question}`, the question of `{entryName}`";
        }
        return members;
    }

    internal const string StateParameterName = "self";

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

    internal static IEnumerable<(EntryArgumentKind Kind, int Index)> EntryArguments(
        Hir.BoundTransitionEntry entry, IReadOnlyList<string> capabilities) =>
        EntryArguments(entry.IsCreation, entry.Parameters.Length, capabilities.Count);

    internal static IEnumerable<(EntryArgumentKind Kind, int Index)> EntryArguments(
        bool isCreation, int parameterCount, int capabilityCount)
    {
        if (!isCreation)
            yield return (EntryArgumentKind.State, 0);
        for (var i = 0; i < parameterCount; i++)
            yield return (EntryArgumentKind.Parameter, i);
        for (var i = 0; i < capabilityCount; i++)
            yield return (EntryArgumentKind.Capability, i);
    }

    internal static bool EmitsParameterlessMethod(
        TransitionEntry entry, IReadOnlyList<string> typeParams, TransitionsBlock block) =>
        typeParams.Count == 0 && !EntryArguments(entry, block.Capabilities).Any();

    internal static bool EmitsParameterlessMethod(
        Hir.BoundTransitionEntry entry, IReadOnlyList<string> typeParams, Hir.BoundTransitions block) =>
        typeParams.Count == 0 && !EntryArguments(entry.IsCreation, entry.Parameters.Length,
            block.CapabilitiesInForce.Length > 0 ? block.CapabilitiesInForce.Length : block.Capabilities.Length).Any();

    internal static string CommandField(TransitionEntry entry, ParamDecl parameter) => CommandField(entry.Name, parameter.Name);

    internal static string CommandField(Hir.BoundTransitionEntry entry, Hir.BoundParameter parameter) =>
        CommandField(entry.Name, parameter.Name);

    internal static string CommandField(string entry, string parameter)
    {
        var pascal = CSharpSpelling.ToPascalCase(parameter);
        return string.Equals(pascal, entry, StringComparison.Ordinal)
            ? CSharpSpelling.EscapeCSharpIdentifier(parameter)
            : pascal;
    }
}
