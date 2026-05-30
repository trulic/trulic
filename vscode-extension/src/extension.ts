import * as path from "path";
import * as vscode from "vscode";
import {
  LanguageClient,
  LanguageClientOptions,
  ServerOptions,
} from "vscode-languageclient/node";

// -------------------------------------------------------------------------
// Live verification — trulic/liveDecorations notification handling
// (ADR-0004).
//
// The server sends one notification per source file per discharge cycle
// with the latest per-assertion state. We translate each row into a
// TextEditor.setDecorations call, picking the icon + colour by state.
// -------------------------------------------------------------------------

type LiveDecorationState =
  | "Unknown"
  | "Running"
  | "Verified"
  | "Failed"
  | "Unverified"
  | "Refused";

interface LiveDecoration {
  EntryName: string;
  TargetFunction: string;
  Line: number;
  Column: number;
  State: LiveDecorationState;
  ShortMessage?: string;
  Expected?: string;
  Actual?: string;
}

interface LiveDecorationsParams {
  Uri: string;
  Decorations: LiveDecoration[];
}

const LIVE_DECORATIONS_METHOD = "trulic/liveDecorations";

let client: LanguageClient | undefined;
let outputChannel: vscode.OutputChannel;
let dllWatcher: vscode.FileSystemWatcher | undefined;
let restartDebounce: ReturnType<typeof setTimeout> | undefined;

const liveDecorationsByUri = new Map<string, LiveDecoration[]>();
let decorationTypes: Record<LiveDecorationState, vscode.TextEditorDecorationType>;

function createDecorationTypes(
  extensionUri: vscode.Uri,
): Record<LiveDecorationState, vscode.TextEditorDecorationType> {
  // Each state renders both an inline coloured dot (before the assertion)
  // and a matching gutter icon, per ADR-0004's "inline + gutter" surface.
  const ctorDot = (color: string, icon: string) =>
    vscode.window.createTextEditorDecorationType({
      before: {
        contentText: "● ",
        color,
        margin: "0 0.4em 0 0",
      },
      gutterIconPath: vscode.Uri.joinPath(extensionUri, "media", `dot-${icon}.svg`),
      gutterIconSize: "contain",
    });
  return {
    Unknown: ctorDot("rgba(180,180,180,0.6)", "unknown"),
    Running: ctorDot("rgba(120,180,255,0.85)", "running"),
    Verified: ctorDot("rgb(76,175,80)", "verified"),
    Failed: ctorDot("rgb(244,67,54)", "failed"),
    // Unverified (couldn't be discharged) and Refused (encoder declined)
    // are distinct states in the four-state model and must read as distinct
    // colours: deep orange vs. amber/yellow (ADR-0004 / #268).
    Unverified: ctorDot("rgb(255,112,67)", "unverified"),
    Refused: ctorDot("rgb(255,193,7)", "refused"),
  };
}

function applyDecorationsToVisibleEditors(): void {
  for (const editor of vscode.window.visibleTextEditors) {
    if (editor.document.languageId !== "trulic") continue;
    applyDecorationsToEditor(editor);
  }
}

function applyDecorationsToEditor(editor: vscode.TextEditor): void {
  const uri = editor.document.uri.toString();
  const fileUri = editor.document.uri.fsPath;
  const rows =
    liveDecorationsByUri.get(uri) ?? liveDecorationsByUri.get(fileUri) ?? [];
  const groups: Record<LiveDecorationState, vscode.DecorationOptions[]> = {
    Unknown: [],
    Running: [],
    Verified: [],
    Failed: [],
    Unverified: [],
    Refused: [],
  };
  for (const row of rows) {
    const line = Math.max(0, row.Line - 1);
    const column = Math.max(0, row.Column - 1);
    const range = new vscode.Range(line, column, line, column);
    const hover = new vscode.MarkdownString(
      row.ShortMessage ? `**${row.State}** — ${row.ShortMessage}` : `**${row.State}**`,
    );
    // A failed row with an actual/expected payload offers a command link
    // into the side-by-side diff editor (the trulic.openVerifyDiff command).
    if (
      row.State === "Failed" &&
      (row.Expected !== undefined || row.Actual !== undefined)
    ) {
      // Store the payload in the extension-side map and pass only a small,
      // stable id through the command URI. Embedding the full expected/actual
      // text here would blow the command: URI length limit for exactly the
      // large mismatches this diff editor is meant to handle. The id is keyed
      // by (uri, entry) so a re-render overwrites rather than leaks.
      const id = `${uri}::${row.EntryName}`;
      verifyDiffPayloads.set(id, {
        expected: row.Expected ?? "",
        actual: row.Actual ?? "",
      });
      const args = encodeURIComponent(JSON.stringify([row.EntryName, id]));
      // Trust ONLY the diff command, not the whole markdown body. row.State /
      // row.ShortMessage above are source-derived and could otherwise embed a
      // malicious `command:` link that would execute from a fully-trusted hover.
      hover.isTrusted = { enabledCommands: ["trulic.openVerifyDiff"] };
      hover.appendMarkdown(
        `\n\n[Show expected/actual diff](command:trulic.openVerifyDiff?${args})`,
      );
    }
    groups[row.State].push({ range, hoverMessage: hover });
  }
  for (const [state, decos] of Object.entries(groups) as [
    LiveDecorationState,
    vscode.DecorationOptions[],
  ][]) {
    editor.setDecorations(decorationTypes[state], decos);
  }
}

