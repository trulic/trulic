import * as path from "path";
import { execFile } from "child_process";
import { cliExecutable } from "./cli";
import { reviewDecision, Action } from "./decisionReview";
import * as vscode from "vscode";
import { createMarkdownPlugin } from "./markdown";
import {
  LanguageClient,
  LanguageClientOptions,
  ServerOptions,
} from "vscode-languageclient/node";
import {
  ALL_STATES,
  buildDiffUris,
  buildHoverModel,
  decodeLiveDecorations,
  decorationRange,
  diffPayload,
  diffPayloadId,
  LIVE_DECORATIONS_METHOD,
  LiveDecoration,
  LiveDecorationsParams,
  LiveDecorationState,
  obligationSummary,
  OPEN_VERIFY_DIFF_COMMAND,
  resolveDiffContent,
  rowsForTarget,
  shortName,
  STATE_STYLES,
  VERIFY_DIFF_SCHEME,
} from "./liveVerification";
import {
  FIND_REFERENCES_COMMAND,
  groupReferences,
  ReferenceGroup,
  referenceLabel,
  referenceSelection,
  referencesTitle,
  decodeReferences,
  TrulicReference,
  TrulicReferencesResponse,
  TRULIC_REFERENCES_METHOD,
} from "./references";
import {
  promptDecision,
  validateDecisionName,
  EXTRACT_DECISION_PROMPT_COMMAND,
  buildExtractFunctionArgs,
  buildExtractTypeArgs,
  buildMoveArgs,
  EXTRACT_FUNCTION_COMMAND,
  EXTRACT_FUNCTION_PROMPT_COMMAND,
  EXTRACT_TYPE_COMMAND,
  EXTRACT_TYPE_PROMPT_COMMAND,
  MOVE_COMMAND,
  MOVE_PROMPT_COMMAND,
  moveTargetModuleName,
  NEW_MODULE_PICK,
  newModuleUriNextTo,
  validateModuleName,
  validateUpperIdentifier,
} from "./refactorCommands";
import {
  activationErrorMessage,
  INSTALL_INSTRUCTIONS_URL,
} from "./activation";
import {
  decodeExploreResponse,
  EXPLORE_RULE_COMMAND,
  exploreNotification,
  formatExploreOutput,
  TRULIC_EXPLORE_METHOD,
} from "./explore";
import {
  groupDecorationsForExplorer,
  mapStateToTestOutcome,
  summarizeStatusBar,
} from "./testExplorer";

// -------------------------------------------------------------------------
// Live verification — trulic/liveDecorations notification handling
// (ADR-0004). The vscode-free logic lives in ./liveVerification (unit-tested);
// this file is the thin vscode glue: it maps that logic onto setDecorations,
// MarkdownString, virtual documents, and commands.
// -------------------------------------------------------------------------

let client: LanguageClient | undefined;
let outputChannel: vscode.OutputChannel;
let dllWatcher: vscode.FileSystemWatcher | undefined;
let restartDebounce: ReturnType<typeof setTimeout> | undefined;
let languageServerOperation: Promise<void> | undefined;
let deactivating = false;

const liveDecorationsByUri = new Map<string, LiveDecoration[]>();
let decorationTypes: Record<LiveDecorationState, vscode.TextEditorDecorationType>;
let testController: vscode.TestController | undefined;
let statusBarItem: vscode.StatusBarItem | undefined;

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
  const types = {} as Record<LiveDecorationState, vscode.TextEditorDecorationType>;
  for (const state of ALL_STATES) {
    const style = STATE_STYLES[state];
    types[state] = ctorDot(style.color, style.icon);
  }
  return types;
}

function pruneDiffPayloadsForUri(uri: string): void {
  const prefix = `${uri}::`;
  for (const key of verifyDiffPayloads.keys()) {
    if (key.startsWith(prefix)) verifyDiffPayloads.delete(key);
  }
}

