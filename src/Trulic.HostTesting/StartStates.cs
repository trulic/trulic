using System.Reflection;
using Trulic.Runtime.Internal;

namespace Trulic.HostTesting;

/// <summary>Refuses a start that no command reaches from an entry of the <c>transitions</c> block. A difference after such a
/// start would say nothing about the host.</summary>
internal static class StartStates
{
    /// <exception cref="GapException">The start is not an entry, or nothing tells whether it is one.</exception>
    public static void Require(object start)
    {
        // A type without a block has no entry, so each of its values can be a start.
        if (BlockOf(start) is not { } block)
            return;

        var name = Values.NameOf(StateType(start.GetType()));
        if (block.GetCustomAttribute<TrulicEntryStatesAttribute>() is not { } entry)
            throw new GapException($"The generated code of {name} does not tell where its transitions start. Build it with the Trulic version of Trulic.HostTesting.");

        if (block.GetProperty("Initial")?.GetValue(null) is { } initial)
        {
            if (Values.Compare(initial, start) is [var first, ..])
                throw new GapException($"The case starts at another record than the 'init' of {name}: '{first.Path}' differs. Start at {name}Transitions.Initial, and reach the state with steps.");
            return;
        }
        if (entry.States.Count == 0)
            throw new GapException($"No start of {name} is known to be legal, because its transitions block has no 'init' or moves a whole generic record.");

        var at = Values.CaseOf(entry.Field is { } field ? start.GetType().GetProperty(field)!.GetValue(start)! : start);
        if (!entry.States.Contains(at))
            throw new GapException($"The case starts at {(AreRedacted(start) ? TrulicRender.Redacted : at)}, and {name} starts at {string.Join(" or ", entry.States)}. Start there, and reach a later state with steps.");
    }

    /// <summary>Whether a tag redacts the field that the block of <paramref name="state"/> moves.</summary>
    public static bool AreRedacted(object state) =>
        BlockOf(state)?.GetCustomAttribute<TrulicEntryStatesAttribute>()?.Field is { } field && Values.Redacts(state, field);

    internal static RecordedCommand? Command(Type state, Type step)
    {
        if (step.DeclaringType is not { Name: "Command" } command || command.DeclaringType != state ||
            step.BaseType != command || BlockOf(state) is not { } block)
            return null;

        // Only a machine with unique command names has a generated Command union.
        foreach (var method in block.GetMethods(BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic))
            if (method.GetCustomAttribute<TrulicRuleAttribute>() is { Question: false, Owner: { } owner } rule &&
                rule.Key == step.Name)
                return new(rule.Module, owner, rule.Key);
        return null;
    }

    private static Type? BlockOf(object state) => BlockOf(StateType(state.GetType()));

    /// <summary>The generated <c>{Type}Transitions</c> class, whose name has no type parameters.</summary>
    private static Type? BlockOf(Type type)
    {
        return type.Assembly.GetType($"{type.FullName!.Split('`')[0]}Transitions") is { } block && block.IsDefined(typeof(TrulicGeneratedAttribute))
            ? block
            : null;
    }

    /// <summary>The declared type of a value, which for a case of a union is the union.</summary>
    private static Type StateType(Type type) => type.DeclaringType is { Name: "Variants", DeclaringType: { } union } ? union : type;
}
