using Trulic.Lsp.Handlers;
using Trulic.Lsp.Verification;
using Trulic.Runtime.Internal.Verification;
using Trulic.Verification;
using Trulic.Compiler.Naming;

namespace Trulic.Lsp.Tests;

public class HoverHandlerTests
{
    [Theory]
    [InlineData("get(0)", "get(index: Integer): Option<Integer>")]
    [InlineData("FirstOrNone", "FirstOrNone: Option<Integer>")]
    [InlineData("LastOrNone", "LastOrNone: Option<Integer>")]
    [InlineData("any(x => x > 0)", "any(predicate): Boolean")]
    [InlineData("all(x => x > 0)", "all(predicate): Boolean")]
    public void ListMembersShowTheResult(string expression, string signature)
    {
        const string uri = "file:///list-hover.trulic";
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument(uri, $$"""
            module Test.Hover
            pure Check(xs: List<Integer>): Boolean {
              let a = xs.{{expression}}
              return a == a
            }
            """);

        Assert.Equal("```trulic\nList<Integer>." + signature + "\n```", HoverProvider.GetHover(workspace, uri, 3, 14)?.Markdown);
    }

    [Theory]
    [InlineData("Zone.Utc", "`Zone.Utc` rules out every kind of `DaylightSavingFault` at this call.")]
    [InlineData("zone", "This call can reject with `DaylightSavingFault`. A parameter or other input can carry any value of its type. `Zone.Utc` and `Zone.FixedOffset(hours, minutes)` rule out both kinds.")]
    public void TemporalCall_HoverDescribesTheSite(string argument, string expected)
    {
        const string uri = "file:///temporal-hover.trulic";
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument(uri, $$"""
            module Test.Hover
            pure Convert(local: LocalDateTime, zone: Zone): Instant {
              return local.at({{argument}})
            }
            """);

        var hover = HoverProvider.GetHover(workspace, uri, 3, 16);
        Assert.NotNull(hover);
        Assert.Equal("```trulic\nLocalDateTime.at(Zone): Instant\n```\n\n" + expected, hover.Markdown);
    }

    public static IEnumerable<object[]> HoverLineEndings()
    {
        var declarations = new (string Source, string Signature)[]
        {
            ("shape Sample { Value: Decimal }", "shape Sample\n  Value: Decimal"),
            ("union Sample {\n First\n Second(Value: Integer)\n}", "union Sample\n  First\n  Second(Value: Integer)"),
            ("error Sample {\n First\n Second(Value: Integer)\n}", "error Sample\n  First\n  Second(Value: Integer)"),
            ("trait Sample { Value: Decimal }", "trait Sample\n  Value: Decimal"),
            ("type Sample: Decimal", "type Sample: Decimal"),
            ("pure Sample(n: Integer): Integer { return n }", "pure Sample(n: Integer): Integer"),
        };
        foreach (var newline in new[] { "\n", "\r\n" })
            foreach (var (source, signature) in declarations)
                yield return new object[] { newline, source, signature };
    }

    [Theory]
    [MemberData(nameof(HoverLineEndings))]
    public void Handle_UsesLfForSignaturesAndDocumentation(string newline, string declaration, string signature)
    {
        var workspace = new TrulicWorkspace();
        var source = string.Join(newline, "module Test.Hover", "/// First line.", "/// Second line.", declaration.ReplaceLineEndings(newline));
        workspace.OpenDocument("file:///line-endings.trulic", source);

        var column = declaration.IndexOf("Sample", StringComparison.Ordinal) + 1;
        var result = HoverProvider.GetHover(workspace, "file:///line-endings.trulic", 4, column);

        Assert.NotNull(result);
        Assert.Equal($"```trulic\n{signature}\n```\n---\nFirst line.\nSecond line.\n", result.Markdown);
    }

    [Fact]
    public void Handle_OnAnExtern_ShowsItsJustification_AfterTheDocs()
    {
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument("file:///extern.trulic", """
            extern module Test.Hover impl "Hover.impl.cs"

            /// Hashes the bytes.
            public extern Hash(data: Bytes): Bytes
              because "the BCL digest is deterministic"
            """);

        var result = HoverProvider.GetHover(workspace, "file:///extern.trulic", 4, 15);

        Assert.NotNull(result);
        Assert.Equal(
            "```trulic\nextern Hash(data: Bytes): Bytes\n```\n---\nHashes the bytes.\n\n**Trusted because:** the BCL digest is deterministic\n",
            result.Markdown);
    }

