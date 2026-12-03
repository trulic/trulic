using System;
using System.Linq;
using System.Reflection;
using Trulic.Runtime;
using Xunit;

namespace Trulic.Compiler.Tests.E2E;

public class ConstrainedAliasHostBoundaryTests
{
    private static readonly Lazy<Assembly> Loaded = new(() => AliasLandingE2ETests.CompileAndLoad("""
        module Sample.Boundary

        type Positive: Integer
          check value > 0 rejects NonPositive("must be positive")

        type NonNegative: Integer
          check value >= 0 rejects Negative("must not be negative")

        type Wrapped: Positive

        type BothCheck: Wrapped
          check value.Value.Value > 0 rejects OuterFailure("outer check")

        type OuterCheck: NonNegative
          check value.Value > 0 rejects OuterFailure("outer check")

        shape Box {
          Amount: Positive
        }

        union Phase {
          Open
          Closed

          transitions {
            Start: init => Open
            Finish(amount: Positive): Open => Closed
            Cancel(amount: Positive): Open => Closed
          }
        }

        pure ReadAmount(amount: Positive): Integer
          verify "reads" { (1) == 1 }
        {
          return amount.Value;
        }

        pure ReadBox(box: Box): Integer
          verify "reads" { (Box { Amount: 1 }) == 1 }
        {
          return box.Amount.Value;
        }

        pure ReadWrapped(amount: Wrapped): Integer
          verify "reads" { (1) == 1 }
        {
          return amount.Value.Value;
        }

        pure ReadBoth(amount: BothCheck): Integer
          verify "reads" { (1) == 1 }
        {
          return amount.Value.Value.Value;
        }

        pure ReadOuter(amount: OuterCheck): Integer
          verify "reads" { (1) == 1 }
        {
          return amount.Value.Value;
        }

        pure ReadNonNegative(amount: NonNegative): Integer
          verify "reads" { (0) == 0 }
        {
          return amount.Value;
        }
        """));

    private static readonly Lazy<Assembly> Rejecting = new(() => AliasLandingE2ETests.CompileAndLoad("""
        module Sample.EntryRejections

        type Positive: Integer
          check value > 0 rejects NonPositive("must be positive")

        error ModeError {
          Disabled
        }

        shape MeteredBox {
          Amount: Positive
          Total: Integer
          check Total < Amount.Value * 10 rejects TooBig("total exceeds ten amounts")
        }

        pure Read(amount: Positive): Integer
          rejects Positive.NonPositive
          verify "reads" { (1) == 1 }
        {
          return amount.Value;
        }

        pure Unmatched(amount: Positive, enabled: Boolean): Integer
          rejects ModeError.Disabled
          check enabled rejects ModeError.Disabled
          verify "reads" {
            (1, true) == 1
            (1, false) rejects ModeError.Disabled
          }
        {
          return amount.Value;
        }

        pure ReadMetered(box: MeteredBox): Integer
          rejects Positive.NonPositive
          verify "reads" { (MeteredBox { Amount: 1, Total: 5 }) == 1 }
        {
          return box.Amount.Value;
        }
        """));

    [Theory]
    [InlineData("ReadAmount", "Positive", "NonPositive")]
    [InlineData("ReadBox", "Box", "NonPositive")]
    [InlineData("ReadWrapped", "Wrapped", "NonPositive")]
    [InlineData("ReadBoth", "BothCheck", "NonPositive")]
    [InlineData("ReadOuter", "OuterCheck", "OuterFailure")]
    public void Invalid_alias_fails_at_public_entry(string function, string argument, string rejection)
    {
        Assert.Equal(1L, Invoke(function, Make(argument, 1)));

        var failed = Assert.Throws<TargetInvocationException>(() => Invoke(function, Default(argument)));
        var error = Assert.IsType<AliasValidationException>(failed.InnerException);
        var owner = rejection == "NonPositive" ? "Positive" : "OuterCheck";
        Assert.Equal($"Sample.Boundary.{owner}.{rejection}", error.RejectionKind);
        Assert.Equal(rejection == "NonPositive" ? "must be positive" : "outer check", error.Error.Message);
    }

    [Fact]
    public void Default_alias_that_passes_its_checks_enters_the_body()
    {
        Assert.Equal(0L, Invoke("ReadNonNegative", Default("NonNegative")));
    }

