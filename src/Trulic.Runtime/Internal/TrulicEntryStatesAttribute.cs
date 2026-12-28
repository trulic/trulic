using System;
using System.Collections.Generic;
using System.ComponentModel;

namespace Trulic.Runtime.Internal;

/// <summary>Publishes, on a generated <c>{Type}Transitions</c> class, the states its <c>transitions</c> block starts in,
/// so that a tool can refuse a start that no command can reach.</summary>
[AttributeUsage(AttributeTargets.Class, AllowMultiple = false, Inherited = false)]
[EditorBrowsable(EditorBrowsableState.Never)]
public sealed class TrulicEntryStatesAttribute : Attribute
{
    public TrulicEntryStatesAttribute(string? field, params string[] states)
    {
        Field = field;
        States = states;
    }

    /// <summary>The field that holds the state, or null when the type is the state.</summary>
    public string? Field { get; }

    /// <summary>The case names of the start states. A block that moves a whole record, or that states no entry, has
    /// none.</summary>
    public IReadOnlyList<string> States { get; }
}
