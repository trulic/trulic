using System.Text.RegularExpressions;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// The shell reading the workflow gates share: which text in a <c>run:</c>
/// script is a command, and how a command splits into words.
/// </summary>
/// <remarks>
/// One reader rather than one per gate, for the reason <see cref="WorkflowYaml"/>
/// gives for the YAML: two gates asking the same question separately give
/// different answers, and the narrower one goes quiet without saying so. Two
/// gates over these scripts already asked it — one stripped comments and one did
/// not, and the one that did not credited a command the shell would never run.
/// </remarks>
internal static class ShellScript
{
    private static readonly Regex Word = new(@"""[^""]*""|'[^']*'|\S+", RegexOptions.Compiled);

    /// <summary>
    /// The commands a script holds: continuations joined so a command spanning
    /// lines is one, and comments removed so text the shell never runs is not
    /// read as a command.
    /// </summary>
    public static IEnumerable<string> Commands(string script) =>
        script.Replace("\\\n", " ", StringComparison.Ordinal)
            .Split('\n')
            .Select(WithoutComment)
            .Where(line => line.Trim().Length > 0);

    /// <summary>
    /// Shell words, with quoted runs kept whole and their quotes dropped. A
    /// <c>${{ … }}</c> expression is NOT one word here; a reader needing that
    /// keeps its own splitter and says why.
    /// </summary>
    public static List<string> Words(string line) =>
        [.. Word.Matches(line).Select(match => match.Value.Trim('"', '\'')).Where(word => word.Length > 0)];

    /// <summary>
    /// A line without its comment. A <c>#</c> opens one only outside quotes and
    /// at a word boundary, so <c>--filter '#tag'</c> survives.
    /// </summary>
    public static string WithoutComment(string line)
    {
        var quote = '\0';

        for (var index = 0; index < line.Length; index++)
        {
            var current = line[index];

            if (quote != '\0')
            {
                if (current == quote)
                {
                    quote = '\0';
                }

                continue;
            }

            if (current is '"' or '\'')
            {
                quote = current;
            }
            else if (current == '#' && (index == 0 || char.IsWhiteSpace(line[index - 1])))
            {
                return line[..index];
            }
        }

        return line;
    }
}
