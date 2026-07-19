using System.Globalization;

namespace Trulic.Compiler.CodeGen;

/// <summary>
/// Builds the stable documentation anchor fragment for a <c>check</c> clause
/// (#210). A labelled check anchors on its author-chosen label
/// (<c>#/types/Age/check/at-least-18</c>) so the reference survives refactors;
/// an unlabelled check falls back to its positional index within its scope
/// (<c>#/types/Age/check/0</c>). Shared by both documentation emitters so the
/// JSON artifact and the rendered Markdown agree on every fragment.
/// </summary>
internal static class CheckAnchor
{
    /// <param name="anchorBase">
    /// The containing declaration's fragment, e.g. <c>/types/Age</c>,
    /// <c>/shapes/Order</c>, or <c>/functions/AddItem</c>.
    /// </param>
    /// <param name="label">The check's label, or <c>null</c> when omitted.</param>
    /// <param name="index">The check's zero-based position within its scope.</param>
    public static string Fragment(string anchorBase, string? label, int index)
    {
        var leaf = label ?? index.ToString(CultureInfo.InvariantCulture);
        return $"#{anchorBase}/check/{leaf}";
    }
}
