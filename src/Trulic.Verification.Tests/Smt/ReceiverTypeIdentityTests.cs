using System;
using System.IO;
using System.Linq;
using Xunit;

namespace Trulic.Verification.Tests.Smt;

/// <summary>
/// Z3 reads a member of a member as a field of the type the first member
/// holds, and that type is the one its declaration names, not a name of the
/// proving module (Codex round 3 on #1286). An imported <c>Holder</c>'s
/// <c>Owner: Person</c> is its own module's <c>Person</c>, whose <c>Age</c>
/// is a positive <c>Years</c>; the proving module's <c>Person</c>, whose
/// <c>Age</c> is a negative <c>Neg</c>, is another type. Read by the name the
/// field writes, <c>h.Owner.Age</c> took the proving module's field: a false
/// claim was proven, and a true one failed. The field index is keyed by the
/// type the receiver resolves to.
/// </summary>
public sealed class ReceiverTypeIdentityTests
{
    private static readonly Lazy<VerifyRun> SharedRun = new(RunAll);

    private static VerifyRun RunAll()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "trulic-receiver-identity-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        try
        {
            File.WriteAllText(Path.Combine(tempDir, "Lib.trulic"), Lib);
            File.WriteAllText(Path.Combine(tempDir, "App.trulic"), App);
            return VerifyRunner.Run(tempDir);
        }
        finally
        {
            try { Directory.Delete(tempDir, recursive: true); }
            catch (IOException) { /* best-effort */ }
            catch (UnauthorizedAccessException) { /* best-effort */ }
        }
    }

    private const string Lib = """
        module Rv.Lib

        type Years: Integer
          check value > 0 rejects NotPositive

        shape Person {
          Age: Years
        }

        shape Holder {
          Owner: Person
        }
        """;

    private const string App = """
        module Rv.App

        import Rv.Lib { Holder }

        type Neg: Integer
          check value < 0 rejects NotNegative

        shape Person {
          Age: Neg
        }

        pure Age(h: Holder): Integer
          verify "ages" {
            (Holder { Owner: Rv.Lib.Person { Age: 3 } }) == 3
          }
          verify "an age is negative" forall (h) {
            (h) < 0
          }
          verify "an age is positive" forall (h) {
            (h) > 0
          }
        {
          return h.Owner.Age;
        }

        pure Keep(p: Person): Integer
          verify "keeps" {
            (Person { Age: -1 }) == -1
          }
          verify "a kept age is negative" forall (p) {
            (p) < 0
          }
        {
          return p.Age;
        }
        """;

    private static VerificationResult Claim(string entry) =>
        Assert.Single(SharedRun.Value.Results, r => r.EntryName == entry);

    [Fact]
    public void AMemberOfAnImportedRecordsField_IsNotReadAsTheLocalNamesField()
    {
        var result = Claim("forall_Age_an_age_is_negative");
        Assert.True(result.State == VerificationState.Failed, $"{result.State}: {result.Message}");
    }

    [Fact]
    public void ItIsReadAsItsOwnTypesField()
    {
        var result = Claim("forall_Age_an_age_is_positive");
        Assert.True(result.State == VerificationState.Verified, $"{result.State}: {result.Message}");
    }

    [Fact]
    public void TheLocalRecordsField_KeepsItsOwnType()
    {
        var result = Claim("forall_Keep_a_kept_age_is_negative");
        Assert.True(result.State == VerificationState.Verified, $"{result.State}: {result.Message}");
    }
}