    [Fact]
    public void Function_returns_only_the_alias_rejection_its_clause_carries()
    {
        var functions = Rejecting.Value.GetType("Sample.EntryRejections.EntryRejectionsFunctions")!;
        var positive = Rejecting.Value.GetType("Sample.EntryRejections.Positive")!;
        var valid = Activator.CreateInstance(positive, 1L);
        var invalid = Activator.CreateInstance(positive);
        var read = functions.GetMethod("Read")!;
        var unmatched = functions.GetMethod("Unmatched")!;

        Assert.Equal((true, (object?)1L), AliasLandingE2ETests.Outcome(read.Invoke(null, [valid])));
        var rejection = AliasLandingE2ETests.Outcome(read.Invoke(null, [invalid]));
        Assert.False(rejection.IsOk);
        Assert.Equal("NonPositive", rejection.Payload!.GetType().Name);

        var failed = Assert.Throws<TargetInvocationException>(() => unmatched.Invoke(null, [invalid, true]));
        Assert.Equal("Sample.EntryRejections.Positive.NonPositive",
            Assert.IsType<AliasValidationException>(failed.InnerException).RejectionKind);
    }

    [Theory]
    [InlineData("Finish")]
    [InlineData("Cancel")]
    public void Named_and_dispatched_transitions_recheck_alias_arguments(string name)
    {
        var phase = Find("Phase");
        var transitions = Find("PhaseTransitions");
        var open = phase.GetField("Open")?.GetValue(null) ?? phase.GetProperty("Open")!.GetValue(null);
        var command = phase.GetNestedType("Command")!.GetNestedType(name)!;
        var valid = Make("Positive", 1);
        var invalid = Default("Positive");
        var named = transitions.GetMethod(name)!;
        var apply = transitions.GetMethod("Apply")!;

        Assert.True(AliasLandingE2ETests.Outcome(named.Invoke(null, [open, valid])).IsOk);
        Assert.True(AliasLandingE2ETests.Outcome(apply.Invoke(null, [open, Activator.CreateInstance(command, valid)])).IsOk);

        var namedFailure = Assert.Throws<TargetInvocationException>(() => named.Invoke(null, [open, invalid]));
        var applyFailure = Assert.Throws<TargetInvocationException>(() =>
            apply.Invoke(null, [open, Activator.CreateInstance(command, invalid)]));
        Assert.Equal("Sample.Boundary.Positive.NonPositive", Assert.IsType<AliasValidationException>(namedFailure.InnerException).RejectionKind);
        Assert.Equal("Sample.Boundary.Positive.NonPositive", Assert.IsType<AliasValidationException>(applyFailure.InnerException).RejectionKind);
    }

    [Fact]
    public void Entry_returns_the_alias_rejection_after_the_record_check_passes()
    {
        var functions = Rejecting.Value.GetType("Sample.EntryRejections.EntryRejectionsFunctions")!;
        var box = Rejecting.Value.GetType("Sample.EntryRejections.MeteredBox")!;
        var positive = Rejecting.Value.GetType("Sample.EntryRejections.Positive")!;
        var valid = Activator.CreateInstance(positive, 1L);
        var amount = box.GetProperty("Amount")!;
        var read = functions.GetMethod("ReadMetered")!;

        object UncheckedAmount(long total)
        {
            var value = Activator.CreateInstance(box, valid, total)!;
            amount.SetValue(value, Activator.CreateInstance(positive));
            return value;
        }

        var rejection = AliasLandingE2ETests.Outcome(read.Invoke(null, [UncheckedAmount(-1)]));
        Assert.False(rejection.IsOk);
        Assert.Equal("NonPositive", rejection.Payload!.GetType().Name);

        var failed = Assert.Throws<TargetInvocationException>(() => read.Invoke(null, [UncheckedAmount(5)]));
        Assert.Equal("Sample.EntryRejections.MeteredBox.TooBig",
            Assert.IsType<RecordValidationException>(failed.InnerException).RejectionKind);
    }

    private static object Default(string name) =>
        name == "Box" ? Construct(name, Default("Positive")) : Activator.CreateInstance(Find(name))!;

    private static object Make(string name, long value) => name switch
    {
        "Box" => Construct(name, Make("Positive", value)),
        "Wrapped" => Construct(name, Make("Positive", value)),
        "BothCheck" => Construct(name, Make("Wrapped", value)),
        "OuterCheck" => Construct(name, Make("NonNegative", value)),
        _ => Construct(name, value),
    };

    private static object Construct(string name, object value) => Activator.CreateInstance(Find(name), value)!;

    private static Type Find(string name) => Loaded.Value.GetType("Sample.Boundary." + name, throwOnError: true)!;

    private static object? Invoke(string function, object value) =>
        Loaded.Value.GetTypes()
            .Where(type => type.Name.EndsWith("Functions", StringComparison.Ordinal))
            .Select(type => type.GetMethod(function, BindingFlags.Public | BindingFlags.Static))
            .OfType<MethodInfo>().Single().Invoke(null, [value]);
}
