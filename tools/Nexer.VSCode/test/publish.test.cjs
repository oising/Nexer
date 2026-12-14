"use strict";

const test = require("node:test");
const assert = require("node:assert/strict");
const path = require("node:path");
const { publishHost } = require("../scripts/publish-host.cjs");

test("publishes the helper and all dependencies to a clean extension host directory", () => {
  const root = path.resolve("extension");
  const calls = [];
  publishHost({
    extensionPath: root,
    fileSystem: {
      existsSync: project => {
        assert.equal(project, path.resolve(root, "..", "Nexer.Preview", "Nexer.Preview.csproj"));
        return true;
      },
      rmSync: (output, options) => calls.push(["clean", output, options]),
      copyFileSync: (source, destination) => calls.push(["copy", source, destination])
    },
    spawn: (command, args, options) => {
      calls.push(["publish", command, args, options]);
      return { status: 0 };
    }
  });
  assert.deepEqual(calls[0], ["clean", path.join(root, "host"), { recursive: true, force: true }]);
  assert.deepEqual(calls[1], ["publish", "dotnet", [
    "publish", path.resolve(root, "..", "Nexer.Preview", "Nexer.Preview.csproj"),
    "--configuration", "Release", "--output", path.join(root, "host"), "--self-contained", "false"
  ], { cwd: root, stdio: "inherit" }]);
  assert.deepEqual(calls.slice(2), ["LICENSE", "LICENSE-Unicode.txt", "THIRD-PARTY-NOTICES.txt"]
    .map(name => ["copy", path.resolve(root, "..", "..", name), path.join(root, name)]));
});

test("does not delete host output when the project is missing", () => {
  assert.throws(() => publishHost({
    fileSystem: {
      existsSync: () => false,
      rmSync: () => assert.fail("must not delete output")
    }
  }), /project not found/);
});

test("reports a failed publish", () => {
  assert.throws(() => publishHost({
    fileSystem: { existsSync: () => true, rmSync: () => {} },
    spawn: () => ({ status: 1 })
  }), /publish failed/);
});
