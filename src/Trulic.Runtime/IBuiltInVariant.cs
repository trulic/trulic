namespace Trulic.Runtime;

/// <summary>
/// Marks a union the LANGUAGE declares, rather than one a module does.
/// <para>
/// Every built-in union is laid out as an emitted one — nested backing records
/// under <c>Variants</c>, static readonly members under the declared name — so
/// nothing about the SHAPE tells the two apart. This marker is what does, and
/// it exists because one consumer has to: <c>.text</c> renders a built-in
/// variant by its name, and a declared union by the host default
/// (<c>docs/language-reference.md</c> §3.1.2).
/// </para>
/// <para>
/// A marker rather than a written-down list of type names. A list drifted the
/// moment a third built-in union existed: <c>InvalidStateError</c> rendered
/// <c>InvalidState { }</c> while its two siblings rendered their variant name,
/// and nothing noticed. <c>BuiltInVariantRenderingTests</c> derives its axis
/// from this marker, so a fourth built-in union is covered when it is declared.
/// </para>
/// <para>
/// Internal: it is a fact the runtime uses about itself, and no host or
/// emitted code reads it.
/// </para>
/// </summary>
internal interface IBuiltInVariant
{
}
