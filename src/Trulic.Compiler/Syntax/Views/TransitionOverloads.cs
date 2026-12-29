using System;
using System.Collections.Generic;

namespace Trulic.Compiler.Syntax.Views;

/// <summary>The transitions of one name that a call can mean by its number of inputs. The typing pass chooses among them
/// by the input types and records its choice on the call; each later reader takes that record.</summary>
internal static class TransitionOverloads
{
    /// <summary>The indexes of the transitions named <paramref name="name"/> that take <paramref name="passed"/> positional
    /// inputs, and of those that take them when the last inputs fill some of the block's
    /// <paramref name="capabilities"/>. The only transition of a name is the one called, whatever the number.</summary>
    public static (IReadOnlyList<int> Exact, IReadOnlyList<int> WithCapabilities) Taking<T>(
        IReadOnlyList<T> transitions, Func<T, string?> nameOf, Func<T, int> inputsOf, string name, int passed, int capabilities)
    {
        var named = new List<int>();
        for (var i = 0; i < transitions.Count; i++)
            if (string.Equals(nameOf(transitions[i]), name, StringComparison.Ordinal))
                named.Add(i);
        if (named.Count == 1)
            return (named, []);
        return (named.FindAll(i => inputsOf(transitions[i]) == passed),
            named.FindAll(i => passed > inputsOf(transitions[i]) && passed <= inputsOf(transitions[i]) + capabilities));
    }

    /// <summary>The one transition of <see cref="Taking"/>, or null when the number of inputs leaves more than one.</summary>
    public static int? OnlyOne((IReadOnlyList<int> Exact, IReadOnlyList<int> WithCapabilities) taking)
    {
        var first = taking.Exact.Count > 0 ? taking.Exact : taking.WithCapabilities;
        return first.Count == 1 ? first[0] : null;
    }
}
