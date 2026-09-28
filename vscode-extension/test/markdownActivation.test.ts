import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";

const mocks = vi.hoisted(() => {
  const disposable = () => ({ dispose: vi.fn() });
  return {
    disposable,
    openDocument: undefined as undefined | ((doc: { languageId: string }) => void),
    documents: [] as { languageId: string }[],
    start: vi.fn(async () => {}),
    stop: vi.fn(async () => {}),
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
    dispose = vi.fn();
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
  commands: { registerCommand: mocks.disposable },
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

  it("returns the Markdown API without a language server", async () => {
    const { api } = await activate();
    expect(api).toBe(mocks.plugin);
    expect(mocks.created).not.toHaveBeenCalled();
    mocks.openDocument!({ languageId: "plaintext" });
    expect(mocks.created).not.toHaveBeenCalled();
  });

  it("starts once when Trulic opens after Markdown", async () => {
    await activate();
    mocks.openDocument!({ languageId: "trulic" });
    mocks.openDocument!({ languageId: "trulic" });
    expect(mocks.created).toHaveBeenCalledTimes(1);
    expect(mocks.start).toHaveBeenCalledTimes(1);
  });

  it("starts for an existing Trulic document", async () => {
    mocks.documents.push({ languageId: "trulic" });
    await activate();
    expect(mocks.start).toHaveBeenCalledTimes(1);
  });

  it("waits for an in-flight start before stopping", async () => {
    let release!: () => void;
    mocks.start.mockImplementation(() => new Promise<void>(resolve => { release = resolve; }));
    const { deactivate } = await activate();
    mocks.openDocument!({ languageId: "trulic" });
    const stopped = deactivate();
    expect(mocks.stop).not.toHaveBeenCalled();
    release();
    await stopped;
    expect(mocks.stop).toHaveBeenCalledTimes(1);
  });
});
