namespace Trulic.Parsing.Tests;

using System.Reflection;

/// <summary>
/// Simple test runner to execute all tests and report results.
/// In a real implementation, these would be proper NUnit/xUnit tests.
/// </summary>
public static class TestRunner
{
    public static void Main(string[] args)
    {
        Console.WriteLine("=".PadRight(80, '='));
        Console.WriteLine("Trulic Accumulating Parsers - Test Suite");
        Console.WriteLine("=".PadRight(80, '='));
        Console.WriteLine();

        var testClass = typeof(AccumulatingParserTests);
        var testMethods = testClass.GetMethods(BindingFlags.Public | BindingFlags.Instance)
            .Where(m => m.Name.StartsWith("Test"))
            .ToList();

        var passed = 0;
        var failed = 0;
        var failedTests = new List<string>();

        var testInstance = new AccumulatingParserTests();

        foreach (var method in testMethods)
        {
            try
            {
                Console.Write($"Running {method.Name}...");
                method.Invoke(testInstance, null);
                Console.WriteLine(" ✓ PASSED");
                passed++;
            }
            catch (Exception ex)
            {
                Console.WriteLine($" ✗ FAILED");
                Console.WriteLine($"  Error: {ex.InnerException?.Message ?? ex.Message}");
                failed++;
                failedTests.Add(method.Name);
            }
        }

        Console.WriteLine();
        Console.WriteLine("=".PadRight(80, '='));
        Console.WriteLine($"Test Results: {passed} passed, {failed} failed out of {testMethods.Count} total");
        Console.WriteLine("=".PadRight(80, '='));

        if (failed > 0)
        {
            Console.WriteLine();
            Console.WriteLine("Failed tests:");
            foreach (var test in failedTests)
            {
                Console.WriteLine($"  - {test}");
            }
        }

        Environment.Exit(failed > 0 ? 1 : 0);
    }
}
