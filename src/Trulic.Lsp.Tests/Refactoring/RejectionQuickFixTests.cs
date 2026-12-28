using OmniSharp.Extensions.LanguageServer.Protocol.Models;
using Trulic.Lsp.Handlers;
using CompilerSeverity = Trulic.Compiler.Diagnostics.DiagnosticSeverity;
using LspDiagnostic = OmniSharp.Extensions.LanguageServer.Protocol.Models.Diagnostic;

namespace Trulic.Lsp.Tests.Refactoring;

public class RejectionQuickFixTests
{
    private const string Uri = "file:///temporal-fix.trulic";

    [Theory]
    [InlineData("day.plus(CalendarDuration.Days(1))", "NoSuchDayInMonth")]
    [InlineData("day.plus(span)", "CalendarShiftFault.NoSuchDayInMonth")]
    [InlineData("shifted", "NoSuchDayInMonth")]
    public void ImpossibleRejectionArm_OffersVersionedRemoval(string subject, string pattern)
    {
        var source = $$"""
            module Test.Temporal
            pure NextDay(day: Date): Date
            {
              let span = CalendarDuration.Days(1)
              let shifted = day.plus(span)
              return match {{subject}} { {{pattern}} => day, value => value }

              verify "crosses a month end" { (Date("2024-01-31")) == Date("2024-02-01") }
            }
            """;
        var current = new TrulicWorkspace();
        current.OpenDocument(Uri, source, version: 7);
        var finding = Assert.Single(current.GetDiagnostics(Uri), d => d.Code == DiagnosticCodes.UnknownVariantPattern);
        Assert.Equal(CompilerSeverity.Error, finding.Severity);
        Assert.Equal(6, finding.Location.Line);
        Assert.Equal("This arm cannot match 'NoSuchDayInMonth'. `CalendarDuration.Days` rules out 'CalendarShiftFault' at this call.", finding.Message);
        var statement = source.Split('\n')[5];
        Assert.Equal(statement.IndexOf(pattern, StringComparison.Ordinal) + 1, finding.Location.Column);

        var changed = ApplyFix(current, source, [finding]);
        Assert.Equal(source.Replace(pattern + " => day,", "", StringComparison.Ordinal), changed);
        current.OpenDocument(Uri, changed, version: 8);
        Assert.DoesNotContain(current.GetDiagnostics(Uri), diagnostic => diagnostic.Severity == CompilerSeverity.Error);
    }

    [Fact]
    public async Task TwoRequestsOnOneVersion_ShareTheVersionsTree()
    {
        var source = """
            module Test.Temporal
            pure NextDay(day: Date): Date
            {
              return match day.plus(CalendarDuration.Days(1)) { NoSuchDayInMonth => day, value => value }

              verify "crosses a month end" { (Date("2024-01-31")) == Date("2024-02-01") }
            }
            """;
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument(Uri, source, version: 7);
        var published = DiagnosticsPublisher.ConvertDiagnostics(
            [.. workspace.GetDiagnostics(Uri).Where(d => d.Code == DiagnosticCodes.UnknownVariantPattern)]);
        var request = new CodeActionParams
        {
            TextDocument = new TextDocumentIdentifier { Uri = OmniSharp.Extensions.LanguageServer.Protocol.DocumentUri.From(Uri) },
            Range = Assert.Single(published).Range,
            Context = new CodeActionContext { Diagnostics = new Container<LspDiagnostic>(published) },
        };
        var handler = new TrulicCodeActionHandler(workspace);
        Assert.True(workspace.HasSyntaxTree(Uri));
        var tree = workspace.GetSyntaxTree(Uri);

        var first = await handler.Handle(request, CancellationToken.None);
        Assert.Same(tree, workspace.GetSyntaxTree(Uri));
        var second = await handler.Handle(request, CancellationToken.None);

        Assert.Same(tree, workspace.GetSyntaxTree(Uri));
        Assert.Contains(first!, action => action.CodeAction?.Kind == CodeActionKind.QuickFix);
        Assert.Equal(first!.Count(), second!.Count());
    }

    public static IEnumerable<object[]> ClauseEdits()
    {
        (string Clause, string Replacement)[] layouts =
        [
            ("Fault", "rejects Fault.Live"),
            ("Fault.Dead | Fault.Live", "rejects Fault.Live"),
            ("Fault.Dead | /* invalid input */ Fault.Live", "rejects /* invalid input */ Fault.Live"),
            ("Fault.Dead | // invalid input\n    Fault.Live", "// invalid input\n    rejects Fault.Live"),
        ];
        foreach (var (clause, replacement) in layouts)
            foreach (var newline in new[] { "\n", "\r\n" })
                yield return [clause, replacement, newline];
    }

