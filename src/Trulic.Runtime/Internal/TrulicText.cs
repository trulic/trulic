using System;
using System.Globalization;
using System.ComponentModel;

namespace Trulic.Runtime.Internal;

/// <summary>
/// The value → text projection behind Trulic's <c>.Text</c> intrinsic: the one
/// EXPLICIT, machine-independent rendering a domain may ask for.
///
/// <para>Implicit rendering is refused (<c>TRULIC2106</c>) because
/// <c>"x" + value</c> called the host's <c>ToString()</c> under the ambient
/// culture, so one value produced different text on different machines — seven
/// renderings of one instant across seven cultures, in three calendars. This is
/// the replacement, and it is the reason the refusal removes an unsound path
/// rather than a capability.</para>
///
/// <para><b>The property.</b> Every rendering here is a function of the VALUE
/// alone: no ambient culture, no ambient time zone. For every type that has a
/// Trulic literal spelling, the text IS that spelling, so it parses back to the
/// same value through the generated boundary parser. That round trip is what
/// makes the choice of format a decision rather than a preference — it ties
/// <c>.Text</c> to the same accepted-format table the boundary and the literal
/// rule already share.</para>
///
/// <para>Rendering routes through <see cref="InvariantFormat"/>, the runtime's
/// single owner of invariant formatting — the same one a failing verify row
/// renders through, so a value reads identically in a domain string and in a
/// diagnostic.</para>
/// </summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public static class TrulicText
{
    /// <summary>The declared alias or member name of a known enum value.</summary>
    public static string OfEnum<TEnum>(TEnum value) where TEnum : struct, Enum =>
        TrulicEnumAliasAttribute.TextOfEnum(value);

    /// <summary>
    /// <paramref name="value"/> as its canonical Trulic text.
    /// </summary>
    /// <exception cref="InvalidOperationException">
    /// <paramref name="value"/> is null. A Trulic value never is, so this is a
    /// DEFECT at the host seam rather than a rejection (§3.11) — see the note
    /// on the null arm below for why it is not empty text.
    /// </exception>
    public static string Of(object? value) => value switch
    {
        // NOT `string.Empty`. A null here is reachable: a host that defeats
        // the generated constructor's nullable annotations can put one where a
        // `String` value belongs (measured, and pinned by
        // `TextProjection_OnANullValue_IsADefect`).
        //
        // Rendering it as "" would PRETEND the value existed and happened to
        // render as nothing (design-philosophy §6). That is the exact shape of
        // the defect this whole rule removes: no diagnostic, no parse error, a
        // wrong answer that looks fine — a row comparing against "" would even
        // pass. A defect is the language's answer for a programmer error, and
        // it is what `Option.Value` already throws when asked for a value that
        // is not there.
        //
        // `TrulicRender.Describe` deliberately answers differently: it renders
        // a FAILING ROW, so it must never throw while reporting a failure. The
        // two have different remits, and this is the domain one.
        null => throw new InvalidOperationException(
            "Cannot render a null as text: a Trulic value is never null. This is a defect at "
            + "the host boundary — a value reached generated code through a constructor or a "
            + "conversion that bypassed its non-null contract."),

        // A string is already text. Returned unchanged rather than quoted:
        // `.Text` yields the VALUE's text, not its source spelling.
        string s => s,

        // A Trulic enum member renders as its declared wire string: the alias
        // when the member carries one, else the member name (#353).
        Enum e => TrulicEnumAliasAttribute.TextOf(e),

        _ => InvariantFormat.FormatValue(value, null, CultureInfo.InvariantCulture),
    };
}