function pruneDocumentLiveState(uri: string, fsPath?: string): void {
  liveDecorationsByUri.delete(uri);
  pruneDiffPayloadsForUri(uri);
  testController?.items.delete(`file:${uri}`);
  if (fsPath && fsPath !== uri) {
    liveDecorationsByUri.delete(fsPath);
    pruneDiffPayloadsForUri(fsPath);
    testController?.items.delete(`file:${fsPath}`);
  }
  updateStatusBar();
}

function clearAllLiveState(): void {
  liveDecorationsByUri.clear();
  verifyDiffPayloads.clear();
  testController?.items.replace([]);
  if (decorationTypes) applyDecorationsToVisibleEditors();
  updateStatusBar();
}

function applyDecorationsToVisibleEditors(): void {
  for (const editor of vscode.window.visibleTextEditors ?? []) {
    if (editor.document.languageId !== "trulic") continue;
    applyDecorationsToEditor(editor);
  }
}

function applyDecorationsToEditor(editor: vscode.TextEditor): void {
  const uri = editor.document.uri.toString();
  const fileUri = editor.document.uri.fsPath;
  const rows =
    liveDecorationsByUri.get(uri) ?? liveDecorationsByUri.get(fileUri) ?? [];
  pruneDiffPayloadsForUri(uri);
  const groups = {} as Record<LiveDecorationState, vscode.DecorationOptions[]>;
  for (const state of ALL_STATES) groups[state] = [];
  for (const row of rows) {
    const lineIndex = Math.max(0, row.line - 1);
    const lineLength = lineIndex < editor.document.lineCount
      ? editor.document.lineAt(lineIndex).range.end.character
      : undefined;
    const span = decorationRange(row, lineLength);
    const range = new vscode.Range(
      span.startLine,
      span.startCharacter,
      span.endLine,
      span.endCharacter,
    );

    // All hover content + trust + diff-payload decisions are pure logic in
    // ./liveVerification (unit-tested). Here we only build the MarkdownString
    // and stash the payload for the diff command to resolve by id.
    const model = buildHoverModel(row, uri);
    const hover = new vscode.MarkdownString(model.markdown);
    hover.isTrusted = model.isTrusted;
    const payload = diffPayload(row);
    if (payload !== undefined) {
      verifyDiffPayloads.set(diffPayloadId(uri, row.entryName), payload);
    }
    groups[row.state].push({ range, hoverMessage: hover });
  }
  for (const [state, decos] of Object.entries(groups) as [
    LiveDecorationState,
    vscode.DecorationOptions[],
  ][]) {
    editor.setDecorations(decorationTypes[state], decos);
  }
}

function syncTestExplorerForDocument(uri: string, decorations: readonly LiveDecoration[]): void {
  if (!testController) return;
  const fileId = `file:${uri}`;
  if (decorations.length === 0) {
    testController.items.delete(fileId);
    return;
  }

  const parsedUri = vscode.Uri.parse(uri);
  const fileNode = groupDecorationsForExplorer(uri, decorations);
  const fileItem = testController.createTestItem(fileNode.id, fileNode.label, parsedUri);
  const caseItems: { item: vscode.TestItem; row: LiveDecoration }[] = [];

  for (const targetNode of fileNode.targets) {
    const targetItem = testController.createTestItem(targetNode.id, targetNode.label, parsedUri);
    const targetLine = Math.max(0, targetNode.line - 1);
    targetItem.range = new vscode.Range(targetLine, 0, targetLine, 0);
    for (const caseNode of targetNode.cases) {
      const caseItem = testController.createTestItem(caseNode.id, caseNode.label, parsedUri);
      const span = decorationRange(caseNode.row);
      caseItem.range = new vscode.Range(span.startLine, span.startCharacter, span.endLine, span.endCharacter);
      targetItem.children.add(caseItem);
      caseItems.push({ item: caseItem, row: caseNode.row });
    }
    fileItem.children.add(targetItem);
  }

  testController.items.add(fileItem);

  const run = testController.createTestRun(
    new vscode.TestRunRequest(caseItems.map((c) => c.item)),
    "Trulic Live Verification",
    false,
  );
  try {
    for (const { item, row } of caseItems) {
      const outcome = mapStateToTestOutcome(row);
      switch (outcome.kind) {
        case "passed":
          run.passed(item);
          break;
        case "failed": {
          const message = outcome.expected !== undefined && outcome.actual !== undefined
            ? vscode.TestMessage.diff(outcome.message, outcome.expected, outcome.actual)
            : new vscode.TestMessage(outcome.message);
          if (item.uri && item.range) {
            message.location = new vscode.Location(item.uri, item.range);
          }
          run.failed(item, message);
          break;
        }
        case "errored": {
          const message = new vscode.TestMessage(outcome.message);
          if (item.uri && item.range) {
            message.location = new vscode.Location(item.uri, item.range);
          }
          run.errored(item, message);
          break;
        }
        case "started":
          run.started(item);
          break;
        case "enqueued":
          run.enqueued(item);
          break;
      }
    }
  } finally {
    run.end();
  }
}

