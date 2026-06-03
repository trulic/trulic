using Spectre.Console.Cli;

namespace Trulic.Cli.Output;

/// <summary>
/// Runs before every command and configures the ambient console for plain or
/// rich output (#325). Auto-detection (stdout redirection / <c>NO_COLOR</c>)
/// applies to all commands; commands whose settings implement
/// <see cref="IPlainOutputSettings"/> can additionally force plain text with
/// <c>--plain</c>.
/// </summary>
internal sealed class OutputModeInterceptor : ICommandInterceptor
{
    public void Intercept(CommandContext context, CommandSettings settings)
    {
        var plainFlag = settings is IPlainOutputSettings p && p.Plain;
        CliOutput.Configure(CliOutput.IsPlain(plainFlag));
    }
}
