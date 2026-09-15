using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Trulic.Compiler.Analysis;
using Xunit;

namespace Trulic.Verification.Tests.Smt;

/// <summary>
/// Pins the invariant the #367 soundness argument rests on: the equality
/// policy's opaque-scalar table and the compiler's built-in type names are the
/// same set, modulo the three documented exceptions.
/// <para>
/// Why this matters. `UndeclaredEquality` is reached only when NOTHING in the
/// parsed module set declares the name, and it then grants Z3 `=` on the type's
/// spelling alone. That is sound only because a Trulic program cannot reference
/// a type without it being parsed — so an undeclared name must be a built-in.
/// If the policy table ever listed a name that is NOT a built-in, that name
/// would be user-declarable and the encoder would trust a spelling again, which
/// is precisely the hole the evidence-based classifier closed. Drift in the
/// other direction is merely conservative (a new built-in falls to its sort
/// family and refuses), but it is still worth knowing about.
/// </para>
/// The two lists live in different files and different languages, so nothing
/// but this test ties them together.
/// </summary>
public class SmtEncodingPolicyScalarTableTests
{
    /// <summary>
    /// Built-ins deliberately absent from the policy's NAME table. They are not
    /// exceptions to the soundness argument — every one still answers
    /// <c>ByValue</c> — they just reach it by the other route.
    /// </summary>
    private static readonly HashSet<string> ExpectedExceptions = new(StringComparer.Ordinal)
    {
        // Carried by a primitive Z3 sort: SortFamily maps these to
        // IntSort / RealSort / BoolSort, and PrimitiveEquality answers ByValue
        // from the sort, so no name-table entry is needed.
        "Integer", "Int32", "Int64", "Decimal", "Boolean", "Money",
        // Stays on the uninterpreted family: an extern fault carries no declared
        // equality the encoder can expand, so it refuses.
        "ExternFault",
        // Same, for the same reason: a Locale is a closed union of case
        // tailorings, and the encoder expands no variant equality (#729).
        "Locale",
        // And a DayOfWeek is a closed union of seven days (#795, ADR-0029).
        "DayOfWeek",
        // A Collation exists only as a host-supplied capability. Collated sort
        // refuses before scalar equality encoding can ask about the value.
        "Collation",
        // `CalendarDuration` is NOT an exception (#798, ADR-0029). It is a
        // scalar whose value rides in the sort element, exactly as `Zone` and
        // `Duration` do, so it carries a name-table row. What refuses over it
        // is ARITHMETIC, and that is a different question: ADR-0029 says the
        // name "still carries an uninterpreted sort, so EQUALITY over it
        // discharges". `CalendarShiftFault` is not here either, for the reason
        // `DaylightSavingFault` is not: an error name is no built-in TYPE
        // name, so the set this list subtracts from never held it.
    };

    /// <summary>
    /// The names the policy maps to <c>ByValue</c> by literal match, read from
    /// the policy source itself so the assertion cannot drift with it.
    /// </summary>
    private static HashSet<string> PolicyScalarTable()
    {
        var source = File.ReadAllText(PolicyModulePath());
        var body = source[source.IndexOf("pure UndeclaredEquality", StringComparison.Ordinal)..];

        // Only the match arms in the body, not the verify rows above it.
        var arms = body[body.IndexOf("return match typeName {", StringComparison.Ordinal)..];
        arms = arms[..arms.IndexOf("};", StringComparison.Ordinal)];

        return Regex
            .Matches(arms, @"""(?<name>\w+)""\s*=>\s*EqualityEncoding\.ByValue")
            .Select(m => m.Groups["name"].Value)
            .ToHashSet(StringComparer.Ordinal);
    }

    private static string PolicyModulePath()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !Directory.Exists(Path.Combine(dir.FullName, "src")))
            dir = dir.Parent;

        Assert.NotNull(dir);
        var path = Path.Combine(
            dir!.FullName, "src", "Trulic.Verification", "SmtEncodingPolicy.trulic");
        Assert.True(File.Exists(path), $"policy module not found at {path}");
        return path;
    }

    [Fact]
    public void PolicyScalarTable_IsExactly_TheBuiltInsMinusTheDocumentedExceptions()
    {
        var expected = SymbolTable.BuiltInTypeNames
            .Where(n => !ExpectedExceptions.Contains(n))
            .OrderBy(n => n, StringComparer.Ordinal)
            .ToList();

        var actual = PolicyScalarTable()
            .OrderBy(n => n, StringComparer.Ordinal)
            .ToList();

        Assert.Equal(expected, actual);
    }

    [Fact]
    public void EveryPolicyScalar_IsABuiltIn_SoItCannotBeUserDeclared()
    {
        // The load-bearing direction: a name in the policy table that users can
        // declare would let the encoder trust a spelling over a declaration.
        var notBuiltIn = PolicyScalarTable()
            .Where(n => !SymbolTable.BuiltInTypeNames.Contains(n))
            .ToList();

        Assert.Empty(notBuiltIn);
    }

    [Fact]
    public void TheDocumentedExceptions_AreStillBuiltIns()
    {
        // Guards the exception list itself: if a name here stops being a
        // built-in, this test's premise has changed and the first assertion
        // would silently start comparing a different set.
        foreach (var name in ExpectedExceptions)
            Assert.Contains(name, SymbolTable.BuiltInTypeNames);
    }
}