    [Fact]
    public void Handle_OnAnExternWithABlankBecause_ShowsNoJustification()
    {
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument("file:///extern.trulic", """
            extern module Test.Hover impl "Hover.impl.cs"

            /// Hashes the bytes.
            public extern Hash(data: Bytes): Bytes
              because "  "
            """);

        var result = HoverProvider.GetHover(workspace, "file:///extern.trulic", 4, 15);

        Assert.NotNull(result);
        Assert.Equal(
            "```trulic\nextern Hash(data: Bytes): Bytes\n```\n---\nHashes the bytes.\n",
            result.Markdown);
    }

    private const string TestModule = """
        module Test.Hover

        /// The monetary amount type.
        type Money: Decimal

        trait Billable {
            Total: Decimal
        }

        union OrderStatus {
            Draft
            Confirmed
            Paid
        }

        /// Represents a customer order.
        shape Order : Billable {
            Id: String
            Status: OrderStatus
            Total: Decimal
        }

        /// Calculates the total for an order.
        pure CalculateTotal(order: Order): Money {
            return order.Total
        }
        """;

    private TrulicWorkspace CreateWorkspace()
    {
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument("file:///test.trulic", TestModule);
        return workspace;
    }

    [Fact]
    public void Handle_OnShape_ReturnsShapeInfo()
    {
        var workspace = CreateWorkspace();

        // "Order" in "shape Order : Billable {" — line 17
        var result = HoverProvider.GetHover(workspace, "file:///test.trulic", 17, 7);
        Assert.NotNull(result);
        Assert.Contains("Order", result.Markdown);
        Assert.Contains("shape", result.Markdown);
    }

    [Fact]
    public void Handle_OnFunction_ReturnsSignature()
    {
        var workspace = CreateWorkspace();

        // "CalculateTotal" in function declaration — line 24
        var result = HoverProvider.GetHover(workspace, "file:///test.trulic", 24, 6);
        Assert.NotNull(result);
        Assert.Contains("CalculateTotal", result.Markdown);
        Assert.Contains("Order", result.Markdown);  // param type
        Assert.Contains("Money", result.Markdown);   // return type
    }

    [Fact]
    public void Handle_OnTypeAlias_ReturnsBaseTypeInfo()
    {
        var workspace = CreateWorkspace();

        // "Money" in "type Money: Decimal"
        var result = HoverProvider.GetHover(workspace, "file:///test.trulic", 4, 6);
        Assert.NotNull(result);
        Assert.Contains("Money", result.Markdown);
        Assert.Contains("Decimal", result.Markdown);
    }

    [Fact]
    public void Handle_OnUnion_ReturnsVariantList()
    {
        var workspace = CreateWorkspace();

        // "OrderStatus" in union declaration
        var result = HoverProvider.GetHover(workspace, "file:///test.trulic", 10, 7);
        Assert.NotNull(result);
        Assert.Contains("OrderStatus", result.Markdown);
        Assert.Contains("Draft", result.Markdown);
        Assert.Contains("Confirmed", result.Markdown);
        Assert.Contains("Paid", result.Markdown);
    }

    [Fact]
    public void Handle_OnUnionWithTransitions_SummarizesArrowsClaimsAndEndStates_OutsideTheFence()
    {
        // #744: a union's own transitions block reads in the hover as the
        // one-line arrows, the never claims, and the states the graph starts
        // and ends in. It leaves the clauses out, so it is a labelled summary
        // after the `trulic` fence, never source inside it.
        var source = """
            module Test.Machine

            union Post {
              Draft
              Review
              Archived

              transitions {
                Write: init => Draft
                Submit: Draft => Review
                Archive(note: String): [Draft, Review] => Archived
                Touch: Review => unchanged
                never ever Archived => Draft because "audit"
              }
            }
            """;
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument("file:///machine.trulic", source);

        var result = HoverProvider.GetHover(workspace, "file:///machine.trulic", 3, 8);
        Assert.NotNull(result);
        Assert.Equal(
            "```trulic\nunion Post\n  Draft\n  Review\n  Archived\n```\n"
            + "Transitions, summarized (clauses left out):\n\n"
            + "- `Write: init => Draft`\n"
            + "- `Submit: Draft => Review`\n"
            + "- `Archive(note: String): [Draft, Review] => Archived`\n"
            + "- `Touch: Review => unchanged`\n"
            + "- `never ever Archived => Draft`\n\n"
            + "Starts as `Draft` · Final states `Archived`",
            result.Markdown.ReplaceLineEndings("\n"));
    }

