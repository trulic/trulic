# Trulic VS Code Extension

Language support for Trulic — syntax highlighting, diagnostics, go-to-definition, hover, completions, signature help, document symbols, semantic tokens, formatting, live verification, and a refactoring suite.

## Using the Extension

1. Install [Trulic from the Visual Studio Marketplace](https://marketplace.visualstudio.com/items?itemName=trulic.trulic), or build a local copy (see [Packaging](#packaging))
2. Install the CLI with `dotnet tool install --global Trulic.Cli`, or set `trulic.lspPath` in VS Code settings
3. Open any `.trulic` file — the language server starts automatically

On Windows, the .NET SDK can install `trulic.cmd` in the tool folder. For a local install,
set `trulic.lspPath` to the full path of that launcher. The language server and decision
review commands use the same CLI.

### Formatting

**Format Document** (Shift+Alt+F) writes the layout that `trulic compile fix` writes, with the
`formatting` settings of the project's `trulic.json`. It formats the unsaved text of the current
document and applies no fix: it migrates no syntax and adds no `verify` row. A document that does
not parse, or that the formatter cannot write without moving a comment (`TRULIC9002`), stays as it is.

Format on save follows `editor.formatOnSave`, which is off by default. To turn it on for Trulic
alone, add this to your settings:

```json
"[trulic]": { "editor.formatOnSave": true }
```

The server formats whole documents only. A save formats a Trulic document only when VS Code formats
the whole file, as with `editor.formatOnSaveMode` `"file"`, the default. It never formats only the
changed lines.

### Markdown

Fenced code blocks marked `trulic` receive syntax colours in both the Markdown
editor and the built-in preview. Backtick and tilde fences support trailing
metadata such as `trulic emit`. The preview uses the existing Trulic grammar
with VS Code's preview colour styles; its colours can differ from the editor theme.
Markdown preview does not require the Trulic CLI. The language server starts
when you open a Trulic document or run **Trulic: Restart Language Server**.

### Refactoring

| Refactor | How to invoke | What it does |
|---|---|---|
| **Find All References** | Right-click → *Trulic: Find All References*, or Shift+F12 | Shift+F12 shows the standard flat peek; the Trulic command additionally populates the **Trulic References** tree view in the Explorer, grouped by usage kind (type positions, patterns, with-expressions, verify blocks, imports, tag applications, fulfills) |
| **Rename** | F2 on any symbol | Renames across every module in the workspace — declarations, references, imports, patterns, with-expressions. Module renames also rename the `.trulic` file. Refusals (built-ins, read-only stdlib symbols, conflicts) explain why with a `TRULIC` code |
| **Move declaration** | Code action (lightbulb) on a declaration, or *Trulic: Move Declaration to Another Module* | Moves a top-level declaration to another module (or a brand-new one), adjusting imports everywhere; refuses moves that would create import cycles |
| **Extract to decision record** | Code action on an inline question | Accept the next number or type a name. The record goes at the end of the module. |
| **Decision references** | F12 on a decision name or number, Shift+F12 on the record | Jump to the record or find its targets and citations. F2 updates them across the project. Protected records have no navigation links. |
| **Extract type alias** | Code action on a function `check` clause | Turns the check into a named `type` alias, retypes the parameter, and replaces every structurally identical check in the module |
| **Extract function** | Code action on a selected expression | Creates a named function from the selection; free variables become parameters; the kind (pure/contextual) follows the selection's capability use |
| **Remove dead outcome** | Quick fix (lightbulb) on a `TRULIC3022` diagnostic | Removes the `else`, match arm or `then` that Z3 proved no input reaches, as `trulic compile fix` does. Offered only while the function is unchanged since Z3 answered and the result still analyzes. The dead code itself is faded (the diagnostic spans the branch body, arm or guard condition and is tagged *Unnecessary*), with the squiggle at the severity `trulic.json` gives the code |
| **Add missing cases** | Quick fix on a `TRULIC2077` diagnostic | Adds one arm per missing case after the written arms, each with `___` for its result. It keeps every guard and never adds a catch-all |
| **Draft a row** | Quick fix on `TRULIC3001`, `TRULIC3002`, `TRULIC3005` or `TRULIC3017` | Adds a row with the inputs the tool knows and `___` for each value you state: a block for a function with no row, a row that names a declared rejection, or the input that reaches an outcome or tells a surviving mutation apart. The blank keeps the build red until you state the result |
| **Add boundary rows** | Code action on a comparison of a parameter with a number or a named constant | Adds rows at the threshold and one step to each side on the grid the parameter's type declares, such as 99.99, 100.00 and 100.01 for an alias rounded by 0.01. A number type without a declared grid gets no rows |
| **Name arguments** | Code action in the arguments of a call | Puts the parameter name before each positional argument and leaves each argument in place, so they still run in the order written |

`fulfills` spec IDs are findable (grouped under *Fulfilled by*) but never renameable — they belong to external systems.

### Commands

| Command | Description |
|---|---|
| `Trulic: Restart Language Server` | Stop and restart the LSP server without reloading the window |
| `Trulic: Find All References (grouped by usage)` | Query references for the symbol at the cursor and show them in the Trulic References view |
| `Trulic: Move Declaration to Another Module` | Pick a target module (or create a new one) for the declaration at the cursor |
| `Trulic: Review Decision Target` | Inspect the decision and the rules that depend on it |
| `Trulic: Acknowledge Decision Change` | Record that you reviewed the change to a decision |
| `Trulic: Explore Current Rule` | Search for inputs that exercise the rule at the cursor |
| `Trulic: Show Verification Obligation Details` | Inspect the claim that Trulic must check |
| `Trulic: Open Verify Failure Diff` | Compare the expected and actual results of a failed row |
| `Trulic: Extract Type Alias from Check` | Move a check to a named alias |
| `Trulic: Extract Function from Selection` | Move the selected expression to a function |

The server also restarts automatically when the `trulic.lspPath` setting changes.

## Development

### Prerequisites

- Node.js 18+
- .NET 11 SDK (for building the LSP server)

### First-time setup

```bash
cd vscode-extension
npm ci
```

### Build and run

Press **F5** in VS Code to build and launch the Extension Development Host. The `preLaunchTask` compiles the TypeScript automatically.

Three launch configurations are available:

| Configuration | Use when |
|---|---|
| **Launch Extension** | One-shot build, then launch |
| **Launch Extension (Watch All)** | Watches both extension TypeScript and LSP server .NET code — full hot-reload |
| **Extension + LSP Debug** | Launch extension + attach .NET debugger to the LSP server process |

### Hot-reload for the LSP server

Enable auto-restart so the LSP server restarts whenever `dotnet watch` rebuilds it:

```jsonc
// .vscode/settings.json (in the vscode-extension folder)
{
  "trulic.dev.autoRestart": true,
  "trulic.dev.serverProject": "../src/Trulic.Cli"  // default, adjust if needed
}
```

Then use **Launch Extension (Watch All)** which starts both:
- **esbuild watch** — rebuilds the extension TypeScript on save (~50ms)
- **dotnet watch** — rebuilds the LSP server on .cs file save

When the server DLL changes on disk, the extension detects it and automatically restarts the LSP client. The full cycle from saving a `.cs` file to having a restarted server is typically a few seconds.

### Iteration workflows

| What changed | What to do |
|---|---|
| Extension TypeScript | Save → esbuild rebuilds → `Ctrl+R` in dev window |
| TextMate grammar | `Ctrl+R` in dev window (no build needed) |
| TextMate grammar, to review the effect | `npm test`, read the corpus snapshot diff, then `npx vitest run -u` |
| LSP server (.NET) | Save → `dotnet watch` rebuilds → auto-restart (with `dev.autoRestart`) |
| Both sides | Save both → watchers rebuild → `Ctrl+R` in dev window |

`npm run preview` writes one self-contained page to `out/preview.html`. It
holds every `examples/*.trulic` module in colour, one colour per scope family,
with a legend and a per-token tooltip that names the exact scope. Open it to
judge how the grammar looks; the snapshots tell you what changed, and the page
tells you whether the change reads well. The page is never committed — `out/`
is git-ignored.

The corpus snapshots live in `test/__snapshots__/corpus/`, one file per
`examples/*.trulic` module. Each holds one line of source and one line of
`"token"→scope`, so a grammar change shows as a readable diff. Read that diff
before you regenerate: the diff is the record of what the change did to real
source.

A structural rule scopes the shape the formatter writes, and names any further
layout it takes in its own comment. A TextMate rule matches inside one line, so
it cannot follow the parser through every newline and comment the parser skips.
The LSP's semantic tokens colour the keywords, types, identifiers and strings on
any layout, so a rule that declines a layout costs the title, requirement,
parameter and `meta` scopes alone.

### Debugging the LSP server

Use the **Extension + LSP Debug** compound launch configuration to debug both the TypeScript client and the .NET server simultaneously. The "Attach to LSP Server" config attaches to the running `trulic` process via CoreCLR.

### Settings

| Setting | Default | Description |
|---|---|---|
| `trulic.lspPath` | `"trulic"` | Path to the CLI executable or its .NET tool launcher |
| `trulic.dev.autoRestart` | `false` | Auto-restart LSP when server binary changes |
| `trulic.dev.serverProject` | `"../src/Trulic.Cli"` | Path to the CLI project for DLL watching |

### npm scripts

| Script | Description |
|---|---|
| `npm run compile` | Build with esbuild (single run) |
| `npm run watch` | Build with esbuild in watch mode |
| `npm run lint` | Type-check with tsc (no emit) |
| `npm test` | Run the vitest suite, including the grammar corpus snapshot |
| `npx vitest run -u` | Regenerate the corpus snapshots after a grammar change |
| `npm run preview` | Render every `examples/*.trulic` module to `out/preview.html` |
| `npm run package` | Minified build + `vsce package` for distribution |

### Packaging

Stable extensions use the Trulic version. For a preview or nightly, match the CLI to the
[Trulic download](https://github.com/trulic/trulic/blob/main/docs/guide/getting-started/README.md#previews-and-nightlies).
The extension uses a [separate numeric version](https://github.com/trulic/trulic/blob/main/CONTRIBUTING.md#releasing).

A local build uses the
`0.0.0` version in `package.json`. Run these commands from `vscode-extension`
to build and install a local copy.

```bash
npm run package
code --install-extension ./trulic-0.0.0.vsix
```
