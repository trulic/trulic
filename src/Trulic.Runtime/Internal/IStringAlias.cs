using System.ComponentModel;

namespace Trulic.Runtime.Internal;

/// <summary>
/// An alias whose chain ends at <c>String</c> (#825). Generated code implements
/// it; a host does not.
/// <para>
/// A variant's field or a union's type case that holds one renders as a
/// <c>String</c> does, a quoted literal (§3.1.2). The field's type may be a
/// type parameter, so <see cref="InvariantFormat"/> decides from the value
/// rather than from the declaration.
/// </para>
/// </summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public interface IStringAlias
{
    /// <summary>The string the alias holds, at the end of its chain.</summary>
    string Text { get; }
}