    [Fact]
    public void Handle_OnUnionWithTransitions_AValueRejection_ShowsTheErrorItRejectsWith()
    {
        // A rejection that reads a value (D38) rejects with the value's
        // declared error, which the spelling does not name: the hover shows
        // it beside the spelling. A static owner names its error already.
        var source = """
            module Test.Machine

            error Fault {
              Bad
            }

            shape Holder {
              Bad: Fault
            }

            union Post {
              Draft
              Sent

              transitions {
                init Draft
                Send(k: Holder, n: Integer) {
                  Draft => Sent when n > 0
                  otherwise rejects k.Bad
                }
                Ship(n: Integer) {
                  Draft => Sent when n > 0
                  otherwise rejects Fault.Bad
                }
              }
            }
            """;
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument("file:///machine.trulic", source);

        var result = HoverProvider.GetHover(workspace, "file:///machine.trulic", 11, 8);
        Assert.NotNull(result);
        var markdown = result.Markdown.ReplaceLineEndings("\n");
        Assert.Contains("- `Send(k: Holder, n: Integer): otherwise rejects k.Bad: Fault`\n", markdown, StringComparison.Ordinal);
        Assert.Contains("- `Ship(n: Integer): otherwise rejects Fault.Bad`\n", markdown, StringComparison.Ordinal);
    }

    [Fact]
    public void Handle_OnUnionWithTransitions_ABacktickInATarget_KeepsTheCodeSpanWhole()
    {
        // A string payload with a backtick would close a one-backtick span
        // early; the span takes a longer fence instead.
        var source = """
            module Test.Machine

            union Post {
              Draft
              Cancelled(Reason: String)

              transitions {
                Cancel: Draft => Cancelled("say `hi`")
              }
            }
            """;
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument("file:///machine.trulic", source);

        var result = HoverProvider.GetHover(workspace, "file:///machine.trulic", 3, 8);
        Assert.NotNull(result);
        Assert.Contains(
            "- ``Cancel: Draft => Cancelled(\"say `hi`\")``\n",
            result.Markdown.ReplaceLineEndings("\n"),
            StringComparison.Ordinal);
    }

    [Fact]
    public void Handle_OnTrait_ReturnsTraitFields()
    {
        var workspace = CreateWorkspace();

        // "Billable" in trait declaration
        var result = HoverProvider.GetHover(workspace, "file:///test.trulic", 6, 7);
        Assert.NotNull(result);
        Assert.Contains("Billable", result.Markdown);
        Assert.Contains("Total", result.Markdown);
    }

    [Fact]
    public void Handle_WithDocComment_IncludesDocumentation()
    {
        var workspace = CreateWorkspace();

        // "Money" has doc comment "The monetary amount type."
        var result = HoverProvider.GetHover(workspace, "file:///test.trulic", 4, 6);
        Assert.NotNull(result);
        Assert.Contains("monetary amount", result.Markdown);
    }

    [Fact]
    public void Handle_OnKeyword_ReturnsNull()
    {
        var workspace = CreateWorkspace();

        // "module" keyword at line 1, col 1
        var result = HoverProvider.GetHover(workspace, "file:///test.trulic", 1, 1);
        Assert.Null(result);
    }

    [Fact]
    public void Handle_OnUnknownPosition_ReturnsNull()
    {
        var workspace = CreateWorkspace();

        var result = HoverProvider.GetHover(workspace, "file:///test.trulic", 999, 1);
        Assert.Null(result);
    }

    // --- Edge cases ---

    [Fact]
    public void Handle_OnBuiltInType_ReturnsBuiltInInfo()
    {
        var source = """
            module Test.BuiltIn

            type Age: Integer
            """;
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument("file:///test.trulic", source);

        // "Integer" is a built-in type
        var result = HoverProvider.GetHover(workspace, "file:///test.trulic", 3, 11);
        Assert.NotNull(result);
        Assert.Contains("Integer", result.Markdown);
        Assert.Contains("built-in", result.Markdown);
    }

