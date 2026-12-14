import * as childProcess from "node:child_process";
import * as fs from "node:fs";
import * as path from "node:path";
import * as vscode from "vscode";
import { DiagnosticItem, ExtensionMessage, HelperMessage, NdjsonDecoder, Snapshot, encodeMessage } from "./protocol";
import { PreviewState } from "./previewState";

const PREVIEW_COMMAND = "nexer.preview";
const DEBOUNCE_MS = 250;
const READY_TIMEOUT_MS = 10000;

function errorMessage(error: unknown): string {
  return error instanceof Error ? error.message : String(error);
}

function isXamlDocument(document: vscode.TextDocument): boolean {
  return document.languageId.toLowerCase() === "xaml" || document.fileName.toLowerCase().endsWith(".xaml");
}

function checkDotnet10(extensionPath: string): Promise<void> {
  return new Promise<void>((resolve, reject) => {
    let child: childProcess.ChildProcessWithoutNullStreams;
    try {
      child = childProcess.spawn("dotnet", ["--list-runtimes"], {
        cwd: extensionPath,
        windowsHide: true
      });
    } catch (error) {
      reject(error);
      return;
    }

    let stdout = "";
    let stderr = "";
    const timeout = setTimeout(() => {
      child.kill();
      reject(new Error("Timed out checking for the .NET 10 runtime."));
    }, 10000);

    child.stdout.setEncoding("utf8");
    child.stderr.setEncoding("utf8");
    child.stdout.on("data", data => (stdout += data));
    child.stderr.on("data", data => (stderr += data));
    child.once("error", error => {
      clearTimeout(timeout);
      reject(error);
    });
    child.once("close", code => {
      clearTimeout(timeout);
      if (code !== 0) {
        reject(new Error(stderr.trim() || "Could not query installed .NET runtimes."));
      } else if (!/Microsoft\.NETCore\.App\s+10\.\d/i.test(stdout)) {
        reject(new Error("Nexer Preview requires the .NET 10 runtime. Install .NET 10 and try again."));
      } else {
        resolve();
      }
    });
  });
}

export class PreviewPseudoterminal implements vscode.Pseudoterminal {
  private readonly onDidWriteEmitter = new vscode.EventEmitter<string>();
  readonly onDidWrite = this.onDidWriteEmitter.event;
  private readonly state = new PreviewState();
  private child: childProcess.ChildProcessWithoutNullStreams | undefined;
  private ready = false;
  private closed = false;
  private columns = 80;
  private rows = 24;
  private activeDocument: vscode.TextDocument | undefined;
  private updateTimer: NodeJS.Timeout | undefined;
  private readyTimer: NodeJS.Timeout | undefined;
  private shutdownTimer: NodeJS.Timeout | undefined;
  private replayVersion: number | undefined;
  private diagnostics: DiagnosticItem[] = [];
  private subscriptions: vscode.Disposable[];

  constructor(
    private readonly context: vscode.ExtensionContext,
    private readonly outputChannel: vscode.OutputChannel,
    private readonly diagnosticCollection: vscode.DiagnosticCollection,
    initialDocument: vscode.TextDocument
  ) {
    this.setDocument(initialDocument);

    this.subscriptions = [
      vscode.window.onDidChangeActiveTextEditor(editor => {
        if (editor) {
          this.setDocument(isXamlDocument(editor.document) ? editor.document : undefined);
        }
      }),
      vscode.workspace.onDidChangeTextDocument(event => {
        if (this.activeDocument && event.document.uri.toString() === this.activeDocument.uri.toString()) {
          this.scheduleUpdate(event.document);
        }
      })
    ];
  }

  open(initialDimensions: vscode.TerminalDimensions | undefined): void {
    if (initialDimensions) {
      this.setDimensions(initialDimensions);
    }
    this.launch();
  }

