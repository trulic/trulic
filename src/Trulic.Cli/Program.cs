using Spectre.Console.Cli;
using Trulic.Cli.Commands;

var app = new CommandApp();

app.Configure(config =>
{
    config.SetApplicationName("trulic");
    config.SetApplicationVersion("0.1.0");

    config.AddBranch("compile", compile =>
    {
        compile.SetDescription("Compile .trulic source files");

        compile.AddCommand<CompileRunCommand>("run")
            .WithDescription("Compile and emit C# source and test files")
            .WithExample("compile", "run", "--input", "./domain", "--output", "./Generated");

        compile.AddCommand<CompileCheckCommand>("check")
            .WithDescription("Parse and analyze without emitting code")
            .WithExample("compile", "check", "--input", "./domain");

        compile.AddCommand<CompileDocsCommand>("docs")
            .WithDescription("Render living documentation (JSON + Markdown + Mermaid) from .trulic sources")
            .WithExample("compile", "docs", "--input", "./domain", "--output", "./docs-out");
    });

    config.AddCommand<InitCommand>("init")
        .WithDescription("Initialize a new Trulic project in the current directory")
        .WithExample("init", "--name", "MyDomain");

    config.AddCommand<LspCommand>("lsp")
        .WithDescription("Start the Trulic language server over stdio");
});

return await app.RunAsync(args).ConfigureAwait(false);