    [Theory]
    [MemberData(nameof(ClauseEdits))]
    public void DeadContractMembers_KeepOnlyLiveKinds(string clause, string replacement, string newline)
    {
        var source = $$"""
            module Test.Temporal
            error Fault { Dead, Live }
            pure Check(n: Integer): Integer
              rejects {{clause}}
              check n != 0 rejects Fault.Live
            {
              return n

              verify "value or rejection" {
                (1) == 1
                (0) rejects Fault.Live
              }
            }
            """.ReplaceLineEndings(newline);
        var current = new TrulicWorkspace();
        current.OpenDocument(Uri, source, version: 7);
        var finding = Assert.Single(current.GetDiagnostics(Uri), d => d.Code == "TRULIC3003");
        Assert.Equal(CompilerSeverity.Error, finding.Severity);
        var changed = ApplyFix(current, source, [finding]);
        var oldClause = $"\n  rejects {clause}\n".ReplaceLineEndings(newline);
        var newClause = $"\n  {replacement}\n".ReplaceLineEndings(newline);
        Assert.Equal(source.Replace(oldClause, newClause, StringComparison.Ordinal), changed);
        current.OpenDocument(Uri, changed, version: 8);
        Assert.DoesNotContain(current.GetDiagnostics(Uri), diagnostic => diagnostic.Severity == CompilerSeverity.Error);
    }

    [Fact]
    public void FixedZone_RemovesTheWholeRejectsClauseOnce()
    {
        const string source = """
            module Test.Temporal
            pure Convert(local: LocalDateTime): Instant
              rejects DaylightSavingFault
            {
              return local.at(Zone.Utc)

              verify "a unique instant" {
                (LocalDateTime("2026-03-29T02:30:00")) == Instant("2026-03-29T02:30:00Z")
              }
            }
            """;
        var current = new TrulicWorkspace();
        current.OpenDocument(Uri, source, version: 7);
        var dead = current.GetDiagnostics(Uri).ToList();
        Assert.Equal(2, dead.Count);
        Assert.All(dead, diagnostic =>
        {
            Assert.Equal(DiagnosticCodes.DeadContractMember, diagnostic.Code);
            Assert.Equal(CompilerSeverity.Error, diagnostic.Severity);
        });
        var changed = ApplyFix(current, source, dead);
        Assert.Equal(source.Replace("rejects DaylightSavingFault", "", StringComparison.Ordinal), changed);
        current.OpenDocument(Uri, changed, version: 8);
        Assert.Empty(current.GetDiagnostics(Uri));
    }

    [Fact]
    public void InlineClause_PreservesACommentTheFormatterCanKeep()
    {
        const string source = """
            module Test.Temporal

            error Fault { Dead, Live }

            pure Check(n: Integer): Integer rejects Fault.Dead | // live kind
              Fault.Live check n != 0 rejects Fault.Live
            {
              return n

              verify "value or rejection" {
                (1) == 1
                (0) rejects Fault.Live
              }
            }
            """;
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument(Uri, source, version: 7);
        var findings = workspace.GetDiagnostics(Uri);
        Assert.Single(findings, finding => finding.Code == DiagnosticCodes.DeadContractMember);
        var changed = ApplyFix(workspace, source, findings);
        var formatted = Trulic.Compiler.Formatting.Formatter.Format(changed);
        Assert.Empty(formatted.Diagnostics);
        Assert.NotNull(formatted.Output);
        Assert.Contains("// live kind", formatted.Output, StringComparison.Ordinal);
        workspace.OpenDocument(Uri, formatted.Output, version: 8);
        Assert.Empty(workspace.GetDiagnostics(Uri));
    }

    [Fact]
    public void NextLineComma_RemovesTheArmAndPreservesTheFollowingComment()
    {
        const string source = """
            module Test.Temporal
            private pure NextDay(day: Date): Date {
              return match day.plus(CalendarDuration.Days(1)) {
                NoSuchDayInMonth => day
                // The successful shift
                ,value => value
              }
            }
            """;
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument(Uri, source, version: 7);
        var finding = Assert.Single(workspace.GetDiagnostics(Uri), d => d.Code == DiagnosticCodes.UnknownVariantPattern);
        var changed = ApplyFix(workspace, source, [finding]);
        Assert.Equal(source.Replace("NoSuchDayInMonth => day", "", StringComparison.Ordinal)
            .Replace(",value", "value", StringComparison.Ordinal), changed);
        workspace.OpenDocument(Uri, changed, version: 8);
        Assert.Empty(workspace.GetDiagnostics(Uri));
    }