    [Fact]
    public void Handle_OnTag_ReturnsTagInfo()
    {
        var source = """
            module Test.Tags

            tag PII propagates redacts
            """;
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument("file:///test.trulic", source);

        var result = HoverProvider.GetHover(workspace, "file:///test.trulic", 3, 5);
        Assert.NotNull(result);
        Assert.Equal("```trulic\ntag PII propagates redacts\n```", result.Markdown.ReplaceLineEndings("\n"));
    }

    [Fact]
    public void Handle_FunctionWithNoParams_ShowsEmptyParens()
    {
        var source = """
            module Test.NoParams

            pure GetValue(): Integer {
                return 42
            }
            """;
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument("file:///test.trulic", source);

        var result = HoverProvider.GetHover(workspace, "file:///test.trulic", 3, 6);
        Assert.NotNull(result);
        Assert.Contains("GetValue", result.Markdown);
        Assert.Contains("()", result.Markdown);
    }

    [Fact]
    public void Handle_OnError_ReturnsVariants()
    {
        var source = """
            module Test.Errors

            error OrderError {
                NotFound(Id: String)
                Conflict
            }
            """;
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument("file:///test.trulic", source);

        var result = HoverProvider.GetHover(workspace, "file:///test.trulic", 3, 7);
        Assert.NotNull(result);
        Assert.Contains("OrderError", result.Markdown);
        Assert.Contains("NotFound", result.Markdown);
        Assert.Contains("Conflict", result.Markdown);
    }

    [Fact]
    public void Handle_ShapeWithDocComment_IncludesDoc()
    {
        var workspace = CreateWorkspace();

        // "Order" has doc comment "Represents a customer order." — line 17
        var result = HoverProvider.GetHover(workspace, "file:///test.trulic", 17, 7);
        Assert.NotNull(result);
        Assert.Contains("customer order", result.Markdown);
    }

    [Fact]
    public void Handle_FunctionWithRejects_ShowsRejectsClause()
    {
        var source = """
            module Test.Rejects

            error FooError {
                Bad
            }

            pure Validate(x: Integer): Integer rejects FooError {
                return x
            }
            """;
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument("file:///test.trulic", source);

        var result = HoverProvider.GetHover(workspace, "file:///test.trulic", 7, 6);
        Assert.NotNull(result);
        Assert.Contains("Validate", result.Markdown);
        Assert.Contains("rejects", result.Markdown);
        Assert.Contains("FooError", result.Markdown);
    }

    // D7 (#922): an entity had no hover at all.
    [Fact]
    public void Handle_OnEntity_ShowsItsSignatureAndSummary()
    {
        var source = """
            module Test.Entities

            /// A customer account.
            entity Account {
                Id: String
                Balance: Decimal
            }
            """;
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument("file:///test.trulic", source);

        var result = HoverProvider.GetHover(workspace, "file:///test.trulic", 4, 8);

        Assert.NotNull(result);
        Assert.Equal(
            "```trulic\nentity Account\n  Id: String\n  Balance: Decimal\n```\n---\nA customer account.\n",
            result.Markdown);
    }

    [Fact]
    public void Handle_OnEntityWithAnExplicitIdentity_ShowsItsIdentityFields()
    {
        // The identity is the entity's equality contract, so the hover
        // spells it as the declaration does.
        var source = """
            module Test.Entities

            entity Enrollment(StudentId, CourseId) {
                StudentId: String
                CourseId: String
                Grade: Integer
            }
            """;
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument("file:///test.trulic", source);

        var result = HoverProvider.GetHover(workspace, "file:///test.trulic", 3, 8);

        Assert.NotNull(result);
        Assert.Equal(
            "```trulic\nentity Enrollment(StudentId, CourseId)\n  StudentId: String\n  CourseId: String\n  Grade: Integer\n```",
            result.Markdown);
    }

