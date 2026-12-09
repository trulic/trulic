using System.Collections.Generic;
using System.ComponentModel;

namespace Trulic.Runtime.Internal;

/// <summary>
/// A variant whose payload its rendering shows (#825): a variant of a
/// <c>union</c> or a kind of an <c>error</c> a module declares. Generated code
/// implements it; a host does not. <see cref="ExternFault"/>'s one kind renders
/// the same way without it, so no host-facing type implements an internal one.
/// <para>
/// A declared variant is a record, and its shape does not tell it from any
/// other record, so <see cref="InvariantFormat"/> reads this marker to render it
/// as Trulic constructs it (§3.1.2). A built-in union carries
/// <see cref="IBuiltInVariant"/> instead.
/// </para>
/// </summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public interface IDeclaredVariant
{
    /// <summary>The payload's fields by name, in declaration order; empty for
    /// a payload-free variant.</summary>
    IReadOnlyList<KeyValuePair<string, object?>> Payload { get; }
}
