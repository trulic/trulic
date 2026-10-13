using Trulic.Compiler.Analysis;
using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.Analysis;

public sealed class ExpressionTypesBoundResultTests
{
    [Fact]
    public void UfcsResult_RequiresAVisibleFunctionExactArityAndOwnedReceiver()
    {
        var module = TrulicParser.Parse("""
            module T
            shape Source { Value: String }
            shape Other { Value: String }
            pure ReadText(value: Source): String { return value.Value; }
            pure Good(value: Source): String { return value.ReadText(); }
            pure Wrong(value: Other): String { return value.ReadText(); }
            pure WrongArity(value: Source): String { return value.ReadText("x"); }
            pure Unknown(value: Source): String { return value.Missing(); }
            """);
        var analysis = ModuleAnalysis.Build(module, [module]);

        var good = Resolve("Good");
        Assert.NotNull(good);
        Assert.Equal(new BoundTypeIdentity.BuiltIn("String"), good.Identity);
        Assert.Null(Resolve("Wrong"));
        Assert.Null(Resolve("WrongArity"));
        Assert.Null(Resolve("Unknown"));

        BoundType? Resolve(string name)
        {
            var function = module.Declarations.OfType<FunctionDecl>()
                .Single(candidate => candidate.Name == name);
            var returned = Assert.IsType<ReturnStatement>(Assert.Single(function.Body!.Statements));
            var types = function.Params.ToDictionary(parameter => parameter.Name, parameter => parameter.Type);
            var scope = types.ToDictionary(pair => pair.Key, pair => pair.Value.Name);
            var boundTypes = types.ToDictionary(pair => pair.Key, pair => analysis.BindType(pair.Value)!);
            return ExpressionTypes.ResolveBoundType(returned.Value, scope, types, boundTypes, analysis);
        }
    }

    [Fact]
    public void BindingInitializers_FollowSequentialAndPatternShadowing()
    {
        var module = TrulicParser.Parse("""
            module T
            union Choice { Text(Value: Integer), Empty }
            pure Use(flag: Boolean, left: Choice): Integer {
              let selected = if (flag) { 1 } else { "s" };
              let selected = left;
              return match selected {
                Text(selected) => match selected { _ => 1 }
                Empty => 0
              };
            }
            """);
        var analysis = ModuleAnalysis.Build(module, [module]);
        var root = Assert.Single(CodeRootEnumerator.Enumerate(module));
        var sites = BoundSites.Collect(root, analysis, node => node is MatchExpr)
            .OrderBy(site => site.Node.Location.Line)
            .ToList();

        Assert.Equal(2, sites.Count);
        Assert.Equal("left", Assert.IsType<IdentifierExpr>(sites[0].BindingInitializers["selected"]).Name);
        Assert.DoesNotContain("selected", sites[1].BindingInitializers.Keys);
        Assert.Contains("selected", sites[1].Binders);
    }

    [Fact]
    public void BindingInitializers_PreserveCapturedValuesAcrossLaterShadowing()
    {
        var module = TrulicParser.Parse("""
            module T
            union Choice { A, B }
            pure Use(flag: Boolean, left: Choice, right: Choice): Integer {
              let source = if (flag) { left } else { right };
              let selected = source;
              let source = 1;
              return match selected { A => 1, B => 2 };
            }
            """);
        var analysis = ModuleAnalysis.Build(module, [module]);
        var root = Assert.Single(CodeRootEnumerator.Enumerate(module));
        var site = Assert.Single(BoundSites.Collect(root, analysis, node => node is MatchExpr));

        Assert.IsType<IfExpr>(site.BindingInitializers["selected"]);
        Assert.IsType<LiteralExpr>(site.BindingInitializers["source"]);
        Assert.DoesNotContain("selected", site.Lets.Keys);
        Assert.NotSame(site.Lets, site.BindingInitializers);
    }

