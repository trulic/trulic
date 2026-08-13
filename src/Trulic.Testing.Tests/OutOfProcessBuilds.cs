using Xunit;

namespace Trulic.Testing.Tests;

/// <summary>
/// The fixtures that shell out to MSBuild share this collection, so only one of
/// them drives a build at a time. They build different projects, but those
/// projects reference the same three toolchain projects, and two MSBuild
/// processes writing one project's <c>obj</c> is a race no assertion can see.
/// </summary>
[CollectionDefinition(Name)]
public sealed class OutOfProcessBuilds
{
    public const string Name = "Out-of-process MSBuild";
}
