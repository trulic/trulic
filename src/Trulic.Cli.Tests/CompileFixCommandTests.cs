using System;
using System.IO;
using Trulic.Cli.Commands;
using Xunit;

namespace Trulic.Cli.Tests;

/// <summary>
/// Tests for <c>trulic compile fix</c> (#209, #217): <c>--check</c> reports
/// without writing and fails when a fix or the formatter would change a file,
/// the default rewrites in place and is idempotent, a parse error bails, and
/// a system with nothing to fix exits zero.
/// </summary>
[Collection("CliConsole")]
public sealed class CompileFixCommandTests : IDisposable
{
    private readonly string _dir;

    public CompileFixCommandTests()
    {
        _dir = Path.Combine(Path.GetTempPath(), "trulic-fix-" + Guid.NewGuid().ToString("N"));
        CliCommandHarness.MakeRoot(_dir);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_dir))
                Directory.Delete(_dir, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Best-effort cleanup.
        }
    }

    private string Write(string name, string content)
    {
        var path = Path.Combine(_dir, name);
        File.WriteAllText(path, content);
        return path;
    }

    private (int ExitCode, string Output) RunFix(params string[] args) =>
        CliCommandHarness.RunIn<CompileFixCommand>(_dir, "fix", args);

    private const string Guarded = """
        module M

        pure Add(a: MoneyValue, b: MoneyValue): MoneyValue
            rejects MoneyError
        {
            if (a.Currency != b.Currency) {
                reject MoneyError.CurrencyMismatch(a.Currency, b.Currency);
            }
            return a;
        }
        """;

    [Fact]
    public void Check_OnGuardedSource_ExitsOne_AndDoesNotWrite()
    {
        var path = Write("a.trulic", Guarded);
        var (exit, output) = RunFix("--check");

        Assert.Equal(1, exit);
        Assert.Contains("would fix", output);
        Assert.Equal(Guarded, File.ReadAllText(path)); // untouched
    }

    [Fact]
    public void Default_RewritesInPlace_AndIsIdempotent()
    {
        var path = Write("a.trulic", Guarded);
        var (exit, output) = RunFix();

        Assert.Equal(0, exit);
        Assert.Contains("fixed", output);
        var written = File.ReadAllText(path);
        Assert.Contains("check a.Currency == b.Currency rejects MoneyError.CurrencyMismatch(a.Currency, b.Currency)", written);
        Assert.DoesNotContain("if (", written);

        // Re-running finds nothing to fix and leaves the file byte-identical.
        var (exit2, _) = RunFix();
        Assert.Equal(0, exit2);
        Assert.Equal(written, File.ReadAllText(path));
    }

    [Fact]
    public void NoGuards_ExitsZero_AndDoesNotWrite()
    {
        const string clean = """
            module M

            pure Add(a: MoneyValue, b: MoneyValue): MoneyValue
                rejects MoneyError
                check a.Currency == b.Currency rejects MoneyError.CurrencyMismatch(a.Currency, b.Currency)
            {
                return a;
            }
            """;
        // Formatted first, so the formatter half has nothing to do either.
        var formatted = Trulic.Compiler.Formatting.Formatter.Format(
            clean, Trulic.Compiler.Formatting.FormattingOptions.Default).Output!;
        var path = Write("a.trulic", formatted);
        var (exit, output) = RunFix();

        Assert.Equal(0, exit);
        Assert.Equal("Nothing to fix across 1 file(s).\n", output);
        Assert.Equal(formatted, File.ReadAllText(path)); // untouched
    }

    [Fact]
    public void ParseError_ExitsOne_AndDoesNotWrite()
    {
        var path = Write("bad.trulic", "module M\ntrait {{{ broken");
        var (exit, _) = RunFix();

        Assert.Equal(1, exit);
        Assert.Equal("module M\ntrait {{{ broken", File.ReadAllText(path)); // untouched
    }

    [Fact]
    public void EmptyRoot_ExitsOne_WithTrulic4014()
    {
        var (exit, output) = RunFix();
        Assert.Equal(1, exit);
        Assert.Contains("ERR TRULIC4014", output, StringComparison.Ordinal);
        Assert.Contains("Error: no .trulic file under the root; not fixing.", output, StringComparison.Ordinal);
    }

    // The formatter half (#217): an unformatted but valid source, with extra
    // blank lines and tight braces.
    private const string Unformatted = "module M\n\n\n\ntrait A { X: Integer }\n";
    private const string Formatted = "module M\n\ntrait A {\n    X: Integer\n}\n";

    [Fact]
    public void Check_OnUnformattedSource_ExitsOne_AndDoesNotWrite()
    {
        var path = Write("a.trulic", Unformatted);
        var (exit, output) = RunFix("--check");

        Assert.Equal(1, exit);
        Assert.Equal(
            "  would fix a.trulic (formatting)\n1 of 1 file(s) would change. Run trulic compile fix.\n",
            output);
        Assert.Equal(Unformatted, File.ReadAllText(path)); // untouched
    }

    // A comment between a check's condition and `rejects` has no place in
    // the printed form, so the formatter refuses the file.
    private const string FormatterMustSkip = """
        module M

        type Age: Integer
          check value >= 0 /* nonneg */ rejects E.Bad

        error E {
          Bad
        }
        """;

    [Fact]
    public void Default_OnAFileTheFormatterMustSkip_SaysItSkipped_NotNothingToFix()
    {
        var path = Write("a.trulic", FormatterMustSkip);
        var (exit, output) = RunFix();

        Assert.Equal(0, exit);
        Assert.Equal(
            "  skipped a.trulic (formatting would drop a comment)\n"
            + "Fixed 0 of 1 file(s); 1 skipped: move the comment the formatter would drop, then run trulic compile fix again.\n",
            output);
        Assert.Equal(FormatterMustSkip, File.ReadAllText(path)); // untouched
    }

    [Fact]
    public void Check_OnAFileTheFormatterMustSkip_ExitsOne_AndDoesNotWrite()
    {
        var path = Write("a.trulic", FormatterMustSkip);
        var (exit, output) = RunFix("--check");

        Assert.Equal(1, exit);
        Assert.Equal(
            "  skipped a.trulic (formatting would drop a comment)\n"
            + "1 of 1 file(s) skipped: move the comment the formatter would drop, then run trulic compile fix.\n",
            output);
        Assert.Equal(FormatterMustSkip, File.ReadAllText(path)); // untouched
    }

    // #744: a comment after a `never` claim stays on its line, so the file
    // is formatted rather than skipped.
    private const string NeverWithComment = """
        module M

        union Status {
            Draft
            Shipped

            transitions {
                Ship: Draft => Shipped
                never Shipped => Draft because "audit"  // after the claim
            }
        }

        """;

    [Fact]
    public void Check_OnANeverClaimWithATrailingComment_ExitsZero()
    {
        Write("a.trulic", NeverWithComment);
        var (exit, output) = RunFix("--check");

        Assert.Equal(0, exit);
        Assert.Equal("Nothing to fix across 1 file(s).\n", output);
    }

    [Fact]
    public void Check_OnFormattedSource_ExitsZero()
    {
        Write("a.trulic", Formatted);
        var (exit, output) = RunFix("--check");

        Assert.Equal(0, exit);
        Assert.Equal("Nothing to fix across 1 file(s).\n", output);
    }

    [Fact]
    public void Default_Formats_InPlace_AndIsIdempotent()
    {
        var path = Write("a.trulic", Unformatted);
        var (exit, output) = RunFix();

        Assert.Equal(0, exit);
        Assert.Equal("  fixed a.trulic (formatting)\nFixed 1 of 1 file(s).\n", output);
        Assert.Equal(Formatted, File.ReadAllText(path));

        var (exit2, _) = RunFix();
        Assert.Equal(0, exit2);
        Assert.Equal(Formatted, File.ReadAllText(path));
    }

    [Fact]
    public void InvalidConfig_ExitsOne_AndDoesNotWrite()
    {
        var path = Write("a.trulic", Unformatted);
        Write("trulic.json", "{ \"formatting\": { \"indentStyle\": \"Spaces3\" } }");
        var (exit, output) = RunFix();

        Assert.Equal(1, exit);
        Assert.Contains("indentStyle", output, StringComparison.Ordinal);
        Assert.Contains("Error: invalid trulic.json; not fixing.", output, StringComparison.Ordinal);
        Assert.Equal(Unformatted, File.ReadAllText(path)); // untouched
    }

    // ADR-0014: `compile fix` strips a removed `namespace` clause, which is
    // otherwise a fatal parse error the parse-dependent rewriters can't touch.

    [Fact]
    public void StripsRemovedNamespaceClause_InPlace()
    {
        var path = Write("m.trulic", "module M\nnamespace Acme.Billing\n\nshape S {\n  Id: String\n}\n");
        var (exit, output) = RunFix();

        Assert.Equal(0, exit);
        Assert.Contains("fixed", output);
        var result = File.ReadAllText(path);
        Assert.DoesNotContain("namespace Acme.Billing", result);
        Assert.Contains("module M", result);
        Assert.Contains("shape S", result);
    }

    [Fact]
    public void StripsNamespaceClause_Check_ExitsOne_AndDoesNotWrite()
    {
        var original = "module M\nnamespace Acme\n\nshape S {\n  Id: String\n}\n";
        var path = Write("m.trulic", original);
        var (exit, output) = RunFix("--check");

        Assert.Equal(1, exit);
        Assert.Contains("would fix", output);
        Assert.Equal(original, File.ReadAllText(path)); // untouched
    }

    [Fact]
    public void StripsNamespaceClause_ThenAppliesIfRejectRewrite()
    {
        // Both fixes apply in one pass: the clause is removed and the guard
        // below it becomes a precondition check.
        var path = Write("m.trulic", """
            module M
            namespace Acme

            pure Add(a: MoneyValue, b: MoneyValue): MoneyValue
                rejects MoneyError
            {
                if (a.Currency != b.Currency) {
                    reject MoneyError.CurrencyMismatch(a.Currency, b.Currency);
                }
                return a;
            }
            """);
        var (exit, _) = RunFix();

        Assert.Equal(0, exit);
        var result = File.ReadAllText(path);
        Assert.DoesNotContain("namespace Acme", result);
        Assert.Contains("check", result);
    }

    // #542: the strip loop re-parses and deletes the flagged clause line each
    // pass. If `RemoveLine` cannot modify the source — an out-of-bounds line
    // number or a line-ending the textual split does not recognize — it returns
    // the input unchanged, and the loop must stop instead of spinning to its
    // 64-iteration cap doing no useful work.

    [Fact]
    public void StripNamespaceClauses_OnRemovableClause_RemovesLineAndCountsOnce()
    {
        var (output, applied) = CompileFixCommand.StripNamespaceClauses(
            "module M\nnamespace Acme.Billing\n\nshape S {\n  Id: String\n}\n");

        Assert.Equal(1, applied);
        Assert.DoesNotContain("namespace Acme.Billing", output);
        Assert.Contains("module M", output);
        Assert.Contains("shape S", output);
    }

    [Fact]
    public void StripNamespaceClauses_MisplacedAndDuplicate_RemovesAll()
    {
        // The parser flags the removed clause wherever it sits (#400), so the
        // strip loop also removes clauses that drifted below declarations and
        // duplicated clauses — one line per pass.
        var (output, applied) = CompileFixCommand.StripNamespaceClauses(
            "module M\nnamespace Acme.Billing\n\nshape S {\n  Id: String\n}\n\nnamespace Acme.Sales\n");

        Assert.Equal(2, applied);
        Assert.DoesNotContain("namespace", output);
        Assert.Contains("module M", output);
        Assert.Contains("shape S", output);
    }

    [Fact]
    public void StripNamespaceClauses_ClauseSharingLineWithDeclaration_PreservesDeclaration()
    {
        // The strip removes exactly the clause's span, never the whole line: a
        // declaration sharing the clause's line must survive (data-loss guard).
        var (output, applied) = CompileFixCommand.StripNamespaceClauses(
            "module M\nnamespace Acme shape S { Sku: String }\n");

        Assert.Equal(1, applied);
        Assert.Equal("module M\nshape S { Sku: String }\n", output);
        var (module, diagnostics) = Trulic.Compiler.Syntax.TrulicParser.TryParse(output);
        Assert.NotNull(module);
        Assert.Empty(diagnostics);
    }

    [Fact]
    public void StripNamespaceClauses_DocCommentedClause_StripsClauseAndKeepsDocComment()
    {
        // A doc comment in front of the clause must not defeat the fix; the
        // clause line goes, the comment line stays (it re-attaches to the next
        // declaration), and the result parses clean.
        var (output, applied) = CompileFixCommand.StripNamespaceClauses(
            "module M\n\n/// order doc\nnamespace Acme.Billing\n\nshape S {\n  Sku: String\n}\n");

        Assert.Equal(1, applied);
        Assert.DoesNotContain("namespace", output);
        Assert.Contains("/// order doc", output);
        Assert.Contains("shape S", output);
        var (module, diagnostics) = Trulic.Compiler.Syntax.TrulicParser.TryParse(output);
        Assert.NotNull(module);
        Assert.Empty(diagnostics);
    }

    [Fact]
    public void StripNamespaceClauses_WhenLineUnremovable_BreaksInsteadOfSpinning()
    {
        // A `\r`-only source: the lexer counts a bare CR as a line break, so the
        // clause is flagged on line 2, but `RemoveLine` splits on `\n` and sees a
        // single line — line 2 is out of bounds, so removal is a no-op. Before the
        // fix the loop re-parsed this unchanged source until the 64-cap; now it
        // stops immediately, applying nothing and returning the source verbatim.
        const string source = "module M\rnamespace Acme\r\rshape S {\r  Id: String\r}\r";

        var (output, applied) = CompileFixCommand.StripNamespaceClauses(source);

        Assert.Equal(0, applied);
        Assert.Equal(source, output); // returned verbatim — no spinning, no partial edit
    }

    [Fact]
    public void RemoveLine_OutOfBoundsLine_ReturnsSourceUnchanged()
    {
        const string source = "a\nb\nc";
        Assert.Equal(source, CompileFixCommand.RemoveLine(source, 0));
        Assert.Equal(source, CompileFixCommand.RemoveLine(source, 99));
    }

    // -------------------------------------------------------------------------
    // The one foreign-spelling rename (#1246, ADR-0038): `DateTime` was a
    // Trulic name and `LocalDateTime` means what it meant. The width
    // spellings get no fix, because the bound is the author's to state.
    // -------------------------------------------------------------------------

    private const string Zoneless = """
        module M

        shape Booking {
          Local: DateTime
          Days: List<DateTime>
        }

        pure Start(): DateTime {
          return DateTime("2026-01-01T09:30");
        }
        """;

    [Fact]
    public void Fix_RenamesDateTime_InTypePositionsAndAtTheLiteralHead()
    {
        var path = Write("a.trulic", Zoneless);
        var (exit, output) = RunFix();

        Assert.Equal(0, exit);
        Assert.Contains("fixed", output);
        var written = File.ReadAllText(path);
        Assert.Contains("Local: LocalDateTime", written, StringComparison.Ordinal);
        Assert.Contains("Days: List<LocalDateTime>", written, StringComparison.Ordinal);
        Assert.Contains("pure Start(): LocalDateTime", written, StringComparison.Ordinal);
        Assert.Contains("return LocalDateTime(\"2026-01-01T09:30\");", written, StringComparison.Ordinal);

        var (again, _) = RunFix("--check");
        Assert.Equal(0, again);
    }

    [Fact]
    public void Fix_LeavesTheWidthSpellingsForTheAuthor()
    {
        const string source = """
            module M

            pure Count(n: Int32): Integer {
              return 1;
            }
            """;
        var path = Write("a.trulic", source);
        var (exit, _) = RunFix();

        Assert.Equal(0, exit);
        Assert.Contains("n: Int32", File.ReadAllText(path), StringComparison.Ordinal);
    }

    [Fact]
    public void Fix_DeclinesTheRename_WhenTheSystemDeclaresTheName()
    {
        Write("a.trulic", """
            module A

            shape DateTime {
              Ticks: Integer
            }
            """);
        var path = Write("b.trulic", """
            module B

            import A

            pure Read(d: DateTime): Integer {
              return d.Ticks;
            }
            """);
        RunFix();

        Assert.Contains("d: DateTime", File.ReadAllText(path), StringComparison.Ordinal);
    }

    // A name the system owns is not the built-in's old spelling: the rename
    // edits only the type references and literal heads analysis reports as
    // TRULIC2159, and declines where a declaration owns the name. Each source
    // below compiles as written, and the fix leaves it alone. A binding owns
    // no PascalCase spelling any more (#1241, D16); see ValuesSpelledDateTime.

    public static TheoryData<string, string> OwnedSpellings() => new()
    {
        {
            "a union variant, bare and qualified",
            """
            module M

            union ColumnType {
              Text
              DateTime
              Number
            }

            pure Kind(c: ColumnType): String
              verify "names" { (ColumnType.DateTime) == "dt" }
              verify "others" { (ColumnType.Text) == "other" }
            {
              return match c {
                DateTime => "dt"
                _ => "other"
              };
            }
            """
        },
        {
            "an enum member",
            """
            module M

            enum Precision {
              Date
              DateTime
            }

            pure Name(p: Precision): String
              verify "names" { (Precision.DateTime) == "dt" }
              verify "others" { (Precision.Date) == "d" }
            {
              return match p {
                DateTime => "dt"
                Date => "d"
              };
            }
            """
        },
    };

    [Theory]
    [MemberData(nameof(OwnedSpellings))]
    public void Fix_LeavesADateTimeTheSystemOwns(string owner, string source)
    {
        var path = Write("a.trulic", source);
        var (exit, _) = RunFix();

        Assert.Equal(0, exit);
        var written = File.ReadAllText(path);
        Assert.True(!written.Contains("LocalDateTime", StringComparison.Ordinal),
            $"{owner}: the fix renamed a name the system owns:\n{written}");
        Assert.Equal(Occurrences(source, "DateTime"), Occurrences(written, "DateTime"));
    }

    /// <summary>A binding that shares the old spelling does not stop the type
    /// references beside it, which still name the built-in.</summary>
    // A value name starts lowercase (#1241, D16, TRULIC2165), and the fix
    // renames a PascalCase one and every read of it to its value spelling.
    // A binding spelled `DateTime` is a value like any other: it becomes
    // `dateTime`, never `LocalDateTime`.

    public static TheoryData<string, string> ValuesSpelledDateTime() => new()
    {
        {
            "a parameter",
            """
            module M

            pure Echo(DateTime: String): String
              verify "echo" { ("x") == "x" }
            {
              return DateTime;
            }
            """
        },
        {
            "a lambda parameter",
            """
            module M

            pure Echo(xs: List<String>): List<String>
              verify "echo" { (["x"]) == ["x"] }
            {
              return xs.map(DateTime => DateTime);
            }
            """
        },
    };

    [Theory]
    [MemberData(nameof(ValuesSpelledDateTime))]
    public void Fix_GivesAValueSpelledDateTime_ItsValueSpelling(string owner, string source)
    {
        var path = Write("a.trulic", source);
        var (exit, _) = RunFix();

        Assert.Equal(0, exit);
        var written = File.ReadAllText(path);
        Assert.True(!written.Contains("LocalDateTime", StringComparison.Ordinal),
            $"{owner}: the fix took a value for the built-in's old spelling:\n{written}");
        Assert.Equal(0, Occurrences(written, "DateTime"));
        Assert.Equal(Occurrences(source, "DateTime"), Occurrences(written, "dateTime"));
        var (again, _) = RunFix("--check");
        Assert.Equal(0, again);
    }

    [Fact]
    public void Fix_RenamesAPascalCaseValueName_AndEveryReadOfIt()
    {
        var path = Write("a.trulic", """
            module M

            union Status {
              Draft
              Ready(N: Integer)
            }

            pure Make(Status: Status, Count: Integer): Status
              verify "ready" { (Status.Draft, 2) == Status.Ready(2) }
            {
              return match Status {
                Draft => Status.Ready(Count)
                _ => Status
              };
            }
            """);

        var (check, checkOutput) = RunFix("--check");
        Assert.Equal(1, check);
        Assert.Contains("would fix", checkOutput, StringComparison.Ordinal);

        var (exit, output) = RunFix();
        Assert.Equal(0, exit);
        Assert.Contains("fixed", output, StringComparison.Ordinal);
        var written = File.ReadAllText(path);
        Assert.Contains("pure Make(status: Status, count: Integer): Status", written, StringComparison.Ordinal);
        // The type and its cases keep their spelling; the fix also formats.
        Assert.Contains("(Status.Draft, 2) == Status.Ready(2)", written, StringComparison.Ordinal);
        Assert.Contains("return match status {", written, StringComparison.Ordinal);
        Assert.Contains("Draft => Status.Ready(count)", written, StringComparison.Ordinal);
        Assert.Contains("_ => status", written, StringComparison.Ordinal);

        var (again, _) = RunFix("--check");
        Assert.Equal(0, again);
    }

    /// <summary>The error path: a rename that would capture a name already in
    /// the declaration is declined, so the source keeps its spelling and the
    /// author keeps the diagnostic.</summary>
    [Fact]
    public void Fix_DeclinesAValueNameRename_ThatWouldCaptureAName()
    {
        const string source = """
            module M

            pure Add(Amount: Integer, amount: Integer): Integer {
              return Amount + amount;
            }
            """;
        var path = Write("a.trulic", source);
        RunFix();

        var written = File.ReadAllText(path);
        Assert.Contains("pure Add(Amount: Integer, amount: Integer)", written, StringComparison.Ordinal);
        Assert.Contains("return Amount + amount;", written, StringComparison.Ordinal);
    }

    /// <summary>A union's own transitions block (#744) declares value names
    /// too: the rename reaches its parameter and every read of it in the
    /// block.</summary>
    [Fact]
    public void Fix_RenamesAUnionTransitionsParameter_AndItsReads()
    {
        var path = Write("a.trulic", """
            module M

            error DoorError {
              Weak
            }

            union Door {
              Open
              Shut

              transitions {
                Close(Force: Integer): Open => Shut
                  check Force > 0 rejects DoorError.Weak
              }
            }
            """);
        var (exit, _) = RunFix();

        Assert.Equal(0, exit);
        var written = File.ReadAllText(path);
        Assert.Contains("Close(force: Integer): Open => Shut", written, StringComparison.Ordinal);
        Assert.Contains("check force > 0 rejects DoorError.Weak", written, StringComparison.Ordinal);
        var (again, _) = RunFix("--check");
        Assert.Equal(0, again);
    }

    /// <summary>A claim about a transition binds a value name (#744's
    /// claims, merged into D16): the fix renames the binding and its reads in
    /// the <c>where</c> clause and the rows. (A binding spelled like a
    /// parameter of the block once lowercased is declined, as every rename
    /// that could capture a value name of its declaration is.)</summary>
    [Fact]
    public void Fix_RenamesATransitionClaimsBinding_AndItsReads()
    {
        var path = Write("a.trulic", """
            module M

            union Job {
              Candidate
              Failed

              transitions {
                Fail(n: Integer): Candidate => Failed

                verify "fails" forall (state, Tries: Integer) where Tries > 0 {
                  Fail(state, Tries) == Failed
                }
              }
            }
            """);
        var (exit, _) = RunFix();

        Assert.Equal(0, exit);
        var written = File.ReadAllText(path);
        Assert.Contains("forall (state, tries: Integer) where tries > 0 {", written, StringComparison.Ordinal);
        Assert.Contains("Fail(state, tries) == Failed", written, StringComparison.Ordinal);
        var (again, _) = RunFix("--check");
        Assert.Equal(0, again);
    }

    /// <summary>A clauses-only transition of a shape's block over a union
    /// that declares its own graph (#744's decorated unions): its parameter
    /// and the reads in its clauses are renamed, once, though the clauses
    /// are copied into the union's transition.</summary>
    [Fact]
    public void Fix_RenamesADecoratingTransitionParameter_AndItsReads()
    {
        var path = Write("a.trulic", """
            module M

            error OrderError {
              WrongAmount
            }

            union OrderStatus {
              Draft
              Paid

              transitions {
                Pay: Draft => Paid
              }
            }

            shape Order {
              Status: OrderStatus
              Total: Integer
              PaidAmount: Integer

              transitions on Status {
                Pay(Amount: Integer)
                  check Amount == Total rejects OrderError.WrongAmount
                  with { PaidAmount: Amount }
              }
            }
            """);
        var (exit, _) = RunFix();

        Assert.Equal(0, exit);
        var written = File.ReadAllText(path);
        Assert.Contains("Pay(amount: Integer)", written, StringComparison.Ordinal);
        Assert.Contains("check amount == Total rejects OrderError.WrongAmount", written, StringComparison.Ordinal);
        Assert.Contains("with { PaidAmount: amount }", written, StringComparison.Ordinal);
        var (again, _) = RunFix("--check");
        Assert.Equal(0, again);
    }

    /// <summary>The error path of two names with one value spelling (#1241,
    /// review S2): <c>ID</c> and <c>Id</c> both suggest <c>id</c>, so the
    /// first takes it and the second keeps its spelling and its diagnostic,
    /// rather than both landing on one name.</summary>
    [Fact]
    public void Fix_GivesAValueSpelling_ToOnlyOneOfTwoNamesThatShareIt()
    {
        var path = Write("a.trulic", """
            module M

            pure Add(ID: Integer, Id: Integer): Integer {
              return ID + Id;
            }
            """);
        RunFix();

        var written = File.ReadAllText(path);
        Assert.Contains("pure Add(id: Integer, Id: Integer)", written, StringComparison.Ordinal);
        Assert.Contains("return id + Id;", written, StringComparison.Ordinal);
    }

    [Fact]
    public void Fix_RenamesTheTypeReferences_BesideABindingOfTheSameName()
    {
        var path = Write("a.trulic", """
            module M

            pure Echo(DateTime: String, at: DateTime): String
              verify "echo" { ("x", DateTime("2026-01-01T09:30")) == "x" }
            {
              return DateTime;
            }
            """);
        var (exit, _) = RunFix();

        Assert.Equal(0, exit);
        var written = File.ReadAllText(path);
        Assert.Contains("Echo(dateTime: String, at: LocalDateTime)", written, StringComparison.Ordinal);
        Assert.Contains("(\"x\", LocalDateTime(\"2026-01-01T09:30\"))", written, StringComparison.Ordinal);
        Assert.Contains("return dateTime;", written, StringComparison.Ordinal);
    }

    /// <summary>A member's old spelling and a value written as a call are
    /// rewritten to the value spelling (#1249), across files, and the system
    /// then builds with nothing left to fix.</summary>
    [Fact]
    public void Fix_RewritesAMembersOldSpelling_AndAValueWrittenAsACall()
    {
        var path = Write("a.trulic", """
            module M

            pure Sizes(names: List<String>): Integer
              verify "sizes" { (["ab", "c"]) == 4 }
            {
              return names.length() + names.reverse.head().Value.length;
            }
            """);
        var (check, checkOutput) = RunFix("--check");
        Assert.Equal(1, check);
        Assert.Contains("would fix", checkOutput, StringComparison.Ordinal);

        var (exit, _) = RunFix();

        Assert.Equal(0, exit);
        var written = File.ReadAllText(path);
        Assert.Contains("return names.Length + names.Reverse.Head.Value.Length;", written, StringComparison.Ordinal);
        Assert.Equal(0, RunFix("--check").ExitCode);
    }

    private static int Occurrences(string text, string word) =>
        System.Text.RegularExpressions.Regex.Count(text, $@"(?<![\w]){word}(?!\w)");
}