function updateStatusBar(): void {
  if (!statusBarItem) return;
  const active = vscode.window.activeTextEditor;
  const activeIsTrulic = active?.document.languageId === "trulic";
  if (!activeIsTrulic && liveDecorationsByUri.size === 0) {
    statusBarItem.hide();
    return;
  }
  const model = summarizeStatusBar(
    liveDecorationsByUri,
    activeIsTrulic ? active.document.uri.toString() : undefined,
  );
  statusBarItem.text = model.text;
  statusBarItem.tooltip = model.tooltip;
  statusBarItem.backgroundColor =
    model.severity === "error"
      ? new vscode.ThemeColor("statusBarItem.errorBackground")
      : model.severity === "warning"
        ? new vscode.ThemeColor("statusBarItem.warningBackground")
        : undefined;
  statusBarItem.show();
}

function handleLiveDecorations(params: LiveDecorationsParams): void {
  if (params.decorations.length === 0) {
    pruneDocumentLiveState(params.uri);
  } else {
    liveDecorationsByUri.set(params.uri, params.decorations);
    syncTestExplorerForDocument(params.uri, params.decorations);
    updateStatusBar();
  }
  applyDecorationsToVisibleEditors();
}

async function exploreRule(uriArg?: string, lineArg?: number, characterArg?: number): Promise<void> {
  if (!client) {
    void vscode.window.showInformationMessage("Trulic Language Server is not running.");
    return;
  }
  const active = vscode.window.activeTextEditor;
  const uri = uriArg ?? (active?.document.languageId === "trulic" ? active.document.uri.toString() : undefined);
  if (!uri) {
    void vscode.window.showInformationMessage("Open a Trulic file to explore a rule.");
    return;
  }
  const line = lineArg ?? active?.selection.active.line ?? 0;
  const character = characterArg ?? active?.selection.active.character ?? 0;

  const raw = await vscode.window.withProgress(
    {
      location: vscode.ProgressLocation.Window,
      title: "Trulic: exploring rule…",
      cancellable: false,
    },
    async () =>
      client!.sendRequest<unknown>(TRULIC_EXPLORE_METHOD, { uri, line, character }),
  );
  const response = decodeExploreResponse(raw);
  if (!response) {
    void vscode.window.showInformationMessage("Place the cursor inside a pure Trulic function to explore it.");
    return;
  }

  outputChannel.appendLine(formatExploreOutput(response));
  const notice = exploreNotification(response);
  const SHOW_OUTPUT = "Show Output";
  const picked = notice.level === "warning"
    ? await vscode.window.showWarningMessage(notice.message, SHOW_OUTPUT)
    : await vscode.window.showInformationMessage(notice.message, SHOW_OUTPUT);
  if (picked === SHOW_OUTPUT) {
    outputChannel.show(true);
  }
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
    return resolveDiffContent(uri.path, uri.query, verifyDiffPayloads);
  }
}

