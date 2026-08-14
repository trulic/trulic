using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// Reads the leading number out of each ADR file name and reports every number
/// that more than one file claims. Backs the CI gate in
/// <see cref="AdrNumberingTests"/>.
/// </summary>
internal static class AdrNumbering
{
    /// <summary>
    /// Groups the given ADR file names or paths by the number each one claims.
    /// A file name with no leading digit claims no number and is skipped.
    /// Leading zeros do not separate two claims, so <c>21-a.md</c> collides
    /// with <c>0021-b.md</c>.
    /// </summary>
    /// <returns>
    /// One line for each colliding number, naming the number and every file that
    /// claims it. An empty string when each number is claimed once.
    /// </returns>
    public static string DuplicateNumberReport(IEnumerable<string> adrFiles)
    {
        var claims = new Dictionary<string, List<string>>(StringComparer.Ordinal);

        foreach (var file in adrFiles)
        {
            var name = Path.GetFileName(file);
            if (!TryReadNumber(name, out var number))
            {
                continue;
            }

            if (!claims.TryGetValue(number, out var claimants))
            {
                claimants = [];
                claims[number] = claimants;
            }

            claimants.Add(name);
        }

        var lines = claims
            .Where(claim => claim.Value.Count > 1)
            .OrderBy(claim => claim.Key.Length)
            .ThenBy(claim => claim.Key, StringComparer.Ordinal)
            .Select(claim =>
                "ADR number " + claim.Key.PadLeft(4, '0')
                + " is claimed by " + claim.Value.Count + " files: "
                + string.Join(", ", claim.Value.OrderBy(name => name, StringComparer.Ordinal)));

        return string.Join("\n", lines);
    }

    /// <summary>
    /// Reads the digit run the file name starts with, less its leading zeros:
    /// <c>0021</c> and <c>21</c> give one number, and an all-zero run gives
    /// <c>0</c>. The number stays text, so no digit run is too long to compare.
    /// </summary>
    private static bool TryReadNumber(string fileName, out string number)
    {
        var digits = 0;
        while (digits < fileName.Length && char.IsAsciiDigit(fileName[digits]))
        {
            digits++;
        }

        if (digits == 0)
        {
            number = "";
            return false;
        }

        var withoutLeadingZeros = fileName[..digits].TrimStart('0');
        number = withoutLeadingZeros.Length == 0 ? "0" : withoutLeadingZeros;
        return true;
    }
}
