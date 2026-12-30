import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import { spawn } from "node:child_process";
import { once } from "node:events";
import { mkdtempSync, readFileSync, rmSync, writeFileSync } from "node:fs";
import { tmpdir } from "node:os";
import { delimiter, dirname, join } from "node:path";
import { pathToFileURL } from "node:url";
import { createMessageConnection, StreamMessageReader, StreamMessageWriter } from "vscode-jsonrpc/node";

const mocks = vi.hoisted(() => {
  const disposable = () => ({ dispose: vi.fn() });
  return {
    disposable,
    openDocument: undefined as undefined | ((doc: { languageId: string }) => Promise<void> | undefined),
    closeDocument: undefined as undefined | ((doc: { languageId: string; uri: { toString: () => string; fsPath: string } }) => void),
    changeConfig: undefined as undefined | ((e: { affectsConfiguration: (s: string) => boolean }) => void),
    documents: [] as { languageId: string }[],
    commands: new Map<string, (...args: unknown[]) => Promise<void>>(),
    callOrder: [] as string[],
    clientOptions: undefined as Record<string, unknown> | undefined,
    serverOptions: undefined as { command: string; args: string[] } | undefined,
    lspPath: undefined as string | undefined,
    workspaceFolder: undefined as string | undefined,
    notificationHandler: undefined as undefined | ((params: unknown) => void),
    diffProvider: undefined as undefined | { provideTextDocumentContent: (uri: { path: string; query: string }) => string },
    start: vi.fn(async () => {}),
    stop: vi.fn(async () => {}),
    dispose: vi.fn(async () => {}),
    created: vi.fn(),
    plugin: { extendMarkdownIt: vi.fn((md) => md), dispose: vi.fn() },
  };
});

vi.mock("../src/markdown", () => ({ createMarkdownPlugin: async () => mocks.plugin }));
vi.mock("vscode-languageclient/node", () => ({
  LanguageClient: class {
    constructor(_id: string, _name: string, serverOptions: typeof mocks.serverOptions, clientOptions: Record<string, unknown>) {
      mocks.serverOptions = serverOptions;
      mocks.clientOptions = clientOptions;
      mocks.created();
    }
    start = (...args: unknown[]) => {
      mocks.callOrder.push("start");
      return mocks.start(...args);
    };
    stop = mocks.stop;
    dispose = mocks.dispose;
    onNotification = vi.fn((method: string, handler: (params: unknown) => void) => {
      mocks.callOrder.push(`onNotification:${method}`);
      mocks.notificationHandler = handler;
    });
  },
}));
vi.mock("vscode", () => ({
  Uri: { joinPath: vi.fn(), parse: vi.fn((s: string) => ({ toString: () => s })) },
  Range: class { constructor(public a: number, public b: number, public c: number, public d: number) {} },
  Location: class { constructor(public uri: unknown, public range: unknown) {} },
  MarkdownString: class { isTrusted: unknown; constructor(public value: string) {} },
  EventEmitter: class { event = vi.fn(); },
  ThemeColor: class { constructor(public id: string) {} },
  StatusBarAlignment: { Left: 1, Right: 2 },
  ProgressLocation: { Window: 10, Notification: 15 },
  TestRunProfileKind: { Run: 1 },
  TestRunRequest: class { constructor(public include?: unknown[]) {} },
  TestMessage: class {
    location?: unknown;
    constructor(public message: string) {}
    static diff(message: string, expected: string, actual: string) {
      return { message, expected, actual };
    }
  },
  tests: {
    createTestController: () => ({
      ...mocks.disposable(),
      items: { add: vi.fn(), delete: vi.fn(), replace: vi.fn() },
      createTestItem: (id: string, label: string, uri?: unknown) => ({
        id,
        label,
        uri,
        range: undefined as unknown,
        children: { add: vi.fn(), delete: vi.fn(), replace: vi.fn() },
      }),
      createTestRun: () => ({
        passed: vi.fn(),
        failed: vi.fn(),
        errored: vi.fn(),
        started: vi.fn(),
        enqueued: vi.fn(),
        end: vi.fn(),
      }),
      createRunProfile: () => mocks.disposable(),
    }),
  },
  window: {
    visibleTextEditors: [] as unknown[],
    activeTextEditor: undefined as unknown,
    createOutputChannel: () => ({ ...mocks.disposable(), appendLine: vi.fn() }),
    createTextEditorDecorationType: mocks.disposable,
    createStatusBarItem: () => ({
      ...mocks.disposable(),
      text: "",
      tooltip: "",
      command: undefined as string | undefined,
      backgroundColor: undefined as unknown,
      show: vi.fn(),
      hide: vi.fn(),
    }),
    onDidChangeVisibleTextEditors: mocks.disposable,
    onDidChangeActiveTextEditor: mocks.disposable,
    createTreeView: mocks.disposable,
    showErrorMessage: vi.fn(),
    showWarningMessage: vi.fn(),
    showQuickPick: vi.fn(),
    showInputBox: vi.fn(),
    showInformationMessage: vi.fn(),
    withProgress: vi.fn((_opts: unknown, task: () => unknown) => task()),
  },
  commands: { registerCommand: (name: string, callback: (...args: unknown[]) => Promise<void>) => {
    mocks.commands.set(name, callback);
    return mocks.disposable();
  } },
  workspace: {
    get textDocuments() { return mocks.documents; },
    isTrusted: true,
    get workspaceFolders() {
      return mocks.workspaceFolder ? [{ uri: { scheme: "file", fsPath: mocks.workspaceFolder } }] : [];
    },
    getConfiguration: () => ({ get: (name: string, fallback: unknown) => name === "lspPath" ? mocks.lspPath ?? fallback : fallback }),
    createFileSystemWatcher: mocks.disposable,
    registerTextDocumentContentProvider: (_scheme: string, provider: typeof mocks.diffProvider) => {
      mocks.diffProvider = provider;
      return mocks.disposable();
    },
    onDidChangeConfiguration: (callback: typeof mocks.changeConfig) => {
      mocks.changeConfig = callback;
      return mocks.disposable();
    },
    onDidOpenTextDocument: (callback: typeof mocks.openDocument) => {
      mocks.openDocument = callback;
      return mocks.disposable();
    },
    onDidCloseTextDocument: (callback: typeof mocks.closeDocument) => {
      mocks.closeDocument = callback;
      return mocks.disposable();
    },
  },
}));

