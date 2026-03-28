# Trulic VS Code Extension

Language support for Trulic — syntax highlighting, diagnostics, go-to-definition, hover, completions, document symbols, and semantic tokens.

## Using the Extension

1. Install the extension (see [Development](#development) or package a `.vsix`)
2. Ensure `trulic` is on your PATH, or set `trulic.lspPath` in VS Code settings
3. Open any `.trulic` file — the language server starts automatically

### Commands

| Command | Description |
|---|---|
| `Trulic: Restart Language Server` | Stop and restart the LSP server without reloading the window |

The server also restarts automatically when the `trulic.lspPath` setting changes.

## Development

### Prerequisites

- Node.js 18+
- .NET 10 SDK (for building the LSP server)

### First-time setup

```bash
cd vscode-extension
npm install
```

### Build and run

Press **F5** in VS Code to build and launch the Extension Development Host. The `preLaunchTask` compiles the TypeScript automatically.

Two launch configurations are available:

| Configuration | Use when |
|---|---|
| **Launch Extension** | One-shot build, then launch |
| **Launch Extension (Watch)** | Starts esbuild watcher, then launch — rebuilds on save |

### Iteration workflows

| What changed | What to do |
|---|---|
| Extension TypeScript | Save → esbuild rebuilds (~50ms) → `Ctrl+R` in dev window to reload |
| TextMate grammar | `Ctrl+R` in dev window (no build needed) |
| LSP server (.NET) | `dotnet build src/Trulic.Lsp` → run `Trulic: Restart Language Server` |
| Both sides | `dotnet build src/Trulic.Lsp` → `Ctrl+R` in dev window |

### Debugging the LSP server

Use the **Extension + LSP Debug** compound launch configuration to debug both the TypeScript client and the .NET server simultaneously. The "Attach to LSP Server" config attaches to the running `trulic` process via CoreCLR.

### npm scripts

| Script | Description |
|---|---|
| `npm run compile` | Build with esbuild (single run) |
| `npm run watch` | Build with esbuild in watch mode |
| `npm run lint` | Type-check with tsc (no emit) |
| `npm run package` | Minified build + `vsce package` for distribution |

### Packaging

```bash
npm run package
```

This produces a `.vsix` file that can be installed via `code --install-extension trulic-0.1.0.vsix`.
