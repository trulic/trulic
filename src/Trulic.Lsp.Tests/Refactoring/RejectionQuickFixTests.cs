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
              verify "crosses a month end" { (Date("2024-01-31")) == Date("2024-02-01") }
            {
              let span = CalendarDuration.Days(1);
              let shifted = day.plus(span);
              return match {{subject}} { {{pattern}} => day, value => value };
            }
            """;
        var current = new TrulicWorkspace();
        current.OpenDocument(Uri, source, version: 7);
        var finding = Assert.Single(current.GetDiagnostics(Uri), d => d.Code == DiagnosticCodes.UnknownVariantPattern);
        Assert.Equal(CompilerSeverity.Error, finding.Severity);
        Assert.Equal(7, finding.Location.Line);
        Assert.Equal("This arm cannot match 'NoSuchDayInMonth'. `CalendarDuration.Days` rules out 'CalendarShiftFault' at this call.", finding.Message);
        var statement = source.Split('\n')[6];
        Assert.Equal(statement.IndexOf(pattern, StringComparison.Ordinal) + 1, finding.Location.Column);

        var changed = ApplyFix(current, source, [finding]);
        Assert.Equal(source.Replace(pattern + " => day,", "", StringComparison.Ordinal), changed);
        current.OpenDocument(Uri, changed, version: 8);
        Assert.DoesNotContain(current.GetDiagnostics(Uri), diagnostic => diagnostic.Severity == CompilerSeverity.Error);
    }

    [Theory]
    [InlineData("Fault", "rejects Fault.Live")]
    [InlineData("Fault.Dead | Fault.Live", "rejects Fault.Live")]
    public void DeadContractMembers_KeepOnlyLiveKinds(string clause, string replacement)
    {
        var source = $$"""
            module Test.Temporal
            error Fault { Dead, Live }
            pure Check(n: Integer): Integer
              rejects {{clause}}
              check n != 0 rejects Fault.Live
              verify "value or rejection" {
                (1) == 1
                (0) rejects Fault.Live
              }
            {
              return n;
            }
            """;
        var current = new TrulicWorkspace();
        current.OpenDocument(Uri, source, version: 7);
        var finding = Assert.Single(current.GetDiagnostics(Uri), d => d.Code == "TRULIC3003");
        Assert.Equal(CompilerSeverity.Error, finding.Severity);
        var changed = ApplyFix(current, source, [finding]);
        Assert.Equal(source.Replace($"\n  rejects {clause}\n", $"\n  {replacement}\n", StringComparison.Ordinal), changed);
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
              verify "a unique instant" {
                (LocalDateTime("2026-03-29T02:30:00")) == Instant("2026-03-29T02:30:00Z")
              }
            { return local.at(Zone.Utc); }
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

    private static string ApplyFix(TrulicWorkspace workspace, string source, IReadOnlyList<Trulic.Compiler.Diagnostics.Diagnostic> findings)
    {
        var diagnostics = new Container<LspDiagnostic>(DiagnosticsPublisher.ConvertDiagnostics(findings));
        var action = Assert.Single(new TrulicCodeActionHandler(workspace).RejectionActions(Uri, diagnostics)).CodeAction!;
        Assert.Equal(CodeActionKind.QuickFix, action.Kind);
        var document = Assert.Single(action.Edit!.DocumentChanges!).TextDocumentEdit!;
        Assert.Equal(7, document.TextDocument.Version);
        var edit = Assert.Single(document.Edits);
        var lines = source.Split('\n');
        int Offset(Position position) => lines.Take(position.Line).Sum(line => line.Length + 1) + position.Character;
        return source[..Offset(edit.Range.Start)] + edit.NewText + source[Offset(edit.Range.End)..];
    }
}
