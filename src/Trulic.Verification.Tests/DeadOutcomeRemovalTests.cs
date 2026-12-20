using System.Linq;
using Trulic.Compiler.Formatting;
using Xunit;

namespace Trulic.Verification.Tests;

/// <summary>
/// The <c>compile fix</c> removal of a dead outcome (#1276, TRULIC3022): each
/// case pins the whole rewritten source (canonically formatted, as
/// <c>compile fix</c> writes it) and the count of removals. A removal that
/// would add an error is not applied.
/// </summary>
public sealed class DeadOutcomeRemovalTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ShortElseIf_DeadMiddleThenKeepsTheRemainingShortLinks(bool fourthLink)
    {
        string Source(string body) => "module Test.Links\npure Pick(n: Integer): Integer { " + body
            + "\nverify \"branches\" { (-1) == 1\n (0) == 2\n (5) == " + (fourthLink ? "4" : "3")
            + "\n (8) == 3 }\n}";
        var tail = "else if (n == 0) { return 2; } " + (fourthLink ? "else if (n == 5) { return 4; } " : "") + "return 3;";
        var source = Source("if (n < 0) { return 1; } else if (n < -5) { return 99; } " + tail);
        var module = Compiler.Syntax.TrulicParser.Parse(source);
        Assert.DoesNotContain(Compiler.Analysis.SemanticAnalyzer.Analyze([module]).Diagnostics,
            d => d.Severity == Compiler.Diagnostics.DiagnosticSeverity.Error);
        var result = Fix(source);
        Assert.Equal(1, result.Applied);
        Assert.Equal(Formatted(Source("if (n < 0) { return 1; } " + tail)), result.Output);
        Assert.Equal(0, Fix(result.Output).Applied);
    }

    [Theory]
    [InlineData("n < 0", "n >= 0", "if (n < 0) { return -1; } else { return 1; }", true, 1)]
    [InlineData("n < 0", "n < 0", "if (n < 0) { return -1; } else { return 1; }", true, 1)]
    [InlineData("n < -10", "n < 0", "if (n < 0) { return -1; } else { return 1; }", true, 1)]
    [InlineData("n < 0", "n < 0", "if (n < 0) { return -1; } else {} return 1;", false, 1)]
    [InlineData("n < 0", "n >= 0", "if (n < 0) { return -1; } else if (n >= 0) { return 1; } return 1;", false, 0)]
    [InlineData("n < -10", "n < 0", "if (n < -10) { return 0; } else if (n < 0) { return -1; } return 1;", false, 0)]
    public void ShortElseIf_DeadSidesProduceEquivalentValidEdits(string outer, string inner, string expected, bool hasFinalElse, int expectedApplied)
    {
        string Source(string body) => "module Test.Short\npure Sign(n: Integer): Integer rejects E "
            + "check n >= -10 rejects E.Bad\n{ " + body + "\nverify \"signs\" { (-3) == -1\n (4) == 1\n (-11) rejects E.Bad }\n}\nerror E { Bad }";
        var body = outer == "n < -10"
            ? "if (" + outer + ") { return 0; } else if (" + inner + ") { return -1; }"
                + (hasFinalElse ? " else { return 1; }" : " return 1;")
            : "if (" + outer + ") { return -1; } else if (" + inner + ") { return " + (inner == "n < 0" ? "0" : "1") + "; }"
                + (hasFinalElse ? " else { return " + (inner == "n < 0" ? "1" : "0") + "; }" : " return 1;");
        var module = Compiler.Syntax.TrulicParser.Parse(Source(body));
        Assert.DoesNotContain(Compiler.Analysis.SemanticAnalyzer.Analyze([module]).Diagnostics,
            d => d.Severity == Compiler.Diagnostics.DiagnosticSeverity.Error);
        var result = Fix(Source(body));
        Assert.Equal(expectedApplied, result.Applied);
        Assert.Equal(Formatted(Source(expected)), result.Output);
        Assert.Equal(0, Fix(result.Output).Applied);
    }

    public static System.Collections.Generic.IEnumerable<object[]> GroupedLeafCases =>
        from op in new[] { "&&", "||" }
        from grouping in new[] { "none", "left", "right", "both", "nested" }
        from expression in new[] { false, true }
        select new object[] { op, grouping, expression };

    [Theory]
    [MemberData(nameof(GroupedLeafCases))]
    public void GroupedDeadLeaf_RewritesBalancedWholeSource(string op, string grouping, bool expression)
    {
        var left = op == "&&" ? "n > 0" : "n <= 0";
        var right = op == "&&" ? "n >= 0" : "n < 0";
        var groupedLeft = grouping is "left" or "both" ? "(" + left + ")" : grouping == "nested" ? "((" + left + "))" : left;
        var groupedRight = grouping is "right" or "both" or "nested" ? "(" + right + ")" : right;
        string Source(string condition) => "module Test.GroupedLeaf\npure Pick(n: Integer): Integer\n{ "
            + (expression ? "return " + condition + " ? 1 : 0" : "if (" + condition + ") { return 1 } return 0")
            + "\n verify \"sides\" { (1) == " + (op == "&&" ? "1" : "0") + "\n (0) == " + (op == "&&" ? "0" : "1") + " }\n}\n";
        var result = Fix(Source(groupedLeft + " " + op + " " + groupedRight));
        Assert.Equal(1, result.Applied);
        Assert.Equal(Formatted(Source(left)), result.Output);
        Assert.Equal(0, Fix(result.Output).Applied);
    }

    private static (string Output, int Applied) Fix(string source)
    {
        var result = DeadOutcomeRemoval.Rewrite([source], config: null).Single();
        var formatted = Formatter.Format(result.Output, FormattingOptions.Default).Output;
        Assert.NotNull(formatted);
        return (formatted!, result.Applied);
    }

    /// <summary><see cref="Fix"/>, also counting the runs of the rule.</summary>
    private static (string Output, int Applied, int Runs) FixCounted(string source)
    {
        var result = DeadOutcomeRemoval.Rewrite([source], null, null, null, default, out var runs).Single();
        return (Formatter.Format(result.Output, FormattingOptions.Default).Output!, result.Applied, runs);
    }

    private static string Formatted(string source) => Formatter.Format(source, FormattingOptions.Default).Output!;

    /// <summary>A module of <paramref name="count"/> functions, each with
    /// DeadElseSource's dead inner else, or with it already removed.</summary>
    private static string SignsModule(int count, bool removed) =>
        "module Test.Dead\n\n" + string.Join("\n", Enumerable.Range(1, count).Select(i => $$"""
            pure Sign{{i}}(n: Integer): Integer
            {
              if (n < 0) {
                return -1
              } else {
            {{(removed
                ? "    return 1;"
                : "    if (n >= 0) {\n      return 1;\n    } else {\n      return 0;\n    }")}}
              }

              verify "signs" {
                (-3) == -1
                (4) == 1
              }
            }

            """));

    /// <summary>SignsModule's one function with its dead inner else nested
    /// <paramref name="depth"/> deep: each level is an <c>if (n &gt;= 0)</c>
    /// whose else is dead and whose then holds the next level, so each
    /// outcome lies inside the span of every one outside it. Its five rows
    /// are what the nesting's size asks of the function (TRULIC3005);
    /// depth 0 is the function with every dead else removed.</summary>
    private static string NestedSignModule(int depth)
    {
        static string Level(int k, string indent) => k == 0
            ? indent + "return 1;"
            : indent + "if (n >= 0) {\n" + Level(k - 1, indent + "  ") + "\n"
                + indent + "} else {\n" + indent + "  return 0;\n" + indent + "}";
        return "module Test.Dead\n\n" + $$"""
            pure Sign1(n: Integer): Integer
            {
              if (n < 0) {
                return -1
              } else {
            {{Level(depth, "    ")}}
              }

              verify "signs" {
                (-3) == -1
                (-1) == -1
                (0) == 1
                (4) == 1
                (9) == 1
              }
            }

            """;
    }

    [Fact]
    public void ACheckedTypesFingerprint_IgnoresADocCommentAndTransitions_ButNotItsChecks()
    {
        // A published TRULIC3005 carries the fingerprint of its owner, and its quick fix is offered only while
        // the fingerprint still matches. A doc comment on a checked type must not hide the fix.
        static ulong Of(string source) => DeadOutcomeRule.Fingerprint(Compiler.Hir.BoundCheckOwner
            .Of(Compiler.Hir.HirBinder.Bind([Compiler.Syntax.TrulicParser.Parse(source)])[0])
            .Single(owner => owner.Name == "Limit").AsBoundFunction());
        const string plain = "module M\n\nprivate type Limit: Integer\n    check value > 0 rejects Fault.Bad\n    verify \"limit\" { (1) == 1 }\n";

        var documented = plain.Replace("\n\nprivate", "\n/// Positive limit.\nprivate", StringComparison.Ordinal);
        var stricter = plain.Replace("value > 0", "value > 1", StringComparison.Ordinal);

        Assert.Equal(Of(plain), Of(documented));
        Assert.NotEqual(Of(plain), Of(stricter));
    }

    [Fact]
    public void SeventeenDeadOutcomesInOneFile_AreAllRemoved()
    {
        // Copilot r4441173374: the rewrite stopped after 16 passes, so an
        // outcome past them was left and the next `compile fix --check`
        // failed after a `compile fix` that reported success. These 17 are
        // nested, each holding the ones inside it. One pass plans each over
        // what the removals before it left, so it removes all 17, and the
        // next finds none: the rewrite runs until no removal applies, and
        // asks the rule twice where it asked 18 times.
        var (output, applied, runs) = FixCounted(NestedSignModule(17));

        Assert.Equal((17, Formatted(NestedSignModule(0)), 2), (applied, output, runs));
    }

    [Fact]
    public void DeadOutcomesOfSeveralFunctions_AreRemovedInOnePass_LastToFirst()
    {
        // One pass removes the outcomes of a file from its last decision site
        // back, so each one's lines still hold where the pass's analysis
        // found it (first to first, a removal moved the lines of the rest
        // and they waited for later passes); asking the rule again after each
        // removal made this file 6 runs of it over the whole system.
        var (output, applied, runs) = FixCounted(SignsModule(5, removed: false));

        Assert.Equal((5, Formatted(SignsModule(5, removed: true)), 2), (applied, output, runs));
    }

    [Fact]
    public void DeadElseOfTheLastElseIf_TurnsItIntoElse()
    {
        var (output, applied) = Fix(DeadOutcomeRuleTests.DeadElseSource);

        Assert.Equal(1, applied);
        Assert.Equal(Formatted("""
            module Test.Dead

            pure Sign(n: Integer): Integer
            {
              if (n < 0) {
                return -1
              } else {
                return 1
              }

              verify "signs" {
                (-3) == -1
                (4) == 1
              }
            }
            """), output);
    }

    [Fact]
    public void Plan_LiftsAMultiLineLiveSide_ToTheIndentOfTheIf_AsTheEditorWritesIt()
    {
        // The editor's quick fix applies Plan's text as written, with no
        // formatter after it, so the lifted lines must already sit where
        // `compile fix` puts them: four columns out, at the `if`'s indent.
        var source = """
            module Test.Dead

            pure Sign(n: Integer): Integer {
                if (n < 0) {
                    return -1
                } else {
                    if (n >= 0) {
                        let m = n * 2
                        return m - n
                    } else {
                        return 0
                    }
                }

                verify "signs" {
                    (-3) == -1
                    (4) == 4
                }
            }

            """.ReplaceLineEndings("\n");
        var finding = Assert.Single(DeadOutcomeRule.Run([Compiler.Syntax.TrulicParser.Parse(source)]).Findings);

        var removal = DeadOutcomeRemoval.Plan(Trulic.Compiler.Syntax.Tree.SyntaxTree.Parse(source), finding);

        Assert.NotNull(removal);
        Assert.Equal((7, 9, 12, 10, "let m = n * 2\n        return m - n"),
            (removal!.Start.Line, removal.Start.Column, removal.End.Line, removal.End.Column, removal.Text));
        var output = DeadOutcomeRemoval.Apply(source, removal);
        Assert.Equal(Formatted(output), output);
    }

    /// <summary>The removal finds the dead branch and the live lines through the syntax tree, so it lifts
    /// them at the right place for each line break the lexer reads, and keeps that line break.</summary>
    [Theory]
    [InlineData("\n")]
    [InlineData("\r\n")]
    [InlineData("\r")]
    public void Plan_LiftsAMultiLineLiveSide_AtEachLineBreak(string lineBreak)
    {
        var source = """
            module Test.Dead

            pure Sign(n: Integer): Integer
            {
                if (n < 0) {
                    return -1
                } else {
                    if (n >= 0) {
                        let m = n * 2
                        return m - n
                    } else {
                        return 0
                    }
                }

                verify "signs" {
                    (-3) == -1
                    (4) == 4
                }
            }

            """.ReplaceLineEndings(lineBreak);
        var finding = Assert.Single(DeadOutcomeRule.Run([Compiler.Syntax.TrulicParser.Parse(source)]).Findings);

        var output = DeadOutcomeRemoval.Apply(source, DeadOutcomeRemoval.Plan(Trulic.Compiler.Syntax.Tree.SyntaxTree.Parse(source), finding)!);

        Assert.Equal("""
            module Test.Dead

            pure Sign(n: Integer): Integer
            {
                if (n < 0) {
                    return -1
                } else {
                    let m = n * 2
                    return m - n
                }

                verify "signs" {
                    (-3) == -1
                    (4) == 4
                }
            }

            """.ReplaceLineEndings(lineBreak), output);
    }

    [Fact]
    public void DeadThenWithoutElse_RemovesTheStatement()
    {
        var (output, applied) = Fix("""
            module Test.Dead

            error E {
              Negative
            }

            pure Next(n: Integer): Integer
              rejects E
              check n >= 0 rejects E.Negative
            {
              if (n < 0) {
                return 0
              }
              return n + 1

              verify "next" {
                (1) == 2
                (-1) rejects E.Negative
              }
            }
            """);

        Assert.Equal(1, applied);
        Assert.Equal(Formatted("""
            module Test.Dead

            error E {
              Negative
            }

            pure Next(n: Integer): Integer
              rejects E
              check n >= 0 rejects E.Negative
            {
              return n + 1

              verify "next" {
                (1) == 2
                (-1) rejects E.Negative
              }
            }
            """), output);
    }

    [Fact]
    public void DeadArms_AreDropped()
    {
        // Arm 3 and the catch-all are both dead: the two guards cover every
        // Integer, which is also what makes the match exhaustive without the
        // catch-all.
        var (output, applied) = Fix("""
            module Test.Dead

            pure Size(n: Integer): Integer
            {
              return match n {
                _ when n >= 10 => 2
                _ when n < 10 => 1
                _ when n == 100 => 3
                _ => 0
              }

              verify "sizes" {
                (12) == 2
                (3) == 1
              }
            }
            """);

        Assert.Equal(2, applied);
        Assert.Equal(Formatted("""
            module Test.Dead

            pure Size(n: Integer): Integer
            {
              return match n {
                _ when n >= 10 => 2
                _ when n < 10 => 1
              }

              verify "sizes" {
                (12) == 2
                (3) == 1
              }
            }
            """), output);
    }

    [Fact]
    public void ADeadTableRow_IsDropped_AndTheCatchAllThatClosesTheTableStays()
    {
        // The check leaves no input for the last two rows. Without the catch-all the rows no longer close the input,
        // and the claim would stop being proved, so only the middle row goes.
        var (output, applied) = Fix("""
            module Test.Dead

            error E {
              Small
            }

            pure Size(n: Integer): Integer
              rejects E
              check n > 10 rejects E.Small
            {
              return match (n, n) {
                (> 5, _) => 2
                (> 3, _) => 1
                (_, _) => 0
              }

              verify "sizes" {
                (12) == 2
                (3) rejects E.Small
              }
              verify "always two" forall (n) where n > 10 {
                (n) == 2
              }
            }
            """);

        Assert.Equal(1, applied);
        Assert.Equal(Formatted("""
            module Test.Dead

            error E {
              Small
            }

            pure Size(n: Integer): Integer
              rejects E
              check n > 10 rejects E.Small
            {
              return match (n, n) {
                (> 5, _) => 2

                (_, _) => 0
              }

              verify "sizes" {
                (12) == 2
                (3) rejects E.Small
              }
              verify "always two" forall (n) where n > 10 {
                (n) == 2
              }
            }
            """), output);
    }

    [Fact]
    public void DeadElseOfAnIfThatEndsTheBody_LeavesTheThenSide()
    {
        // Dropping the else alone would leave the body without a return
        // when the condition is false; the condition always holds, so the
        // then side's statements take the if's place.
        var (output, applied) = Fix("""
            module Test.Dead

            error E {
              Negative
            }

            pure Pos(n: Integer): Integer
              rejects E
              check n >= 0 rejects E.Negative
            {
              let m = n + 1
              if (n >= 0) {
                return m
              } else {
                return 0
              }

              verify "pos" {
                (1) == 1
                (-1) rejects E.Negative
              }
            }
            """);

        Assert.Equal(1, applied);
        Assert.Equal(Formatted("""
            module Test.Dead

            error E {
              Negative
            }

            pure Pos(n: Integer): Integer
              rejects E
              check n >= 0 rejects E.Negative
            {
              let m = n + 1
              return m

              verify "pos" {
                (1) == 1
                (-1) rejects E.Negative
              }
            }
            """), output);
    }

    [Fact]
    public void DeadArmWhoseRemovalLeavesAVariantUncovered_IsLeftAsWritten()
    {
        // `Draft => 2` is dead (the check makes the guard above it hold), but
        // without it no unguarded arm covers Draft: analysis rejects the
        // match, so the arm stays and keeps its diagnostic without a fix.
        var source = """
            module Test.Dead

            union Status { Draft, Active }

            error E {
              NotPositive
            }

            pure Rank(s: Status, n: Integer): Integer
              rejects E
              check n > 0 rejects E.NotPositive
            {
              return match s {
                Draft when n > 0 => 1
                Draft => 2
                Active => 3
              }

              verify "ranks" {
                (Draft, 1) == 1
                (Active, 1) == 3
                (Draft, 0) rejects E.NotPositive
              }
            }
            """;
        Assert.Contains(
            DeadOutcomeRule.Run([Compiler.Syntax.TrulicParser.Parse(source)]).Findings,
            f => f.Diagnostic.Message.StartsWith("Rank: match arm 2 (line 15) is unreachable", System.StringComparison.Ordinal));

        var result = DeadOutcomeRemoval.Rewrite([source], config: null).Single();

        Assert.Equal(0, result.Applied);
        Assert.Same(source, result.Output);
    }

    // `Id` rejects a negative input, so `Id(n) < 0` is never true where it
    // returns, and the then side is dead. The row `(-1)` is rejected by
    // `Id` in the condition: removing the `if` would remove the rejection.
    private const string DeadThenBehindARejectingCall = """
        module Test.Dead

        error E {
          Negative
        }

        pure Id(n: Integer): Integer
          rejects E
          check n >= 0 rejects E.Negative
        {
          return n

          verify "id" {
            (1) == 1
            (-1) rejects E.Negative
          }
        }

        pure F(n: Integer): Integer
          rejects E
        {
          if (Id(n) < 0) {
            return 1
          }
          return 2

          verify "f" {
            (1) == 2
            (-1) rejects E.Negative
          }
        }
        """;

    [Fact]
    public void DeadThenWhoseConditionCallsARejectingFunction_IsLeftAsWritten()
    {
        Assert.Equal(
            ["F: then branch (line 22) is unreachable: the condition on line 22 and the check of `Id` on line 9 leave no input for it. Remove it."],
            DeadOutcomeRule.Run([Compiler.Syntax.TrulicParser.Parse(DeadThenBehindARejectingCall)]).Findings
                .Select(f => f.Diagnostic.Message));

        var result = DeadOutcomeRemoval.Rewrite([DeadThenBehindARejectingCall], config: null).Single();

        Assert.Equal(0, result.Applied);
        Assert.Same(DeadThenBehindARejectingCall, result.Output);
    }

    [Fact]
    public void DeadElseWhoseConditionCanOverflow_IsLeftAsWritten()
    {
        // `n + 1 > n` holds wherever it returns, so the else is dead; at
        // Integer's maximum it throws, which the then side alone would not.
        var source = """
            module Test.Dead

            pure G(n: Integer): Integer
            {
              if (n + 1 > n) {
                return 1
              } else {
                return 2
              }

              verify "g" {
                (1) == 1
              }
            }
            """;
        Assert.Equal(
            ["G: else branch (line 7) is unreachable: the condition on line 5 leaves no input for it. Remove it."],
            DeadOutcomeRule.Run([Compiler.Syntax.TrulicParser.Parse(source)]).Findings.Select(f => f.Diagnostic.Message));

        var result = DeadOutcomeRemoval.Rewrite([source], config: null).Single();

        Assert.Equal(0, result.Applied);
        Assert.Same(source, result.Output);
    }

    [Fact]
    public void DeadArmWhoseGuardCallsARejectingFunction_IsLeftAsWritten()
    {
        // The guard is evaluated for every input, and rejects a negative one.
        var source = """
            module Test.Dead

            error E {
              Negative
            }

            pure Id(n: Integer): Integer
              rejects E
              check n >= 0 rejects E.Negative
            {
              return n

              verify "id" {
                (1) == 1
                (-1) rejects E.Negative
              }
            }

            pure Size(n: Integer): Integer
              rejects E
            {
              return match n {
                _ when Id(n) < 0 => 2
                _ => 1
              }

              verify "size" {
                (1) == 1
                (-1) rejects E.Negative
              }
            }
            """;
        Assert.Contains(
            DeadOutcomeRule.Run([Compiler.Syntax.TrulicParser.Parse(source)]).Findings,
            f => f.Diagnostic.Message.StartsWith("Size: ", System.StringComparison.Ordinal));

        var result = DeadOutcomeRemoval.Rewrite([source], config: null).Single();

        Assert.Equal(0, result.Applied);
        Assert.Same(source, result.Output);
    }

    [Theory]
    [InlineData("n < 0", true)]
    [InlineData("n >= 0 && !(n == 4) || n != -1", true)]
    [InlineData("Status.Draft == s", true)]
    [InlineData("n + 1 > n", false)]
    [InlineData("-n < 0", false)]
    [InlineData("n / 2 > 0", false)]
    [InlineData("Id(n) < 0", false)]
    [InlineData("xs.length > 0", false)]
    public void ACondition_CanBeDropped_OnlyWhenItCannotThrowOrReject(string condition, bool cannotFail)
    {
        var parsed = Compiler.Syntax.TrulicParser.Parse($$"""
            module Test.Dead

            pure F(n: Integer): Boolean
            {
              return {{condition}}
            }
            """);
        var hir = Compiler.Hir.HirBinder.Bind([parsed])[0];
        var body = hir.DeclarationsOf<Compiler.Hir.BoundFunctionDecl>().Single().Body!;
        var returned = Assert.IsType<Compiler.Hir.BoundReturn>(Assert.Single(body.Statements));

        Assert.Equal(cannotFail, DeadOutcomeRemoval.CannotFail(returned.Value));
    }

    private static Compiler.Config.TrulicProjectConfig Configured(Compiler.Config.ConfigSeverityOverride severity) =>
        Compiler.Config.TrulicProjectConfig.Empty with
        {
            Diagnostics = new System.Collections.Generic.Dictionary<string, Compiler.Config.ConfigSeverityOverride>
            {
                [Compiler.Diagnostics.DiagnosticCodes.UnreachableOutcome] = severity,
            },
        };

    [Theory]
    [InlineData(Compiler.Config.ConfigSeverityOverride.Warning)]
    [InlineData(Compiler.Config.ConfigSeverityOverride.Info)]
    [InlineData(Compiler.Config.ConfigSeverityOverride.None)]
    public void ADeadOutcomeTheProjectLowered_IsKept(Compiler.Config.ConfigSeverityOverride severity)
    {
        var source = DeadOutcomeRuleTests.DeadElseSource;

        var result = DeadOutcomeRemoval.Rewrite([source], Configured(severity)).Single();

        Assert.False(DeadOutcomeRemoval.Removes(Configured(severity)));
        Assert.Equal(0, result.Applied);
        Assert.Same(source, result.Output);
    }

    [Fact]
    public void ADeadOutcomeTheProjectKeepsAnError_IsRemoved()
    {
        var result = DeadOutcomeRemoval.Rewrite(
            [DeadOutcomeRuleTests.DeadElseSource], Configured(Compiler.Config.ConfigSeverityOverride.Error)).Single();

        Assert.True(DeadOutcomeRemoval.Removes(Configured(Compiler.Config.ConfigSeverityOverride.Error)));
        Assert.Equal(1, result.Applied);
        Assert.Equal(Formatted("""
            module Test.Dead

            pure Sign(n: Integer): Integer
            {
              if (n < 0) {
                return -1
              } else {
                return 1
              }

              verify "signs" {
                (-3) == -1
                (4) == 1
              }
            }
            """), Formatted(result.Output));
    }

    // DeadElseSource beside `Size`, whose match dispatches on comparisons
    // with no `_` arm: TRULIC2030, a warning.
    private static readonly string DeadElseAndAnOpenMatch = DeadOutcomeRuleTests.DeadElseSource + """


        pure Size(n: Integer): Integer
        {
          return match n {
            >= 10 => 2
            < 9 => 1
          }

          verify "sizes" {
            (12) == 2
            (3) == 1
          }
        }
        """;

    [Fact]
    public void GuardAdvicePromotedToErrorStillStopsRemoval()
    {
        const string source = """
            module Test.Guard
            error E { Bad }
            pure F(n: Integer): Integer rejects E
            {
              if (n == 2) { reject E.Bad }
              return n

              verify "f" { (1) == 1
                (2) rejects E.Bad }
            }
            """;
        var promoted = Compiler.Config.TrulicProjectConfig.Empty with
        {
            Diagnostics = new System.Collections.Generic.Dictionary<string, Compiler.Config.ConfigSeverityOverride>(
                System.StringComparer.OrdinalIgnoreCase)
            {
                ["trulic6001"] = Compiler.Config.ConfigSeverityOverride.Error,
            },
        };
        Assert.True(DeadOutcomeRemoval.KeepsAnalysis(source, source, [], config: null));
        Assert.False(DeadOutcomeRemoval.KeepsAnalysis(source, source, [], promoted));
    }

    [Fact]
    public void ASystemTheBuildRejectsForARaisedWarning_IsLeftAsWritten()
    {
        // Pass-8 N17: `compile` fails on a warning trulic.json raises to an
        // error, as on any error. The rewrite counted only what stops a run,
        // which no raised warning does, so it rewrote a system the build
        // rejects.
        var config = Configured(Compiler.Config.ConfigSeverityOverride.Error) with
        {
            Diagnostics = new System.Collections.Generic.Dictionary<string, Compiler.Config.ConfigSeverityOverride>
            {
                ["TRULIC3022"] = Compiler.Config.ConfigSeverityOverride.Error,
                ["TRULIC2030"] = Compiler.Config.ConfigSeverityOverride.Error,
            },
        };

        var result = DeadOutcomeRemoval.Rewrite([DeadElseAndAnOpenMatch], config).Single();

        Assert.Equal(0, result.Applied);
        Assert.Same(DeadElseAndAnOpenMatch, result.Output);
    }

    [Fact]
    public void ASystemWithAWarningTheProjectLeavesAWarning_IsRewritten()
    {
        // The twin: the warning at its default severity fails no build.
        var result = DeadOutcomeRemoval.Rewrite([DeadElseAndAnOpenMatch], config: null).Single();

        Assert.Equal(1, result.Applied);
    }

    [Fact]
    public void ASystemThatDoesNotAnalyze_IsLeftAsWritten()
    {
        // `Dup` is declared twice (TRULIC2003), once with a check and once
        // without. The rule answers F's dead then side from the first body;
        // the author may mean the second, under which `F(-1)` takes it. So a
        // system with an analysis error is not rewritten, as the editor only
        // asks a stage that analyzed.
        const string source = """
            module Test.Dup

            error E {
              Negative
            }

            pure Dup(n: Integer): Integer
              rejects E
              check n >= 0 rejects E.Negative
            {
              return n

              verify "a" {
                (1) == 1
                (-1) rejects E.Negative
              }
            }

            pure Dup(n: Integer): Integer
            {
              return n

              verify "b" {
                (1) == 1
              }
            }

            pure F(n: Integer): Integer
              rejects E
            {
              let y = Dup(n)
              if (n < 0) {
                return 0
              }
              return y

              verify "f" {
                (1) == 1
              }
            }
            """;
        var module = Compiler.Syntax.TrulicParser.Parse(source);
        var analysis = Compiler.Analysis.SemanticAnalyzer.Analyze([module]);
        Assert.Equal(
            ["TRULIC2003 19: Duplicate function declaration 'Dup'"],
            analysis.Diagnostics.Where(d => d.Severity == Compiler.Diagnostics.DiagnosticSeverity.Error)
                .Select(d => $"{d.Code} {d.Location.Line}: {d.Message}"));
        Assert.Equal(
            ["F: then branch (line 32) is unreachable: the condition on line 32 and the check of `Dup` on line 9 leave no input for it. Remove it."],
            DeadOutcomeRule.Run(analysis.Modules).Findings.Select(f => f.Diagnostic.Message));

        var result = DeadOutcomeRemoval.Rewrite([source], config: null).Single();

        Assert.Equal(0, result.Applied);
        Assert.Same(source, result.Output);
    }

    [Fact]
    public void NothingDead_LeavesTheSourceAsWritten()
    {
        var source = DeadOutcomeRuleTests.DeadElseSource.Replace("if (n >= 0)", "if (n > 0)", System.StringComparison.Ordinal);

        var result = DeadOutcomeRemoval.Rewrite([source], config: null).Single();

        Assert.Equal(0, result.Applied);
        Assert.Same(source, result.Output);
    }
}