async function openVerifyDiff(entryName: string, id: string): Promise<void> {
  // The payload was stored under `id` when the hover was rendered; the command
  // URI carries only the id, never the (possibly large) text.
  const uris = buildDiffUris(entryName, id);
  await vscode.commands.executeCommand(
    "vscode.diff",
    vscode.Uri.parse(uris.expected),
    vscode.Uri.parse(uris.actual),
    `Verify failure: ${entryName}`,
  );
}

/**
 * The obligation-map CodeLens's click (#204): moves the cursor to the row
 * that covers the function, or to where its next row goes. The server sends
 * LSP coordinates, which are 0-based like vscode.Position.
 */
async function goToObligation(uri: string, line: number, character: number): Promise<void> {
  const document = await vscode.workspace.openTextDocument(vscode.Uri.parse(uri));
  const editor = await vscode.window.showTextDocument(document);
  const position = new vscode.Position(line, character);
  editor.selection = new vscode.Selection(position, position);
  editor.revealRange(new vscode.Range(position, position), vscode.TextEditorRevealType.InCenterIfOutsideViewport);
}

function showObligationDetails(targetFunction: string): void {
  const name = shortName(targetFunction);
  const rows = rowsForTarget(liveDecorationsByUri, targetFunction);
  if (rows.length === 0) {
    vscode.window.showInformationMessage(
      `No verification results yet for ${name}.`,
    );
    return;
  }
  outputChannel.show(true);
  outputChannel.appendLine(`Verification obligations — ${name}:`);
  outputChannel.appendLine(obligationSummary(rows));
}

// -------------------------------------------------------------------------
// Language client lifecycle (unchanged from the pre-#276 extension, plus
// the live-decoration wiring on start).
// -------------------------------------------------------------------------

async function createClient(): Promise<LanguageClient> {
  const config = vscode.workspace.getConfiguration("trulic");
  const lspPath = config.get<string>("lspPath", "trulic");

  const serverOptions: ServerOptions = {
    command: await cliExecutable(lspPath),
    args: ["lsp"],
  };

  // TrulicWatchedFilesHandler dynamically registers **/*.trulic and its companion
  // watchers on the server, so omit static synchronize.fileEvents to avoid duplicates.
  const clientOptions: LanguageClientOptions = {
    documentSelector: [{ scheme: "file", language: "trulic" }],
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
  c.onNotification(LIVE_DECORATIONS_METHOD, (raw: unknown) => {
    const params = decodeLiveDecorations(raw);
    if (params) handleLiveDecorations(params);
    else outputChannel.appendLine("Trulic: ignored a live verification payload of an unknown shape.");
  });
  await c.start();
}

function queueLanguageServerOperation(operation: () => Promise<void>): Promise<void> {
  const pending = (languageServerOperation ?? Promise.resolve())
    .catch(() => {})
    .then(async () => {
      if (!deactivating) await operation();
    });
  languageServerOperation = pending;
  const clearPending = () => {
    if (languageServerOperation === pending) languageServerOperation = undefined;
  };
  void pending.then(clearPending, clearPending);
  return pending;
}

async function createAndStartClient(): Promise<void> {
  setupDllWatcher();
  const startingClient = await createClient();
  client = startingClient;
  try {
    await startClient(startingClient);
  } catch (error) {
    client = undefined;
    await startingClient.dispose();
    throw error;
  }
}

function restartClient(): Promise<void> {
  return queueLanguageServerOperation(async () => {
    outputChannel.appendLine("Restarting Trulic Language Server...");
    clearAllLiveState();
    if (client) {
      await client.stop();
      await client.dispose();
      client = undefined;
    }
    await createAndStartClient();
    outputChannel.appendLine("Trulic Language Server restarted.");
  });
}

function setupDllWatcher(): void {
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
      restartClient().catch((err) =>
        outputChannel.appendLine(`Failed to restart LSP: ${err}`),
      );
    }, 500);
  });

  outputChannel.appendLine(
    `Watching server binary for changes (project: ${serverProject}).`,
  );
}

// -------------------------------------------------------------------------
// Trulic References tree view — grouped by usage kind via trulic/references
// -------------------------------------------------------------------------