  close(): void {
    if (this.closed) {
      return;
    }
    this.closed = true;
    clearTimeout(this.updateTimer);
    clearTimeout(this.readyTimer);
    for (const subscription of this.subscriptions) {
      subscription.dispose();
    }
    this.subscriptions = [];
    this.diagnosticCollection.clear();
    if (preview === this) {
      preview = undefined;
      terminal = undefined;
    }
    if (this.child) {
      const child = this.child;
      this.child = undefined;
      if (this.ready && child.stdin.writable) {
        child.stdin.end(encodeMessage({ type: "shutdown" }));
        const shutdownTimer = setTimeout(() => child.kill(), 1000);
        child.once("close", () => clearTimeout(shutdownTimer));
      } else {
        child.kill();
      }
    }
    this.onDidWriteEmitter.dispose();
  }

  handleInput(data: string): void {
    if (this.ready) {
      this.writeToHelper({ type: "input", data });
    }
  }

  setDimensions(dimensions: vscode.TerminalDimensions): void {
    if (dimensions && Number.isInteger(dimensions.columns) && Number.isInteger(dimensions.rows)) {
      this.columns = Math.max(1, dimensions.columns);
      this.rows = Math.max(1, dimensions.rows);
      if (this.ready) {
        this.writeToHelper({ type: "resize", columns: this.columns, rows: this.rows });
      }
    }
  }

  setDocument(document: vscode.TextDocument | undefined): void {
    clearTimeout(this.updateTimer);
    this.updateTimer = undefined;
    this.activeDocument = document && isXamlDocument(document) ? document : undefined;
    this.diagnostics = [];
    this.diagnosticCollection.clear();
    if (this.activeDocument) {
      this.sendSnapshot(this.activeDocument);
    }
  }

  private scheduleUpdate(document: vscode.TextDocument): void {
    this.activeDocument = document;
    this.diagnostics = [];
    this.diagnosticCollection.clear();
    clearTimeout(this.updateTimer);
    this.updateTimer = setTimeout(() => {
      this.updateTimer = undefined;
      if (!this.closed && this.activeDocument === document) {
        this.sendSnapshot(document);
      }
    }, DEBOUNCE_MS);
  }

  private sendSnapshot(document: vscode.TextDocument): void {
    const snapshot = this.state.update(document.uri.toString(), document.getText());
    if (this.ready && this.replayVersion === undefined) {
      this.sendUpdate(snapshot);
    }
  }

  private sendUpdate(snapshot: Snapshot): void {
    this.state.recordSent(snapshot);
    this.writeToHelper({ type: "update", ...snapshot });
  }

  private finishReplay(version: number): void {
    if (this.replayVersion !== version) {
      return;
    }
    this.replayVersion = undefined;
    if (!this.updateTimer && this.state.snapshot && this.state.snapshot.version > version) {
      this.sendUpdate(this.state.snapshot);
    }
  }

