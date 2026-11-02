using System;
using System.IO;
using System.Linq;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;
using Trulic.Verification.Smt;
using Xunit;

namespace Trulic.Verification.Tests.Smt;

/// <summary>
/// The sampler draws a shape or an entity (#751, plan step 5): each field
/// from its own type's generator, a nested record and a list of records the
/// same way, and it keeps only a record that passes its type's checks, as
/// no path builds one that fails them. A cross-field check is filtered, not
/// solved, under a bounded budget; a sample the budget cannot fill is left
/// out like one a <c>where</c> clause rejects, and a claim no sample reaches
/// is refused as before. The interpreter builds a record from a literal and
/// a <c>with</c>, reads its fields and compares two records field by field.
/// A claim over a record that Z3 refuses is then sampled rather than refused
/// for want of a generator.
/// </summary>
public class SamplerRecordTests : IDisposable
{
    private readonly string _tempDir;

    public SamplerRecordTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "trulic-sampler-record-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        try { Directory.Delete(_tempDir, recursive: true); }
        catch (IOException) { /* best-effort */ }
        catch (UnauthorizedAccessException) { /* best-effort */ }
        GC.SuppressFinalize(this);
    }

    private static ConjectureSampler.Result Sample(string source, int caseCount = 200)
    {
        var module = TrulicParser.Parse(source);
        // A claim is only worth sampling over a program a build admits. The
        // fixture states the claim under test and no example row, so the
        // missing happy-path row (TRULIC3001) is the one error it may carry.
        Assert.DoesNotContain(
            SemanticAnalyzer.Analyze([module]).Diagnostics,
            d => d.Severity == DiagnosticSeverity.Error && d.Code != DiagnosticCodes.MissingHappyPathVerification);
        var fn = module.Declarations.OfType<FunctionDecl>().Single(f => f.ForallBlocks.Count > 0);
        return ConjectureSampler.Sample(fn.ForallBlocks[0], fn, module, 0xC0FFEE, caseCount);
    }

    // Z3 refuses the inexact `/`, so the pipeline hands each claim below to
    // the sampler.
    private const string Account = @"
