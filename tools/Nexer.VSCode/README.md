# Nexer Preview for VS Code

The extension previews the active `.xaml` document in an integrated VS Code
Pseudoterminal. It runs in the desktop workspace extension host, including a
remote workspace extension host; it has no web extension entry point and
declares virtual workspaces and untrusted workspaces unsupported.

## Requirements

- VS Code 1.80 or later, running as a desktop client.
- .NET 10 runtime available as `dotnet` on the extension host's `PATH`.
- The packaged `host/Nexer.Preview.dll` helper and its published runtime files.

The helper is launched as `dotnet <absolute-extension-path>\host\Nexer.Preview.dll`
with the extension directory as its working directory. It must keep stdout
reserved for protocol messages and use stderr for logs.

## Usage and limitations

Open a trusted workspace and an active Nexer `.xaml` document, then run
**Nexer: Preview Active XAML** from the Command Palette. Type into the preview
terminal to interact with it. Changes to the active XAML document, including
unsaved changes, are sent to the helper; switching to another XAML editor
switches the preview document.

The preview uses the bundled helper, not the workspace's build or application
code. It is not a full application debugger and cannot execute project
code-behind, bindings, commands, or user-defined types. Built-in `Window`,
`ScrollableWindow`, and `Application` roots use a restricted subset of controls
and properties; unsupported features are reported in Problems. Custom controls
are replaced with placeholders where possible. An `Application` preview does
not start its application's windows. The last successful preview stays visible
when an update is invalid; successful updates reset the preview's control state.

### Commands

- **Nexer: Preview Active XAML** starts the preview for the active XAML document.
- **Nexer: Restart Preview** restarts the helper and replays the latest snapshot
  and terminal dimensions without replacing the terminal. If the latest
  snapshot has not rendered, the last successfully rendered snapshot is
  replayed first to restore the last good preview.
- **Nexer: Stop Preview** closes the helper and terminal.

Unsaved changes are debounced by 250 ms. Warnings and errors are published to
the VS Code Problems collection for the active document; diagnostics for stale
document versions are ignored. Invalid XAML does not clear the last rendered
preview; a successful render clears error diagnostics while retaining warnings.
When diagnostics exceed the protocol size limit, the list is truncated with an
omission notice; omitted errors still mark the update as failed.

## Helper protocol (NDJSON, UTF-8)

The extension sends `{"type":"hello","protocol":1}` when the helper starts and
waits for `{"type":"ready","protocol":1}` before sending snapshots or terminal
events. Each line is a JSON object:

| Direction | Message |
| --- | --- |
| Extension → helper | `{"type":"update","version":1,"uri":"...","text":"..."}` |
| Extension → helper | `{"type":"input","data":"..."}` |
| Extension → helper | `{"type":"resize","columns":80,"rows":24}` |
| Extension → helper | `{"type":"shutdown"}` |
| Helper → extension | `{"type":"output","data":"..."}` |
| Helper → extension | `{"type":"diagnostics","version":1,"items":[{"severity":"warning","message":"...","line":1,"column":1}]}` |
| Helper → extension | `{"type":"rendered","version":1}` |
| Helper → extension | `{"type":"restart"}` |
| Helper → extension | `{"type":"fatal","message":"..."}` |

Diagnostic line and column values are 1-based. A `restart` asks the extension to
relaunch the helper and replay the last successfully rendered snapshot before
the latest snapshot (if different), along with dimensions. The extension waits
for `rendered` before sending the newer snapshot, and suppresses diagnostics
for the obsolete replay. Versions increase within each helper process.
The helper requests restart after at most 100 load attempts, including failed
loads. `rendered` acknowledges a successful load; the helper should not clear
or replace its visible preview on an invalid update.

## Development, testing, and packaging

Building requires Node.js and npm for the extension tooling, and a .NET 10 SDK
for the helper. From this directory:

```powershell
npm install
npm test
npm run build
npm run package
```

`npm run compile` compiles the strictly typed TypeScript extension into `dist`.
`npm test` compiles the extension and runs its focused Node tests.
`npm run build` compiles the extension and publishes
`tools\Nexer.Preview\Nexer.Preview.csproj` in Release, framework-dependent
mode into `host`, replacing that generated directory.
`npm run package` runs the Node tests, publishes the host, and packages the
extension and the full host publish output with `@vscode/vsce`. The target
extension host still needs the .NET 10 runtime. Copy/install the resulting
`.vsix` on the desktop or remote extension host as appropriate.
