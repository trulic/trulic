using Trulic.Compiler.Analysis.ScalarArithmeticPolicy;
using Trulic.Compiler.Analysis.Binding;

namespace Trulic.Compiler.Tests.Analysis;

public class NumericArithmeticDomainTests
{
    [Fact]
    public void ArithmeticParameters_AdmitExactlyTheTwoNumericKinds()
    {
        var numeric = typeof(ScalarArithmeticPolicyFunctions).GetMethod("NumericResult")!;
        var sum = typeof(ScalarArithmeticPolicyFunctions).GetMethod("SumResult")!;
        var parameters = numeric.GetParameters().Skip(1).Concat(sum.GetParameters()).ToArray();
        Assert.Equal(4, parameters.Length);
        var kind = parameters[0].ParameterType;
        Assert.Equal("NumericKind", kind.Name);
        Assert.All(parameters, parameter => Assert.Equal(kind, parameter.ParameterType));
        Assert.Equal(new[] { "Decimal", "Integer" }, kind.GetNestedType("Variants")!
            .GetNestedTypes().Select(type => type.Name).OrderBy(name => name).ToArray());
    }

    [Fact]
    public void EveryNumericPair_PreservesTheOperatorMappingAndSymmetry()
    {
        (NumericKind Kind, string Name)[] kinds = [(NumericKind.Integer, "Integer"), (NumericKind.Decimal, "Decimal"), (NumericKind.Decimal, "Rational")];
        string[] operators = ["+", "-", "*", "/", "<", "<=", ">", ">=", "==", "!=", "%", "unknown"];
        var counts = new Dictionary<string, int>();
        var sums = new Dictionary<string, int>();
        foreach (var (left, leftName) in kinds)
        foreach (var (right, rightName) in kinds)
        {
            var sumName = leftName != "Integer" || rightName != "Integer" ? "Rational" : "Integer";
            var sum = ArithmeticResult.Denotes(sumName);
            Assert.Equal(sum, ScalarArithmeticPolicyFunctions.SumResult(left, right));
            Assert.Equal(sum, ScalarArithmeticPolicyFunctions.SumResult(right, left));
            sums[sumName] = sums.GetValueOrDefault(sumName) + 1;
            foreach (var op in operators)
            {
                var expectedName = op switch
                {
                    "+" or "-" or "*" => sumName,
                    "/" => "Rational",
                    "<" or "<=" or ">" or ">=" => "Boolean",
                    _ => null,
                };
                var expected = expectedName is null ? ArithmeticResult.Refused : ArithmeticResult.Denotes(expectedName);
                Assert.Equal(expected, ScalarArithmeticPolicyFunctions.NumericResult(op, left, right));
                Assert.Equal(expected, ScalarArithmeticPolicyFunctions.NumericResult(op, right, left));
                if (op is not ("==" or "!="))
                {
                    var fit = ExpressionTypes.ClassifyScalarArithmetic(op, leftName, rightName);
                    Assert.True(fit.Governed);
                    Assert.Equal(expectedName, fit.Result);
                }
                var key = expectedName ?? "Refused";
                counts[key] = counts.GetValueOrDefault(key) + 1;
            }
        }
        Assert.Equal(4, counts.Count);
        Assert.Equal(3, counts["Integer"]);
        Assert.Equal(33, counts["Rational"]);
        Assert.Equal(36, counts["Boolean"]);
        Assert.Equal(36, counts["Refused"]);
        Assert.Equal(2, sums.Count);
        Assert.Equal(1, sums["Integer"]);
        Assert.Equal(8, sums["Rational"]);
    }

    [Theory]
    [InlineData("Boolean")]
    [InlineData("Uuid")]
    [InlineData("String")]
    [InlineData("unknown")]
    [InlineData(null)]
    public void NonNumericOperands_DoNotEnterNumericArithmetic(string? name)
    {
        Assert.Null(ExpressionTypes.ClassifyScalarArithmetic("*", name, "Integer").Result);
        Assert.Null(ExpressionTypes.ClassifyScalarArithmetic("*", "Integer", name).Result);
    }
}
