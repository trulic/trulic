using System.Collections;
using System.Collections.Generic;
using System.ComponentModel;

namespace Trulic.Runtime.Internal;

/// <summary>
/// The texts that a form or a query string holds under one name. The name does not tell a value from a list, so
/// a scalar reads <see cref="Text"/> and a list reads each text.
/// </summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public sealed class TextValues(IReadOnlyList<string?> texts) : IReadOnlyList<object?>
{
    /// <summary>The one text of a scalar, or null for more than one.</summary>
    public string? Text => texts.Count == 1 ? texts[0] : null;

    /// <summary>Whether a Razor check box gave the texts: <c>true</c> before its hidden <c>false</c>.</summary>
    public bool IsChecked => texts is [("true" or "True"), ("false" or "False")];

    public int Count => texts.Count;

    public object? this[int index] => texts[index];

    public IEnumerator<object?> GetEnumerator() => texts.GetEnumerator();

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

    public override string ToString() => string.Join(", ", texts);
}
