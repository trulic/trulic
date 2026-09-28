import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";

const mocks = vi.hoisted(() => {
  const disposable = () => ({ dispose: vi.fn() });
  return {
    disposable,
    openDocument: undefined as undefined | ((doc: { languageId: string }) => Promise<void> | undefined),
    documents: [] as { languageId: string }[],
    commands: new Map<string, () => Promise<void>>(),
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
    constructor() { mocks.created(); }
    start = mocks.start;
    stop = mocks.stop;
    dispose = mocks.dispose;
    onNotification = vi.fn();
  },
}));
vi.mock("vscode", () => ({
  Uri: { joinPath: vi.fn() },
  EventEmitter: class { event = vi.fn(); },
  window: {
    createOutputChannel: () => ({ ...mocks.disposable(), appendLine: vi.fn() }),
    createTextEditorDecorationType: mocks.disposable,
    onDidChangeVisibleTextEditors: mocks.disposable,
    createTreeView: mocks.disposable,
    showErrorMessage: vi.fn(),
  },
  commands: { registerCommand: (name: string, callback: () => Promise<void>) => {
    mocks.commands.set(name, callback);
    return mocks.disposable();
  } },
  workspace: {
    get textDocuments() { return mocks.documents; },
    getConfiguration: () => ({ get: (_name: string, fallback: unknown) => fallback }),
    createFileSystemWatcher: mocks.disposable,
    registerTextDocumentContentProvider: mocks.disposable,
    onDidChangeConfiguration: mocks.disposable,
    onDidOpenTextDocument: (callback: typeof mocks.openDocument) => {
      mocks.openDocument = callback;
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
});
