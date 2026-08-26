using System;
using System.Linq;
using System.Text;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// One fenced <c>```trulic</c> code block extracted from a Markdown document,
/// carrying enough position information to point a reader at the exact block
/// when the docs-snippets gate rejects it.
/// </summary>
/// <param name="RelativePath">Doc path relative to the repo root.</param>
/// <param name="BlockIndex">Zero-based index of this trulic block within the file.</param>
/// <param name="StartLine">1-based line of the opening fence in the source file.</param>
/// <param name="InfoString">The fence info string after the language token (e.g. <c>ignore</c>).</param>
/// <param name="Code">The block body (fence lines excluded), normalized to LF.</param>
public sealed record DocSnippet(
    string RelativePath,
    int BlockIndex,
    int StartLine,
    string InfoString,
    string Code)
{
    /// <summary>
    /// A block opts out of the compile gate with an <c>ignore</c> (or
    /// <c>no-check</c>) flag in its info string — used for deliberately-invalid
    /// examples, illustrative fragments, and pseudo-code that cannot stand alone
    /// as a compilable module.
    /// </summary>
    public bool IsIgnored => HasFlag("ignore") || HasFlag("no-check");

    /// <summary>
    /// A block opts IN to the strongest gate with an <c>emit</c> flag
    /// (<c>```trulic emit</c>): beyond parse + semantic analysis, its emitted C#
    /// (host code and verification manifest) must compile under Roslyn.
    /// <para>
    /// Semantic analysis alone cannot see a codegen defect — #586 shipped a
    /// documented <c>match</c> guard whose emitted pattern Roslyn rejected, and
    /// the gate was blind to it twice over: the block was <c>ignore</c>d, and
    /// the gate stopped at analysis. A block carrying this flag must be a
    /// complete, self-contained module.
    /// </para>
    /// </summary>
    public bool RequiresEmit => HasFlag("emit");

    /// <summary>
    /// A block opts OUT of having its <c>verify</c> rows executed with a
    /// <c>no-verify</c> flag (<c>```trulic emit no-verify</c>), under the
    /// opt-out policy in ADR-0017. Only meaningful on an <c>emit</c>-gated
    /// block, because that is the only population whose rows run.
    /// <para>
    /// Carrying no rows is not on its own a reason to take the flag: a block
    /// shows no rows because nobody wrote any, so accepting that lets any block
    /// leave the executed set by deleting its rows. The reason has to be that
    /// the rows CANNOT run — external state, or a deliberately-broken teaching
    /// example. No block in the corpus carries it today, which
    /// <c>DocsSnippetsCompilationTests.VerifyExecutionOptOuts_AreExactlyTheExpectedSet</c>
    /// asserts.
    /// </para>
    /// </summary>
    public bool SkipsVerifyExecution => HasFlag("no-verify");

    /// <summary>
    /// Whether the block's text opens a <c>verify</c> block. Textual on
    /// purpose: an <c>ignore</c>d block need not parse, and this predicate's
    /// population includes every one of them — it measures how much of the
    /// documented `verify` surface the execution gate does NOT reach.
    /// </summary>
    public bool DeclaresVerifyRows =>
        Code.Split('\n').Any(line =>
        {
            var trimmed = line.TrimStart();
            if (!trimmed.StartsWith("verify", StringComparison.Ordinal) || trimmed.Length == "verify".Length)
                return false;
            // The terminator is "not an identifier character", not "whitespace":
            // the lexer separates the keyword from the label, so `verify"a label"`
            // parses, and a whitespace test would drop such a block out of this
            // measured population without failing anything.
            var next = trimmed["verify".Length];
            return !char.IsLetterOrDigit(next) && next != '_';
        });

    /// <summary>
    /// The diagnostic code a block DEMONSTRATES, from a <c>fails &lt;CODE&gt;</c>
    /// flag (<c>```trulic fails TRULIC3002</c>); <c>null</c> when the block is
    /// an ordinary one that must analyse cleanly.
    /// <para>
    /// A doc that states a rule the build enforces has two ways to say so, and
    /// only one of them is checkable. It can ASSERT the refusal in prose, which
    /// nothing re-reads — that is how the Contract Rejection Obligation claim
    /// stood in four documents for four releases while the toolchain shipped a
    /// warning (#859). Or it can SHOW the refused program, and let the gate
    /// insist the refusal is still real. An `ignore`d counter-example is the
    /// first shape wearing the second's clothes: nothing compiles it, so it
    /// goes on illustrating a refusal that has stopped happening.
    /// </para>
    /// </summary>
    public string? DemonstratedFailure
    {
        get
        {
            var tokens = Tokens();
            var at = Array.IndexOf(tokens, "fails");
            return at >= 0 && at + 1 < tokens.Length ? tokens[at + 1] : null;
        }
    }

    private bool HasFlag(string flag) =>
        Tokens().Any(t => string.Equals(t, flag, StringComparison.Ordinal));

    private string[] Tokens() =>
        InfoString.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
}