    [Fact]
    public void EstablishedOperatorsAndWithPreserveOwnedResults()
    {
        var shared = TrulicParser.Parse("""
            module Shared
            shape Box { Text: String }
            """);
        var consumer = TrulicParser.Parse("""
            module Consumer
            import Shared { Box }
            type String: Integer

            pure TextValue(): Boolean {
              return ("a" + "b").startsWith("a");
            }
            pure Updated(box: Box): Boolean {
              return (box with { Text: "x" }).Text.startsWith("x");
            }
            """);
        var analysis = ModuleAnalysis.Build(consumer, [shared, consumer]);

        AssertBuiltInBoolean(Resolve("TextValue"));
        AssertBuiltInBoolean(Resolve("Updated"));

        BoundType? Resolve(string name)
        {
            var function = consumer.Declarations.OfType<FunctionDecl>()
                .Single(candidate => candidate.Name == name);
            var returned = Assert.IsType<ReturnStatement>(Assert.Single(function.Body!.Statements));
            var types = function.Params.ToDictionary(parameter => parameter.Name, parameter => parameter.Type);
            var scope = types.ToDictionary(pair => pair.Key, pair => pair.Value.Name);
            var boundTypes = types.ToDictionary(pair => pair.Key, pair => analysis.BindType(pair.Value)!);
            return ExpressionTypes.ResolveBoundType(returned.Value, scope, types, boundTypes, analysis);
        }

        static void AssertBuiltInBoolean(BoundType? type)
        {
            Assert.NotNull(type);
            Assert.Equal(new BoundTypeIdentity.BuiltIn("Boolean"), type.Identity);
        }
    }

    [Fact]
    public void ListComposition_PreservesIdentityWidensBuiltInsAndDeclinesNominalMixtures()
    {
        var module = TrulicParser.Parse("""
            module T
            type Quantity: Integer
            type Amount: Quantity

            pure NumericLeft(whole: Integer, part: Decimal): List<Decimal> {
              return [whole, part];
            }
            pure NumericRight(whole: Integer, part: Decimal): List<Decimal> {
              return [part, whole];
            }
            pure Homogeneous(left: Quantity, right: Quantity): List<Quantity> {
              return [left, right];
            }
            pure HomogeneousChain(left: Amount, right: Amount): List<Amount> {
              return [left, right];
            }
            pure Mixed(left: Quantity, right: Integer): List<Integer> {
              return [left, right];
            }
            """);
        var analysis = ModuleAnalysis.Build(module, [module]);

        AssertList("NumericLeft", new BoundTypeIdentity.BuiltIn("Decimal"));
        AssertList("NumericRight", new BoundTypeIdentity.BuiltIn("Decimal"));
        AssertList("Homogeneous", new BoundTypeIdentity.Declared("T", "Quantity"));
        AssertList("HomogeneousChain", new BoundTypeIdentity.Declared("T", "Amount"));
        Assert.Null(Resolve("Mixed"));

        void AssertList(string name, BoundTypeIdentity expectedElement)
        {
            var list = Assert.IsType<BoundTypeIdentity.BuiltIn>(Resolve(name)?.Identity);
            Assert.Equal("List", list.Name);
            Assert.Equal(expectedElement, Assert.Single(Resolve(name)!.TypeArguments).Identity);
        }

        BoundType? Resolve(string name)
        {
            var function = module.Declarations.OfType<FunctionDecl>()
                .Single(candidate => candidate.Name == name);
            var returned = Assert.IsType<ReturnStatement>(Assert.Single(function.Body!.Statements));
            var types = function.Params.ToDictionary(parameter => parameter.Name, parameter => parameter.Type);
            var scope = types.ToDictionary(pair => pair.Key, pair => pair.Value.Name);
            var boundTypes = types.ToDictionary(pair => pair.Key, pair => analysis.BindType(pair.Value)!);
            return ExpressionTypes.ResolveBoundType(returned.Value, scope, types, boundTypes, analysis);
        }
    }

    [Fact]
    public void ListComposition_DoesNotJoinSameSpelledForeignElements()
    {
        var shared = TrulicParser.Parse("""
            module Shared
            type Quantity: Integer
            shape Box { Values: List<Quantity> }
            """);
        var consumer = TrulicParser.Parse("""
            module Consumer
            import Shared { Box }
            type Quantity: String

            pure Mixed(box: Box, local: Quantity): List<Quantity> {
              return [box.Values[0], local];
            }
            """);
        var analysis = ModuleAnalysis.Build(consumer, [shared, consumer]);
        var function = consumer.Declarations.OfType<FunctionDecl>().Single();
        var returned = Assert.IsType<ReturnStatement>(Assert.Single(function.Body!.Statements));
        var types = function.Params.ToDictionary(parameter => parameter.Name, parameter => parameter.Type);
        var scope = types.ToDictionary(pair => pair.Key, pair => pair.Value.Name);
        var boundTypes = types.ToDictionary(pair => pair.Key, pair => analysis.BindType(pair.Value)!);

        Assert.Null(ExpressionTypes.ResolveBoundType(
            returned.Value, scope, types, boundTypes, analysis));
    }