type ReferenceTreeNode =
  | { kind: "group"; group: ReferenceGroup }
  | { kind: "reference"; reference: TrulicReference };

class TrulicReferencesProvider implements vscode.TreeDataProvider<ReferenceTreeNode> {
  private readonly emitter = new vscode.EventEmitter<ReferenceTreeNode | undefined>();
  readonly onDidChangeTreeData = this.emitter.event;

  private groups: ReferenceGroup[] = [];
  private title = "";

  setResult(response: TrulicReferencesResponse | null): void {
    this.groups = response ? groupReferences(response) : [];
    this.title = response ? referencesTitle(response) : "";
    this.emitter.fire(undefined);
  }

  get viewTitle(): string {
    return this.title;
  }

  getTreeItem(node: ReferenceTreeNode): vscode.TreeItem {
    if (node.kind === "group") {
      const item = new vscode.TreeItem(
        `${node.group.label} (${node.group.references.length})`,
        vscode.TreeItemCollapsibleState.Expanded,
      );
      item.contextValue = "trulicReferenceGroup";
      return item;
    }

    const reference = node.reference;
    const selection = referenceSelection(reference);
    const item = new vscode.TreeItem(
      referenceLabel(reference),
      vscode.TreeItemCollapsibleState.None,
    );
    item.command = {
      command: "vscode.open",
      title: "Open",
      arguments: [
        vscode.Uri.parse(reference.uri),
        {
          selection: new vscode.Range(
            selection.line,
            selection.start,
            selection.line,
            selection.end,
          ),
        },
      ],
    };
    return item;
  }

  getChildren(node?: ReferenceTreeNode): ReferenceTreeNode[] {
    if (!node) {
      return this.groups.map((group) => ({ kind: "group", group }) as ReferenceTreeNode);
    }
    if (node.kind === "group") {
      return node.group.references.map(
        (reference) => ({ kind: "reference", reference }) as ReferenceTreeNode,
      );
    }
    return [];
  }
}

async function findAllReferences(
  provider: TrulicReferencesProvider,
  treeView: vscode.TreeView<ReferenceTreeNode>,
): Promise<void> {
  const editor = vscode.window.activeTextEditor;
  if (!editor || editor.document.languageId !== "trulic" || !client) return;

  const response = decodeReferences(await client.sendRequest<unknown>(
    TRULIC_REFERENCES_METHOD,
    {
      uri: editor.document.uri.toString(),
      line: editor.selection.active.line,
      character: editor.selection.active.character,
    },
  ));

  provider.setResult(response);
  if (response) {
    treeView.title = provider.viewTitle;
    // The view's `when` clause keys off this context so results stay visible
    // even when the user switches to a non-Trulic editor
    await vscode.commands.executeCommand("setContext", "trulicReferences.hasResults", true);
    await vscode.commands.executeCommand("trulicReferences.focus");
  } else {
    // Clear stale results from a previous query
    treeView.title = "Trulic References";
    await vscode.commands.executeCommand("setContext", "trulicReferences.hasResults", false);
    void vscode.window.showInformationMessage("No Trulic symbol at the cursor.");
  }
}

// -------------------------------------------------------------------------
// Refactor prompt commands: gather names / targets, then call the server
// -------------------------------------------------------------------------

async function promptExtractType(uri: string, line: number, character: number): Promise<void> {
  const name = await vscode.window.showInputBox({
    prompt: "Name for the extracted type alias",
    validateInput: validateUpperIdentifier,
  });
  if (!name) return;
  await vscode.commands.executeCommand(
    EXTRACT_TYPE_COMMAND,
    ...buildExtractTypeArgs(uri, line, character, name),
  );
}

async function promptExtractFunction(
  uri: string,
  startLine: number,
  startCharacter: number,
  endLine: number,
  endCharacter: number,
): Promise<void> {
  const name = await vscode.window.showInputBox({
    prompt: "Name for the extracted function",
    validateInput: validateUpperIdentifier,
  });
  if (!name) return;
  await vscode.commands.executeCommand(
    EXTRACT_FUNCTION_COMMAND,
    ...buildExtractFunctionArgs(uri, startLine, startCharacter, endLine, endCharacter, name),
  );
}

