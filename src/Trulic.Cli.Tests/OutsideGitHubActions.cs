using System;
using Xunit;
using Xunit.Abstractions;
using Xunit.Sdk;

[assembly: TestFramework("Trulic.Cli.Tests.OutsideGitHubActions", "Trulic.Cli.Tests")]

namespace Trulic.Cli.Tests;

/// <summary>
/// The suite pins the output a terminal gets, also when CI runs it in a
/// GitHub workflow. The build reads <c>GITHUB_ACTIONS</c> from the process, and
/// a command can run without <see cref="CliCommandHarness"/>, so the suite
/// clears the variable once, before any test runs.
/// <see cref="Output.GitHubActions.Simulate"/> turns the workflow commands on
/// for a test, and a test that starts a build process sets the variable on it.
/// </summary>
public sealed class OutsideGitHubActions : XunitTestFramework
{
    public OutsideGitHubActions(IMessageSink messageSink)
        : base(messageSink)
    {
        Environment.SetEnvironmentVariable("GITHUB_ACTIONS", null);
        Environment.SetEnvironmentVariable("GITHUB_STEP_SUMMARY", null);
        CliCommandHarness.InstallAsyncLocalConsole();
    }
}