shape Account {
  Balance: Decimal
  Limit: Decimal

  check Balance >= 0.0 rejects Negative
  check Balance <= Limit rejects OverLimit
}
";

    [Fact]
    public void AClaimTrueOfEveryValidRecord_IsSampled()
    {
        // False for an Account its checks refuse (Balance -3, Limit -5), so
        // a sampler that drew one would report it.
        var r = Sample(@"
module S
" + Account + @"
pure Third(a: Account): Decimal
  verify ""a third is within the limit"" forall (a) {
    (a) <= a.Limit
  }
{
  return a.Balance / 3.0;
}
");
        Assert.True(r.Outcome == ConjectureSampler.Outcome.Verified, $"{r.Outcome}: {r.Detail}");
        Assert.True(r.CasesRun > 0);
    }

    [Fact]
    public void AClaimFalseOfAValidRecord_IsACounterExampleNamingTheRecord()
    {
        var r = Sample(@"
module S
" + Account + @"
pure Third(a: Account): Decimal
  verify ""a third is under one"" forall (a) {
    (a) < 1.0
  }
{
  return a.Balance / 3.0;
}
");
        Assert.Equal(ConjectureSampler.Outcome.Failed, r.Outcome);
        Assert.Contains("a = Account { Balance: ", r.Detail, StringComparison.Ordinal);
        Assert.Contains(", Limit: ", r.Detail, StringComparison.Ordinal);
    }

    [Fact]
    public void ANestedRecord_IsDrawnValid()
    {
        var r = Sample(@"
module S
" + Account + @"
shape Wallet {
  Main: Account
  Spare: Decimal

  check Spare >= 0.0 rejects NoSpare
}

pure Share(w: Wallet): Decimal
  verify ""a share is not negative"" forall (w) {
    (w) >= 0.0
  }
{
  return w.Main.Balance / 3.0 + w.Spare / 3.0;
}
");
        Assert.True(r.Outcome == ConjectureSampler.Outcome.Verified, $"{r.Outcome}: {r.Detail}");
    }

    [Fact]
    public void AListOfRecords_IsDrawnWithValidRecords()
    {
        // The list's own length check is filtered with the record's.
        var r = Sample(@"
module S
" + Account + @"
shape Book {
  Entries: List<Account>
  Total: Decimal

  check Total >= 0.0 rejects Negative
  check Entries.Length <= 3 rejects TooMany
}

pure Share(b: Book): Decimal
  verify ""a share is not negative"" forall (b) {
    (b) >= 0.0
  }
{
  return b.Total / 3.0;
}
");
        Assert.True(r.Outcome == ConjectureSampler.Outcome.Verified, $"{r.Outcome}: {r.Detail}");
    }

    [Fact]
    public void AGenericRecord_IsDrawnAtItsArguments()
    {
        var r = Sample(@"
module S

shape Box<T> {
  Item: T
  Weight: Decimal

  check Weight >= 0.0 rejects Light
}

pure Share(b: Box<Integer>): Decimal
  verify ""a share is not negative"" forall (b) {
    (b) >= 0.0
  }
{
  return b.Weight / 3.0;
}
");
        Assert.True(r.Outcome == ConjectureSampler.Outcome.Verified, $"{r.Outcome}: {r.Detail}");
    }

    [Fact]
    public void AGenericRecordAtAnArgumentWithNoGenerator_IsRefused()
    {
        var r = Sample(@"
module S

shape Box<T> {
  Item: T
  Weight: Decimal

  check Weight >= 0.0 rejects Light
}

pure Share(b: Box<String>): Decimal
  verify ""a share is not negative"" forall (b) {
    (b) >= 0.0
  }
{
  return b.Weight / 3.0;
}
");
        Assert.Equal(ConjectureSampler.Outcome.Refused, r.Outcome);
        Assert.Equal(ConjectureSampler.Decline.BindingDomain, r.Declined);
        Assert.Contains("`Item`", r.Detail, StringComparison.Ordinal);
    }

    [Fact]
    public void ARecordWhoseChecksTheDrawsNeverPass_IsRefused_NotSampled()
    {
        // No drawn pair passes both checks, so the budget runs out on every
        // case and no sample reaches the claim.
        var r = Sample(@"
module S

shape Odd {
  A: Decimal
  B: Decimal

  check A * A == B + 0.3 rejects NotSquare
  check B * B == A + 0.7 rejects NotSquareEither
}

pure Share(o: Odd): Decimal
  verify ""a share is small"" forall (o) {
    (o) <= 1000000.0
  }
{
  return o.A / 3.0;
}
");
        Assert.Equal(ConjectureSampler.Outcome.Refused, r.Outcome);
        Assert.Equal(ConjectureSampler.Decline.NoSampleReached, r.Declined);
        Assert.Contains("check constraints rejected all", r.Detail, StringComparison.Ordinal);
    }

    [Fact]
    public void ARecordTheBodyBuildsAndCompares_IsEvaluated()
    {
        // A literal and a `with` build records, and `==` compares them field
        // by field.
        var r = Sample(@"
module S
" + Account + @"
pure Halved(a: Account): Account
  verify ""halving keeps the limit"" forall (a) {
    (a) == Account { Balance: a.Balance / 2.0, Limit: a.Limit }
  }
{
  return a with { Balance: a.Balance / 2.0 };
}
");
        Assert.True(r.Outcome == ConjectureSampler.Outcome.Verified, $"{r.Outcome}: {r.Detail}");
    }

    [Fact]
    public void ARecordBuiltOutsideItsChecks_ThrowsAsTheHostDoes()
    {
        // The function does not carry `Account.Negative`, so a literal that
        // fails the check throws on the host: a counter-example.
        var r = Sample(@"
module S
" + Account + @"
pure Shifted(a: Account): Decimal
  verify ""the shifted balance is small"" forall (a) {
    (a) <= 1000000.0
  }
{
  let b = Account { Balance: a.Balance - 1.0, Limit: a.Limit };
  return b.Balance / 3.0;
}
");
        Assert.Equal(ConjectureSampler.Outcome.Failed, r.Outcome);
        Assert.Contains("lands as a Account and fails `Balance >= 0.0`", r.Detail, StringComparison.Ordinal);
    }

    [Fact]
    public void ThePipeline_SamplesARecordClaimZ3Refuses()
    {
        File.WriteAllText(Path.Combine(_tempDir, "Records.trulic"), @"module Sampler.Records
" + Account + @"
pure Third(a: Account): Decimal
  verify ""happy"" {
    (Account { Balance: 3.0, Limit: 9.0 }) == 1.0
  }
  verify ""a third is within the limit"" forall (a) {
    (a) <= a.Limit
  }
{
  return a.Balance / 3.0;
}
");
        var run = VerifyRunner.Run(_tempDir);
        var claim = Assert.Single(run.Results, r => r.EntryName == "forall_Third_a_third_is_within_the_limit");
        Assert.True(claim.State == VerificationState.Verified, $"{claim.State}: {claim.Message}");
        Assert.NotNull(claim.SampledCases);
        Assert.True(claim.SampledCases > 0);
        Assert.DoesNotContain(run.Diagnostics, d => d.Code == "TRULIC3008");
    }

    // An alias over a record narrows it with checks of its own (review B2):
    // a `Rich` is an Account whose balance is at least 100.
    private const string Rich = @"
type Rich: Account check value.Balance >= 100.0 rejects Poor(""a rich account holds a hundred"")
";

    [Fact]
    public void ABindingOfAnAliasOverARecord_IsDrawnWithinTheAliasChecks()
    {
        // False of an Account its alias refuses (Balance 2), so a sampler
        // that drew one would report it.
        var r = Sample(@"
module S
" + Account + Rich + @"
pure Third(r: Rich): Decimal
  verify ""a third of a rich balance is at least 30"" forall (r) {
    (r) >= 30.0
  }
{
  return r.Balance / 3.0;
}
");
        Assert.True(r.Outcome == ConjectureSampler.Outcome.Verified, $"{r.Outcome}: {r.Detail}");
        Assert.True(r.CasesRun > 0);
    }

    [Fact]
    public void AFieldOfAnAliasOverARecord_IsDrawnWithinTheAliasChecks()
    {
        var r = Sample(@"
module S
" + Account + Rich + @"
shape Vault {
  Owner: Rich
}

pure Third(v: Vault): Decimal
  verify ""a third of the owner's balance is at least 30"" forall (v) {
    (v) >= 30.0
  }
{
  return v.Owner.Balance / 3.0;
}
");
        Assert.True(r.Outcome == ConjectureSampler.Outcome.Verified, $"{r.Outcome}: {r.Detail}");
        Assert.True(r.CasesRun > 0);
    }
}

