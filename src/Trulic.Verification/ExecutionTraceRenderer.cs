using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace Trulic.Verification;

public static class ExecutionTraceRenderer
{
    public static IReadOnlyList<string> Render(ExecutionTrace? trace)
    {
        var lines = new List<string>();
        if (trace is null || trace.IsEmpty)
            return lines;

        if (trace.Bindings.Count > 0)
        {
            lines.Add("values:");
            foreach (var b in trace.Bindings)
            {
                var valueLines = b.RenderedValue.ReplaceLineEndings("\n").Split('\n');
                var suffix = b.Tags.Count > 0 ? "  @" + string.Join(" @", b.Tags) : string.Empty;
                var head = $"  {b.Name} = ";
                lines.Add(head + valueLines[0] + (valueLines.Length == 1 ? suffix : string.Empty));
                var pad = new string(' ', head.Length);
                for (var i = 1; i < valueLines.Length; i++)
                {
                    var last = i == valueLines.Length - 1;
                    lines.Add(pad + valueLines[i] + (last ? suffix : string.Empty));
                }
            }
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