    [Fact]
    public void Handle_OnTheModuleName_ShowsTheRationale()
    {
        var source = """
            module Test.Reasons

            rationale {
              Why this module exists.

              A second paragraph.
            }

            type Age: Integer
            """;
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument("file:///test.trulic", source);

        var result = HoverProvider.GetHover(workspace, "file:///test.trulic", 1, 13);

        Assert.NotNull(result);
        Assert.Equal(
            "```trulic\nmodule Test.Reasons\n```\n---\nWhy this module exists.\n\nA second paragraph.\n",
            result.Markdown);
    }

    private const string ClaimsModule = """
        module Test.Status

        /// Doubles its input.
        pure Twice(n: Integer): Integer
        {
          return n * 2

          verify "doubles" {
            (1) == 2
            (2) == 4
          }
          verify "even" forall (n) {
            (n) == n * 2
          }
        }
        """;

    [Fact]
    public void Handle_OnAFunctionWithClaims_AddsOneStatusLine()
    {
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument("file:///status.trulic", ClaimsModule);
        var states = new VerificationStateStore();
        states.Update(new VerificationResult(
            VerifyEntryNaming.EntryName("Twice", "doubles", 0, 2), "file:///status.trulic", 6, 5,
            VerificationState.Verified));
        states.Update(new VerificationResult(
            VerifyEntryNaming.EntryName("Twice", "doubles", 1, 2), "file:///status.trulic", 7, 5,
            VerificationState.Failed));
        states.Update(new VerificationResult(
            VerifyEntryNaming.ClaimEntryName(ClaimKind.Forall, "Twice", "even"), "file:///status.trulic", 9, 3,
            VerificationState.Refused));

        var result = HoverProvider.GetHover(workspace, "file:///status.trulic", 4, 6, states);

        Assert.NotNull(result);
        Assert.Equal(
            "```trulic\npure Twice(n: Integer): Integer\n```\n---\nDoubles its input.\n\n"
            + "**Status:** rows 1/2 verified (1 failed) · forall 1 refused\n",
            result.Markdown);
    }

    [Fact]
    public void Handle_BeforeAnyResult_CountsEveryClaimAsPending()
    {
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument("file:///status.trulic", ClaimsModule);

        var result = HoverProvider.GetHover(workspace, "file:///status.trulic", 4, 6, new VerificationStateStore());

        Assert.NotNull(result);
        Assert.Equal(
            "```trulic\npure Twice(n: Integer): Integer\n```\n---\nDoubles its input.\n\n"
            + "**Status:** rows 0/2 verified (2 pending) · forall 1 pending\n",
            result.Markdown);
    }

    [Fact]
    public void Handle_CountsAnUnverifiedRow_ApartFromAFailedOne()
    {
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument("file:///status.trulic", ClaimsModule);
        var states = new VerificationStateStore();
        states.Update(new VerificationResult(
            VerifyEntryNaming.EntryName("Twice", "doubles", 0, 2), "file:///status.trulic", 6, 5,
            VerificationState.Unverified));
        states.Update(new VerificationResult(
            VerifyEntryNaming.EntryName("Twice", "doubles", 1, 2), "file:///status.trulic", 7, 5,
            VerificationState.Verified));
        states.Update(new VerificationResult(
            VerifyEntryNaming.ClaimEntryName(ClaimKind.Forall, "Twice", "even"), "file:///status.trulic", 9, 3,
            VerificationState.Verified));

        var result = HoverProvider.GetHover(workspace, "file:///status.trulic", 4, 6, states);

        Assert.NotNull(result);
        Assert.Equal(
            "```trulic\npure Twice(n: Integer): Integer\n```\n---\nDoubles its input.\n\n"
            + "**Status:** rows 1/2 verified (1 unverified) · forall 1 proven\n",
            result.Markdown);
    }

    [Fact]
    public void Handle_NamesASampledClaim_ByItsBadge_NotAsProven()
    {
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument("file:///status.trulic", ClaimsModule);
        var states = new VerificationStateStore();
        states.Update(new VerificationResult(
            VerifyEntryNaming.ClaimEntryName(ClaimKind.Forall, "Twice", "even"), "file:///status.trulic", 9, 3,
            VerificationState.Verified, SampledCases: 200));

        var result = HoverProvider.GetHover(workspace, "file:///status.trulic", 4, 6, states);

        Assert.NotNull(result);
        Assert.Equal(
            "```trulic\npure Twice(n: Integer): Integer\n```\n---\nDoubles its input.\n\n"
            + "**Status:** rows 0/2 verified (2 pending) · forall 1 sampled(200)\n",
            result.Markdown);
    }