async function promptMove(uri: string, line: number, character: number): Promise<void> {
  // Gather candidate target modules from the workspace's .trulic files.
  // Raw byte reads: opening TextDocuments for every file would be slow in
  // large workspaces and churn the editor's document lifecycle.
  const files = await vscode.workspace.findFiles("**/*.trulic");
  const moduleNames = new Set<string>();
  const decoder = new TextDecoder();
  await Promise.all(
    files.map(async (file) => {
      try {
        const bytes = await vscode.workspace.fs.readFile(file);
        // Extern modules are excluded: the server refuses moves into them
        const name = moveTargetModuleName(decoder.decode(bytes));
        if (name) moduleNames.add(name);
      } catch {
        // Unreadable files just don't contribute a module name
      }
    }),
  );

  const picks = [...[...moduleNames].sort(), NEW_MODULE_PICK];
  const picked = await vscode.window.showQuickPick(picks, {
    placeHolder: "Move declaration to module…",
  });
  if (!picked) return;

  if (picked === NEW_MODULE_PICK) {
    const newModule = await vscode.window.showInputBox({
      prompt: "Name for the new module (e.g. Acme.Shipping)",
      validateInput: validateModuleName,
    });
    if (!newModule) return;
    const newUri = newModuleUriNextTo(uri, newModule);
    await vscode.commands.executeCommand(
      MOVE_COMMAND,
      ...buildMoveArgs(uri, line, character, newModule, newUri),
    );
    return;
  }

  await vscode.commands.executeCommand(
    MOVE_COMMAND,
    ...buildMoveArgs(uri, line, character, picked),
  );
}

async function decisionCommand(action: Action) {
  const uri = vscode.window.activeTextEditor?.document.uri ?? vscode.workspace.workspaceFolders?.[0]?.uri;
  if (!uri || uri.scheme !== "file" || !vscode.workspace.isTrusted) {
    await vscode.window.showErrorMessage("Open a trusted local Trulic project.");
    return;
  }
  const cwd = vscode.window.activeTextEditor ? path.dirname(uri.fsPath) : uri.fsPath;
  try {
    const config = vscode.workspace.getConfiguration("trulic", uri);
    const cli = await cliExecutable(config.get<string>("lspPath", "trulic"));
    const recorded = await reviewDecision(action, {
      run(args) {
        if (vscode.workspace.textDocuments.some(doc => doc.isDirty && doc.uri.scheme === "file"))
          throw new Error("Save changes before you review a decision.");
        return new Promise((resolve, reject) => {
          execFile(cli, ["decisions", ...args, "--json"], {cwd, windowsHide: true, maxBuffer: 16 * 1024 * 1024},
            (error, stdout) => {
              try {
                const result = JSON.parse(stdout);
                if (result.error || error && !result.changes) reject(new Error(result.error ?? "Check project diagnostics."));
                else resolve(result);
              } catch {
                reject(new Error("Cannot read the decision report. Check the Trulic CLI path and version."));
              }
            });
        });
      },
      choose: items => vscode.window.showQuickPick(items, {matchOnDetail: true, title: "Select one decision target or change"}),
      ask: prompt => vscode.window.showInputBox({prompt, ignoreFocusOut: true}),
      confirm: async (detail, button) => await vscode.window.showWarningMessage(
        "Record this decision review?", {modal: true, detail}, button) === button,
    });
    if (recorded) await vscode.window.showInformationMessage("Trulic recorded the decision change.");
  } catch (error) {
    await vscode.window.showErrorMessage(error instanceof Error ? error.message : "Decision review failed.");
  }
}

