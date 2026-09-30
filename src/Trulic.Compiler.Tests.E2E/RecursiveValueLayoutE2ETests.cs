namespace Trulic.Compiler.Tests.E2E;

public class RecursiveValueLayoutE2ETests
{
    [Fact]
    public void ReferenceBackedRecursiveAliases_AreAnalysisCleanAndEmitCompiling()
    {
        CodeGenCompilationTests.AssertEmittedCodeCompiles("""
            module Probe.ReferenceBackedLayout

            type Listed: Option<List<Listed>>
            type Mapped: Result<Map<Integer, Mapped>, Integer>
            """);
    }
}
