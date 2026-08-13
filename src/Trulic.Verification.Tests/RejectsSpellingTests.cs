using System;
using System.IO;
using System.Linq;
using Xunit;

namespace Trulic.Verification.Tests;

/// <summary>
/// How much a <c>rejects</c> row asserts is decided by what it WRITES, and
/// every spelling has to decide something (#589).
///
/// <para>Naming a variant and nothing else is a deliberate any-payload
/// assertion. Supplying a value pins it. The spellings below are the ones that
/// used to fall through to an unconditional <c>ctx.Pass()</c> — a row that
/// could never fail, which is the defect this work exists to remove, wearing a
/// different spelling. They were found by enumerating what still declined after
/// the payload comparison moved into the emitted types.</para>
/// </summary>
public class RejectsSpellingTests : IDisposable
{
    private readonly string _tempDir;

    public RejectsSpellingTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "trulic-rejects-spelling-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        try { Directory.Delete(_tempDir, recursive: true); }
        catch (IOException) { /* best-effort */ }
        catch (UnauthorizedAccessException) { /* best-effort */ }
        GC.SuppressFinalize(this);
    }

    [Fact]
    public void ABareQualifiedVariant_AcceptsAnyPayload()
    {
        // The deliberate half of the contract, pinned so the fixes below cannot
        // narrow it: `E.Bad` supplies no payload, so any payload satisfies it.
        WriteSource("bare.trulic", """
            module Test.BareVariant

            error E {
              Bad(Why: String)
            }

            pure F(n: Integer): Integer
              rejects E
              check n >= 0 rejects E.Bad("negative")
              verify "the happy path" {
                (5) == 5
              }
              verify "the variant alone" {
                (-1) rejects E.Bad
              }
            {
              return n;
            }
            """);

        var run = VerifyRunner.Run(_tempDir);

        AssertAnalysisClean(run);
        Assert.Equal(VerificationState.Verified, Row(run, "the variant alone").State);
    }

    [Fact]
    public void AnUnqualifiedVariantName_IsPlacedThroughItsOwner()
    {
        // Analysis accepts the bare spelling and raises a rejection obligation
        // for it. The emitter could not place a one-segment name, so the row
        // passed unconditionally and the obligation was discharged by a row
        // that checked nothing.
        WriteSource("unqualified.trulic", """
            module Test.Unqualified

            error E {
              Bad(Why: String)
              Wrong
            }

            pure F(n: Integer): Integer
              rejects E
              check n >= 0 rejects E.Bad("negative")
              verify "the happy path" {
                (5) == 5
              }
              verify "a variant the code never produces" {
                (-1) rejects Wrong
              }
            {
              return n;
            }
            """);

        var run = VerifyRunner.Run(_tempDir);

        AssertAnalysisClean(run);
        Assert.Equal(VerificationState.Failed, Row(run, "never produces").State);
    }

    [Fact]
    public void AZeroArgumentCall_ComparesTheValueItReturns()
    {
        // A zero-field variant emits as a static member, never a factory
        // method, so a zero-argument call is always a function producing a
        // rejection — a supplied VALUE, which the row asked to pin.
        WriteSource("call.trulic", """
            module Test.ZeroArgCall

            error E {
              Bad(Why: String)
            }

            pure MakeWrong(): E
              verify "builds a different error" {
                () == E.Bad("SOMETHING ELSE")
              }
            {
              return E.Bad("SOMETHING ELSE");
            }

            pure F(n: Integer): Integer
              rejects E
              check n >= 0 rejects E.Bad("negative")
              verify "the happy path" {
                (5) == 5
              }
              verify "a value the code never produces" {
                (-1) rejects MakeWrong()
              }
            {
              return n;
            }
            """);

        var run = VerifyRunner.Run(_tempDir);

        AssertAnalysisClean(run);
        Assert.Equal(VerificationState.Failed, Row(run, "never produces").State);
    }

    [Fact]
    public void AnUnqualifiedVariantName_IgnoresAModuleNobodyImported()
    {
        // The bare name is placed in the row's VISIBLE scope. A module the
        // consumer never imported cannot make a name ambiguous — resolving over
        // the whole project would refuse a row that has exactly one owner in
        // scope, which is the same wrong-scope relation this PR removed from the
        // payload comparison.
        WriteSource("lib.trulic", """
            module Test.Lib

            error E {
              Bad(Why: String)
              Wrong
            }
            """);
        WriteSource("unrelated.trulic", """
            module Test.Unrelated

            error Other {
              Wrong
            }
            """);
        WriteSource("app.trulic", """
            module Test.App

            import Test.Lib

            pure F(n: Integer): Integer
              rejects E
              check n >= 0 rejects E.Bad("negative")
              verify "the happy path" {
                (5) == 5
              }
              verify "a variant the code never produces" {
                (-1) rejects Wrong
              }
            {
              return n;
            }
            """);

        var run = VerifyRunner.Run(_tempDir);

        AssertAnalysisClean(run);
        Assert.Equal(VerificationState.Failed, Row(run, "never produces").State);
    }

    [Fact]
    public void AnUnplaceableSpelling_RefusesRatherThanPasses()
    {
        // The residual, and the whole reason a decline exists: two visible
        // errors declare `Wrong`, so the bare name has no single owner. Picking
        // one would bind the row to a variant the author did not write. The row
        // reports Refused — CI stays green on a documented decline, and the
        // author sees the row did not decide.
        WriteSource("ambiguous.trulic", """
            module Test.Ambiguous

            error E {
              Bad(Why: String)
              Wrong
            }

            error F2 {
              Wrong
            }

            pure F(n: Integer): Integer
              rejects E
              check n >= 0 rejects E.Bad("negative")
              verify "the happy path" {
                (5) == 5
              }
              verify "an ambiguous bare name" {
                (-1) rejects Wrong
              }
            {
              return n;
            }
            """);

        var run = VerifyRunner.Run(_tempDir);

        var row = Row(run, "an ambiguous bare name");
        Assert.Equal(VerificationState.Refused, row.State);
        Assert.Contains("qualify it", row.Message ?? "", StringComparison.Ordinal);
    }

    [Fact]
    public void AZeroFieldVariantInBracedForm_IsCheckedAsAVariantTest()
    {
        // `E.Other { }` supplies no payload — there is nothing to compare — so
        // it asserts the VARIANT. It must not be treated as a value to
        // construct: a zero-field variant emits as a static member, not a
        // factory method, so constructing it emits C# that does not compile.
        WriteSource("zerofield.trulic", """
            module Test.ZeroFieldBraced

            error E {
              Bad(Why: String)
              Other
            }

            pure F(n: Integer): Integer
              rejects E
              check n >= 0 rejects E.Other
              verify "the happy path" {
                (5) == 5
              }
              verify "the variant the code produces" {
                (-1) rejects E.Other { }
              }
              verify "a variant the code does not produce" {
                (-1) rejects E.Bad { Why: "negative" }
              }
            {
              return n;
            }
            """);

        var run = VerifyRunner.Run(_tempDir);

        AssertAnalysisClean(run);
        Assert.Equal(VerificationState.Verified, Row(run, "the variant the code produces").State);
        Assert.Equal(VerificationState.Failed, Row(run, "does not produce").State);
    }

    [Fact]
    public void AnImportedBracedVariant_BindsToItsOwnerNotALocalSameName()
    {
        // Settles a review question rather than a defect: with a LOCAL error
        // that also owns `Bad`, the imported braced row must still compare
        // against the imported variant. Binding to the local one would report
        // Failed on a correct row, so the pin is the correct row verifying AND
        // the wrong payload failing — one alone cannot tell the two apart.
        WriteSource("lib.trulic", """
            module Test.Lib

            error E {
              Bad(Why: String)
            }
            """);
        WriteSource("app.trulic", """
            module Test.App

            import Test.Lib

            error Local {
              Bad(Why: String)
            }

            pure G(n: Integer): Integer
              rejects Local
              check n >= 1 rejects Local.Bad("local")
              verify "the local happy path" {
                (5) == 5
              }
              verify "the local rejection" {
                (0) rejects Local.Bad { Why: "local" }
              }
            {
              return n;
            }

            pure F(n: Integer): Integer
              rejects E
              check n >= 0 rejects E.Bad("negative")
              verify "the happy path" {
                (5) == 5
              }
              verify "the imported payload the code produces" {
                (-1) rejects E.Bad { Why: "negative" }
              }
              verify "an imported payload the code never produces" {
                (-1) rejects E.Bad { Why: "WRONG" }
              }
            {
              return n;
            }
            """);

        var run = VerifyRunner.Run(_tempDir);

        AssertAnalysisClean(run);
        Assert.Equal(VerificationState.Verified, Row(run, "the local rejection").State);
        Assert.Equal(VerificationState.Verified, Row(run, "the imported payload the code produces").State);
        Assert.Equal(VerificationState.Failed, Row(run, "never produces").State);
    }

    [Fact]
    public void ABareBracedVariant_IsPlacedThroughItsOwner()
    {
        // A braced form that does not name its owner. Decorating the bare name
        // yields `Variants.Other`, which is not a type — so the extractor must
        // decline and let the owner-backed resolver answer. This spelling
        // emitted uncompilable manifest C# for one commit.
        WriteSource("barebraced.trulic", """
            module Test.BareBraced

            error E {
              Bad(Why: String)
              Other
            }

            pure F(n: Integer): Integer
              rejects E
              check n >= 0 rejects E.Other
              verify "the happy path" {
                (5) == 5
              }
              verify "the variant the code produces" {
                (-1) rejects Other { }
              }
              verify "a variant the code does not produce" {
                (-1) rejects Bad { Why: "negative" }
              }
            {
              return n;
            }
            """);

        var run = VerifyRunner.Run(_tempDir);

        AssertAnalysisClean(run);
        Assert.Equal(VerificationState.Verified, Row(run, "the variant the code produces").State);
        Assert.Equal(VerificationState.Failed, Row(run, "does not produce").State);
    }

    [Fact]
    public void ABareBracedPayload_BindsToTheImportedOwnerNotAnUnimportedSameName()
    {
        // Settles a second review question. The variant comes from a DIRECT
        // import while an unimported module sorting EARLIER declares the same
        // error and variant name. If the value bound to the unimported one, the
        // correct row would fail — so both directions are asserted, since a
        // comparison that always passed would satisfy the first alone.
        WriteSource("aaa-unrelated.trulic", """
            module Aaa.Unrelated

            error E {
              Bad(Why: String)
            }
            """);
        WriteSource("mmm-lib.trulic", """
            module Mmm.Lib

            error E {
              Bad(Why: String)
            }
            """);
        WriteSource("zzz-app.trulic", """
            module Zzz.App

            import Mmm.Lib

            pure F(n: Integer): Integer
              rejects E
              check n >= 0 rejects E.Bad("negative")
              verify "the happy path" {
                (5) == 5
              }
              verify "the payload the code produces" {
                (-1) rejects Bad { Why: "negative" }
              }
              verify "a payload the code never produces" {
                (-1) rejects Bad { Why: "WRONG" }
              }
            {
              return n;
            }
            """);

        var run = VerifyRunner.Run(_tempDir);

        AssertAnalysisClean(run);
        Assert.Equal(VerificationState.Verified, Row(run, "the payload the code produces").State);
        Assert.Equal(VerificationState.Failed, Row(run, "never produces").State);
    }

    /// <summary>
    /// Every spelling a <c>rejects</c> expectation can take, crossed with
    /// whether it names its owner. The axis is the SPELLING, because that is
    /// what four review rounds each got wrong one value at a time — a call that
    /// is really a variant, a braced form with no fields, a name with no owner.
    ///
    /// <para>Clean is the default: a spelling that matches the produced
    /// rejection verifies, and one that does not fails. A spelling that only
    /// names the variant accepts any payload, so it has no failing half —
    /// listed as such rather than dropped.</para>
    /// </summary>
    public static TheoryData<string, string, string, string?> Spellings() => new()
    {
        // key,                    the code rejects with,  the row writes,                differs (null = any-payload)
        { "qualified-bare",         "E.Bad(\"negative\")", "E.Bad",                       null },
        { "qualified-call-empty",   "E.Other",             "E.Other()",                   null },
        { "qualified-braced-empty", "E.Other",             "E.Other { }",                 null },
        { "qualified-positional",   "E.Bad(\"negative\")", "E.Bad(\"negative\")",          "E.Bad(\"WRONG\")" },
        { "qualified-braced",       "E.Bad(\"negative\")", "E.Bad { Why: \"negative\" }",   "E.Bad { Why: \"WRONG\" }" },
        { "bare",                   "E.Bad(\"negative\")", "Bad",                         null },
        { "bare-call-empty",        "E.Other",             "Other()",                     null },
        { "bare-braced-empty",      "E.Other",             "Other { }",                   null },
        { "bare-positional",        "E.Bad(\"negative\")", "Bad(\"negative\")",            "Bad(\"WRONG\")" },
        { "bare-braced",            "E.Bad(\"negative\")", "Bad { Why: \"negative\" }",     "Bad { Why: \"WRONG\" }" },
    };

    [Theory]
    [MemberData(nameof(Spellings))]
    public void EverySpelling_AssertsWhatItWrites(
        string key, string produced, string matching, string? differing)
    {
        var differingRow = differing is null
            ? ""
            : $$"""
                  verify "a rejection the code does not produce" {
                    (-1) rejects {{differing}}
                  }
              """;

        WriteSource($"{key}.trulic", $$"""
            module Test.Spelling

            error E {
              Bad(Why: String)
              Other
            }

            pure F(n: Integer): Integer
              rejects E
              check n >= 0 rejects {{produced}}
              verify "the happy path" {
                (5) == 5
              }
              verify "the rejection the code produces" {
                (-1) rejects {{matching}}
              }
            {{differingRow}}
            {
              return n;
            }
            """);

        var run = VerifyRunner.Run(_tempDir);

        AssertAnalysisClean(run);
        Assert.Equal(
            VerificationState.Verified,
            Row(run, "the rejection the code produces").State);
        if (differing is not null)
        {
            Assert.Equal(
                VerificationState.Failed,
                Row(run, "does not produce").State);
        }
    }

    [Fact]
    public void ACallToAnImportedFunction_IsNotReadAsAVariant()
    {
        // UFCS qualifies an imported call to its generated functions class, so
        // the target arrives with two segments and LOOKS like `Owner.Variant`.
        // Reading the shape rather than asking what the name binds to emitted a
        // type test against `LibFunctions.Variants.MakeWrong`.
        WriteSource("lib.trulic", """
            module Test.Lib

            error E {
              Bad(Why: String)
            }

            pure MakeWrong(): E
              verify "builds a different error" {
                () == E.Bad("SOMETHING ELSE")
              }
            {
              return E.Bad("SOMETHING ELSE");
            }
            """);
        WriteSource("app.trulic", """
            module Test.App

            import Test.Lib

            pure F(n: Integer): Integer
              rejects E
              check n >= 0 rejects E.Bad("negative")
              verify "the happy path" {
                (5) == 5
              }
              verify "the rejection the code produces" {
                (-1) rejects E.Bad("negative")
              }
              verify "a value the code never produces" {
                (-1) rejects MakeWrong()
              }
            {
              return n;
            }
            """);

        var run = VerifyRunner.Run(_tempDir);

        AssertAnalysisClean(run);
        Assert.Equal(
            VerificationState.Verified,
            Row(run, "the rejection the code produces").State);
        Assert.Equal(VerificationState.Failed, Row(run, "never produces").State);
    }

    [Fact]
    public void ACallToAFunctionSharingAVariantName_BindsToTheFunction()
    {
        // A bare name that a FUNCTION and a variant both carry binds to the
        // function — the language's rule, and what `VariantCallResolver`
        // already answers. Resolving it to the variant compared the row against
        // a value the call never produces.
        WriteSource("shadow.trulic", """
            module Test.Shadow

            error E {
              Read(N: Integer)
              Bad(Why: String)
            }

            pure Read(n: Integer): E
              verify "builds a Bad" {
                (1) == E.Bad("from the function")
              }
            {
              return E.Bad("from the function");
            }

            pure F(n: Integer): Integer
              rejects E
              check n >= 0 rejects E.Bad("from the function")
              verify "the happy path" {
                (5) == 5
              }
              verify "the value the function returns" {
                (-1) rejects Read(1)
              }
            {
              return n;
            }
            """);

        var run = VerifyRunner.Run(_tempDir);

        AssertAnalysisClean(run);
        Assert.Equal(
            VerificationState.Verified,
            Row(run, "the value the function returns").State);
    }

    private static void AssertAnalysisClean(VerifyRun run)
    {
        var errors = run.Diagnostics
            .Where(d => d.Severity == Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error)
            .Select(d => $"{d.Code}: {d.Message}")
            .ToList();
        Assert.True(errors.Count == 0, string.Join("\n", errors));
    }

    private static VerificationResult Row(VerifyRun run, string nameFragment) =>
        run.Results.Single(r =>
            r.EntryName.Contains(
                nameFragment.Replace(' ', '_'), StringComparison.OrdinalIgnoreCase));

    private void WriteSource(string fileName, string content) =>
        File.WriteAllText(Path.Combine(_tempDir, fileName), content);
}