export async function activate(
  context: vscode.ExtensionContext,
) {
  const markdown = await createMarkdownPlugin(context.extensionPath);
  context.subscriptions.push(markdown,
    vscode.commands.registerCommand("trulic.reviewDecision", () => decisionCommand("review")),
    vscode.commands.registerCommand("trulic.acknowledgeDecision", () => decisionCommand("acknowledge")),
  );
  outputChannel = vscode.window.createOutputChannel("Trulic");
  context.subscriptions.push(outputChannel);

  decorationTypes = createDecorationTypes(context.extensionUri);
  for (const type of Object.values(decorationTypes))
    context.subscriptions.push(type);

  testController = vscode.tests.createTestController("trulicVerify", "Trulic Verification");
  context.subscriptions.push(testController);
  testController.createRunProfile(
    "Live Verification",
    vscode.TestRunProfileKind.Run,
    (request) => {
      // Live verification updates continuously from the LSP; re-sync the latest
      // verdicts for the requested files (or all tracked files).
      const uris = new Set<string>();
      if (request.include && request.include.length > 0) {
        for (const item of request.include) {
          if (item.uri) uris.add(item.uri.toString());
        }
      } else {
        for (const uri of liveDecorationsByUri.keys()) uris.add(uri);
      }
      for (const uri of uris) {
        syncTestExplorerForDocument(uri, liveDecorationsByUri.get(uri) ?? []);
      }
    },
    true,
  );

  statusBarItem = vscode.window.createStatusBarItem(vscode.StatusBarAlignment.Left, 100);
  statusBarItem.command = "workbench.view.testing.focus";
  context.subscriptions.push(statusBarItem);
  updateStatusBar();

  const diffProvider = new VerifyDiffContentProvider();
  context.subscriptions.push(
    vscode.workspace.registerTextDocumentContentProvider(
      VERIFY_DIFF_SCHEME,
      diffProvider,
    ),
  );

  context.subscriptions.push(
    vscode.commands.registerCommand(
      OPEN_VERIFY_DIFF_COMMAND,
      (entryName: string, id: string) => openVerifyDiff(entryName, id),
    ),
    vscode.commands.registerCommand(
      "trulic.showObligationDetails",
      (functionName: string) => showObligationDetails(functionName),
    ),
    vscode.commands.registerCommand(
      "trulic.goToObligation",
      (uri: string, line: number, character: number) =>
        goToObligation(uri, line, character).catch((err) =>
          outputChannel.appendLine(`Go to obligation failed: ${err}`),
        ),
    ),
    vscode.commands.registerCommand(
      EXPLORE_RULE_COMMAND,
      (uri?: string, line?: number, character?: number) =>
        exploreRule(uri, line, character).catch((err) =>
          outputChannel.appendLine(`Explore rule failed: ${err}`),
        ),
    ),
  );

  context.subscriptions.push(
    vscode.window.onDidChangeVisibleTextEditors(() =>
      applyDecorationsToVisibleEditors(),
    ),
    vscode.window.onDidChangeActiveTextEditor(() => updateStatusBar()),
    vscode.workspace.onDidCloseTextDocument((document) => {
      if (document.languageId !== "trulic") return;
      pruneDocumentLiveState(document.uri.toString(), document.uri.fsPath);
    }),
  );

  const restartCommand = vscode.commands.registerCommand(
    "trulic.restartLsp",
    () =>
      restartClient().catch((err) =>
        outputChannel.appendLine(`Failed to restart LSP: ${err}`),
      ),
  );
  context.subscriptions.push(restartCommand);

  // Trulic References tree view (grouped by usage kind)
  const referencesProvider = new TrulicReferencesProvider();
  const referencesTree = vscode.window.createTreeView("trulicReferences", {
    treeDataProvider: referencesProvider,
  });
  context.subscriptions.push(referencesTree);
  context.subscriptions.push(
    vscode.commands.registerCommand(FIND_REFERENCES_COMMAND, () =>
      findAllReferences(referencesProvider, referencesTree).catch((err) =>
        outputChannel.appendLine(`Find references failed: ${err}`),
      ),
    ),
  );

  // Refactor prompt commands (invoked by server code actions)
  context.subscriptions.push(
    vscode.commands.registerCommand(
      EXTRACT_DECISION_PROMPT_COMMAND,
      (uri: string, line: number, character: number, version: number | null, next: string) =>
        promptDecision(uri, line, character, version, next,
          value => vscode.window.showInputBox({
            prompt: "Number or name for the decision record",
            value,
            validateInput: validateDecisionName,
          }),
          vscode.commands.executeCommand,
        ).catch(err => outputChannel.appendLine(`Extract decision failed: ${err}`)),
    ),
    vscode.commands.registerCommand(
      EXTRACT_TYPE_PROMPT_COMMAND,
      (uri: string, line: number, character: number) =>
        promptExtractType(uri, line, character).catch((err) =>
          outputChannel.appendLine(`Extract type failed: ${err}`),
        ),
    ),
    vscode.commands.registerCommand(
      EXTRACT_FUNCTION_PROMPT_COMMAND,
      (uri: string, startLine: number, startCharacter: number, endLine: number, endCharacter: number) =>
        promptExtractFunction(uri, startLine, startCharacter, endLine, endCharacter).catch((err) =>
          outputChannel.appendLine(`Extract function failed: ${err}`),
        ),
    ),
    vscode.commands.registerCommand(
      MOVE_PROMPT_COMMAND,
      (uri: string, line: number, character: number) =>
        promptMove(uri, line, character).catch((err) =>
          outputChannel.appendLine(`Move declaration failed: ${err}`),
        ),
    ),
  );

  const configWatcher = vscode.workspace.onDidChangeConfiguration((e) => {
    if (e.affectsConfiguration("trulic.lspPath")) {
      if (client || languageServerOperation) {
        restartClient().catch((err) =>
          outputChannel.appendLine(`Failed to restart LSP: ${err}`),
        );
      } else if (
        !deactivating &&
        vscode.workspace.textDocuments.some((doc) => doc.languageId === "trulic")
      ) {
        void queueLanguageServerOperation(() => startLanguageServer());
      }
    }
    if ((client || languageServerOperation) && e.affectsConfiguration("trulic.dev")) {
      setupDllWatcher();
    }
  });
  context.subscriptions.push(configWatcher);

  const startForDocument = (document: vscode.TextDocument) => {
    if (document.languageId !== "trulic" || client || languageServerOperation || deactivating) return;
    return queueLanguageServerOperation(() => startLanguageServer());
  };
  context.subscriptions.push(vscode.workspace.onDidOpenTextDocument(startForDocument));
  for (const document of vscode.workspace.textDocuments) {
    await startForDocument(document);
  }
  return markdown;
}

