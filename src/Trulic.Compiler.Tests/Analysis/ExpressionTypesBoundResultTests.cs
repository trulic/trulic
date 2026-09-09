using Trulic.Compiler.Analysis;
using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.Analysis;

public sealed class ExpressionTypesBoundResultTests
{
    [Fact]
    public void IfExpression_JoinsOnlyTheSameOwnedNestedType()
    {
        var shared = TrulicParser.Parse("""
            module Shared

            shape Token { RemoteOnly: String }
            shape Box { Value: Token, Values: List<Token> }
            shape Holder<T> { Value: T }
            """);
        var consumer = TrulicParser.Parse("""
            module Consumer
            import Shared { Box, Holder }

            shape Token { LocalOnly: String }

            pure Same(left: List<String>, right: List<String>, flag: Boolean): List<String> {
              return if (flag) { left } else { right };
            }
            pure Generic(holder: Holder<String>, known: String, flag: Boolean): String {
              return if (flag) { holder.Value } else { known };
            }
            pure Foreign(box: Box, local: Token, flag: Boolean): Token {
              return if (flag) { box.Value } else { local };
            }
            pure ForeignNested(box: Box, local: List<Token>, flag: Boolean): List<Token> {
              return if (flag) { box.Values } else { local };
            }
            pure Unknown(known: String, flag: Boolean): String {
              return if (flag) { known } else { missing };
            }
            """);
        var analysis = ModuleAnalysis.Build(consumer, [shared, consumer]);

        var same = Resolve("Same");
        Assert.NotNull(same);
        Assert.Equal("List<String>", same.Type.Format());
        Assert.IsType<BoundTypeIdentity.BuiltIn>(same.Identity);
        Assert.IsType<BoundTypeIdentity.BuiltIn>(Assert.Single(same.TypeArguments).Identity);
        var generic = Resolve("Generic");
        Assert.NotNull(generic);
        Assert.Equal("String", generic.Type.Format());
        Assert.IsType<BoundTypeIdentity.BuiltIn>(generic.Identity);
        Assert.Null(Resolve("Foreign"));
        Assert.Null(Resolve("ForeignNested"));
        Assert.Null(Resolve("Unknown"));

        BoundType? Resolve(string name)
        {
            var function = consumer.Declarations.OfType<FunctionDecl>().Single(candidate => candidate.Name == name);
            Assert.NotNull(function.Body);
            var returned = Assert.IsType<ReturnStatement>(Assert.Single(function.Body.Statements));
            var conditional = Assert.IsType<IfExpr>(returned.Value);
            var types = function.Params.ToDictionary(parameter => parameter.Name, parameter => parameter.Type);
            var scope = types.ToDictionary(pair => pair.Key, pair => pair.Value.Name);
            var boundTypes = types.ToDictionary(pair => pair.Key, pair => analysis.BindType(pair.Value)!);
            return ExpressionTypes.ResolveBoundType(conditional, scope, types, boundTypes, analysis);
        }
    }

    [Fact]
    public void LegacyBooleanLowerings_RequireTheirOwnedReceiverAndCallForm()
    {
        var module = TrulicParser.Parse("""
            module T

            pure InList(values: List<Integer>): Boolean { return values.contains(1); }
            pure InMap(values: Map<String, Integer>): Boolean { return values.containsKey("a"); }
            pure WrongList(text: String): Boolean { return text.contains("a"); }
            pure WrongMap(values: List<Integer>): Boolean { return values.containsKey(1); }
            pure Unknown(): Boolean { return missing.contains(1); }
            """);
        var analysis = ModuleAnalysis.Build(module, [module]);

        AssertBuiltInBoolean(Resolve("InList"));
        AssertBuiltInBoolean(Resolve("InMap"));
        Assert.Null(Resolve("WrongList"));
        Assert.Null(Resolve("WrongMap"));
        Assert.Null(Resolve("Unknown"));

        BoundType? Resolve(string name)
        {
            var function = module.Declarations.OfType<FunctionDecl>()
                .Single(candidate => candidate.Name == name);
            var returned = Assert.IsType<ReturnStatement>(Assert.Single(function.Body!.Statements));
            var call = Assert.IsType<CallExpr>(returned.Value);
            var types = function.Params.ToDictionary(parameter => parameter.Name, parameter => parameter.Type);
            var scope = types.ToDictionary(pair => pair.Key, pair => pair.Value.Name);
            var boundTypes = types.ToDictionary(pair => pair.Key, pair => analysis.BindType(pair.Value)!);
            return ExpressionTypes.ResolveBoundType(call, scope, types, boundTypes, analysis);
        }

        static void AssertBuiltInBoolean(BoundType? type)
        {
            Assert.NotNull(type);
            Assert.Equal("Boolean", type.Type.Name);
            Assert.Equal(new BoundTypeIdentity.BuiltIn("Boolean"), type.Identity);
        }
    }

    [Fact]
    public void MatchPayloadBinding_RetainsItsDeclaringUnionAcrossALocalNameCollision()
    {
        var library = TrulicParser.Parse("""
            module Lib
            union Status {
              Draft
              Sent
            }
            union Envelope {
              Holds(State: Status)
              Empty
            }
            """);
        var consumer = TrulicParser.Parse("""
            module App
            import Lib { Envelope }
            union Status {
              Local
            }
            pure Pick(e: Envelope): Integer {
              return match e {
                Holds(state) => match state {
                  Draft => 1
                  Sent => 2
                }
                _ => 3
              };
            }
            """);
        var rewritten = SemanticAnalyzer.Analyze([library, consumer]).Modules;
        var rewrittenConsumer = rewritten.Single(module => module.Name == "App");
        var analysis = ModuleAnalysis.Build(rewrittenConsumer, rewritten);
        var root = Assert.Single(CodeRootEnumerator.Enumerate(rewrittenConsumer));
        var nested = BoundSites.Collect(root, analysis, node => node is MatchExpr)
            .OrderBy(site => site.Node.Location.Line)
            .Last();

        var state = nested.BoundTypes["state"];
        Assert.Equal(new BoundTypeIdentity.Declared("Lib", "Status"), state.Identity);
    }
}
