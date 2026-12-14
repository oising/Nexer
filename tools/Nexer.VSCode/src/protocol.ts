const MAX_LINE_LENGTH = 1024 * 1024;

export interface Snapshot {
  version: number;
  uri: string;
  text: string;
}

export interface DiagnosticItem {
  severity: "warning" | "error";
  message: string;
  line: number;
  column: number;
}

export type HelperMessage =
  | { type: "ready"; protocol: 1 }
  | { type: "output"; data: string }
  | { type: "diagnostics"; version: number; items: DiagnosticItem[] }
  | { type: "rendered"; version: number }
  | { type: "restart" }
  | { type: "fatal"; message: string };

export type ExtensionMessage =
  | { type: "hello"; protocol: 1 }
  | ({ type: "update" } & Snapshot)
  | { type: "input"; data: string }
  | { type: "resize"; columns: number; rows: number }
  | { type: "shutdown" };

function isRecord(value: unknown): value is Record<string, unknown> {
  return value !== null && typeof value === "object" && !Array.isArray(value);
}

function isPositiveInteger(value: unknown): value is number {
  return typeof value === "number" && Number.isSafeInteger(value) && value >= 1;
}

export function parseMessage(line: string): HelperMessage {
  let message: unknown;
  try {
    message = JSON.parse(line) as unknown;
  } catch {
    throw new Error("Helper sent malformed JSON.");
  }
  if (!isRecord(message) || typeof message.type !== "string") {
    throw new Error("Helper sent an invalid protocol message.");
  }
  switch (message.type) {
    case "ready":
      if (message.protocol !== 1) {
        throw new Error(`Unsupported preview protocol: ${String(message.protocol)}.`);
      }
      return { type: "ready", protocol: 1 };
    case "output":
      if (typeof message.data !== "string") {
        throw new Error("Invalid output message from helper.");
      }
      return { type: "output", data: message.data };
    case "diagnostics": {
      if (!isPositiveInteger(message.version) || !Array.isArray(message.items)) {
        throw new Error("Invalid diagnostics message from helper.");
      }
      const items: DiagnosticItem[] = [];
      for (const item of message.items as unknown[]) {
        if (!isRecord(item) || (item.severity !== "warning" && item.severity !== "error") ||
          typeof item.message !== "string" || !isPositiveInteger(item.line) ||
          !isPositiveInteger(item.column)) {
          throw new Error("Invalid diagnostic item from helper.");
        }
        items.push({ severity: item.severity, message: item.message, line: item.line, column: item.column });
      }
      return { type: "diagnostics", version: message.version, items };
    }
    case "rendered":
      if (!isPositiveInteger(message.version)) {
        throw new Error("Invalid rendered message from helper.");
      }
      return { type: "rendered", version: message.version };
    case "restart":
      return { type: "restart" };
    case "fatal":
      if (typeof message.message !== "string") {
        throw new Error("Invalid fatal message from helper.");
      }
      return { type: "fatal", message: message.message };
    default:
      throw new Error(`Unknown preview protocol message: ${message.type}.`);
  }
}

export class NdjsonDecoder {
  private buffer = "";

  constructor(private readonly onMessage: (message: HelperMessage) => void) {}

  push(chunk: string): void {
    this.buffer += chunk;
    if (this.buffer.length > MAX_LINE_LENGTH && !this.buffer.includes("\n")) {
      throw new Error("Helper protocol line exceeded the size limit.");
    }
    let newline: number;
    while ((newline = this.buffer.indexOf("\n")) !== -1) {
      const line = this.buffer.slice(0, newline).replace(/\r$/, "");
      this.buffer = this.buffer.slice(newline + 1);
      if (line.length > MAX_LINE_LENGTH) {
        throw new Error("Helper protocol line exceeded the size limit.");
      }
      if (line.trim().length > 0) {
        this.onMessage(parseMessage(line));
      }
    }
  }
}

export function encodeMessage(message: ExtensionMessage): string {
  return `${JSON.stringify(message)}\n`;
}
