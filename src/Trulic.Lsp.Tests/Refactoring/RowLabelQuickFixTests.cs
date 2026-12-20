using System.Threading;
using OmniSharp.Extensions.LanguageServer.Protocol;
using OmniSharp.Extensions.LanguageServer.Protocol.Models;
using LspDiagnostic = OmniSharp.Extensions.LanguageServer.Protocol.Models.Diagnostic;
using LspRange = OmniSharp.Extensions.LanguageServer.Protocol.Models.Range;

namespace Trulic.Lsp.Tests.Refactoring;

public class RowLabelQuickFixTests
{
    private const string Uri = "file:///labels.trulic";

    [Fact]
    public async Task AdvisoryFix_LabelsTheFirstAmbiguousInputAndSuffix()
    {
        const string source = """
            module Test.Labels

            pure Margin(revenue: Decimal, n: Integer, cost: Decimal): Decimal
            {
              return revenue - cost

              verify "row" { (1000.0, 3, 600.0) == 400.0 }
            }
            """;

        var fixedSource = await ApplyOnlyFixAsync(source, DiagnosticCodes.SameTypedRowInputsShouldBeLabelled);

        Assert.Contains("(revenue: 1000.0, n: 3, cost: 600.0)", fixedSource, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AdvisoryFix_LabelsTheCapabilityTail_AndReanalyzesCleanly()
    {
        const string source = """
            module Test.Labels

            contextual Sum(a: Integer, b: Integer): Integer using [Moment]
            {
              return a + b

              verify "row" { (1, 2, "2026-01-01T00:00:00Z") == 3 }
            }
            """;
        const string expected = """
            module Test.Labels

            contextual Sum(a: Integer, b: Integer): Integer using [Moment]
            {
              return a + b

              verify "row" { (a: 1, b: 2, Moment: "2026-01-01T00:00:00Z") == 3 }
            }
            """;

        var fixedSource = await ApplyOnlyFixAsync(source, DiagnosticCodes.SameTypedRowInputsShouldBeLabelled);

        Assert.Equal(expected, fixedSource);
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument(Uri, fixedSource);
        Assert.DoesNotContain(workspace.GetDiagnostics(Uri), d =>
            d.Code is DiagnosticCodes.SameTypedRowInputsShouldBeLabelled
                or DiagnosticCodes.PositionalRowInputAfterLabel
                or DiagnosticCodes.DuplicateRowInput
                or DiagnosticCodes.UnknownRowLabel);
    }

    [Fact]
    public async Task AdvisoryFix_LabelsBeforeNestedGrouping_AndPreservesComments()
    {
        const string source = """
            module Test.GroupedLabels

            pure Add(left: Integer, right: Integer): Integer
            {
              return left + right

              verify "row" {
                (((1 + /* keep this comment */ 2)), ((3))) == 6
              }
            }
            """;
        const string expected = """
            module Test.GroupedLabels

            pure Add(left: Integer, right: Integer): Integer
            {
              return left + right

              verify "row" {
                (left: ((1 + /* keep this comment */ 2)), right: ((3))) == 6
              }
            }
            """;

        var fixedSource = await ApplyOnlyFixAsync(source, DiagnosticCodes.SameTypedRowInputsShouldBeLabelled);

        Assert.Equal(expected, fixedSource);
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument(Uri, fixedSource);
        Assert.DoesNotContain(workspace.GetDiagnostics(Uri), diagnostic =>
            diagnostic.Severity == Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error);
    }

    [Theory]
    [InlineData("Status", "Draft", "Paid")]
    [InlineData("Status", "Status.Draft", "Status.Paid")]
    [InlineData("Integer", "1.Double()", "2.Double()")]
    [InlineData("Integer", "Double(1)", "Double(2)")]
    [InlineData("Integer", "2", "4")]
    public async Task AdvisoryFix_PreservesWrittenStartsAcrossInputReplacementRoutes(string type, string left, string right)
    {
        foreach (var groups in Enumerable.Range(0, 4))
        {
            var writtenLeft = (groups & 1) == 0 ? left : $"((/* left */ {left}))";
            var writtenRight = (groups & 2) == 0 ? right : $"((/* right */ {right}))";
            var source = $$"""
                module Test.WrittenInputRoutes
                union Status {
                  Draft
                  Paid
                }
                pure Double(n: Integer): Integer
                {
                  return n * 2

                  verify "row" { (1) == 2 }
                }
                pure Pick(left: {{type}}, right: {{type}}): {{type}}
                {
                  return left

                  verify "row" { ({{writtenLeft}}, {{writtenRight}}) == {{writtenLeft}} }
                }
                """;
            var expected = source.Replace($"({writtenLeft}, {writtenRight})",
                $"(left: {writtenLeft}, right: {writtenRight})", StringComparison.Ordinal);

            var fixedSource = await ApplyOnlyFixAsync(source, DiagnosticCodes.SameTypedRowInputsShouldBeLabelled);

            Assert.Equal(expected, fixedSource);
            var workspace = new TrulicWorkspace();
            workspace.OpenDocument(Uri, fixedSource);
            Assert.DoesNotContain(workspace.GetDiagnostics(Uri), d =>
                d.Severity == Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error
                    || d.Code == DiagnosticCodes.SameTypedRowInputsShouldBeLabelled);
        }
    }

    [Theory]
    [InlineData("(1, @) == 1")]
    [InlineData("(1) == it(2, @)")]
    public async Task CapabilityFix_NamesOnlyTheResolvedValue(string row)
    {
        const string clock = "\"2026-02-01T10:00:00Z\"";
        var source = $$"""
            module Test.Clock
            contextual Read(n: Integer): Integer using [Moment] {
              return n
              verify "reads" { {{row.Replace("@", clock, StringComparison.Ordinal)}} }
            }
            """;
        var fixedSource = await ApplyOnlyFixAsync(source, DiagnosticCodes.MissingCapabilityLabel);
        Assert.Equal(source.Replace(clock, "Moment: " + clock, StringComparison.Ordinal), fixedSource);
    }

    [Theory]
    [InlineData("(n: 1, moment: @) == @")]
    [InlineData("(n: 1) != it(2, moment: @)")]
    public async Task CapabilityFix_UsesExactDeclaredSpelling(string row)
    {
        const string source = """
            module Test.Labels

            contextual Now(n: Integer): Instant using [Moment]
            {
              return Moment

              verify "row" { ROW }
            }
            """;

        var original = source.Replace("ROW", row, StringComparison.Ordinal).Replace("@", "\"2026-01-01T00:00:00Z\"", StringComparison.Ordinal);
        var fixedSource = await ApplyOnlyFixAsync(original, DiagnosticCodes.CapabilityLabelCaseMismatch);
        Assert.Equal(original.Replace("moment:", "Moment:", StringComparison.Ordinal), fixedSource);
    }

    [Fact]
    public async Task TransitionCapabilityFix_UsesExactDeclaredSpelling()
    {
        const string source = """
            module Test.TransitionLabels

            union Status {
              Draft
              Active
            }

            entity Job {
              Id: Integer
              Status: Status
              transitions on Status {
                using [Moment]
                Activate: Draft => Active
                verify "row" {
                  Activate(Job.Fresh, moment: "2026-01-01T00:00:00Z") is { Status: Status.Active }
                }
              }
              example Fresh { Id: 1, Status: Status.Draft }
            }
            """;

        var fixedSource = await ApplyOnlyFixAsync(source, DiagnosticCodes.CapabilityLabelCaseMismatch);

        Assert.Contains("Moment: \"2026-01-01T00:00:00Z\"", fixedSource, StringComparison.Ordinal);
    }

    private static async Task<string> ApplyOnlyFixAsync(string source, string code)
    {
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument(Uri, source, 1);
        var diagnostic = Assert.Single(workspace.GetDiagnostics(Uri), d => d.Code == code);
        var lsp = new LspDiagnostic
        {
            Code = diagnostic.Code,
            Message = diagnostic.Message,
            Range = new LspRange(
                new Position(diagnostic.Location.Line - 1, diagnostic.Location.Column - 1),
                new Position(diagnostic.Location.Line - 1, diagnostic.Location.Column - 1 + diagnostic.Length)),
        };
        var handler = new TrulicCodeActionHandler(workspace);
        var result = await handler.Handle(new CodeActionParams
        {
            TextDocument = new TextDocumentIdentifier { Uri = DocumentUri.From(Uri) },
            Range = lsp.Range,
            Context = new CodeActionContext { Diagnostics = new Container<LspDiagnostic>(lsp) },
        }, CancellationToken.None);
        var action = Assert.Single(result!.Where(item => item.IsCodeAction).Select(item => item.CodeAction!),
            action => action.Kind == CodeActionKind.QuickFix);
        var edits = Assert.Single(action.Edit!.DocumentEdits()).Value.ToList();
        var lines = source.Split('\n');
        int Offset(Position position) => lines.Take(position.Line).Sum(line => line.Length + 1) + position.Character;
        foreach (var edit in edits.OrderByDescending(edit => Offset(edit.Range.Start)))
            source = source[..Offset(edit.Range.Start)] + edit.NewText + source[Offset(edit.Range.End)..];
        return source;
    }

}