async function startLanguageServer(): Promise<void> {
  try {
    await createAndStartClient();
    outputChannel.appendLine("Trulic Language Server started.");
  } catch (err) {
    // The CLI missing from PATH (spawn ENOENT) is the common first-run state;
    // degrade with an actionable message instead of a raw activation failure
    // (#484).
    const lspPath = vscode.workspace
      .getConfiguration("trulic")
      .get<string>("lspPath", "trulic");
    const message = activationErrorMessage(err, lspPath);
    outputChannel.appendLine(message);
    void showActivationError(message);
  }
}

async function showActivationError(message: string): Promise<void> {
  const OPEN_SETTINGS = "Open Settings";
  const INSTALL = "Install Instructions";
  const choice = await vscode.window.showErrorMessage(
    message,
    OPEN_SETTINGS,
    INSTALL,
  );
  if (choice === OPEN_SETTINGS) {
    await vscode.commands.executeCommand(
      "workbench.action.openSettings",
      "trulic.lspPath",
    );
  } else if (choice === INSTALL) {
    await vscode.env.openExternal(vscode.Uri.parse(INSTALL_INSTRUCTIONS_URL));
  }
}

export async function deactivate(): Promise<void> {
  deactivating = true;
  if (restartDebounce) {
    clearTimeout(restartDebounce);
  }
  dllWatcher?.dispose();
  await languageServerOperation?.catch(() => {});
  clearAllLiveState();
  if (client) {
    await client.stop();
    await client.dispose();
    client = undefined;
  }
}