    [Fact]
    public void MatchJoin_UsesStrictOwnedIdentityAndNestedArguments()
    {
        var shared = TrulicParser.Parse("""
            module Shared
            shape Token { RemoteOnly: String }
            shape Box { Value: Token }
            shape BoolBox { Value: Boolean }
            """);
        var consumer = TrulicParser.Parse("""
            module Consumer
            import Shared { Box, BoolBox }

            type First: Integer
            type Second: Integer
            shape Token { LocalOnly: String }
            union Boolean { Yes, No }

            pure SameInteger(flag: Boolean, left: Integer, right: Integer): Integer {
              return match flag { true => left, false => right };
            }
            pure MixedNumeric(flag: Boolean, left: Integer, right: Decimal): Decimal {
              return match flag { true => left, false => right };
            }
            pure SameAlias(flag: Boolean, left: First, right: First): First {
              return match flag { true => left, false => right };
            }
            pure SiblingAliases(flag: Boolean, left: First, right: Second): First {
              return match flag { true => left, false => right };
            }
            pure AliasAndBase(flag: Boolean, left: First, right: Integer): First {
              return match flag { true => left, false => right };
            }
            pure SameList(flag: Boolean, left: List<Integer>, right: List<Integer>): List<Integer> {
              return match flag { true => left, false => right };
            }
            pure MixedList(flag: Boolean, left: List<Integer>, right: List<Decimal>): List<Integer> {
              return match flag { true => left, false => right };
            }
            pure ForeignName(flag: Boolean, box: Box, local: Token): Token {
              return match flag { true => box.Value, false => local };
            }
            pure BuiltInAndDeclared(flag: Boolean, box: BoolBox, local: Boolean): Boolean {
              return match flag { true => box.Value, false => local };
            }
            """);
        var analysis = ModuleAnalysis.Build(consumer, [shared, consumer]);

        Assert.Equal("Integer", Resolve("SameInteger")?.Type.Format());
        Assert.Equal(new BoundTypeIdentity.Declared("Consumer", "First"), Resolve("SameAlias")?.Identity);
        Assert.Equal("List<Integer>", Resolve("SameList")?.Type.Format());
        Assert.Null(Resolve("MixedNumeric"));
        Assert.Null(Resolve("SiblingAliases"));
        Assert.Null(Resolve("AliasAndBase"));
        Assert.Null(Resolve("MixedList"));
        Assert.Null(Resolve("ForeignName"));
        Assert.Null(Resolve("BuiltInAndDeclared"));

        BoundType? Resolve(string name)
        {
            var function = consumer.Declarations.OfType<FunctionDecl>()
                .Single(candidate => candidate.Name == name);
            var returned = Assert.IsType<ReturnStatement>(Assert.Single(function.Body!.Statements));
            var types = function.Params.ToDictionary(parameter => parameter.Name, parameter => parameter.Type);
            var scope = types.ToDictionary(pair => pair.Key, pair => pair.Value.Name);
            var boundTypes = types.ToDictionary(pair => pair.Key, pair => analysis.BindType(pair.Value)!);
            return ExpressionTypes.ResolveBoundType(returned.Value, scope, types, boundTypes, analysis);
        }
    }

