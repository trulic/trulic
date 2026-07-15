using Trulic.Runtime;

namespace Trulic.Compiler.Tests.Runtime;

public class ValidationErrorTests
{
    [Fact]
    public void ValidationError_RecordEquality()
    {
        var a = new ValidationError("path", "msg", "CODE");
        var b = new ValidationError("path", "msg", "CODE");
        Assert.Equal(a, b);
    }

    [Fact]
    public void ValidationError_DifferentValues_NotEqual()
    {
        var a = new ValidationError("path1", "msg", "CODE");
        var b = new ValidationError("path2", "msg", "CODE");
        Assert.NotEqual(a, b);
    }

    [Fact]
    public void ValidationResult_Ok_IsOk()
    {
        var result = ValidationResult.Ok(42);
        Assert.True(result.IsOk);
        Assert.Equal(42, result.Value);
    }

    [Fact]
    public void ValidationResult_Error_IsError()
    {
        var error = new ValidationError("$.Name", "Required", "REQUIRED");
        var result = ValidationResult.Error<int>(error);
        Assert.True(result.IsError);
        Assert.Single(result.Error);
        Assert.Equal("$.Name", result.Error[0].Path);
    }

    [Fact]
    public void ValidationResult_MultipleErrors()
    {
        var result = ValidationResult.Error<int>(
            new ValidationError("$.A", "err1", "E1"),
            new ValidationError("$.B", "err2", "E2"));
        Assert.Equal(2, result.Error.Count);
    }

    [Fact]
    public void ValidationResult_Error_ZeroErrors_Throws()
    {
        // #472: zero errors would produce an "error" carrying no diagnosable
        // errors — a vacuous failure. Rejected at the public boundary.
        var ex = Assert.Throws<ArgumentException>(() => ValidationResult.Error<int>());
        Assert.Equal("errors", ex.ParamName);
        Assert.Contains("empty", ex.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void ValidationResult_Error_NullArray_Throws()
    {
        var ex = Assert.Throws<ArgumentNullException>(
            () => ValidationResult.Error<int>((ValidationError[])null!));
        Assert.Equal("errors", ex.ParamName);
    }

    [Fact]
    public void ValidationResult_Error_ArrayContainingNull_Throws()
    {
        var ex = Assert.Throws<ArgumentException>(
            () => ValidationResult.Error<int>(new ValidationError("$.A", "err", "E1"), null!));
        Assert.Equal("errors", ex.ParamName);
        Assert.Contains("null", ex.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void ValidationResult_Error_SnapshotsParamsArray_SoLaterMutationDoesNotChangeResult()
    {
        var errors = new[] { new ValidationError("$.A", "err1", "E1") };
        var result = ValidationResult.Error<int>(errors);

        errors[0] = new ValidationError("$.B", "err2", "E2");

        Assert.Equal("$.A", result.Error[0].Path);
    }
}