    private const string AliasModule = """
        module Test.AliasStatus

        error RadiusError {
          NotPositive
        }

        type RadiusKm: Integer
          check "positive-radius" value > 0 rejects RadiusError.NotPositive
          verify "boundary" {
            (0) rejects RadiusError.NotPositive
            (1) == 1
          }
        """;

    [Fact]
    public void Handle_OnATypeAlias_CountsItsRowsUnderTheAliasEntryNames()
    {
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument("file:///alias.trulic", AliasModule);
        var states = new VerificationStateStore();
        states.Update(new VerificationResult(
            VerifyEntryNaming.AliasEntryName("RadiusKm", "boundary", 0, 2), "file:///alias.trulic", 10, 5,
            VerificationState.Verified));
        // A function row of the same name is another entry; it must not count.
        states.Update(new VerificationResult(
            VerifyEntryNaming.EntryName("RadiusKm", "boundary", 1, 2), "file:///alias.trulic", 11, 5,
            VerificationState.Failed));

        var result = HoverProvider.GetHover(workspace, "file:///alias.trulic", 7, 6, states);

        Assert.NotNull(result);
        Assert.Equal(
            "```trulic\ntype RadiusKm: Integer\n```\n---\n**Status:** rows 1/2 verified (1 pending)\n",
            result.Markdown);
    }

    [Fact]
    public void Handle_OnADeclarationWithoutClaims_AddsNoStatusLine()
    {
        var workspace = CreateWorkspace();

        var result = HoverProvider.GetHover(workspace, "file:///test.trulic", 24, 6, new VerificationStateStore());

        Assert.NotNull(result);
        Assert.Equal(
            "```trulic\npure CalculateTotal(order: Order): Money\n```\n---\nCalculates the total for an order.\n",
            result.Markdown);
    }

    /// <summary>
    /// The state a row of facts names to fold from (#744) is a state of the
    /// block's union: hovering it shows that union, as hovering the state of
    /// a transition row does.
    /// </summary>
    [Fact]
    public void Handle_OnTheStateARowOfFactsStartsFrom_ShowsItsUnion()
    {
        const string source = """
            module Test.From

            union Ev {
              Refund
            }

            union OrderStatus {
              Draft
              Paid
              Refunded

              transitions {
                init Draft
                Pay: Draft => Paid
                Ev {
                  Refund {
                    Paid => Refunded
                    _ => unchanged
                  }
                }
                verify "refund" {
                  [Ev.Refund] from Paid == Refunded
                }
              }
            }
            """;
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument("file:///from.trulic", source);

        // `Paid` after `from` (line 22, columns 24-27)
        var result = HoverProvider.GetHover(workspace, "file:///from.trulic", 22, 25);

        Assert.NotNull(result);
        Assert.Contains("OrderStatus", result.Markdown, StringComparison.Ordinal);
    }

    // Read with `\n` line endings whatever the checkout wrote (a Windows
    // checkout writes CRLF), since the command test edits it with `\n`
    // spellings. A CRLF document has its own case, below.
    private static readonly string HandlesSource = """
        module Test.Handles

        union PaymentEvent {
          Captured
          Refunded
        }

        union Order {
          Draft
          Paid

          transitions {
            init Draft
            PaymentEvent {
              Captured: Draft => Paid
              Refunded: _ => unchanged
            }
          }
        }
        """.ReplaceLineEndings("\n");

    /// <summary>
    /// A fact group's head says what it promises (#744): the group is total
    /// over its union, so every state takes every variant, unlike a command,
    /// which a state with no arrow refuses.
    /// </summary>
    [Fact]
    public void Handle_OnAFactGroupsHead_SaysEveryStateTakesEveryVariant()
    {
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument("file:///handles.trulic", HandlesSource);

        var head = HoverProvider.GetHover(workspace, "file:///handles.trulic", 14, 6);

        Assert.NotNull(head);
        Assert.StartsWith("```trulic\nunion PaymentEvent\n", head.Markdown, StringComparison.Ordinal);
        Assert.EndsWith(
            "\n---\nFacts: every state takes every variant of `PaymentEvent`. A fact has already happened, " +
                "so a state cannot refuse it; a state with no arrow for a variant is `TRULIC2029`.\n",
            head.Markdown,
            StringComparison.Ordinal);
    }

