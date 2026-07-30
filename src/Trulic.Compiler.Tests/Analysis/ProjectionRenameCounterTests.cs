using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Syntax;
using Xunit;

namespace Trulic.Compiler.Tests.Analysis;

/// <summary>
/// The fresh-name counter is allocated per EMITTED METHOD. A projection lowers
/// into two of them — <c>ProjectionEmitter</c> writes
/// <c>Initial =&gt; new State(…)</c> and a separate
/// <c>Apply(state, @event)</c> — so <c>Apply</c>'s <c>__armN_</c> numbering
/// must not depend on whether <c>init</c> happened to need a rename. Sharing
/// one counter across the two is churn with no semantic content: adding an
/// unrelated rename to <c>init</c> renumbers every binder in <c>Apply</c>.
/// <para>
/// Pinned here on the renamer's own output — the rewritten AST — rather than
/// as a codegen golden. A rename in <c>init</c> requires a payload pattern,
/// and an <c>init</c> block declares no parameters or bindings, so its match
/// subject can never be positively typed; the emitter therefore cannot
/// qualify the variant pattern and the emitted C# does not compile for
/// reasons unrelated to this property (the #620 / #627 qualification family).
/// The rewritten AST is where the counter's behaviour actually lives, and it
/// is observable without dragging in that defect.
/// </para>
/// </summary>
public class ProjectionRenameCounterTests
{
    private const string Source = """
        module Test.ProjectionCounter

        union CounterEvent {
          Incremented(By: Integer)
          Reset
        }

        union Seed {
          Both(Left: Integer, Right: Integer)
          Neither
        }

        shape Counter {
          Total: Integer
        }

        projection Counter handles CounterEvent {
          init {
            Total: match Seed.Neither {
              Both { Left: n, Right: n } => n
              _ => 0
            },
          }

          when Incremented(evt) {
            let bump = match evt {
              Incremented(evt) => evt
              _ => 0
            };
            return state with { Total: state.Total + bump };
          }

          when Reset(evt) {
            return state with { Total: 0 };
          }
        }
        """;

    /// <summary>Every name bound by a pattern anywhere in the subtree, in source order.</summary>
    private static List<string> RenamedBinders(AstNode root)
    {
        var names = new List<string>();
        Walk(root);
        return names;

        void Walk(AstNode node)
        {
            if (node is MatchExpr match)
            {
                foreach (var arm in match.Arms)
                    names.AddRange(ExpressionTypes.ArmBoundNames(arm.Pattern));
            }
            foreach (var child in AstWalk.Children(node))
                Walk(child);
        }
    }

    [Fact]
    public void InitAndApply_AllocateFreshNamesIndependently()
    {
        var rewritten = MatchBindingShadowRenamer.RewriteModule(TrulicParser.Parse(Source));
        var proj = rewritten.Declarations.OfType<ProjectionDecl>().Single();

        // `init` repeats a binder in one declaration space, so each occurrence
        // must get its own name — consuming ordinals 0 and 1 of Initial's
        // counter.
        Assert.Equal(["__arm0_n", "__arm1_n"], RenamedBinders(proj.InitBlock));

        // Apply is a DIFFERENT emitted method, so its counter restarts at 0 —
        // it does not continue from init's 2. The handler's inner binder
        // collides with the handler binding `evt`, so it is renamed; the
        // second handler binds nothing and contributes no name.
        Assert.Equal(["__arm0_evt"], RenamedBinders(proj.Handlers[0].Body));
        Assert.Empty(RenamedBinders(proj.Handlers[1].Body));
    }
}
