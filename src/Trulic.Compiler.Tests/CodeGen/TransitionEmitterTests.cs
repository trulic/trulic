using Trulic.Compiler.Analysis;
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
        // The governed union, as CSharpEmitter resolves it, so IsTerminal
        // reads the real graph.
        var stateType = decl.Fields.First(f => f.Name == decl.Transitions!.TargetField).Type.Name;
        var stateUnion = module.Declarations.OfType<UnionDecl>().FirstOrDefault(u => u.Name == stateType);
        return TransitionEmitter.Emit(decl, EmitContext.Build([module]), stateUnion: stateUnion);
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

    /// <summary>
    /// A union with type cases emits as a struct that holds its case's value
    /// (#1241, D8), so a transition reads its state through <c>Value</c>, as
    /// a match over it does, on the union's own block and on a field it types
    /// (#744; review S1: <c>Post.Variants.Draft</c> against the struct was
    /// CS8121). A guarded arrow (#1253) reads it the same way.
    /// </summary>
    [Fact]
    public void AUnionWithTypeCases_ReadsItsStateThroughItsValue()
    {
        var modules = SemanticAnalyzer.Analyze([TrulicParser.Parse("""
            module Test.Posts

            shape Card {
              Number: Integer
            }

            union Post(Card) {
              Draft
              Published

              transitions {
                Write: init => Draft
                Publish(n: Integer) {
                  Draft => Published when n > 0
                  Draft => Draft
                }
              }
            }

            union Stage(Card) {
              Draft
              Published
            }

            shape Page {
              State: Stage

              transitions on State {
                Release: Draft => Published
              }
            }
            """)]).Modules;

        var code = string.Concat(CodeGenPipeline.EmitProject(modules, ["Posts.trulic"], config: null)
            .Select(file => file.SourceText));

        Assert.Contains("{ Value: Post.Variants.Draft } when ((n > 0)) =>", code, StringComparison.Ordinal);
        Assert.Contains("IsTerminal(Post self) => self is { Value: Post.Variants.Published };", code, StringComparison.Ordinal);
        Assert.Contains("return self.State switch", code, StringComparison.Ordinal);
        Assert.Contains("IsTerminal(Page self) => self.State is { Value: Stage.Variants.Published };", code, StringComparison.Ordinal);
        Assert.DoesNotContain(" Post.Variants.Draft =>", code, StringComparison.Ordinal);
        Assert.DoesNotContain(" Stage.Variants.Draft =>", code, StringComparison.Ordinal);
    }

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
                Activate {
                  Draft => Active
                }
              }
            }
            """);

        Assert.Contains("Activate", code);
        Assert.Contains("Item self", code);
        // No domain rejection in this block → the block's channel carries
        // NoRejection beside NotAllowed, never `object` (#415, #744).
        Assert.Contains(
            "global::Trulic.Runtime.Result<Item, global::Trulic.Runtime.TransitionRejection<Status, global::Trulic.Runtime.NoRejection>>",
            code);
        Assert.DoesNotContain(", object>", code);
    }

    [Fact]
    public void RejectingBlock_ChannelCarriesTheAuthorsUnion_Unchanged()
    {
        var code = EmitTransitions("""
            module Test.T
            union Status {
              Draft
              Active
            }
            error ItemError {
              Refused
            }
            shape Item {
              Status: Status
              transitions on Status {
                Activate {
                  Draft => Active
                    check false rejects ItemError.Refused
                }
              }
            }
            """);

        Assert.Contains("Result<Item, global::Trulic.Runtime.TransitionRejection<Status, ItemError>>", code);
        Assert.Contains(".Rejected(ItemError.Refused)", code);
        Assert.Contains(".NotAllowed(self.Status, \"Activate\")", code);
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
                Activate {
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
        // The arrow rejects OrderError, so the block's channel carries the
        // declared union typed, not boxed to `object` (#415, #744).
        Assert.Contains("Result.Error<Order, global::Trulic.Runtime.TransitionRejection<OrderStatus, OrderError>>(new global::Trulic.Runtime.TransitionRejection<OrderStatus, OrderError>.Rejected(", code);
        Assert.Contains("Result.Ok<Order, global::Trulic.Runtime.TransitionRejection<OrderStatus, OrderError>>", code);
        Assert.DoesNotContain(", object>", code);
        // The not-allowed fallback is the channel's own member, never added
        // to the author's union, and never a magic string.
        Assert.Contains("Result.Error<Order, global::Trulic.Runtime.TransitionRejection<OrderStatus, OrderError>>(new global::Trulic.Runtime.TransitionRejection<OrderStatus, OrderError>.NotAllowed(self.Status, \"Pay\"))", code);
        Assert.DoesNotContain($"OrderError.{RetiredTransitionSpellings.InjectedMember}", code);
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
                Publish {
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
    public static global::Trulic.Runtime.Result<Doc, global::Trulic.Runtime.TransitionRejection<DocStatus, DocError>> Publish(Doc self)
    {
        global::Trulic.Runtime.Verification.VerificationContext.TransitionBegins();
        return self.Status switch
        {
            DocStatus.Variants.Draft =>
                !((!global::Trulic.Runtime.TrulicEquality.AreEqual(Title, "")))
                    ? global::Trulic.Runtime.Result.Error<Doc, global::Trulic.Runtime.TransitionRejection<DocStatus, DocError>>(new global::Trulic.Runtime.TransitionRejection<DocStatus, DocError>.Rejected(DocError.BadTitle))
                    :
                !((!global::Trulic.Runtime.TrulicEquality.AreEqual(Body, "")))
                    ? global::Trulic.Runtime.Result.Error<Doc, global::Trulic.Runtime.TransitionRejection<DocStatus, DocError>>(new global::Trulic.Runtime.TransitionRejection<DocStatus, DocError>.Rejected(DocError.BadBody))
                    :
                global::Trulic.Runtime.Result.Ok<Doc, global::Trulic.Runtime.TransitionRejection<DocStatus, DocError>>(self with { Status = DocStatus.Published }),
            _ => global::Trulic.Runtime.Result.Error<Doc, global::Trulic.Runtime.TransitionRejection<DocStatus, DocError>>(new global::Trulic.Runtime.TransitionRejection<DocStatus, DocError>.NotAllowed(self.Status, "Publish")),
        };
    }

    public static bool CanPublish(Doc self) => Publish(self).IsOk;

    public static bool IsTerminal(Doc self) => self.Status is DocStatus.Variants.Published;

    /// <summary>Runs the transition <paramref name="command"/> names on <paramref name="self"/>.</summary>
    public static global::Trulic.Runtime.Result<Doc, global::Trulic.Runtime.TransitionRejection<DocStatus, DocError>> Apply(Doc self, Doc.Command command) => command switch
    {
        Doc.Command.Publish _ => Publish(self),
        _ => throw new global::System.ArgumentException("not a command of this block", nameof(command)),
    };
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
                Publish {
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
    public static global::Trulic.Runtime.Result<Doc, global::Trulic.Runtime.TransitionRejection<DocStatus, DocError>> Publish(Doc self)
    {
        global::Trulic.Runtime.Verification.VerificationContext.TransitionBegins();
        return self.Status switch
        {
            DocStatus.Variants.Draft =>
                // a published doc needs a title
                !((!global::Trulic.Runtime.TrulicEquality.AreEqual(Title, "")))
                    ? global::Trulic.Runtime.Result.Error<Doc, global::Trulic.Runtime.TransitionRejection<DocStatus, DocError>>(new global::Trulic.Runtime.TransitionRejection<DocStatus, DocError>.Rejected(DocError.BadTitle))
                    :
                !((!global::Trulic.Runtime.TrulicEquality.AreEqual(Body, "")))
                    ? global::Trulic.Runtime.Result.Error<Doc, global::Trulic.Runtime.TransitionRejection<DocStatus, DocError>>(new global::Trulic.Runtime.TransitionRejection<DocStatus, DocError>.Rejected(DocError.BadBody))
                    :
                global::Trulic.Runtime.Result.Ok<Doc, global::Trulic.Runtime.TransitionRejection<DocStatus, DocError>>(self with { Status = DocStatus.Published }),
            _ => global::Trulic.Runtime.Result.Error<Doc, global::Trulic.Runtime.TransitionRejection<DocStatus, DocError>>(new global::Trulic.Runtime.TransitionRejection<DocStatus, DocError>.NotAllowed(self.Status, "Publish")),
        };
    }

    public static bool CanPublish(Doc self) => Publish(self).IsOk;

    public static bool IsTerminal(Doc self) => self.Status is DocStatus.Variants.Published;

    /// <summary>Runs the transition <paramref name="command"/> names on <paramref name="self"/>.</summary>
    public static global::Trulic.Runtime.Result<Doc, global::Trulic.Runtime.TransitionRejection<DocStatus, DocError>> Apply(Doc self, Doc.Command command) => command switch
    {
        Doc.Command.Publish _ => Publish(self),
        _ => throw new global::System.ArgumentException("not a command of this block", nameof(command)),
    };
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
                Activate {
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
                Complete {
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
    public static global::Trulic.Runtime.Result<Outer, global::Trulic.Runtime.TransitionRejection<Status, global::Trulic.Runtime.NoRejection>> Complete(Outer self)
    {
        global::Trulic.Runtime.Verification.VerificationContext.TransitionBegins();
        return self.Status switch
        {
            Status.Variants.Draft => global::Trulic.Runtime.Result.Ok<Outer, global::Trulic.Runtime.TransitionRejection<Status, global::Trulic.Runtime.NoRejection>>(self with { Status = Status.Active, Nested = self.Nested with { Leaf = self.Nested.Leaf with { Note = "done" } } }),
            _ => global::Trulic.Runtime.Result.Error<Outer, global::Trulic.Runtime.TransitionRejection<Status, global::Trulic.Runtime.NoRejection>>(new global::Trulic.Runtime.TransitionRejection<Status, global::Trulic.Runtime.NoRejection>.NotAllowed(self.Status, "Complete")),
        };
    }

    public static bool CanComplete(Outer self) => Complete(self).IsOk;

    public static bool IsTerminal(Outer self) => self.Status is Status.Variants.Active;

    /// <summary>Runs the transition <paramref name="command"/> names on <paramref name="self"/>.</summary>
    public static global::Trulic.Runtime.Result<Outer, global::Trulic.Runtime.TransitionRejection<Status, global::Trulic.Runtime.NoRejection>> Apply(Outer self, Outer.Command command) => command switch
    {
        Outer.Command.Complete _ => Complete(self),
        _ => throw new global::System.ArgumentException("not a command of this block", nameof(command)),
    };
""",
            code);
    }

    [Fact]
    public void Transition_NotAllowed_ReturnsTheChannelsOwnMember()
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
                Activate {
                  Draft => Active
                }
              }
            }
            """);

        // A state the entry lists no arrow from is refused with the block's
        // own NotAllowed(State, Command), typed, not a boxed magic string
        // (#415, #744).
        Assert.Contains(
            $"_ => {EmittedTypeNames.Result}.Error<Item, global::Trulic.Runtime.TransitionRejection<Status, global::Trulic.Runtime.NoRejection>>"
            + "(new global::Trulic.Runtime.TransitionRejection<Status, global::Trulic.Runtime.NoRejection>.NotAllowed(self.Status, \"Activate\"))",
            code);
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

                Confirm {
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
    [Fact]
    public void ReplayFromACreationCommand_NamesARefusedCommand_ByItsRecord()
    {
        // #744 F7: no reflection for the name. One arm per command that does
        // not create, spelled as Apply spells it.
        var module = TrulicParser.Parse("""
            module Test.Created

            union Account {
              Open
              Frozen
              Closed

              transitions {
                Start: init => Open
                Freeze: Open => Frozen
                Close: [Open, Frozen] => Closed
              }
            }
            """);
        var code = string.Concat(Trulic.Compiler.CodeGen.CodeGenPipeline.EmitProject([module], ["Test.trulic"], config: null)
            .Select(e => e.SourceText));
        var replay = code[code.IndexOf("Replay(", StringComparison.Ordinal)..];

        Assert.DoesNotContain("GetType()", code, StringComparison.Ordinal);
        Assert.Contains("Account.Command.Freeze _ => ", replay, StringComparison.Ordinal);
        Assert.Contains("NotAllowed(default!, \"Freeze\")", replay, StringComparison.Ordinal);
        Assert.Contains("NotAllowed(default!, \"Close\")", replay, StringComparison.Ordinal);
    }
}
