using System;
using System.Collections.Generic;
using Trulic.Runtime;

namespace Trulic.Compiler.Tests.Runtime;

public class ValidationErrorTests
{
    // --- ParseError-aligned shape: (Path, Code, Message?) (#475) ---

    [Fact]
    public void FieldOrder_RoundTrips_PathCodeMessage()
    {
        var error = new ValidationError("customer.email", "REQUIRED", "Email is required");
        Assert.Equal("customer.email", error.Path);
        Assert.Equal("REQUIRED", error.Code);
        Assert.Equal("Email is required", error.Message);
    }

    [Fact]
    public void Message_DefaultsToNull() =>
        Assert.Null(new ValidationError("customer.email", "REQUIRED").Message);

    [Fact]
    public void NullPath_ThrowsArgumentNullException() =>
        Assert.Equal("Path", Assert.Throws<ArgumentNullException>(
            () => new ValidationError(null!, "CODE")).ParamName);

    [Fact]
    public void NullCode_ThrowsArgumentNullException() =>
        Assert.Equal("Code", Assert.Throws<ArgumentNullException>(
            () => new ValidationError("path", null!)).ParamName);

    [Fact]
    public void With_NullPath_ThrowsArgumentNullException()
    {
        // The guards live in the init accessors, so the synthesized copy
        // constructor path (`with`) cannot smuggle a null past them.
        var error = new ValidationError("path", "CODE");
        Assert.Equal("Path", Assert.Throws<ArgumentNullException>(
            () => error with { Path = null! }).ParamName);
    }

    [Fact]
    public void With_NullCode_ThrowsArgumentNullException()
    {
        var error = new ValidationError("path", "CODE");
        Assert.Equal("Code", Assert.Throws<ArgumentNullException>(
            () => error with { Code = null! }).ParamName);
    }

    [Fact]
    public void With_RoundTripsValues()
    {
        var error = new ValidationError("path", "CODE");
        var withMessage = error with { Message = "detail" };
        Assert.Equal(new ValidationError("path", "CODE", "detail"), withMessage);
        Assert.Null((withMessage with { Message = null }).Message);
        Assert.Equal("other", (error with { Path = "other" }).Path);
    }

    [Fact]
    public void ToString_WithoutMessage_RendersCodeAtPath() =>
        Assert.Equal(
            "REQUIRED at \"customer.email\"",
            new ValidationError("customer.email", "REQUIRED").ToString());

    [Fact]
    public void ToString_WithMessage_RendersCodeAtPathColonMessage() =>
        Assert.Equal(
            "REQUIRED at \"customer.email\": Email is required",
            new ValidationError("customer.email", "REQUIRED", "Email is required").ToString());

    [Fact]
    public void ValidationError_RecordEquality()
    {
        var a = new ValidationError("path", "CODE", "msg");
        var b = new ValidationError("path", "CODE", "msg");
        Assert.Equal(a, b);
    }

    [Fact]
    public void ValidationError_DifferentValues_NotEqual()
    {
        var a = new ValidationError("path1", "CODE", "msg");
        var b = new ValidationError("path2", "CODE", "msg");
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
    public void ValidationResult_Ok_Null_ThrowsArgumentNullException() =>
        // Transitive pin: the #475 Result.Ok guard makes a null "valid value"
        // unrepresentable through the ValidationResult helper too.
        Assert.Equal("value", Assert.Throws<ArgumentNullException>(
            () => ValidationResult.Ok<string>(null!)).ParamName);

    [Fact]
    public void ValidationResult_Error_IsError()
    {
        var error = new ValidationError("$.Name", "REQUIRED", "Required");
        var result = ValidationResult.Error<int>(error);
        Assert.True(result.IsError);
        Assert.Single(result.Error);
        Assert.Equal("$.Name", result.Error[0].Path);
    }

    [Fact]
    public void ValidationResult_MultipleErrors()
    {
        var result = ValidationResult.Error<int>(
            new ValidationError("$.A", "E1", "err1"),
            new ValidationError("$.B", "E2", "err2"));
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
            () => ValidationResult.Error<int>(new ValidationError("$.A", "E1", "err"), null!));
        Assert.Equal("errors", ex.ParamName);
        Assert.Contains("null", ex.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void ValidationResult_Error_SnapshotsParamsArray_SoLaterMutationDoesNotChangeResult()
    {
        var errors = new[] { new ValidationError("$.A", "E1", "err1") };
        var result = ValidationResult.Error<int>(errors);

        errors[0] = new ValidationError("$.B", "E2", "err2");

        Assert.Equal("$.A", result.Error[0].Path);
    }

    /// <summary>
    /// The snapshot is handed out read-only, for the reason
    /// <see cref="ParseResultTests.FailureErrors_CannotBeWrittenThroughACastBack"/>
    /// states: a receiver that casts the list back to the array behind it
    /// changes a result it did not produce.
    /// </summary>
    [Fact]
    public void ErrorList_CannotBeWrittenThroughACastBack()
    {
        var result = ValidationResult.Error<int>(new ValidationError("$.A", "E1", "err1"));

        Assert.IsNotType<ValidationError[]>(result.Error);
        Assert.Throws<NotSupportedException>(
            () => ((IList<ValidationError>)result.Error)[0] = new ValidationError("$.B", "E2"));
        Assert.Throws<NotSupportedException>(
            () => ((IList<ValidationError>)result.Error).Add(new ValidationError("$.B", "E2")));

        Assert.Equal("$.A", result.Error[0].Path);
    }
}
