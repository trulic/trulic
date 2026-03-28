import * as path from "path";
import * as vscode from "vscode";
import {
  LanguageClient,
  LanguageClientOptions,
  ServerOptions,
} from "vscode-languageclient/node";

let client: LanguageClient | undefined;
let outputChannel: vscode.OutputChannel;
let dllWatcher: vscode.FileSystemWatcher | undefined;
let restartDebounce: ReturnType<typeof setTimeout> | undefined;

function createClient(
  fileWatcher: vscode.FileSystemWatcher,
): LanguageClient {
  const config = vscode.workspace.getConfiguration("trulic");
  const lspPath = config.get<string>("lspPath", "trulic");

  const serverOptions: ServerOptions = {
    command: lspPath,
    args: ["lsp"],
  };

  const clientOptions: LanguageClientOptions = {
    documentSelector: [{ scheme: "file", language: "trulic" }],
    synchronize: { fileEvents: fileWatcher },
    outputChannel,
  };

  return new LanguageClient(
    "trulic",
    "Trulic Language Server",
    serverOptions,
    clientOptions,
  );
}

async function restartClient(
  fileWatcher: vscode.FileSystemWatcher,
): Promise<void> {
  outputChannel.appendLine("Restarting Trulic Language Server...");
  if (client) {
    await client.stop();
    client.dispose();
  }
  client = createClient(fileWatcher);
  await client.start();
  outputChannel.appendLine("Trulic Language Server restarted.");
}

function setupDllWatcher(
  fileWatcher: vscode.FileSystemWatcher,
): void {
  dllWatcher?.dispose();

  const config = vscode.workspace.getConfiguration("trulic");
  if (!config.get<boolean>("dev.autoRestart", false)) {
    return;
  }

  const serverProject = config.get<string>(
    "dev.serverProject",
    path.join("..", "src", "Trulic.Cli"),
  );
  const pattern = new vscode.RelativePattern(
    serverProject,
    "bin/**/trulic.dll",
  );

  dllWatcher = vscode.workspace.createFileSystemWatcher(pattern);

  dllWatcher.onDidChange(() => {
    // Debounce: dotnet watch may trigger multiple file events during a rebuild
    if (restartDebounce) {
      clearTimeout(restartDebounce);
    }
    restartDebounce = setTimeout(() => {
      outputChannel.appendLine(
        "LSP server binary changed — auto-restarting...",
      );
      restartClient(fileWatcher).catch((err) =>
        outputChannel.appendLine(`Failed to restart LSP: ${err}`),
      );
    }, 500);
  });

  outputChannel.appendLine(
    `Watching server binary for changes (project: ${serverProject}).`,
  );
}

export async function activate(
  context: vscode.ExtensionContext,
): Promise<void> {
  outputChannel = vscode.window.createOutputChannel("Trulic");
  context.subscriptions.push(outputChannel);

  const fileWatcher = vscode.workspace.createFileSystemWatcher("**/*.trulic");
  context.subscriptions.push(fileWatcher);

  const restartCommand = vscode.commands.registerCommand(
    "trulic.restartLsp",
    () =>
      restartClient(fileWatcher).catch((err) =>
        outputChannel.appendLine(`Failed to restart LSP: ${err}`),
      ),
  );
  context.subscriptions.push(restartCommand);

  // Auto-restart when settings change
  const configWatcher = vscode.workspace.onDidChangeConfiguration((e) => {
    if (e.affectsConfiguration("trulic.lspPath")) {
      restartClient(fileWatcher).catch((err) =>
        outputChannel.appendLine(`Failed to restart LSP: ${err}`),
      );
    }
    if (e.affectsConfiguration("trulic.dev")) {
      setupDllWatcher(fileWatcher);
    }
  });
  context.subscriptions.push(configWatcher);

  setupDllWatcher(fileWatcher);

  client = createClient(fileWatcher);
  await client.start();
  outputChannel.appendLine("Trulic Language Server started.");
}

export async function deactivate(): Promise<void> {
  if (restartDebounce) {
    clearTimeout(restartDebounce);
  }
  dllWatcher?.dispose();
  if (client) {
    await client.stop();
    client.dispose();
  }
}
