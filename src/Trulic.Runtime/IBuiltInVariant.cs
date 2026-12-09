using Trulic.Runtime.Internal;

namespace Trulic.Runtime;

/// <summary>
/// Marks a union the LANGUAGE declares, rather than one a module does.
/// <para>
/// Every built-in union is laid out as an emitted one. It has nested backing
/// records under <c>Variants</c>, and static readonly members under the
/// declared name. So nothing about the SHAPE tells the two apart. This marker
/// does. One consumer needs it. <c>.Text</c> renders a built-in variant by its
/// name, and a declared one through <see cref="IDeclaredVariant"/> (§3.1.2).
/// </para>
/// <para>
/// A marker rather than a written-down list of type names. A list drifted as
/// soon as a third built-in union existed, which rendered as a record while
/// its siblings rendered their variant name.
/// <c>BuiltInVariantRenderingTests</c> derives its axis from this marker. So a
/// fourth built-in union is covered when it is declared.
/// </para>
/// <para>
/// Internal: it is a fact the runtime uses about itself, and no host or
/// emitted code reads it.
/// </para>
/// </summary>
internal interface IBuiltInVariant
{
}
