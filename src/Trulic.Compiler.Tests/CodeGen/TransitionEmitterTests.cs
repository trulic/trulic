using Trulic.Compiler.Ast;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.CodeGen;

public class TransitionEmitterTests
{
    private static string EmitTransitions(string source)
    {
        var module = TrulicParser.Parse(source);
        var decl = module.Declarations.OfType<ShapeDecl>()
            .First(s => s.Transitions is not null);
        return TransitionEmitter.Emit(decl, EmitContext.Build([module]));
    }

    /// <summary>
    /// Pins an emitted transition method against its exact expected text.
    /// Line endings are normalized to LF and the emitter's trailing
    /// method-separator blank line is trimmed, so the comparison is about the
    /// method body — every token, guard order, and indentation level — not the
    /// separator or the host's newline convention.
    /// </summary>
    private static void AssertEmittedEquals(string expected, string actual) =>
        Assert.Equal(
            expected.ReplaceLineEndings("\n").TrimEnd(),
            actual.ReplaceLineEndings("\n").TrimEnd());

    [Fact]
    public void SimpleTransition_GeneratesMethod()
    {
        var code = EmitTransitions("""
            module Test.T

            union Status {
              Draft
              Active
            }

            shape Item {
              Id: String
              Status: Status

              transitions on Status {
                Activate() {
                  Draft => Active
                }
              }
            }
            """);

        Assert.Contains("Activate", code);
        Assert.Contains("Item self", code);
        // No domain rejection in this block → the typed fallback error is the
        // runtime InvalidStateError, never `object` (#415).
        Assert.Contains("global::Trulic.Runtime.Result<Item, global::Trulic.Runtime.InvalidStateError>", code);
        Assert.DoesNotContain(", object>", code);
    }

    [Fact]
    public void DeclaredInvalidStateError_IsNotTheSynthesizedFallback()
    {
        var code = EmitTransitions("""
            module Test.T
            union Status {
              Draft
              Active
            }
            error InvalidStateError {
              Refused
            }
            shape Item {
              Status: Status
              transitions on Status {
                Activate() {
                  Draft => Active
                    check false rejects InvalidStateError.Refused
                }
              }
            }
            """);

        Assert.Contains("Result<Item, InvalidStateError>", code);
        Assert.DoesNotContain(EmittedTypeNames.InvalidStateError, code, StringComparison.Ordinal);
    }

    [Fact]
    public void Transition_ChecksCurrentState_SwitchOnStatusField()
    {
        var code = EmitTransitions("""
            module Test.T

            union Status {
              Draft
              Active
            }

            shape Item {
              Id: String
              Status: Status

              transitions on Status {
                Activate() {
                  Draft => Active
                }
              }
            }
            """);

        Assert.Contains("self.Status switch", code);
        Assert.Contains("Status.Variants.Draft", code);
        Assert.DoesNotContain("Draft_", code);
    }

    [Fact]
    public void TransitionWithCheck_GeneratesGuardCondition()
    {
        var code = EmitTransitions("""
            module Test.T

            union OrderStatus {
              Confirmed
              Paid
            }

            error OrderError {
              InvalidPayment(Expected: Decimal, Received: Decimal)
            }

            shape Order {
              Total: Decimal
              Status: OrderStatus

              transitions on Status {
                Pay(amount: Decimal) {
                  Confirmed => Paid
                    check amount == Total rejects OrderError.InvalidPayment(Total, amount)
                }
              }
            }
            """);

        Assert.Contains("OrderStatus.Variants.Confirmed", code);
        Assert.DoesNotContain("Confirmed_", code);
        // The arrow rejects OrderError, so the helper returns the declared union
        // typed — not boxed to `object` (#415).
        Assert.Contains("Result.Error<Order, OrderError>", code);
        Assert.Contains("Result.Ok<Order, OrderError>", code);
        Assert.DoesNotContain(", object>", code);
        // The invalid-state fallback is a typed variant, not a magic string.
        Assert.Contains("Result.Error<Order, OrderError>(OrderError.InvalidState)", code);
        Assert.DoesNotContain("Invalid state transition", code);
    }

    [Fact]
    public void TransitionWithMultipleChecks_EmitsEveryGuardAsRightAssociatedChain()
    {
        var code = EmitTransitions("""
            module Test.T

            union DocStatus {
              Draft
              Published
            }

            error DocError {
              BadTitle
              BadBody
            }

            shape Doc {
              Title: String
              Body: String
              Status: DocStatus

              transitions on Status {
                Publish() {
                  Draft => Published
                    check Title != "" rejects DocError.BadTitle
                    check Body != "" rejects DocError.BadBody
                }
              }
            }
            """);

        // Pin the whole emitted method (not by substring): both checks become
        // guards, chained right-to-left so the first failing check wins and the
        // update runs only after every check holds. A reordered, dropped, or
        // malformed guard fails this test — AGENTS.md output-pin rule.
        AssertEmittedEquals(
"""
    public static global::Trulic.Runtime.Result<Doc, DocError> Publish(Doc self)
    {
        return self.Status switch
        {
            DocStatus.Variants.Draft =>
                !((!global::Trulic.Runtime.TrulicEquality.AreEqual(Title, "")))
                    ? global::Trulic.Runtime.Result.Error<Doc, DocError>(DocError.BadTitle)
                    :
                !((!global::Trulic.Runtime.TrulicEquality.AreEqual(Body, "")))
                    ? global::Trulic.Runtime.Result.Error<Doc, DocError>(DocError.BadBody)
                    :
                global::Trulic.Runtime.Result.Ok<Doc, DocError>(self with { Status = DocStatus.Published }),
            _ => global::Trulic.Runtime.Result.Error<Doc, DocError>(DocError.InvalidState),
        };
    }
""",
            code);
    }

