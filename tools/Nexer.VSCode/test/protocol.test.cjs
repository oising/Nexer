"use strict";

const test = require("node:test");
const assert = require("node:assert/strict");
const { NdjsonDecoder, encodeMessage, parseMessage } = require("../dist/protocol");
const { PreviewState } = require("../dist/previewState");

test("decodes complete and fragmented UTF-8 NDJSON messages", () => {
  const messages = [];
  const decoder = new NdjsonDecoder(message => messages.push(message));
  const frame = encodeMessage({ type: "output", data: "hello" });

  decoder.push(frame.slice(0, 7));
  assert.deepEqual(messages, []);
  decoder.push(frame.slice(7));

  assert.deepEqual(messages, [{ type: "output", data: "hello" }]);
});

test("validates diagnostic payloads and rejects unknown protocol messages", () => {
  assert.equal(
    parseMessage(JSON.stringify({
      type: "diagnostics",
      version: 3,
      items: [{ severity: "warning", message: "Check this", line: 1, column: 2 }]
    })).type,
    "diagnostics"
  );
  assert.throws(
    () => parseMessage(JSON.stringify({ type: "diagnostics", version: 3, items: [{ severity: "error", message: "bad", line: 0, column: 1 }] })),
    /Invalid diagnostic item/
  );
  assert.throws(() => parseMessage('{"type":"unknown"}'), /Unknown preview protocol message/);
});

test("snapshot versions advance and stale helper results are ignored", () => {
  const state = new PreviewState();
  const first = state.update("file:///first.xaml", "<Window />");
  const second = state.update("file:///first.xaml", "<Window Title='changed' />");

  assert.equal(first.version, 1);
  assert.equal(second.version, 2);
  state.recordSent(first);
  state.recordSent(second);
  assert.equal(state.accepts(1), false);
  assert.equal(state.markRendered(1), false);
  assert.deepEqual(state.lastGood, first);
  assert.equal(state.markRendered(2), true);
  assert.equal(state.lastRenderedVersion, 2);
  assert.deepEqual(state.lastGood, second);
});

test("latest snapshot remains available across helper restarts", () => {
  const state = new PreviewState();
  state.update("file:///preview.xaml", "latest unsaved text");

  assert.deepEqual(state.snapshot, {
    version: 1,
    uri: "file:///preview.xaml",
    text: "latest unsaved text"
  });
});

test("last good snapshot retains its document when a newer update fails", () => {
  const state = new PreviewState();
  const good = state.update("file:///good.xaml", "<Window />");
  state.recordSent(good);
  state.markRendered(good.version);
  const invalid = state.update("file:///other.xaml", "<Window");
  state.recordSent(invalid);
  state.resetSent();

  assert.deepEqual(state.lastGood, good);
  assert.deepEqual(state.snapshot, invalid);
  state.recordSent(good);
  assert.equal(state.markRendered(good.version), false);
  assert.deepEqual(state.lastGood, good);
});
