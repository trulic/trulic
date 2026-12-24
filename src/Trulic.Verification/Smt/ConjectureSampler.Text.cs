using System.Diagnostics.CodeAnalysis;
using System.Numerics;
using System.Text;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Hir;
using Trulic.Compiler.Syntax;

namespace Trulic.Verification.Smt;

[SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Verification inputs must reproduce from a seed.")]
public sealed partial class ConjectureSampler
{
    private const int TextValueLimit = 32;
    private const int TextCandidateLimit = 512;
    private const string Lower = "abcdefghijklmnopqrstuvwxyz";
    private const string Upper = "ABCDEFGHIJKLMNOPQRSTUVWXYZ";
    private const string Digits = "0123456789";

    // Each piece is one NFC code point, the form that a literal and a boundary value have.
    private static readonly string[] WidePieces = ["é", "ß", "İ", "ı", "漢", "😀"];
    private const string Marks = " -_.,:/@#'\"";

    private static Axis RawText(object[] values) => new(values, null, value => value is string,
        (random, retry) => !retry && random.Next(3) == 0 ? values[random.Next(values.Length)] : RandomText(random));

    private static string RandomText(Random random)
    {
        var text = new StringBuilder();
        for (var left = random.Next(13); left > 0; left--)
            _ = random.Next(10) switch
            {
                0 => text.Append(WidePieces[random.Next(WidePieces.Length)]),
                1 or 2 => text.Append(Marks[random.Next(Marks.Length)]),
                3 or 4 => text.Append(Digits[random.Next(Digits.Length)]),
                5 or 6 => text.Append(Upper[random.Next(Upper.Length)]),
                _ => text.Append(Lower[random.Next(Lower.Length)]),
            };
        return text.ToString();
    }

    // The checks of an alias decide which texts exist. Guess from its rows and from the texts and lengths in its checks, then
    // let the evaluator admit each guess. A text that no guess reaches can still come from a row of the rule.
    private static Axis? TextDomain(BoundType type, BoundModule hir, EquivalenceSeeds seeds, IReadOnlyList<FieldCheck>? outer)
    {
        object[] known = [.. StringBoundaries(seeds).Concat((outer ?? []).SelectMany(check => Texts(check.Check.Condition, hir))).Distinct()];
        BoundExpr[] checks = [.. AliasesOf(type, hir).SelectMany(alias => alias.Checks).Select(check => check.Condition)];
        if (checks.Length == 0) return RawText(known);

        if (Admission.Of(type, hir) is not { } admission) return null;
        var values = Admitted([.. TypeRows(type, hir, seeds).Concat<BoundNode>(checks).SelectMany(node => Texts(node, hir)),
            .. known.Cast<string>(), .. Guesses(checks, hir)]);
        if (values.Length == 0) values = Admitted((seeds.RowValues ?? []).OfType<string>());
        return new Axis([.. values], null, value => value is string, values.Length == 0 ? null : (random, _) =>
        {
            var text = values[random.Next(values.Length)];
            for (var tries = random.Next(1, 5); tries > 0; tries--)
                if (Edited(text, random) is var edited && admission.Admits(edited)) text = edited;
            return text;
        }) { Admits = admission.Admits };

        string[] Admitted(IEnumerable<string> texts) =>
            [.. texts.Distinct(StringComparer.Ordinal).Take(TextCandidateLimit).Where(admission.Admits).Take(TextValueLimit)];
    }

    private static IEnumerable<string> Texts(BoundNode root, BoundModule hir) => HirWalk.DescendantsAndSelf(root).Select(node => node switch
    {
        BoundLiteral { Kind: LiteralKind.String } literal => literal.Value,
        BoundConstReference constant => Threshold(constant, hir, null) as string,
        _ => null,
    }).OfType<string>();

    // A check can state a required part, a length, or both.
    private static IEnumerable<string> Guesses(BoundExpr[] checks, BoundModule hir)
    {
        var parts = checks.SelectMany(check => Texts(check, hir)).Append("").Distinct(StringComparer.Ordinal).Take(6).ToArray();
        var lengths = checks.SelectMany(check => Written(check, "Integer", hir)).Cast<BigInteger>()
            .Where(n => n >= 0 && n <= AxisLimit).Select(n => (int)n).Append(8).Distinct().ToArray();
        foreach (var first in parts)
            foreach (var last in parts)
                foreach (var length in lengths)
                    foreach (var fill in "a0A")
                    {
                        var room = length - first.Length - last.Length;
                        if (room >= 0) yield return first + new string(fill, room) + last;
                    }
    }

    private static string Edited(string text, Random random)
    {
        if (text.Length == 0) return text;
        var at = random.Next(text.Length);
        var alphabet = text[at] switch
        {
            >= 'a' and <= 'z' => Lower,
            >= 'A' and <= 'Z' => Upper,
            >= '0' and <= '9' => Digits,
            _ => null,
        };
        if (alphabet is null) return text;
        var other = alphabet[random.Next(alphabet.Length)];
        return random.Next(4) switch
        {
            0 => text.Insert(at, other.ToString()),
            1 => text.Remove(at, 1),
            _ => text.Remove(at, 1).Insert(at, other.ToString()),
        };
    }
}