describe("Extension activation", () => {
  beforeEach(() => {
    vi.resetModules();
    vi.clearAllMocks();
    mocks.documents = [{ languageId: "markdown" }];
    mocks.commands.clear();
    mocks.callOrder = [];
    mocks.clientOptions = undefined;
    mocks.serverOptions = undefined;
    mocks.lspPath = undefined;
    mocks.workspaceFolder = undefined;
    mocks.notificationHandler = undefined;
    mocks.diffProvider = undefined;
    mocks.start.mockImplementation(async () => {});
  });
  afterEach(async () => { await (await import("../src/extension")).deactivate(); });

  async function activate() {
    const extension = await import("../src/extension");
    const api = await extension.activate({
      extensionPath: process.cwd(), subscriptions: [], extensionUri: {} as never,
    } as never);
    return { ...extension, api };
  }

  function gateNextStart() {
    let enter!: () => void;
    let release!: () => void;
    const entered = new Promise<void>(resolve => { enter = resolve; });
    const released = new Promise<void>(resolve => { release = resolve; });
    mocks.start.mockImplementationOnce(() => { enter(); return released; });
    return { entered, release };
  }

  it("returns the Markdown API without a language server", async () => {
    const { api } = await activate();
    expect(api).toBe(mocks.plugin);
    expect(mocks.created).not.toHaveBeenCalled();
    mocks.openDocument!({ languageId: "plaintext" });
    expect(mocks.created).not.toHaveBeenCalled();
  });

  it("starts once when Trulic opens after Markdown", async () => {
    await activate();
    const gate = gateNextStart();
    mocks.openDocument!({ languageId: "trulic" });
    mocks.openDocument!({ languageId: "trulic" });
    await gate.entered;
    gate.release();
    expect(mocks.created).toHaveBeenCalledTimes(1);
    expect(mocks.start).toHaveBeenCalledTimes(1);
  });

  it("starts for an existing Trulic document", async () => {
    mocks.documents.push({ languageId: "trulic" });
    await activate();
    expect(mocks.start).toHaveBeenCalledTimes(1);
  });

  describe.runIf(process.env.TRULIC_TEST_CLI)("installed CLI", () => {
    let cwd: string;
    beforeEach(() => {
      cwd = mkdtempSync(join(tmpdir(), "Trulic project "));
      writeFileSync(join(cwd, "trulic.json"), "{}");
      writeFileSync(join(cwd, "Orders.trulic"), `module Orders
pure Refund(days: Integer): Boolean {
    return days <= 14 [#Window]
    verify "boundary" {
        (14) == true
        (15) == false
    }
}
[#Window]: "How long?" {
    decision "Fourteen days."
    date "2026-10-12"
    because "Contract"
}
`);
    });
    afterEach(() => {
      vi.unstubAllEnvs();
      rmSync(cwd, { recursive: true, force: true });
    });

    it.runIf(process.platform === "win32")("prefers an earlier native install on PATH", async () => {
      const native = join(cwd, "trulic.exe");
      writeFileSync(native, "");
      vi.stubEnv("PATH", [cwd, dirname(process.env.TRULIC_TEST_CLI!)].join(delimiter));
      mocks.documents.push({ languageId: "trulic" });
      await activate();
      expect(mocks.serverOptions).toEqual({ command: native, args: ["lsp"] });
    });

    it.runIf(process.platform === "win32")("rejects a launcher with extra commands", async () => {
      mocks.lspPath = join(cwd, "trulic.cmd");
      writeFileSync(mocks.lspPath, readFileSync(process.env.TRULIC_TEST_CLI!, "utf8") + "\r\necho extra");
      mocks.documents.push({ languageId: "trulic" });
      await activate();
      expect(mocks.created).not.toHaveBeenCalled();
      const { window } = await import("vscode");
      expect(window.showErrorMessage).toHaveBeenCalledWith(
        `Trulic language server failed to start: Expected a .NET tool launcher at '${mocks.lspPath}'.`,
        "Open Settings", "Install Instructions",
      );
    });

    describe.each(["PATH", "trulic.lspPath"])("via %s", source => {
      beforeEach(() => {
        const cli = process.env.TRULIC_TEST_CLI!;
        if (source === "PATH") vi.stubEnv("PATH", dirname(cli) + delimiter + process.env.PATH);
        else mocks.lspPath = cli;
      });

      it("initializes the language server", async () => {
        mocks.documents.push({ languageId: "trulic" });
        await activate();
        const { command, args } = mocks.serverOptions!;
        const child = spawn(command, args, { cwd });
        await once(child, "spawn");
        const closed = once(child, "close");
        const rpc = createMessageConnection(new StreamMessageReader(child.stdout), new StreamMessageWriter(child.stdin));
        try {
          rpc.listen();
          const result = await rpc.sendRequest("initialize", {
            processId: process.pid, rootUri: pathToFileURL(cwd).href, capabilities: {},
          });
          expect(result).toMatchObject({ capabilities: { textDocumentSync: 1 } });
        } finally {
          rpc.dispose();
          child.kill();
          await closed;
        }
      }, 30000);

      it("records the exact reviewer and comment", async () => {
        await activate();
        const { window } = await import("vscode");
        const reviewer = 'River & "Brook"';
        const comment = "Check %PATH% | (day 14) > day 13!";
        mocks.workspaceFolder = cwd;
        vi.mocked(window.showQuickPick).mockImplementation(async items => items[0]);
        vi.mocked(window.showInputBox).mockResolvedValueOnce(reviewer).mockResolvedValueOnce(comment);
        vi.mocked(window.showWarningMessage).mockResolvedValueOnce("Approve Target");
        await mocks.commands.get("trulic.reviewDecision")!();
        expect(window.showErrorMessage).not.toHaveBeenCalled();
        const { reviews } = JSON.parse(readFileSync(join(cwd, "Orders.decisions.json"), "utf8"));
        expect(reviews).toMatchObject([{ reviewer, comment }]);
      }, 30000);
    });
  });

  it("disposes a failed start and retries when another Trulic document opens", async () => {
    mocks.documents.push({ languageId: "trulic" });
    mocks.start.mockRejectedValueOnce(new Error("spawn ENOENT"));
    const { api } = await activate();
    expect(api).toBe(mocks.plugin);
    expect(mocks.dispose).toHaveBeenCalledTimes(1);
    await mocks.openDocument!({ languageId: "trulic" });
    expect(mocks.created).toHaveBeenCalledTimes(2);
    expect(mocks.start).toHaveBeenCalledTimes(2);
  });

  it("retries a failed manual restart when a Trulic document opens", async () => {
    await activate();
    mocks.start.mockRejectedValueOnce(new Error("spawn ENOENT"));
    await mocks.commands.get("trulic.restartLsp")!();
    expect(mocks.dispose).toHaveBeenCalledTimes(1);
    await mocks.openDocument!({ languageId: "trulic" });
    expect(mocks.created).toHaveBeenCalledTimes(2);
    expect(mocks.start).toHaveBeenCalledTimes(2);
  });

  it("waits for an in-flight start before stopping", async () => {
    const gate = gateNextStart();
    const { deactivate } = await activate();
    mocks.openDocument!({ languageId: "trulic" });
    await gate.entered;
    try {
      const stopped = deactivate();
      expect(mocks.stop).not.toHaveBeenCalled();
      gate.release();
      await stopped;
    } finally { gate.release(); }
    expect(mocks.stop).toHaveBeenCalledTimes(1);
  });

  it("waits for a manual restart with no Trulic document before stopping", async () => {
    const { deactivate } = await activate();
    const gate = gateNextStart();
    const restarted = mocks.commands.get("trulic.restartLsp")!();
    await gate.entered;
    try {
      const stopped = deactivate();
      await Promise.resolve();
      expect(mocks.stop).not.toHaveBeenCalled();
      gate.release();
      await Promise.all([restarted, stopped]);
    } finally { gate.release(); }
    expect(mocks.stop).toHaveBeenCalledTimes(1);
  });

  it("queues a manual restart behind a document-triggered start", async () => {
    await activate();
    const gate = gateNextStart();
    mocks.openDocument!({ languageId: "trulic" });
    await gate.entered;
    try {
      const restarted = mocks.commands.get("trulic.restartLsp")!();
      expect(mocks.stop).not.toHaveBeenCalled();
      gate.release();
      await restarted;
    } finally { gate.release(); }
    expect(mocks.start).toHaveBeenCalledTimes(2);
    expect(mocks.stop).toHaveBeenCalledTimes(1);
  });

  it("skips a queued restart when shutdown begins", async () => {
    const { deactivate } = await activate();
    const gate = gateNextStart();
    mocks.openDocument!({ languageId: "trulic" });
    await gate.entered;
    try {
      const restarted = mocks.commands.get("trulic.restartLsp")!();
      const stopped = deactivate();
      gate.release();
      await Promise.all([restarted, stopped]);
    } finally { gate.release(); }
    expect(mocks.start).toHaveBeenCalledTimes(1);
    expect(mocks.stop).toHaveBeenCalledTimes(1);
  });

  it("registers live-decorations notification before starting the client and omits duplicate fileEvents", async () => {
    mocks.documents.push({ languageId: "trulic" });
    await activate();
    expect(mocks.callOrder).toEqual(["onNotification:trulic/liveDecorations", "start"]);
    expect(mocks.clientOptions?.synchronize).toBeUndefined();
  });

  it("stops the first server when trulic.lspPath changes during CLI lookup", async () => {
    const lookup = Promise.withResolvers<string>();
    const entered = Promise.withResolvers<void>();
    const cli = await import("../src/cli");
    const resolve = vi.spyOn(cli, "cliExecutable").mockImplementationOnce(() => {
      entered.resolve();
      return lookup.promise;
    });
    await activate();
    const doc = { languageId: "trulic" };
    mocks.documents.push(doc);
    mocks.openDocument!(doc);
    await entered.promise;
    mocks.lspPath = "replacement.exe";
    mocks.changeConfig!({ affectsConfiguration: section => section === "trulic.lspPath" });
    lookup.resolve("original.exe");
    await vi.waitFor(() => expect(mocks.start).toHaveBeenCalledTimes(2));
    resolve.mockRestore();
    expect(mocks.stop).toHaveBeenCalledTimes(1);
    expect(mocks.dispose).toHaveBeenCalledTimes(1);
    expect(mocks.serverOptions?.command).toBe("replacement.exe");
  });

  it("starts the LSP when trulic.lspPath changes after an initial ENOENT failure", async () => {
    mocks.documents.push({ languageId: "trulic" });
    mocks.start.mockRejectedValueOnce(new Error("spawn ENOENT"));
    await activate();
    expect(mocks.start).toHaveBeenCalledTimes(1);

    mocks.changeConfig!({ affectsConfiguration: (section) => section === "trulic.lspPath" });
    await vi.waitFor(() => expect(mocks.start).toHaveBeenCalledTimes(2));
  });

  it("prunes cached live decorations when a Trulic document closes", async () => {
    mocks.documents.push({ languageId: "trulic" });
    await activate();
    const uri = "file:///sample.trulic";
    mocks.notificationHandler!({
      Uri: uri,
      Decorations: [
        {
          EntryName: "Row1",
          TargetFunction: "Sample.Fn",
          Line: 1,
          Column: 1,
          State: "Failed",
          Expected: "1",
          Actual: "2",
        },
      ],
    });
    mocks.closeDocument!({
      languageId: "trulic",
      uri: { toString: () => uri, fsPath: "/sample.trulic" },
    });
    const showInfo = (await import("vscode")).window.showInformationMessage as ReturnType<typeof vi.fn>;
    await mocks.commands.get("trulic.showObligationDetails")!("Sample.Fn");
    expect(showInfo).toHaveBeenCalledWith("No verification results yet for Fn.");
  });
});
