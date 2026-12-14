"use strict";

const test = require("node:test");
const assert = require("node:assert/strict");
const Module = require("node:module");

const noopDisposable = () => ({ dispose() {} });
const vscode = {
  EventEmitter: class {
    constructor() { this.event = () => {}; }
    fire() {}
    dispose() {}
  },
  window: { onDidChangeActiveTextEditor: noopDisposable },
  workspace: { onDidChangeTextDocument: noopDisposable },
  Range: class {},
  Diagnostic: class {},
  DiagnosticSeverity: { Error: 0, Warning: 1 }
};

const originalLoad = Module._load;
let PreviewPseudoterminal;
try {
  Module._load = function (request, ...args) {
    return request === "vscode" ? vscode : originalLoad.call(this, request, ...args);
  };
  ({ PreviewPseudoterminal } = require("../dist/extension"));
} finally {
  Module._load = originalLoad;
}

function document(uri, text) {
  return {
    languageId: "xaml",
    fileName: uri,
    uri: { toString: () => uri },
    getText: () => text
  };
}

test("restart replays last good document before latest and suppresses replay diagnostics", () => {
  const first = document("file:///good.xaml", "<Window />");
  const latest = document("file:///other.xaml", "<Window");
  const diagnostics = [];
  const pty = new PreviewPseudoterminal(
    { extensionPath: "extension" },
    { appendLine() {}, append() {} },
    { clear() {}, set: (...args) => diagnostics.push(args) },
    first
  );
  const good = pty.state.snapshot;
  pty.state.recordSent(good);
  pty.state.markRendered(good.version);
  pty.setDocument(latest);
  const current = pty.state.snapshot;
  pty.state.resetSent();
  const writes = [];
  const child = { stdin: { write: data => writes.push(JSON.parse(data)) } };
  pty.child = child;

  pty.onHelperMessage(child, { type: "ready", protocol: 1 });
  assert.deepEqual(writes, [
    { type: "resize", columns: 80, rows: 24 },
    { type: "update", ...good }
  ]);
  pty.onHelperMessage(child, {
    type: "diagnostics", version: good.version,
    items: [{ severity: "warning", message: "old", line: 1, column: 1 }]
  });
  assert.deepEqual(diagnostics, []);
  pty.onHelperMessage(child, { type: "rendered", version: good.version });
  assert.deepEqual(writes[2], { type: "update", ...current });
  assert.equal(pty.state.lastGood.uri, "file:///good.xaml");
});

test("an edit pending debounce during replay is not sent as an obsolete snapshot", () => {
  const first = document("file:///good.xaml", "<Window />");
  const second = document("file:///other.xaml", "<Window");
  const pty = new PreviewPseudoterminal(
    { extensionPath: "extension" },
    { appendLine() {}, append() {} },
    { clear() {}, set() {} },
    first
  );
  const good = pty.state.snapshot;
  pty.state.recordSent(good);
  pty.state.markRendered(good.version);
  pty.setDocument(second);
  pty.state.resetSent();
  const writes = [];
  const child = { stdin: { write: data => writes.push(JSON.parse(data)) } };
  pty.child = child;
  pty.onHelperMessage(child, { type: "ready", protocol: 1 });
  pty.scheduleUpdate(second);
  pty.onHelperMessage(child, { type: "rendered", version: good.version });
  assert.equal(writes.length, 2);
  clearTimeout(pty.updateTimer);
});

test("a replay error does not strand the current snapshot", () => {
  const first = document("file:///good.xaml", "<Window />");
  const second = document("file:///other.xaml", "<Window");
  const pty = new PreviewPseudoterminal(
    { extensionPath: "extension" },
    { appendLine() {}, append() {} },
    { clear() {}, set() {} },
    first
  );
  const good = pty.state.snapshot;
  pty.state.recordSent(good);
  pty.state.markRendered(good.version);
  pty.setDocument(second);
  const current = pty.state.snapshot;
  pty.state.resetSent();
  const writes = [];
  const child = { stdin: { write: data => writes.push(JSON.parse(data)) } };
  pty.child = child;
  pty.onHelperMessage(child, { type: "ready", protocol: 1 });
  pty.onHelperMessage(child, {
    type: "diagnostics", version: good.version,
    items: [{ severity: "error", message: "replay failed", line: 1, column: 1 }]
  });
  assert.deepEqual(writes[2], { type: "update", ...current });
});

test("failed snapshots are released even when stale without discarding last good or pending renders", () => {
  const first = document("file:///good.xaml", "<Window />");
  const pty = new PreviewPseudoterminal(
    { extensionPath: "extension" },
    { appendLine() {}, append() {} },
    { clear() {}, set() {} },
    first
  );
  const good = pty.state.snapshot;
  pty.state.recordSent(good);
  pty.state.markRendered(good.version);
  const stale = pty.state.update("file:///bad.xaml", "<Window");
  pty.state.recordSent(stale);
  const current = pty.state.update("file:///bad.xaml", "<Window ");
  pty.state.recordSent(current);
  const child = {};
  pty.child = child;
  pty.ready = true;
  const error = [{ severity: "error", message: "invalid", line: 1, column: 1 }];

  pty.onHelperMessage(child, { type: "diagnostics", version: stale.version, items: error });
  assert.equal(pty.state.sentSnapshots.has(stale.version), false);
  assert.equal(pty.state.sentSnapshots.has(current.version), true);
  assert.deepEqual(pty.state.lastGood, good);
  pty.onHelperMessage(child, { type: "diagnostics", version: current.version, items: error });
  assert.equal(pty.state.sentSnapshots.size, 0);
  assert.deepEqual(pty.state.lastGood, good);
  assert.deepEqual(pty.state.snapshot, current);
});

test("warning-only diagnostics retain a snapshot until rendered", () => {
  const first = document("file:///test.xaml", "<Window />");
  const pty = new PreviewPseudoterminal(
    { extensionPath: "extension" },
    { appendLine() {}, append() {} },
    { clear() {}, set() {} },
    first
  );
  const snapshot = pty.state.snapshot;
  pty.state.recordSent(snapshot);
  const child = {};
  pty.child = child;
  pty.ready = true;
  pty.onHelperMessage(child, {
    type: "diagnostics", version: snapshot.version,
    items: [{ severity: "warning", message: "warning", line: 1, column: 1 }]
  });
  pty.onHelperMessage(child, { type: "rendered", version: snapshot.version });
  assert.deepEqual(pty.state.lastGood, snapshot);
});