/// <summary>
/// Extracts fenced <c>```trulic</c> code blocks from Markdown. Recognizes
/// CommonMark backtick fences of length ≥ 3, matches the closing fence by
/// character and length, and records each block's info string so the gate can
/// honor per-block opt-out flags. Only <c>trulic</c>-tagged fences are returned;
/// <c>csharp</c>/<c>json</c>/untagged fences are skipped.
/// </summary>
public static class DocSnippetExtractor
{
    public static IReadOnlyList<DocSnippet> Extract(string relativePath, string markdown)
    {
        var text = markdown.Replace("\r\n", "\n").Replace("\r", "\n");
        var lines = text.Split('\n');
        var snippets = new List<DocSnippet>();
        var blockIndex = 0;

        var i = 0;
        while (i < lines.Length)
        {
            var line = lines[i];
            if (!TryParseOpeningFence(line, out var fenceLen, out var info))
            {
                i++;
                continue;
            }

            var startLine = i + 1;
            var body = new StringBuilder();
            var j = i + 1;
            var closed = false;
            for (; j < lines.Length; j++)
            {
                if (IsClosingFence(lines[j], fenceLen))
                {
                    closed = true;
                    break;
                }
                body.Append(lines[j]).Append('\n');
            }

            var language = FirstToken(info);
            if (string.Equals(language, "trulic", StringComparison.Ordinal))
            {
                var rest = info.Length > language.Length ? info[language.Length..].Trim() : string.Empty;
                snippets.Add(new DocSnippet(relativePath, blockIndex++, startLine, rest, body.ToString()));
            }

            // Advance past the closing fence (or to EOF for an unterminated block).
            i = closed ? j + 1 : j;
        }

        return snippets;
    }

    private static bool TryParseOpeningFence(string line, out int fenceLen, out string info)
    {
        fenceLen = 0;
        info = string.Empty;
        var trimmed = line.TrimStart();
        var count = 0;
        while (count < trimmed.Length && trimmed[count] == '`') count++;
        if (count < 3)
            return false;
        // An opening info string may not itself contain a backtick (CommonMark).
        var infoSpan = trimmed[count..];
        if (infoSpan.Contains('`'))
            return false;
        fenceLen = count;
        info = infoSpan.Trim();
        return true;
    }

    private static bool IsClosingFence(string line, int openLen)
    {
        var trimmed = line.TrimStart();
        var count = 0;
        while (count < trimmed.Length && trimmed[count] == '`') count++;
        if (count < openLen)
            return false;
        // A closing fence carries no info string.
        return trimmed[count..].Trim().Length == 0;
    }

    private static string FirstToken(string info)
    {
        var idx = info.IndexOfAny([' ', '\t']);
        return idx < 0 ? info : info[..idx];
    }
}
