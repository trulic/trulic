import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";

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
    constructor(_id: string, _name: string, _serverOptions: unknown, clientOptions: Record<string, unknown>) {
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
  Uri: { joinPath: vi.fn() },
  Range: class { constructor(public a: number, public b: number, public c: number, public d: number) {} },
  MarkdownString: class { isTrusted: unknown; constructor(public value: string) {} },
  EventEmitter: class { event = vi.fn(); },
  window: {
    visibleTextEditors: [] as unknown[],
    createOutputChannel: () => ({ ...mocks.disposable(), appendLine: vi.fn() }),
    createTextEditorDecorationType: mocks.disposable,
    onDidChangeVisibleTextEditors: mocks.disposable,
    createTreeView: mocks.disposable,
    showErrorMessage: vi.fn(),
    showInformationMessage: vi.fn(),
  },
  commands: { registerCommand: (name: string, callback: (...args: unknown[]) => Promise<void>) => {
    mocks.commands.set(name, callback);
    return mocks.disposable();
  } },
  workspace: {
    get textDocuments() { return mocks.documents; },
    getConfiguration: () => ({ get: (_name: string, fallback: unknown) => fallback }),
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

describe("Markdown activation", () => {
  beforeEach(() => {
    vi.resetModules();
    vi.clearAllMocks();
    mocks.documents = [{ languageId: "markdown" }];
    mocks.commands.clear();
    mocks.callOrder = [];
    mocks.clientOptions = undefined;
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

  it("starts the LSP when trulic.lspPath changes after an initial ENOENT failure", async () => {
    mocks.documents.push({ languageId: "trulic" });
    mocks.start.mockRejectedValueOnce(new Error("spawn ENOENT"));
    await activate();
    expect(mocks.start).toHaveBeenCalledTimes(1);

    mocks.changeConfig!({ affectsConfiguration: (section) => section === "trulic.lspPath" });
    await new Promise((resolve) => setTimeout(resolve, 0));
    expect(mocks.start).toHaveBeenCalledTimes(2);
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