    [Fact]
    public void TransitionWithMultipleChecks_KeepsBecauseNoteWithItsCheck()
    {
        var code = EmitTransitions("""
            module Test.T

            union DocStatus {
              Draft
              Published
            }

            error DocError {
              BadTitle
              BadBody
            }

            shape Doc {
              Title: String
              Body: String
              Status: DocStatus

              transitions on Status {
                Publish() {
                  Draft => Published
                    check Title != "" rejects DocError.BadTitle
                      because "a published doc needs a title"
                    check Body != "" rejects DocError.BadBody
                }
              }
            }
            """);

        // The `because` note is emitted immediately above the condition it
        // explains, not hoisted away from its guard.
        AssertEmittedEquals(
"""
    public static global::Trulic.Runtime.Result<Doc, DocError> Publish(Doc self)
    {
        return self.Status switch
        {
            DocStatus.Variants.Draft =>
                // a published doc needs a title
                !((!global::Trulic.Runtime.TrulicEquality.AreEqual(Title, "")))
                    ? global::Trulic.Runtime.Result.Error<Doc, DocError>(DocError.BadTitle)
                    :
                !((!global::Trulic.Runtime.TrulicEquality.AreEqual(Body, "")))
                    ? global::Trulic.Runtime.Result.Error<Doc, DocError>(DocError.BadBody)
                    :
                global::Trulic.Runtime.Result.Ok<Doc, DocError>(self with { Status = DocStatus.Published }),
            _ => global::Trulic.Runtime.Result.Error<Doc, DocError>(DocError.InvalidState),
        };
    }
""",
            code);
    }

    [Fact]
    public void TransitionWithWithUpdates_GeneratesWithExpression()
    {
        var code = EmitTransitions("""
            module Test.T

            union Status {
              Draft
              Active
            }

            shape Item {
              Id: String
              Status: Status

              transitions on Status {
                Activate() {
                  Draft => Active
                }
              }
            }
            """);

        Assert.Contains("self with {", code);
        Assert.Contains("Status =", code);
    }

    [Fact]
    public void TransitionWithDeepWithUpdates_GeneratesNestedWithExpression()
    {
        var code = EmitTransitions("""
            module Test.T

            union Status {
              Draft
              Active
            }

            shape Leaf {
              Note: String
            }

            shape Nested {
              Leaf: Leaf
            }

            shape Outer {
              Nested: Nested
              Status: Status

              transitions on Status {
                Complete() {
                  Draft => Active
                    with { Nested.Leaf.Note: "done" }
                }
              }
            }
            """);

        // Pin the whole emitted method: the deep `with` path threads each
        // intermediate field through its own nested record update rather than
        // assigning the leaf value to an intermediate field.
        AssertEmittedEquals(
"""
    public static global::Trulic.Runtime.Result<Outer, global::Trulic.Runtime.InvalidStateError> Complete(Outer self)
    {
        return self.Status switch
        {
            Status.Variants.Draft => global::Trulic.Runtime.Result.Ok<Outer, global::Trulic.Runtime.InvalidStateError>(self with { Status = Status.Active, Nested = self.Nested with { Leaf = self.Nested.Leaf with { Note = "done" } } }),
            _ => global::Trulic.Runtime.Result.Error<Outer, global::Trulic.Runtime.InvalidStateError>(global::Trulic.Runtime.InvalidStateError.InvalidState),
        };
    }
""",
            code);
    }

    [Fact]
    public void Transition_InvalidState_ReturnsError()
    {
        var code = EmitTransitions("""
            module Test.T

            union Status {
              Draft
              Active
            }

            shape Item {
              Id: String
              Status: Status

              transitions on Status {
                Activate() {
                  Draft => Active
                }
              }
            }
            """);

        // Invalid-state is a typed InvalidState variant, not a boxed magic
        // string (#415).
        Assert.Contains($"_ => {EmittedTypeNames.Result}.Error<Item, global::Trulic.Runtime.InvalidStateError>(global::Trulic.Runtime.InvalidStateError.InvalidState)", code);
        Assert.DoesNotContain("Invalid state transition", code);
    }

    [Fact]
    public void TransitionWithCapabilities_AddsRequiredParams()
    {
        var code = EmitTransitions("""
            module Test.T

            union Status {
              Draft
              Confirmed
            }

            shape Order {
              Id: String
              Status: Status

              transitions on Status {
                using [Moment]

                Confirm() {
                  Draft => Confirmed
                }
              }
            }
            """);

        // ADR-0011 (#452): a required, non-nullable host-supplied parameter —
        // no injected default, no nullable-optional shape, no __cap_ local.
        Assert.Contains("global::System.DateTimeOffset moment", code);
        Assert.DoesNotContain("moment = null", code);
        Assert.DoesNotContain("??", code);
        Assert.DoesNotContain("__cap_", code);
        Assert.DoesNotContain("UtcNow", code);
    }

    [Fact]
    public void TraitTypedParameter_ResolvesToInterfaceForm()
    {
        // A trait-typed transition parameter must resolve to the emitted
        // interface (`IBillable`), not the raw trait name (`Billable`, which is
        // not a real C# type). This requires the EmitContext to be threaded into
        // ResolveType for parameter types — the same way FunctionEmitter does.
        var code = EmitTransitions("""
            module Test.T

            trait Billable {
              Total: Decimal
            }

            union Status {
              Draft
              Active
            }

            shape Item {
              Id: String
              Status: Status

              transitions on Status {
                Activate(charge: Billable) {
                  Draft => Active
                }
              }
            }
            """);

        Assert.Contains("IBillable charge", code);
        // The raw trait name must not survive as a parameter type.
        Assert.DoesNotContain("Billable charge", code.Replace("IBillable charge", ""));
    }
}
