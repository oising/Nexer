import { Snapshot } from "./protocol";

export class PreviewState {
  private version = 0;
  snapshot: Snapshot | undefined;
  lastRenderedVersion = 0;
  lastGood: Snapshot | undefined;
  private readonly sentSnapshots = new Map<number, Snapshot>();

  update(uri: string, text: string): Snapshot {
    this.snapshot = { version: ++this.version, uri, text };
    return this.snapshot;
  }

  accepts(version: number): boolean {
    return this.snapshot !== undefined && version === this.snapshot.version;
  }

  recordSent(snapshot: Snapshot): void {
    this.sentSnapshots.set(snapshot.version, snapshot);
  }

  resetSent(): void {
    this.sentSnapshots.clear();
  }

  markFailed(version: number): void {
    this.sentSnapshots.delete(version);
  }

  markRendered(version: number): boolean {
    const snapshot = this.sentSnapshots.get(version);
    if (!snapshot) {
      return false;
    }
    if (version >= this.lastRenderedVersion) {
      this.lastRenderedVersion = version;
      this.lastGood = snapshot;
    }
    for (const sentVersion of this.sentSnapshots.keys()) {
      if (sentVersion <= version) {
        this.sentSnapshots.delete(sentVersion);
      }
    }
    return this.accepts(version);
  }
}
