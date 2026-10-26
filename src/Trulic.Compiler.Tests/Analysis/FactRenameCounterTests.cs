using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Syntax;
using Xunit;

namespace Trulic.Compiler.Tests.Analysis;

/// <summary>
/// The fresh-name counter is allocated per EMITTED METHOD. A read model's
/// block lowers into two of them (#744): <c>TransitionEmitter</c> writes
/// <c>Initial =&gt; new State(…)</c> from <c>init { … }</c> and a separate
/// <c>Apply(self, @event)</c> from the facts of a <c>handles</c> group, so
/// <c>Apply</c>'s <c>__armN_</c> numbering must not depend on whether
/// <c>init</c> happened to need a rename. Sharing one counter across the two
/// is churn with no semantic content: adding an unrelated rename to
/// <c>init</c> renumbers every binder in <c>Apply</c>.
/// <para>
/// A fact's binding is a local of its case in <c>Apply</c>, so an arm binder
/// that reuses it collides (CS0136) and is renamed, as one that reuses a
/// transition's parameter is. Carried over from the projection's
/// <c>Initial</c> and <c>Apply</c>, which #744 retired with
/// <c>projection</c>; pinned on the renamer's own output, the rewritten AST.
/// </para>
/// </summary>
public class FactRenameCounterTests
{
    private const string Source = """
        module Test.FactCounter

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

          transitions {
            init {
              Total: match Seed.Neither {
                Both { Left: n, Right: n } => n
                _ => 0
              }
            }

            handles CounterEvent {
              Incremented(evt): _ => with {
                Total: Total + match evt {
                  Incremented { By: evt } => evt
                  _ => 0
                }
              }
              Reset: _ => with { Total: 0 }
            }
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
        var block = rewritten.Declarations.OfType<ShapeDecl>().Single().Transitions!;

        // `init` repeats a binder in one declaration space, so each occurrence
        // must get its own name — consuming ordinals 0 and 1 of Initial's
        // counter.
        Assert.Equal(["__arm0_n", "__arm1_n"], RenamedBinders(Assert.Single(block.InitRecord!).Value));

        // Apply is a DIFFERENT emitted method, so its counter restarts at 0 —
        // it does not continue from init's 2. The fact's inner binder
        // collides with the fact's binding `evt`, so it is renamed; the
        // second fact binds nothing and contributes no name.
        var facts = Assert.Single(block.Handles).Facts;
        Assert.Equal(["__arm0_evt"], RenamedBinders(Assert.Single(facts[0].Arrows).WithUpdates[0].Value));
        Assert.Empty(facts[1].Arrows.SelectMany(arrow => arrow.WithUpdates).SelectMany(update => RenamedBinders(update.Value)));
    }
}
