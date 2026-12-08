using System.Collections.Generic;
using System.Text;

namespace Trulic.Verification;

public static class WitnessPrettyPrinter
{
    public static string Format(WitnessModel witness)
    {
        var sb = new StringBuilder();
        Format(witness, sb, indent: 0);
        return sb.ToString();
    }

    public static string FormatActualExpected(string? expected, string? actual)
    {
        var expectedText = expected ?? "?";
        var actualText = actual ?? "?";
        bool multiline = expectedText.Contains('\n') || actualText.Contains('\n');
        var sb = new StringBuilder();
        if (multiline)
        {
            sb.Append("expected:\n");
            AppendIndented(sb, expectedText, indent: 2);
            sb.Append("\nactual:\n");
            AppendIndented(sb, actualText, indent: 2);
        }
        else
        {
            sb.Append("expected: ").Append(expectedText);
            sb.Append('\n');
            sb.Append("actual:   ").Append(actualText);
        }
        return sb.ToString();
    }

    public static string FormatResult(VerificationResult result)
    {
        var hasAv = result.Actual is not null || result.Expected is not null;
        var hasWitness = result.Witness is not null;
        if (!hasAv && !hasWitness) return string.Empty;
        var sb = new StringBuilder();
        if (hasAv)
            sb.Append(FormatActualExpected(result.Expected, result.Actual));
        if (hasWitness)
        {
            if (hasAv) sb.Append("\n\n");
            sb.Append("witness:\n");
            AppendIndented(sb, Format(result.Witness!), indent: 2);
        }
        return sb.ToString();
    }

    private static void Format(WitnessModel witness, StringBuilder sb, int indent)
    {
        switch (witness.Kind)
        {
            case WitnessKind.Primitive:
                sb.Append(witness.PrimitiveValue ?? "?");
                break;
            case WitnessKind.Shape:
                FormatFields(name: null, fields: witness.Fields, sb, indent);
                break;
            case WitnessKind.Variant:
                FormatFields(name: witness.VariantName, fields: witness.Fields, sb, indent);
                break;
            case WitnessKind.List:
                FormatList(witness.Elements, sb, indent);
                break;
        }
    }

    private static void FormatFields(
        string? name,
        IReadOnlyDictionary<string, WitnessModel>? fields,
        StringBuilder sb,
        int indent)
    {
        if (name is not null) sb.Append(name).Append(' ');
        if (fields is null || fields.Count == 0)
        {
            sb.Append("{}");
            return;
        }
        sb.Append("{\n");
        var keys = new List<string>(fields.Keys);
        keys.Sort(System.StringComparer.Ordinal);
        foreach (var key in keys)
        {
            AppendIndent(sb, indent + 2);
            sb.Append(key).Append(": ");
            Format(fields[key], sb, indent + 2);
            sb.Append('\n');
        }
        AppendIndent(sb, indent);
        sb.Append('}');
    }

    private static void FormatList(
        IReadOnlyList<WitnessModel>? elements, StringBuilder sb, int indent)
    {
        if (elements is null || elements.Count == 0)
        {
            sb.Append("[]");
            return;
        }
        sb.Append("[\n");
        for (int i = 0; i < elements.Count; i++)
        {
            AppendIndent(sb, indent + 2);
            Format(elements[i], sb, indent + 2);
            sb.Append('\n');
        }
        AppendIndent(sb, indent);
        sb.Append(']');
    }

    private static void AppendIndent(StringBuilder sb, int width)
    {
        for (int i = 0; i < width; i++) sb.Append(' ');
    }

    private static void AppendIndented(StringBuilder sb, string text, int indent)
    {
        text = text.ReplaceLineEndings("\n");
        int start = 0;
        for (int i = 0; i < text.Length; i++)
        {
            if (text[i] == '\n')
            {
                AppendIndent(sb, indent);
                sb.Append(text, start, i - start);
                sb.Append('\n');
                start = i + 1;
            }
        }
        if (start < text.Length)
        {
            AppendIndent(sb, indent);
            sb.Append(text, start, text.Length - start);
        }
    }
}
