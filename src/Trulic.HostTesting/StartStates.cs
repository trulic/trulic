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
        var type = start.GetType();
        var state = StateType(type);
        // A type without a block has no entry, so each of its values can be a start.
        if (state.Assembly.GetType($"{state.FullName}Transitions") is not { } block || !block.IsDefined(typeof(TrulicGeneratedAttribute)))
            return;

        var name = Values.NameOf(state);
        if (block.GetCustomAttribute<TrulicEntryStatesAttribute>() is not { } entry)
            throw new GapException($"The generated code of {name} does not tell where its transitions start. Build it with the Trulic version of Trulic.HostTesting.");

        if (block.GetProperty("Initial")?.GetValue(null) is { } initial)
        {
            if (Values.Compare(initial, start) is [var first, ..])
                throw new GapException($"The case starts at another record than the 'init' of {name}: '{first.Path}' differs. Start at {name}Transitions.Initial, and reach the state with steps.");
            return;
        }
        if (entry.States.Count == 0)
            throw new GapException($"The transitions block of {name} has no 'init', so no start is known to be legal. Add one.");

        var at = Values.CaseOf(entry.Field is { } field ? type.GetProperty(field)!.GetValue(start)! : start);
        if (!entry.States.Contains(at))
            throw new GapException($"The case starts at {at}, and {name} starts at {string.Join(" or ", entry.States)}. Start there, and reach {at} with steps.");
    }

    /// <summary>The declared type of a value, which for a case of a union is the union.</summary>
    private static Type StateType(Type type) => type.DeclaringType is { Name: "Variants", DeclaringType: { } union } ? union : type;
}
