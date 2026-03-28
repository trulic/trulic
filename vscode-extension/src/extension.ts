import * as vscode from "vscode";
import {
  LanguageClient,
  LanguageClientOptions,
  ServerOptions,
} from "vscode-languageclient/node";

let client: LanguageClient | undefined;
let outputChannel: vscode.OutputChannel;

function createClient(
  context: vscode.ExtensionContext,
): LanguageClient {
  const config = vscode.workspace.getConfiguration("trulic");
  const lspPath = config.get<string>("lspPath", "trulic");

  const serverOptions: ServerOptions = {
    command: lspPath,
    args: ["lsp"],
  };

  const clientOptions: LanguageClientOptions = {
    documentSelector: [{ scheme: "file", language: "trulic" }],
    synchronize: {
      fileEvents: vscode.workspace.createFileSystemWatcher("**/*.trulic"),
    },
    outputChannel,
  };

  return new LanguageClient(
    "trulic",
    "Trulic Language Server",
    serverOptions,
    clientOptions,
  );
}

async function startClient(context: vscode.ExtensionContext): Promise<void> {
  client = createClient(context);
  await client.start();
  outputChannel.appendLine("Trulic Language Server started.");
}

export async function activate(
  context: vscode.ExtensionContext,
): Promise<void> {
  outputChannel = vscode.window.createOutputChannel("Trulic");
  context.subscriptions.push(outputChannel);

  const restartCommand = vscode.commands.registerCommand(
    "trulic.restartLsp",
    async () => {
      outputChannel.appendLine("Restarting Trulic Language Server...");
      if (client) {
        await client.stop();
        client.dispose();
      }
      await startClient(context);
      outputChannel.appendLine("Trulic Language Server restarted.");
    },
  );
  context.subscriptions.push(restartCommand);

  // Auto-restart when lspPath setting changes
  const configWatcher = vscode.workspace.onDidChangeConfiguration((e) => {
    if (e.affectsConfiguration("trulic.lspPath")) {
      vscode.commands.executeCommand("trulic.restartLsp");
    }
  });
  context.subscriptions.push(configWatcher);

  await startClient(context);
}

export async function deactivate(): Promise<void> {
  if (client) {
    await client.stop();
    client.dispose();
  }
}