function handleLiveDecorations(params: LiveDecorationsParams): void {
  liveDecorationsByUri.set(params.Uri, params.Decorations);
  applyDecorationsToVisibleEditors();
}

// -------------------------------------------------------------------------
// Virtual document provider for the side-by-side failure diff editor.
// URI scheme: trulic-verify:/<encoded entry name>/<side>?id=<n>
// The expected/actual payloads are held in an extension-side map keyed by id,
// not embedded in the URI — large actual/expected text would otherwise exceed
// URI length limits and fail to open, which is exactly the complex-mismatch
// case the diff is meant for.
// -------------------------------------------------------------------------

const verifyDiffPayloads = new Map<string, { expected: string; actual: string }>();

class VerifyDiffContentProvider
  implements vscode.TextDocumentContentProvider
{
  private readonly _onDidChange = new vscode.EventEmitter<vscode.Uri>();
  readonly onDidChange = this._onDidChange.event;

  provideTextDocumentContent(uri: vscode.Uri): string {
    const id = new URLSearchParams(uri.query).get("id") ?? "";
    const payload = verifyDiffPayloads.get(id);
    if (payload === undefined) {
      return "";
    }
    if (uri.path.endsWith("/expected")) {
      return payload.expected;
    }
    if (uri.path.endsWith("/actual")) {
      return payload.actual;
    }
    return "";
  }
}

async function openVerifyDiff(entryName: string, id: string): Promise<void> {
  // The payload was stored under `id` when the hover was rendered; the command
  // URI carries only the id, never the (possibly large) text.
  const query = new URLSearchParams({ id }).toString();
  const expectedUri = vscode.Uri.parse(
    `trulic-verify:/${encodeURIComponent(entryName)}/expected?${query}`,
  );
  const actualUri = vscode.Uri.parse(
    `trulic-verify:/${encodeURIComponent(entryName)}/actual?${query}`,
  );
  await vscode.commands.executeCommand(
    "vscode.diff",
    expectedUri,
    actualUri,
    `Verify failure: ${entryName}`,
  );
}

function showObligationDetails(targetFunction: string): void {
  // targetFunction is the module-qualified FQN passed by the CodeLens.
  // Match it exactly — a suffix/endsWith match would mix obligations from
  // different modules whose FQNs share a tail (e.g. Other.M.F vs M.F).
  const shortName = targetFunction.includes(".")
    ? targetFunction.slice(targetFunction.lastIndexOf(".") + 1)
    : targetFunction;
  const rows: LiveDecoration[] = [];
  for (const list of liveDecorationsByUri.values()) {
    for (const row of list) {
      if (row.TargetFunction === targetFunction) {
        rows.push(row);
      }
    }
  }
  if (rows.length === 0) {
    vscode.window.showInformationMessage(
      `No verification results yet for ${shortName}.`,
    );
    return;
  }
  const summary = rows
    .map((r) => `${r.State.padEnd(11)} ${r.EntryName}${r.ShortMessage ? ` — ${r.ShortMessage}` : ""}`)
    .join("\n");
  outputChannel.show(true);
  outputChannel.appendLine(`Verification obligations — ${shortName}:`);
  outputChannel.appendLine(summary);
}

// -------------------------------------------------------------------------
// Language client lifecycle (unchanged from the pre-#276 extension, plus
// the live-decoration wiring on start).
// -------------------------------------------------------------------------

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

async function startClient(c: LanguageClient): Promise<void> {
  await c.start();
  c.onNotification(LIVE_DECORATIONS_METHOD, handleLiveDecorations);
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
  await startClient(client);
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

  decorationTypes = createDecorationTypes(context.extensionUri);
  for (const type of Object.values(decorationTypes))
    context.subscriptions.push(type);

  const diffProvider = new VerifyDiffContentProvider();
  context.subscriptions.push(
    vscode.workspace.registerTextDocumentContentProvider(
      "trulic-verify",
      diffProvider,
    ),
  );

  context.subscriptions.push(
    vscode.commands.registerCommand(
      "trulic.openVerifyDiff",
      (entryName: string, id: string) => openVerifyDiff(entryName, id),
    ),
    vscode.commands.registerCommand(
      "trulic.showObligationDetails",
      (functionName: string) => showObligationDetails(functionName),
    ),
  );

  context.subscriptions.push(
    vscode.window.onDidChangeVisibleTextEditors(() =>
      applyDecorationsToVisibleEditors(),
    ),
  );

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
  await startClient(client);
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