    [Fact]
    public void MatchAndTable_JoinResultsInTheirBinderOwnedEnvironments()
    {
        var module = TrulicParser.Parse("""
            module T

            union Choice {
              Text(Value: String)
              Empty
            }

            pure FromMatch(choice: Choice): String {
              return match choice {
                Text(value) => value
                Empty => ""
              };
            }
            pure FromTable(choice: Choice): String {
              return table (choice) {
                (Text(value)) => value
                (Empty) => ""
              };
            }
            pure MixedMatch(choice: Choice): String {
              return match choice {
                Text(value) => value
                Empty => 0
              };
            }
            """);
        var analysis = ModuleAnalysis.Build(module, [module]);

        AssertBuiltInString(Resolve("FromMatch"));
        AssertBuiltInString(Resolve("FromTable"));
        Assert.Null(Resolve("MixedMatch"));

        BoundType? Resolve(string name)
        {
            var function = module.Declarations.OfType<FunctionDecl>()
                .Single(candidate => candidate.Name == name);
            var returned = Assert.IsType<ReturnStatement>(Assert.Single(function.Body!.Statements));
            var types = function.Params.ToDictionary(parameter => parameter.Name, parameter => parameter.Type);
            var scope = types.ToDictionary(pair => pair.Key, pair => pair.Value.Name);
            var boundTypes = types.ToDictionary(pair => pair.Key, pair => analysis.BindType(pair.Value)!);
            return ExpressionTypes.ResolveBoundType(returned.Value, scope, types, boundTypes, analysis);
        }

        static void AssertBuiltInString(BoundType? type)
        {
            Assert.NotNull(type);
            Assert.Equal("String", type.Type.Name);
            Assert.Equal(new BoundTypeIdentity.BuiltIn("String"), type.Identity);
        }
    }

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

    /// <summary>The policy's keyed results type a call only on a receiver
    /// kind the policy states it for, and with the argument count it states
    /// (#1105).</summary>
    [Fact]
    public void KeyedResults_RequireTheirReceiverKindAndArgumentCount()
    {
        var module = TrulicParser.Parse("""
            module T

            pure InList(values: List<Integer>): Boolean { return values.contains(1); }
            pure InMap(values: Map<String, Integer>): Boolean { return values.containsKey("a"); }
            pure InText(text: String): Boolean { return text.contains("a"); }
            pure WrongText(text: String): Boolean { return text.containsKey("a"); }
            pure WrongMap(values: List<Integer>): Boolean { return values.containsKey(1); }
            pure WrongCount(values: List<Integer>): Boolean { return values.contains(1, 2); }
            pure Unknown(): Boolean { return missing.contains(1); }
            pure GetList(values: List<Integer>): Option<Integer> { return values.get(0); }
            pure GetMap(values: Map<String, Decimal>): Option<Decimal> { return values.get("a"); }
            """);
        var analysis = ModuleAnalysis.Build(module, [module]);

        AssertBuiltInBoolean(Resolve("InList"));
        AssertBuiltInBoolean(Resolve("InMap"));
        AssertBuiltInBoolean(Resolve("InText"));
        Assert.Null(Resolve("WrongText"));
        Assert.Null(Resolve("WrongMap"));
        Assert.Null(Resolve("WrongCount"));
        Assert.Null(Resolve("Unknown"));
        Assert.Equal("Option<Integer>", Resolve("GetList")!.Type.Format());
        Assert.Equal("Option<Decimal>", Resolve("GetMap")!.Type.Format());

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

    // A payload construction through a module qualifier is a value of the
    // union its owner binds in that module, in both spellings, also when the
    // import list leaves the union out. A binder that takes the qualifier's
    // name shadows the import, so the spelling then names no union.
    [Theory]
    [InlineData("L.Fig.Circle(n)")]
    [InlineData("L.Fig.Circle { R: n }")]
    public void AQualifiedPayloadConstruction_IsAValueOfTheUnionItsOwnerBinds(string construction)
    {
        var lib = TrulicParser.Parse("""
            module Lib
            union Fig { Circle(R: Integer), Dot }
            pure Make(n: Integer): Fig { return Fig.Dot; }
            """);
        var app = TrulicParser.Parse($$"""
            module App
            import Lib as L { Make }
            pure Use(n: Integer): Integer { return {{construction}}; }
            """);
        var analysis = ModuleAnalysis.Build(app, [lib, app]);
        var function = app.Declarations.OfType<FunctionDecl>().Single();
        var returned = Assert.IsType<ReturnStatement>(Assert.Single(function.Body!.Statements));
        var types = function.Params.ToDictionary(parameter => parameter.Name, parameter => parameter.Type);
        var scope = types.ToDictionary(pair => pair.Key, pair => pair.Value.Name);

        var bound = ExpressionTypes.ResolveBoundType(returned.Value, scope, types, null, analysis);
        Assert.Equal(new BoundTypeIdentity.Declared("Lib", "Fig"), bound?.Identity);
        Assert.Null(ExpressionTypes.ResolveBoundType(
            returned.Value, scope, types, null, analysis, new HashSet<string>(StringComparer.Ordinal) { "L" }));
    }
}
