"use strict";

const fs = require("node:fs");
const path = require("node:path");
const { spawnSync } = require("node:child_process");

function publishHost(options = {}) {
  const fileSystem = options.fileSystem || fs;
  const spawn = options.spawn || spawnSync;
  const extensionPath = options.extensionPath || path.resolve(__dirname, "..");
  const project = path.resolve(extensionPath, "..", "Nexer.Preview", "Nexer.Preview.csproj");
  const output = path.join(extensionPath, "host");

  if (!fileSystem.existsSync(project)) {
    throw new Error(`Preview host project not found: ${project}`);
  }
  fileSystem.rmSync(output, { recursive: true, force: true });
  const result = spawn("dotnet", [
    "publish", project, "--configuration", "Release",
    "--output", output, "--self-contained", "false"
  ], { cwd: extensionPath, stdio: "inherit" });
  if (result.error) {
    throw result.error;
  }
  if (result.status !== 0) {
    throw new Error(`Preview host publish failed (${result.signal || `exit code ${result.status}`}).`);
  }
  for (const name of ["LICENSE", "LICENSE-Unicode.txt", "THIRD-PARTY-NOTICES.txt"]) {
    fileSystem.copyFileSync(path.resolve(extensionPath, "..", "..", name), path.join(extensionPath, name));
  }
}

if (require.main === module) {
  try {
    publishHost();
  } catch (error) {
    console.error(error.message);
    process.exitCode = 1;
  }
}

module.exports = { publishHost };
