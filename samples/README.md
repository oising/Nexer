# Nexer samples

Every sample targets .NET 10 and references the projects in `src`, so it always runs against the current code. Run
the commands below from the root of the repository, in an interactive terminal.

| Sample | Shows |
|---|---|
| [Nexer.Demo](#nexerdemo) | The controls, dialogs, data binding and data templates, all authored in XAML. Start here. |
| [Nexer.Extensions.Hosting.Demo](#nexerextensionshostingdemo) | An app on the .NET generic host, with dependency injection and a background service. |
| [Nexer.PowerShell](#nexerpowershell) | A PowerShell module with a full-screen viewer for background jobs. |
| [Nexer.Backend.Sample](#nexerbackendsample) | The terminal host, input and rendering without the widget toolkit. |

## Nexer.Demo

```
dotnet run --project samples/Nexer.Demo
```

F10 or Alt+letter opens the menus, F6 switches windows and Alt+X exits. The main window has a button for most of the
demos; the others are in the **Demo** menu. Each one is a `.xaml` file with code-behind in
[`Nexer.Demo/Windows`](Nexer.Demo/Windows):

| Window | Open it with | Shows |
|---|---|---|
| [`DemoMainWindow`](Nexer.Demo/Windows/DemoMainWindow.xaml) | Opens at startup | Buttons, and progress bars driven by timers |
| [`DemoMsgBoxWindow`](Nexer.Demo/Windows/DemoMsgBoxWindow.xaml) | **MessageBoxes** | Message boxes |
| [`DemoTextFieldWindow`](Nexer.Demo/Windows/DemoTextFieldWindow.xaml) | **Fields** | Text fields, spinner and progress bar |
| [`DemoCheckBoxWindow`](Nexer.Demo/Windows/DemoCheckBoxWindow.xaml) | **CheckBoxes** | Radio buttons, check boxes and a combo box |
| [`DemoTextWindow`](Nexer.Demo/Windows/DemoTextWindow.xaml) | **3 Text** | Text areas |
| [`DemoTreeViewWindow`](Nexer.Demo/Windows/DemoTreeViewWindow.xaml) | **TreeView** | Tree views, a directory list and a list |
| [`DemoScrollableWindow`](Nexer.Demo/Windows/DemoScrollableWindow.xaml) | **Scroll** | A window that scrolls over a larger canvas |
| [`DemoSplitPaneWindow`](Nexer.Demo/Windows/DemoSplitPaneWindow.xaml) | **Split** | Split panes |
| [`DemoBindingWindow`](Nexer.Demo/Windows/DemoBindingWindow.xaml) | **Demo → Data binding (MVVM)...** | A form with compiled bindings, commands and validation |
| [`DemoTemplateWindow`](Nexer.Demo/Windows/DemoTemplateWindow.xaml) | **Demo → Data templates...** | A list of 200 jobs with two-line rows that update live |
| [`DemoTerminalWindow`](Nexer.Demo/Windows/DemoTerminalWindow.xaml) | **Demo → Terminal (shell)...** | Your shell in a window |

Two switches run it without an interactive terminal:

- `-- --smoke` renders every window headlessly and exits; add `--dump` to print the frames.
- `-- --screenshots <directory>` writes the screenshots used in the main README as SVG.

See [data binding](../docs/binding.md), [controls](../docs/controls.md) and [XAML](../docs/xaml.md).

## Nexer.Extensions.Hosting.Demo

```
dotnet run --project samples/Nexer.Extensions.Hosting.Demo
```

A small task list. The application, its windows and its view models are created by dependency injection, and a
`BackgroundService` updates the uptime shown in the window from another thread. Pass `-- --smoke` to render one frame
headlessly and exit.

## Nexer.PowerShell

```powershell
dotnet build samples/Nexer.PowerShell -c Release
Import-Module ./samples/Nexer.PowerShell/bin/Release/net10.0/Nexer.PowerShell.psd1
```

`Show-NexerJob` shows background jobs and their live output. See [powershell.md](../docs/powershell.md) for the
supported PowerShell versions and how to use it.

## Nexer.Backend.Sample

```
dotnet run --project samples/Nexer.Backend.Sample
```

Draws a box and shows each key, mouse, resize, focus and paste event as it is decoded. Ctrl+Q quits. Pass `-- --smoke`
to render one frame and exit; unlike the other samples, this still needs a terminal. See
[backend.md](../docs/backend.md).