  launch(): void {
    if (this.closed) {
      return;
    }
    if (this.child) {
      clearTimeout(this.shutdownTimer);
      this.child.kill();
      this.child = undefined;
    }
    this.ready = false;
    this.replayVersion = undefined;
    this.state.resetSent();
    if (this.updateTimer && this.activeDocument) {
      clearTimeout(this.updateTimer);
      this.updateTimer = undefined;
      this.sendSnapshot(this.activeDocument);
    }
    clearTimeout(this.readyTimer);

    const helperPath = path.resolve(this.context.extensionPath, "host", "Nexer.Preview.dll");
    if (!fs.existsSync(helperPath)) {
      this.writeTerminal("\r\n[Nexer Preview] Bundled host not found: " + helperPath + "\r\n");
      this.outputChannel.appendLine(`Preview host not found: ${helperPath}`);
      return;
    }

    let child: childProcess.ChildProcessWithoutNullStreams;
    try {
      child = childProcess.spawn("dotnet", [helperPath], {
        cwd: this.context.extensionPath,
        windowsHide: true,
        stdio: ["pipe", "pipe", "pipe"]
      });
    } catch (error) {
      this.reportFailure(`Could not start the preview host: ${errorMessage(error)}`);
      return;
    }

    this.child = child;
    const decoder = new NdjsonDecoder(message => this.onHelperMessage(child, message));
    child.stdout.setEncoding("utf8");
    child.stderr.setEncoding("utf8");
    child.stdout.on("data", chunk => {
      if (this.child !== child) {
        return;
      }
      try {
        decoder.push(String(chunk));
      } catch (error) {
        this.protocolFailure(child, errorMessage(error));
      }
    });
    child.stderr.on("data", data => {
      if (this.child === child) {
        this.outputChannel.append(`[Nexer Preview host] ${data}`);
      }
    });
    child.once("error", error => {
      if (this.child === child) {
        this.reportFailure(`Preview host process error: ${error.message}`);
      }
    });
    child.once("close", (code, signal) => {
      clearTimeout(this.shutdownTimer);
      if (this.child !== child) {
        return;
      }
      this.child = undefined;
      this.ready = false;
      clearTimeout(this.readyTimer);
      if (!this.closed) {
        this.writeTerminal(`\r\n[Nexer Preview] Host exited (${signal || `code ${code}`}). Run “Nexer: Restart Preview” to try again.\r\n`);
        this.outputChannel.appendLine(`Preview host exited with code ${code}, signal ${signal || "none"}.`);
      }
    });

    child.stdin.setDefaultEncoding("utf8");
    child.stdin.on("error", error => {
      if (this.child === child) {
        this.outputChannel.appendLine(`Preview host stdin error: ${error.message}`);
      }
    });
    child.stdin.write(encodeMessage({ type: "hello", protocol: 1 }));
    this.readyTimer = setTimeout(() => {
      if (this.child === child && !this.ready) {
        this.protocolFailure(child, "Timed out waiting for the preview host handshake.");
      }
    }, READY_TIMEOUT_MS);
  }

  private onHelperMessage(child: childProcess.ChildProcessWithoutNullStreams, message: HelperMessage): void {
    if (this.child !== child) {
      return;
    }
    if (message.type === "ready") {
      if (this.ready) {
        this.protocolFailure(child, "Helper sent more than one ready message.");
        return;
      }
      this.ready = true;
      clearTimeout(this.readyTimer);
      this.writeToHelper({ type: "resize", columns: this.columns, rows: this.rows });
      const lastGood = this.state.lastGood;
      const current = this.state.snapshot;
      if (lastGood && current && lastGood.version < current.version) {
        this.replayVersion = lastGood.version;
        this.sendUpdate(lastGood);
      } else if (current) {
        this.sendUpdate(current);
      }
      return;
    }

    if (!this.ready) {
      this.protocolFailure(child, `Helper sent ${message.type} before its ready message.`);
      return;
    }

    switch (message.type) {
      case "output":
        this.writeTerminal(message.data);
        break;
      case "diagnostics":
        this.setDiagnostics(message);
        if (message.items.some(item => item.severity === "error")) {
          this.state.markFailed(message.version);
          this.finishReplay(message.version);
        }
        break;
      case "rendered":
        if (this.state.markRendered(message.version) && !this.updateTimer && this.activeDocument) {
          this.diagnostics = this.diagnostics.filter(diagnostic => diagnostic.severity === "warning");
          this.applyDiagnostics();
        }
        this.finishReplay(message.version);
        break;
      case "restart":
        this.outputChannel.appendLine("Preview host requested a restart.");
        this.launch();
        break;
      case "fatal":
        this.reportFailure(`Preview host failure: ${message.message}`);
        child.kill();
        break;
    }
  }

  private setDiagnostics(message: Extract<HelperMessage, { type: "diagnostics" }>): void {
    if (this.updateTimer || !this.state.accepts(message.version) || !this.activeDocument) {
      return;
    }
    this.diagnostics = message.items.map(item => ({
      severity: item.severity,
      message: item.message,
      line: item.line,
      column: item.column
    }));
    this.applyDiagnostics();
  }

