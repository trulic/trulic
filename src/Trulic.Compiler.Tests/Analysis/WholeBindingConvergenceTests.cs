using Trulic.Compiler.Analysis;
using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.Analysis;

/// <summary>
/// One reading of what a type case's binding holds (#744; Codex 4405584912):
/// the scope the declarations give a transition root
/// (<see cref="TransitionPatterns.HeldBy"/>, through
/// <see cref="CodeRootEnumerator"/>) and the typed table
/// (<see cref="ModuleAnalysis.CaseTypeOf"/>, which the editor's graph reads
/// too) name the same type for each spelling, head and source, in one module
/// and split over two.
/// </summary>
public class WholeBindingConvergenceTests
{
    [Theory]
    [MemberData(nameof(TypeCaseBindingTests.Cases), MemberType = typeof(TypeCaseBindingTests))]
    public void TheRootsScope_AndTheTypedTable_AgreeOnWhatABindingHolds(string spelling, string position, bool split)
    {
        var (_, _, binder, holds, _) = TypeCaseBindingTests.Spellings[spelling];
        var modules = TypeCaseBindingTests.Modules(TypeCaseBindingTests.App(spelling, position, "1.0"), split);
        var app = modules[^1];
        var analysis = ModuleAnalysis.Build(app, modules);

        var root = Assert.Single(
            CodeRootEnumerator.Enumerate(app, modules),
            root => root.Kind == CodeRootKind.TransitionWithUpdate && root.Types is { } types && types.ContainsKey(binder));
        var written = root.Types![binder];
        Assert.Equal(holds, written.Format());

        var host = app.Declarations.OfType<ShapeDecl>().Single(shape => shape.Transitions is not null);
        var pattern = position == "head"
            ? host.Transitions!.Handles.Single().Facts[0].HeadPattern!
            : host.Transitions!.Entries.Single().Arrows.Single().SourcePatterns!.Single();
        var typed = analysis.Typed.TypeOf(Assert.Single(TransitionPatterns.Binders(pattern), b => b.Name == binder));
        Assert.NotNull(typed);
        Assert.True(ModuleAnalysis.SameType(analysis.BindType(written)!, typed!),
            $"the root holds `{written.Format()}`, the typed table `{typed!.Type.Format()}`");
    }

    /// <summary>An inline case's whole binding: the root names the case
    /// (<c>Ev.Variants.Captured</c>; its payload record has no written
    /// type), and the typed table holds that case.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AnInlineCasesWholeBinding_NamesTheCaseInBoth(bool split)
    {
        const string library = """
            union Ev {
              Captured(Amount: Integer)
              Tick
            }
            """;
        const string app = """
            shape Ledger {
              Total: Integer

              transitions {
                init { Total: 0 }
                Ev {
                  Captured c: _ => with { Total: c.Amount }
                  Tick: _ => unchanged
                }
              }
            }
            """;
        List<ModuleDecl> modules = split
            ? [TrulicParser.Parse($"module Probe.Lib\n\n{library}\n"), TrulicParser.Parse($"module Probe.App\n\nimport Probe.Lib\n\n{app}\n")]
            : [TrulicParser.Parse($"module Probe.App\n\n{library}\n\n{app}\n")];
        var analysis = ModuleAnalysis.Build(modules[^1], modules);

        var root = Assert.Single(CodeRootEnumerator.Enumerate(modules[^1], modules),
            root => root.Kind == CodeRootKind.TransitionWithUpdate);
        Assert.Equal("Ev.Variants.Captured", root.Scope["c"]);
        Assert.False(root.Types?.ContainsKey("c") ?? false);

        var head = (BindingPattern)modules[^1].Declarations.OfType<ShapeDecl>().Single().Transitions!.Handles.Single().Facts[0].HeadPattern!;
        var typed = analysis.Typed.TypeOf(head.Name);
        Assert.Equal("Captured", Assert.IsType<BoundTypeIdentity.Case>(typed?.Identity).CaseName);
    }
}