    /// <summary>A command's name is no union, so its hover says nothing of facts.</summary>
    [Fact]
    public void Handle_OnACommandsName_SaysNothingOfFacts()
    {
        var workspace = new TrulicWorkspace();
        var source = WithACommand(HandlesSource);
        workspace.OpenDocument("file:///handles.trulic", source);

        var command = HoverProvider.GetHover(workspace, "file:///handles.trulic", 14, 6);

        Assert.Equal("    Close: Paid => Draft", source.Split('\n')[13]);
        Assert.DoesNotContain("Facts:", command?.Markdown ?? "", StringComparison.Ordinal);
    }

    /// <summary>
    /// A group's head spelled decomposed (NFD) is wider in the source than the
    /// name it reads as: every character of the head, its last included, is
    /// on the head.
    /// </summary>
    [Theory]
    [InlineData(System.Text.NormalizationForm.FormC)]
    [InlineData(System.Text.NormalizationForm.FormD)]
    public void Handle_OnTheLastCharacterOfADecomposedGroupHead_SaysEveryStateTakesEveryVariant(System.Text.NormalizationForm form)
    {
        var name = "PäymëntEvent".Normalize(form);
        var source = HandlesSource.Replace("PaymentEvent {", name + " {", StringComparison.Ordinal);
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument("file:///handles.trulic", source);
        Assert.Equal($"    {name} {{", source.Split('\n')[13]);

        var last = HoverProvider.GetHover(workspace, "file:///handles.trulic", 14, 4 + name.Length);

        Assert.NotNull(last);
        Assert.Contains(
            $"Facts: every state takes every variant of `{name.Normalize(System.Text.NormalizationForm.FormC)}`.",
            last.Markdown, StringComparison.Ordinal);
    }

    private static string WithACommand(string source) =>
        source.Replace("    init Draft\n", "    init Draft\n    Close: Paid => Draft\n", StringComparison.Ordinal);

    /// <summary>
    /// A document with CRLF line endings, as a Windows editor writes it, is
    /// read by line and column as an LF one is: the group's head says it
    /// takes facts, and a command on the same line of another document says
    /// nothing of them.
    /// </summary>
    [Fact]
    public void Handle_OnACrlfDocument_FindsTheGroupHeadAndTheCommandAsInAnLfOne()
    {
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument("file:///group.trulic", HandlesSource.ReplaceLineEndings("\r\n"));
        workspace.OpenDocument("file:///command.trulic", WithACommand(HandlesSource).ReplaceLineEndings("\r\n"));

        var head = HoverProvider.GetHover(workspace, "file:///group.trulic", 14, 6);
        var command = HoverProvider.GetHover(workspace, "file:///command.trulic", 14, 6);

        Assert.NotNull(head);
        Assert.Contains("Facts: every state takes every variant of `PaymentEvent`.", head.Markdown, StringComparison.Ordinal);
        Assert.DoesNotContain("Facts:", command?.Markdown ?? "", StringComparison.Ordinal);
    }

    private static readonly string TypeCaseSource = """
        module Test.TypeCases

        shape Card {
          Number: Integer
        }

        union Ev(Card) {
          Stop
        }

        union St(Card) {
          Idle
          Running

          transitions {
            init Idle
            Park(c: Card): Running => c
            Resume: Card => Idle
            Ev {
              Card held: _ => unchanged
              Stop: _ => unchanged
            }
          }
        }
        """.ReplaceLineEndings("\n");

    /// <summary>
    /// A type case (#744 with #1241, D8) is named by its type, so its name
    /// as a fact member and as a state shows that type.
    /// </summary>
    [Theory]
    [InlineData(18, 14)]
    [InlineData(20, 8)]
    public void Handle_OnATypeCaseMemberOrState_ShowsTheTypeItHolds(int line, int column)
    {
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument("file:///tc.trulic", TypeCaseSource);

        var hover = HoverProvider.GetHover(workspace, "file:///tc.trulic", line, column);

        Assert.NotNull(hover);
        Assert.StartsWith("```trulic\nshape Card\n", hover.Markdown, StringComparison.Ordinal);
    }
}
