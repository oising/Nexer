"use strict";

const test = require("node:test");
const assert = require("node:assert/strict");
const { EventEmitter } = require("node:events");
const Module = require("node:module");
const path = require("node:path");

const children = [];
const editorListeners = new Set();
const documentListeners = new Set();
const subscribe = listeners => listener => {
  listeners.add(listener);
  return { dispose: () => listeners.delete(listener) };
};

class MockEmitter {
  constructor() {
    this.listeners = new Set();
    this.event = subscribe(this.listeners);
  }
  fire(value) { for (const listener of this.listeners) listener(value); }
  dispose() { this.listeners.clear(); }
}

class MockChild extends EventEmitter {
  constructor() {
    super();
    this.messages = [];
    this.killed = false;
    this.stdout = new EventEmitter();
    this.stderr = new EventEmitter();
    this.stdout.setEncoding = () => {};
    this.stderr.setEncoding = () => {};
    this.stdin = new EventEmitter();
    this.stdin.writable = true;
    this.stdin.setDefaultEncoding = () => {};
    this.stdin.write = data => this.messages.push(JSON.parse(data));
    this.stdin.end = data => this.messages.push(JSON.parse(data));
  }
  kill() { this.killed = true; return true; }
  receive(message) { this.stdout.emit("data", `${JSON.stringify(message)}\n`); }
  exit() { this.emit("close", 0, null); }
}

const vscode = {
  EventEmitter: MockEmitter,
  window: { onDidChangeActiveTextEditor: subscribe(editorListeners) },
  workspace: { onDidChangeTextDocument: subscribe(documentListeners) },
  Range: class {
    constructor(startLine, startColumn, endLine, endColumn) {
      Object.assign(this, { startLine, startColumn, endLine, endColumn });
    }
  },
  Diagnostic: class {
    constructor(range, message, severity) { Object.assign(this, { range, message, severity }); }
  },
  DiagnosticSeverity: { Error: 0, Warning: 1 }
};

const originalLoad = Module._load;
let PreviewPseudoterminal;
try {
  Module._load = function (request, ...args) {
    if (request === "vscode") return vscode;
    if (request === "node:fs") return { existsSync: () => true };
    if (request === "node:child_process") return {
      spawn: (command, argv, options) => {
        assert.equal(command, "dotnet");
        assert.deepEqual(argv, [path.resolve("extension", "host", "Nexer.Preview.dll")]);
        assert.equal(options.cwd, "extension");
        const child = new MockChild();
        children.push(child);
        return child;
      }
    };
    return originalLoad.call(this, request, ...args);
  };
  ({ PreviewPseudoterminal } = require("../dist/extension"));
} finally {
  Module._load = originalLoad;
}

function createFixture() {
  const document = {
    languageId: "xaml",
    fileName: "view.xaml",
    uri: { toString: () => "file:///view.xaml" },
    text: "<Window />",
    getText() { return this.text; }
  };
  const output = [];
  const diagnostics = [];
  const collection = {
    clear: () => diagnostics.push("clear"),
    set: (uri, items) => diagnostics.push({ uri: uri.toString(), items })
  };
  const pty = new PreviewPseudoterminal(
    { extensionPath: "extension" },
    { appendLine() {}, append() {} },
    collection,
    document
  );
  pty.onDidWrite(data => output.push(data));
  return { pty, document, output, diagnostics };
}

test("pseudoterminal opens, handles updates and restart replay, and closes cleanly", async () => {
  const { pty, document, output, diagnostics } = createFixture();
  pty.open({ columns: 100, rows: 35 });
  const first = children.at(-1);
  assert.deepEqual(first.messages, [{ type: "hello", protocol: 1 }]);
  first.receive({ type: "ready", protocol: 1 });
  assert.deepEqual(first.messages.slice(1), [
    { type: "resize", columns: 100, rows: 35 },
    { type: "update", version: 1, uri: "file:///view.xaml", text: "<Window />" }
  ]);
  first.receive({ type: "output", data: "\u001b[Hpreview" });
  assert.deepEqual(output, ["\u001b[Hpreview"]);
  pty.handleInput("a");
  pty.setDimensions({ columns: 90, rows: 25 });
  assert.deepEqual(first.messages.slice(-2), [
    { type: "input", data: "a" },
    { type: "resize", columns: 90, rows: 25 }
  ]);
  first.receive({ type: "rendered", version: 1 });
  document.text = "<Window";
  for (const listener of documentListeners) listener({ document });
  await new Promise(resolve => setTimeout(resolve, 300));
  assert.deepEqual(first.messages.at(-1), {
    type: "update", version: 2, uri: "file:///view.xaml", text: "<Window"
  });
  first.receive({ type: "diagnostics", version: 2, items: [
    { severity: "error", message: "Invalid XAML", line: 1, column: 1 }
  ] });
  assert.equal(diagnostics.at(-1).items[0].message, "Invalid XAML");
  const beforeReplay = diagnostics.length;
  first.receive({ type: "restart" });
  assert.equal(first.killed, true);
  const second = children.at(-1);
  second.receive({ type: "ready", protocol: 1 });
  assert.deepEqual(second.messages.slice(1), [
    { type: "resize", columns: 90, rows: 25 },
    { type: "update", version: 1, uri: "file:///view.xaml", text: "<Window />" }
  ]);
  second.receive({ type: "diagnostics", version: 1, items: [
    { severity: "warning", message: "obsolete", line: 1, column: 1 }
  ] });
  assert.equal(diagnostics.length, beforeReplay);
  second.receive({ type: "rendered", version: 1 });
  assert.deepEqual(second.messages.at(-1), {
    type: "update", version: 2, uri: "file:///view.xaml", text: "<Window"
  });
  pty.close();
  assert.deepEqual(second.messages.at(-1), { type: "shutdown" });
  assert.equal(editorListeners.size, 0);
  assert.equal(documentListeners.size, 0);
  second.exit();
});

test("malformed helper output stops the process and reports a protocol error", () => {
  const { pty, output } = createFixture();
  pty.open(undefined);
  const child = children.at(-1);
  child.stdout.emit("data", "not-json\n");
  assert.equal(child.killed, true);
  assert.match(output.join(""), /Invalid preview host protocol/);
  child.exit();
  pty.close();
});
