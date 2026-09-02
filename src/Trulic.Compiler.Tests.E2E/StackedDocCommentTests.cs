using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Xunit;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// A <c>&lt;/summary&gt;</c> immediately followed by a <c>&lt;summary&gt;</c>
/// means a new member was inserted between an existing doc comment and the
/// member it documented: the doc now describes the wrong method, and the
/// member it was written for is undocumented.
/// <para>
/// Nothing else sees this. The compiler accepts it under
/// <c>GenerateDocumentationFile</c> with <c>TreatWarningsAsErrors</c>, so it
/// builds clean and ships — it arrived three times in one commit that way,
/// which is what this gate exists for.
/// </para>
/// </summary>
public class StackedDocCommentTests
{
    /// <summary>
    /// The sites present when this gate was written. They are pre-existing and
    /// outside the change that added it, so the count is asserted rather than
    /// the population repaired: a new one anywhere under <c>src/</c> moves the
    /// number and fails here, listing every site so the new one is obvious.
    /// </summary>
    private const int KnownStackedSites = 7;

    // Declared open-before-close for the same reason the condition is one
    // line: the reverse order would make these two lines a match.
    private const string Open = "<summary>";
    private const string Close = "</summary>";

    [Fact]
    public void NoNewStackedDocComment_IsIntroducedAnywhereUnderSrc()
    {
        var root = Path.Combine(GoldenFile.RepoRoot(), "src");
        var found = new List<string>();

        foreach (var file in Directory.EnumerateFiles(root, "*.cs", SearchOption.AllDirectories))
        {
            if (file.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                || file.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
            {
                continue;
            }

            var lines = File.ReadAllLines(file);
            for (var i = 0; i < lines.Length - 1; i++)
            {
                // The tags live in Open/Close above rather than inline, and
                // are declared open-before-close, so this file does not match
                // its own scan.
                if (lines[i].Contains(Close, StringComparison.Ordinal) && lines[i + 1].Contains(Open, StringComparison.Ordinal))
                {
                    found.Add($"  {Path.GetRelativePath(root, file)}:{i + 2}");
                }
            }
        }

        Assert.True(
            found.Count == KnownStackedSites,
            $"Stacked <summary> sites moved from {KnownStackedSites} to {found.Count}. "
            + (found.Count > KnownStackedSites
                ? "A new one means a doc comment describes the member below it rather than the one "
                  + "it was written for, leaving that member undocumented. Move the inserted member "
                  + "below the comment it displaced."
                : "One fewer means a site was repaired, which is welcome — lower the count so the "
                  + "gate keeps its grip.")
            + " Every site now present:\n"
            + string.Join('\n', found.OrderBy(f => f, StringComparer.Ordinal)));
    }
}
