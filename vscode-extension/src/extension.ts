import * as vscode from "vscode";
import {
  LanguageClient,
  LanguageClientOptions,
  ServerOptions,
} from "vscode-languageclient/node";

let client: LanguageClient | undefined;

export function activate(context: vscode.ExtensionContext): void {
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
  };

  client = new LanguageClient(
    "trulic",
    "Trulic Language Server",
    serverOptions,
    clientOptions,
  );

  client.start();
  context.subscriptions.push({
    dispose: () => {
      client?.stop();
    },
  });
}

export function deactivate(): Thenable<void> | undefined {
  return client?.stop();
}
