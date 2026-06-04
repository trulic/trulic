using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace Trulic.Verification;

/// <summary>
/// Renders an <see cref="ExecutionTrace"/> (#344) to plain text lines shared by
/// every surface — the CLI styles them with colour, the LSP joins them into a
/// hover/decoration. Output is markup-free so each consumer escapes/decorates
/// as it needs.
/// </summary>
public static class ExecutionTraceRenderer
{
    /// <summary>
    /// Plain-text lines explaining a failure: each captured binding as
    /// <c>name = value</c> (with a <c>@PII</c> marker when the binding is
    /// governed), followed by a compact branch path. Empty when there is
    /// nothing to show.
    /// </summary>
    public static IReadOnlyList<string> Render(ExecutionTrace trace)
    {
        var lines = new List<string>();
        if (trace is null || trace.IsEmpty)
            return lines;

        if (trace.Bindings.Count > 0)
        {
            lines.Add("values:");
            foreach (var b in trace.Bindings)
                lines.Add($"  {b.Name} = {b.RenderedValue}" + (b.Pii ? "  @PII" : string.Empty));
        }

        if (trace.Branches.Count > 0)
        {
            var path = string.Join(", ", trace.Branches.Select(
                s => "b" + s.BranchId.ToString(CultureInfo.InvariantCulture)
                   + "→" + s.OutcomeId.ToString(CultureInfo.InvariantCulture)));
            lines.Add("path: " + path);
        }

        return lines;
    }
}