    [Theory]
    [InlineData("NoSuchDayInMonth", DiagnosticCodes.UnknownVariantPattern)]
    [InlineData("Missing.Daylight.CalendarShiftFault.NoSuchDayInMonth", DiagnosticCodes.TypeNotInferred)]
    public void MatchWithoutASafeRemoval_OffersNoAction(string pattern, string code)
    {
        var source = $$"""
            module Test.Temporal
            private pure NextDay(day: Date): Date {
              return match day.plus(CalendarDuration.Days(1)) { {{pattern}} => day }
            }
            """;
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument(Uri, source, version: 7);
        var findings = workspace.GetDiagnostics(Uri);
        Assert.Single(findings, d => d.Code == code);
        Assert.Empty(Actions(workspace, findings));
    }

    [Fact]
    public void RejectionsFromACheckPayload_KeepTheirChannelAndOweRows()
    {
        const string source = """
            module Test.Temporal
            error Fault { Bad(When: Instant) }
            pure Convert(local: LocalDateTime, zone: Zone, allow: Boolean): Boolean
              rejects Fault | DaylightSavingFault
              check allow rejects Fault.Bad(local.at(zone))
            {
              return allow

              verify "allow" {
                (LocalDateTime("2026-03-29T02:30:00"), Zone.Utc, true) == true
                (LocalDateTime("2026-03-29T02:30:00"), Zone.Utc, false) rejects Fault.Bad(Instant("2026-03-29T02:30:00Z"))
              }
            }
            """;
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument(Uri, source, version: 7);
        var findings = workspace.GetDiagnostics(Uri);
        Assert.Equal(new[]
        {
            "Rejection 'DaylightSavingFault.AmbiguousByDaylightSaving' is used in function 'Convert' but has no verification",
            "Rejection 'DaylightSavingFault.SkippedByDaylightSaving' is used in function 'Convert' but has no verification",
        }, findings.Where(finding => finding.Code == DiagnosticCodes.MissingRejectionVerification)
            .Select(finding => finding.Message).Order(StringComparer.Ordinal));
        Assert.DoesNotContain(findings, finding => finding.Code == DiagnosticCodes.DeadContractMember);
        Assert.Equal(
            [
                "Add verify row `(local: ___, zone: ___, allow: ___) rejects DaylightSavingFault.AmbiguousByDaylightSaving` to Convert, then state its inputs",
                "Add verify row `(local: ___, zone: ___, allow: ___) rejects DaylightSavingFault.SkippedByDaylightSaving` to Convert, then state its inputs",
            ],
            Actions(workspace, findings).Select(action => action.CodeAction!.Title).Order(StringComparer.Ordinal));
    }

    [Fact]
    public void CheckPredicateWithARejectingCall_OffersNoChannelRemoval()
    {
        const string source = """
            module Test.Temporal
            error Fault { Invalid }
            private pure Inspect(day: Date, span: CalendarDuration, limit: Date): Date
              rejects Fault | CalendarShiftFault
              check day.plus(span) <= limit rejects Fault.Invalid
            { return day }
            """;
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument(Uri, source, version: 7);
        var findings = workspace.GetDiagnostics(Uri);
        Assert.Single(findings, finding => finding.Code == DiagnosticCodes.DeadContractMember);
        Assert.Empty(Actions(workspace, findings));
    }

    private static string ApplyFix(TrulicWorkspace workspace, string source, IReadOnlyList<Trulic.Compiler.Diagnostics.Diagnostic> findings)
    {
        var action = Assert.Single(Actions(workspace, findings)).CodeAction!;
        Assert.Equal(CodeActionKind.QuickFix, action.Kind);
        var document = Assert.Single(action.Edit!.DocumentChanges!).TextDocumentEdit!;
        Assert.Equal(7, document.TextDocument.Version);
        var lines = source.Split('\n');
        int Offset(Position position) => lines.Take(position.Line).Sum(line => line.Length + 1) + position.Character;
        foreach (var edit in document.Edits.OrderByDescending(edit => Offset(edit.Range.Start)))
            source = source[..Offset(edit.Range.Start)] + edit.NewText + source[Offset(edit.Range.End)..];
        return source;
    }

    private static IEnumerable<CommandOrCodeAction> Actions(TrulicWorkspace workspace,
        IReadOnlyList<Trulic.Compiler.Diagnostics.Diagnostic> findings) =>
        new TrulicCodeActionHandler(workspace).FixActions(Uri,
            new Container<LspDiagnostic>(DiagnosticsPublisher.ConvertDiagnostics(findings)));
}
