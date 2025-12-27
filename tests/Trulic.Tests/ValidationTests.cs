using Xunit;
using Trulic.Runtime;
using System.Collections.Generic;

namespace Trulic.Tests
{
    public class ValidationTests
    {
        [Fact]
        public void ValidationError_Record_CanBeCreated()
        {
            var error = new ValidationError("user.email", "Email is required");
            
            Assert.Equal("user.email", error.Path);
            Assert.Equal("Email is required", error.Message);
        }

        [Fact]
        public void ValidationError_RecordsAreEqualByValue()
        {
            var error1 = new ValidationError("user.email", "Email is required");
            var error2 = new ValidationError("user.email", "Email is required");
            
            Assert.Equal(error1, error2);
        }

        [Fact]
        public void ValidationAccumulator_CanAddFailure()
        {
            var accumulator = new ValidationAccumulator();
            
            accumulator.AddFailure("user.email", "Email is required");
            
            var result = accumulator.ToResult("test");
            Assert.True(result.IsFailure);
            Assert.False(result.IsSuccess);
        }

        [Fact]
        public void ValidationAccumulator_CanAddMultipleFailures()
        {
            var accumulator = new ValidationAccumulator();
            
            accumulator.AddFailure("user.email", "Email is required");
            accumulator.AddFailure("user.name", "Name is required");
            
            var result = accumulator.ToResult("test");
            Assert.True(result.IsFailure);
            
            var errors = result.Match(
                success: _ => (IReadOnlyList<ValidationError>)new List<ValidationError>(),
                failure: e => e
            );
            
            Assert.Equal(2, errors.Count);
            Assert.Contains(errors, e => e.Path == "user.email" && e.Message == "Email is required");
            Assert.Contains(errors, e => e.Path == "user.name" && e.Message == "Name is required");
        }

        [Fact]
        public void ValidationAccumulator_EvaluateAddsFalseConditions()
        {
            var accumulator = new ValidationAccumulator();
            
            accumulator.Evaluate(false, new ValidationError("field", "Validation failed"));
            
            var result = accumulator.ToResult("test");
            Assert.True(result.IsFailure);
        }

        [Fact]
        public void ValidationAccumulator_EvaluateIgnoresTrueConditions()
        {
            var accumulator = new ValidationAccumulator();
            
            accumulator.Evaluate(true, new ValidationError("field", "Validation failed"));
            
            var result = accumulator.ToResult("test");
            Assert.True(result.IsSuccess);
        }

        [Fact]
        public void ValidationAccumulator_EvaluateCanBeUsedMultipleTimes()
        {
            var accumulator = new ValidationAccumulator();
            var email = "invalid-email";
            var age = 150;
            
            accumulator.Evaluate(email.Contains("@"), new ValidationError("email", "Invalid email format"));
            accumulator.Evaluate(age < 120, new ValidationError("age", "Age must be less than 120"));
            
            var result = accumulator.ToResult("test");
            Assert.True(result.IsFailure);
            
            var errors = result.Match(
                success: _ => (IReadOnlyList<ValidationError>)new List<ValidationError>(),
                failure: e => e
            );
            
            Assert.Equal(2, errors.Count);
        }

        [Fact]
        public void ValidationAccumulator_ToResultReturnsSuccessWithNoErrors()
        {
            var accumulator = new ValidationAccumulator();
            
            var result = accumulator.ToResult(42);
            
            Assert.True(result.IsSuccess);
            Assert.False(result.IsFailure);
            
            var value = result.Match(
                success: v => v,
                failure: _ => -1
            );
            
            Assert.Equal(42, value);
        }

        [Fact]
        public void ValidationAccumulator_ToResultReturnsFailureWithErrors()
        {
            var accumulator = new ValidationAccumulator();
            
            accumulator.AddFailure("field1", "Error 1");
            
            var result = accumulator.ToResult(42);
            
            Assert.True(result.IsFailure);
            Assert.False(result.IsSuccess);
        }

        [Fact]
        public void ValidationAccumulator_MixedUsageOfAddFailureAndEvaluate()
        {
            var accumulator = new ValidationAccumulator();
            var name = "";
            var email = "user@example.com";
            
            // Direct failure
            accumulator.AddFailure("field", "Direct error");
            
            // Conditional failures
            accumulator.Evaluate(name.Length > 0, new ValidationError("name", "Name is required"));
            accumulator.Evaluate(email.Contains("@"), new ValidationError("email", "Invalid email"));
            
            var result = accumulator.ToResult("user");
            Assert.True(result.IsFailure);
            
            var errors = result.Match(
                success: _ => (IReadOnlyList<ValidationError>)new List<ValidationError>(),
                failure: e => e
            );
            
            // Should have 2 errors: direct error + name validation
            Assert.Equal(2, errors.Count);
            Assert.Contains(errors, e => e.Path == "field");
            Assert.Contains(errors, e => e.Path == "name");
            Assert.DoesNotContain(errors, e => e.Path == "email");
        }

        [Fact]
        public void ValidationAccumulator_ToResultWithComplexType()
        {
            var accumulator = new ValidationAccumulator();
            var user = new { Name = "John", Email = "john@example.com" };
            
            var result = accumulator.ToResult(user);
            
            Assert.True(result.IsSuccess);
            
            // Verify the value is correctly wrapped in the Result
            var retrievedValue = result.Match(
                success: v => v,
                failure: _ => new { Name = "", Email = "" }
            );
            
            Assert.Equal("John", retrievedValue.Name);
            Assert.Equal("john@example.com", retrievedValue.Email);
        }
    }
}
