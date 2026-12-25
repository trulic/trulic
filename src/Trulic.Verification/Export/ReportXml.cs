using System.Globalization;
using System.Linq;
using System.Xml;
using System.Xml.Linq;

namespace Trulic.Verification;

internal static class ReportXml
{
    /// <summary>The text of a report. XML has no form for some characters, so an escape takes the place of each.</summary>
    internal static string Text(XDocument document)
    {
        foreach (var attribute in document.Descendants().Attributes().Where(a => Legal(a.Value) != a.Value).ToList())
            attribute.Value = Legal(attribute.Value);
        foreach (var text in document.DescendantNodes().OfType<XText>().Where(t => Legal(t.Value) != t.Value).ToList())
            text.Value = Legal(text.Value);
        return document.ToString(SaveOptions.None);
    }

    private static string Legal(string text) => text.Select((_, i) => i).All(i => IsLegal(text, i)) ? text
        : string.Concat(text.Select((c, i) =>
            IsLegal(text, i) ? c.ToString() : "\\u" + ((int)c).ToString("X4", CultureInfo.InvariantCulture)));

    private static bool IsLegal(string text, int at) =>
        char.IsHighSurrogate(text[at]) ? at + 1 < text.Length && char.IsLowSurrogate(text[at + 1])
        : char.IsLowSurrogate(text[at]) ? at > 0 && char.IsHighSurrogate(text[at - 1])
        : XmlConvert.IsXmlChar(text[at]);
}