  private applyDiagnostics(): void {
    if (!this.activeDocument) {
      return;
    }
    const lines = this.activeDocument.getText().split(/\r\n|\r|\n/);
    const diagnostics = this.diagnostics.map(item => {
      const line = Math.min(Math.max(item.line - 1, 0), Math.max(lines.length - 1, 0));
      const character = Math.min(Math.max(item.column - 1, 0), (lines[line] || "").length);
      const range = new vscode.Range(line, character, line, Math.min(character + 1, (lines[line] || "").length));
      const diagnostic = new vscode.Diagnostic(
        range,
        item.message,
        item.severity === "error" ? vscode.DiagnosticSeverity.Error : vscode.DiagnosticSeverity.Warning
      );
      diagnostic.source = "Nexer Preview";
      return diagnostic;
    });
    this.diagnosticCollection.set(this.activeDocument.uri, diagnostics);
  }

  private writeToHelper(message: ExtensionMessage): void {
    if (this.child && this.ready) {
      try {
        this.child.stdin.write(encodeMessage(message));
      } catch (error) {
        this.outputChannel.appendLine(`Could not write to preview host: ${errorMessage(error)}`);
      }
    }
  }

  private protocolFailure(child: childProcess.ChildProcessWithoutNullStreams, message: string): void {
    if (this.child !== child) {
      return;
    }
    this.reportFailure(`Invalid preview host protocol: ${message}`);
    this.ready = false;
    child.kill();
  }

  private reportFailure(message: string): void {
    this.outputChannel.appendLine(message);
    this.writeTerminal(`\r\n[Nexer Preview] ${message}\r\n`);
  }

  private writeTerminal(data: string): void {
    if (!this.closed) {
      this.onDidWriteEmitter.fire(data);
    }
  }
}

let outputChannel: vscode.OutputChannel;
let diagnosticCollection: vscode.DiagnosticCollection;
let preview: PreviewPseudoterminal | undefined;
let terminal: vscode.Terminal | undefined;

async function startPreview(context: vscode.ExtensionContext): Promise<void> {
  if (!vscode.workspace.isTrusted) {
    void vscode.window.showErrorMessage("Trust this workspace before starting Nexer Preview.");
    return;
  }
  const editor = vscode.window.activeTextEditor;
  if (!editor || !isXamlDocument(editor.document)) {
    void vscode.window.showErrorMessage("Open a Nexer .xaml document and make it active before starting the preview.");
    return;
  }

  const helperPath = path.resolve(context.extensionPath, "host", "Nexer.Preview.dll");
  if (!fs.existsSync(helperPath)) {
    void vscode.window.showErrorMessage(`Nexer Preview host is missing: ${helperPath}`);
    return;
  }

  try {
    await checkDotnet10(context.extensionPath);
  } catch (error) {
    void vscode.window.showErrorMessage(errorMessage(error));
    outputChannel.appendLine(errorMessage(error));
    return;
  }

  if (terminal && preview) {
    preview.setDocument(editor.document);
    terminal.show(true);
    return;
  }

  preview = new PreviewPseudoterminal(context, outputChannel, diagnosticCollection, editor.document);
  terminal = vscode.window.createTerminal({ name: "Nexer Preview", pty: preview });
  context.subscriptions.push(terminal);
  terminal.show(true);
}

export function activate(context: vscode.ExtensionContext): void {
  outputChannel = vscode.window.createOutputChannel("Nexer Preview");
  diagnosticCollection = vscode.languages.createDiagnosticCollection("nexer-preview");
  context.subscriptions.push(outputChannel, diagnosticCollection);

  context.subscriptions.push(
    vscode.commands.registerCommand(PREVIEW_COMMAND, () => startPreview(context)),
    vscode.commands.registerCommand("nexer.restartPreview", async () => {
      if (preview && terminal) {
        try {
          await checkDotnet10(context.extensionPath);
          preview.launch();
        } catch (error) {
          void vscode.window.showErrorMessage(errorMessage(error));
          outputChannel.appendLine(errorMessage(error));
        }
      } else {
        await startPreview(context);
      }
    }),
    vscode.commands.registerCommand("nexer.stopPreview", () => {
      if (terminal) {
        terminal.dispose();
        terminal = undefined;
        preview = undefined;
      }
    })
  );
}

export function deactivate(): void {
  if (terminal) {
    terminal.dispose();
    terminal = undefined;
  }
  preview = undefined;
}
