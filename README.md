# Nexer

[![CI](https://github.com/oising/Nexer/actions/workflows/ci.yml/badge.svg?branch=main)](https://github.com/oising/Nexer/actions/workflows/ci.yml)

**Build classic text-mode apps for modern terminals in .NET 10, with XAML.** Nexer gives you overlapping windows,
menus, dialogs, a status bar and a full widget set in the spirit of Turbo Vision and
[Jexer](https://gitlab.com/AutumnMeowMeow/jexer). You describe the UI in XAML, which is compiled at build time,
and bind it to view models with MVVM. It runs in any VT terminal with keyboard and mouse.

![The Nexer demo: desktop, menu bar and windows](https://raw.githubusercontent.com/oising/Nexer/main/docs/images/desktop.svg)

| Check boxes, radio buttons, combo box | Data binding with validation | Trees, directory and file lists |
|:---:|:---:|:---:|
| ![Controls](https://raw.githubusercontent.com/oising/Nexer/main/docs/images/controls.svg) | ![Data binding](https://raw.githubusercontent.com/oising/Nexer/main/docs/images/binding.svg) | ![Tree view](https://raw.githubusercontent.com/oising/Nexer/main/docs/images/treeview.svg) |

## Quick start

```xml
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <OutputType>Exe</OutputType>
    <TargetFramework>net10.0</TargetFramework>
  </PropertyGroup>
  <ItemGroup>
    <PackageReference Include="Nexer.Ui" Version="1.0.0-preview.2" />
    <PackageReference Include="Nexer.Xaml" Version="1.0.0-preview.2" />
  </ItemGroup>
</Project>
```

Write a window in XAML (`HelloWindow.xaml`) with a partial code-behind class:

```xml
<Window xmlns="https://nexer.dev/ui" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
        x:Class="MyApp.HelloWindow" Title="Hello" Width="30" Height="8" Centered="True">
  <Label X="2" Y="1" Text="Hello, Nexer!" />
  <Button X="10" Y="3" Text="&amp;OK" Click="OnOk" />
</Window>
```

```csharp
public partial class HelloWindow : Window
{
    public HelloWindow() => InitializeComponent();   // generated from the XAML
    private void OnOk(object? sender, EventArgs e) => Close();
}

// Program.cs
var app = new Application();
app.Windows.Add(new HelloWindow());
await using var host = await ConsoleTerminalHost.StartAsync(new ConsoleTerminalHostOptions());
await app.RunAsync(host);
```

To build from source, clone with submodules (`git clone --recurse-submodules`, or run
`git submodule update --init --recursive` in an existing clone) since XamlX is vendored in `external/XamlX`.

To see everything in action, run the demo in Windows Terminal or any other VT terminal:
`dotnet run --project samples\Nexer.Demo`. F10 or Alt+letter opens the menus, F6 switches windows and Alt+X exits.

## Controls at a glance

| Category | Controls |
|----------|----------|
| Application | `Application` (menu bar, desktop, status bar, themes), `Window`, `ScrollableWindow`, `Desktop` |
| Input | `Button`, `CheckBox`, `RadioGroup` + `RadioButton`, `Field`, `PasswordField`, `ComboBox`, `Spinner` |
| Display | `Label`, `Text` (scrolling, word-wrapped), `ProgressBar` |
| Lists and trees | `List`, `TreeView` + `TreeItem`, `DirectoryTreeItem`, `DirectoryList` |
| Layout | `Panel`, `SplitPane`, `HScroller`/`VScroller`, `BoxLayout`, `AnchorLayout`, `StretchLayout` |
| Menus and status | `Menu`, `MenuItem`, `SubMenu`, `MenuSeparator`, `StatusBar` + `StatusKey`, keyboard accelerators |
| Dialogs | `MessageBox`, `InputBox`, `FileOpenBox`, modal windows (`await window.ShowModalAsync<T>()`) |
| Terminal (`Nexer.Terminal`) | `Terminal` (run a shell or any CLI on a pseudo-terminal inside a window; long lines re-wrap when it is resized), `TerminalWindow`, `TerminalSession` |

Windows can be moved, resized, zoomed, tiled and cascaded, and can be translucent. All of this works from the keyboard and
the mouse. See [docs/controls.md](docs/controls.md) for the full API.

## XAML and data binding

- **Compiled at build time.** Every `.xaml` file is compiled into your assembly. You don't need a runtime parser or
  reflection, and XAML mistakes fail the build with file and line numbers.
- **Typed code-behind.** Each `x:Name` becomes a field, and `InitializeComponent()` is generated for you.
- **Compiled bindings.** `{Binding}` is checked against `x:DataType`, so a typo in a member name is a build error.
  Bindings support two-way binding, converters, `StringFormat`, `ElementName`/`RelativeSource`, validation,
  `ItemsSource` with `ObservableCollection`, and `ICommand`. Changes made to a view model on another thread are
  marshalled to the UI thread for you.
- **Data templates.** `List.ItemTemplate` shows each item as a row of widgets, for example for columns, colours or a
  progress bar. Bindings in the template are checked against the item type, and only the visible rows are built.
  Templates are newer than the `1.0.0-preview.2` packages, so for now they need a build from source.

```xml
<Window xmlns="https://nexer.dev/ui" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
        xmlns:local="clr-namespace:MyApp" x:Class="MyApp.PersonWindow" x:DataType="local:PersonViewModel">
  <Field Text="{Binding Name}" Width="20" />
  <List Y="2" Width="30" Height="5" ItemsSource="{Binding People}" SelectedItem="{Binding Selected}">
    <List.ItemTemplate>
      <DataTemplate>                                   <!-- one row; the item type comes from ItemsSource -->
        <Widget Height="1">
          <Label Text="{Binding Name}" MaxWidth="20" />
          <Label X="22" Text="{Binding Age}" />
        </Widget>
      </DataTemplate>
    </List.ItemTemplate>
  </List>
  <Button Y="8" Text="&amp;Remove" Command="{Binding RemoveCommand}" CommandParameter="{Binding Selected}" />
</Window>
```

```csharp
app.Windows.Add(new PersonWindow { DataContext = new PersonViewModel() });
```

For plain text rows, set `DisplayMemberBinding="{Binding Name}"` instead of a template. See
[docs/xaml.md](docs/xaml.md) and [docs/binding.md](docs/binding.md).

## Preview XAML in VS Code

Nexer Preview renders the active XAML document in an interactive VS Code terminal and updates it as you type,
including unsaved changes.

To build and install the extension from source, initialize the repository submodules as described above, then
install Node.js, npm and the .NET 10 SDK. From `tools\Nexer.VSCode`, run:

```powershell
npm install
npm run package
```

In VS Code, run **Extensions: Install from VSIX...** from the Command Palette and select the generated
`tools\Nexer.VSCode\nexer-preview-0.1.0.vsix`. Previewing requires VS Code 1.80 or later as a desktop client,
a trusted, non-virtual workspace, and the .NET 10 runtime on the extension host's `PATH`. For remote workspaces,
install the extension and runtime on the remote extension host.

Open a Nexer `.xaml` file and run **Nexer: Preview Active XAML** from the Command Palette. Focus the preview
terminal to interact with its controls. For example:

```xml
<Window xmlns="https://nexer.dev/ui"
        xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
        x:Class="Example.WelcomeWindow"
        Title="Welcome" Width="42" Height="12" Centered="True">
  <Label Text="Your name:" X="2" Y="1" />
  <Field Text="Ada" X="14" Y="1" Width="20" />
  <CheckBox Text="Remember me" X="2" Y="3" Checked="True" />
  <Button Text="&amp;Continue" X="14" Y="6" />
</Window>
```

![XAML beside its interactive Nexer preview in the VS Code terminal](docs/images/vscode-preview.png)

The preview is best-effort: it does not run application code, bindings, commands, or custom controls.
Unsupported features are reported in Problems. Invalid edits leave the last successful preview visible;
successful updates reset control state. See the [extension README](tools/Nexer.VSCode/README.md) for supported
roots, limitations, and additional commands.

## PowerShell job viewer

[samples/Nexer.PowerShell](samples/Nexer.PowerShell) is a module for PowerShell 7.6 or later (not published yet) that
adds `Show-NexerJob`: a full-screen view of your background jobs with their live, formatted output, which you can open
from the prompt with a key. See [docs/powershell.md](docs/powershell.md).

## Generic host and dependency injection

`Nexer.Extensions.Hosting` runs a Nexer application on the .NET generic host. The application and startup windows
are built by dependency injection, the host stops when the application exits, and stopping the host (`IHost.StopAsync`,
or SIGTERM, for example from `docker stop` or systemd) exits the application. The terminal runs in raw mode, so Ctrl+C
arrives as a key press, not a signal: it reaches your key bindings and embedded terminals, and doesn't stop the host.
Bind it yourself if you want it to quit, for example `<MenuItem Text="E&amp;xit" Shortcut="Ctrl+C" Command="Exit" />`:

```csharp
var builder = Host.CreateApplicationBuilder(args);
builder.Services.AddSingleton<IPeopleRepository, PeopleRepository>();
builder.Services.AddTransient<PersonViewModel>();
builder.AddNexer<MyApplication>(o => o.Terminal = new ConsoleTerminalHostOptions { MouseMotion = true })
       .AddStartupWindow<PersonWindow>()     // public PersonWindow(PersonViewModel vm) { InitializeComponent(); DataContext = vm; }
       .AddWindow<AboutWindow>();            // resolve later with IServiceProvider.GetRequiredService<AboutWindow>()
await builder.Build().RunAsync();
```

`builder.AddNexer` removes the console logger, because log output written to the console would corrupt the screen.
Log to a file or another sink instead. The application is registered as a singleton (also resolvable as
`Application`). To run on another terminal, for example a `HeadlessHost` in tests, set
`NexerHostOptions.TerminalHostFactory`. See [samples/Nexer.Extensions.Hosting.Demo](samples/Nexer.Extensions.Hosting.Demo)
for a complete app with injected services, a `BackgroundService` that updates the UI, and a `--smoke` switch.

## Develop and test without a terminal

`Nexer.Ui.Testing` runs your whole application headlessly. You can script keys, typing and mouse clicks, then check
the rendered screen, so UI tests run in CI like any other unit test:

```csharp
var driver = new UiDriver(new MyApplication(), 80, 25);
driver.Press("Alt+F");                       // open the File menu
Assert.Contains("Exit", driver.Text());      // the screen as text
var style = driver.Style(1, 0);              // colours and attributes of any cell
```

- **`--smoke`.** `dotnet run --project samples\Nexer.Demo -- --smoke` builds every demo window headlessly, renders
  one frame of each and exits 0. Add `--dump` to print the frames as text. It's a quick check that nothing
  throws and everything draws, and CI runs it on every pull request. Add the same switch to your own app's `Program.cs`
  (an interactive terminal isn't always available, for example in CI or for coding agents).
- **Screenshots.** `ScreenDump.Svg(driver.Frame)` turns any frame into an SVG with the real colours, like the
  images above. They are generated by `dotnet run --project samples\Nexer.Demo -- --screenshots docs\images`.
- **Coding agents.** The [`nexer-tui` skill](.github/skills/nexer-tui/SKILL.md) teaches agents to build, bind and
  test Nexer apps headlessly. It includes a ready-to-use starter template.

## Packages

| Package | Use it for |
|---------|------------|
| `Nexer.Ui` | The widget toolkit. It brings in the terminal host and the VT layers. |
| `Nexer.Xaml` | Compiling `.xaml` at build time and generating code-behind (a development dependency). |
| `Nexer.Ui.Testing` | Running applications headlessly in tests, and exporting SVG screenshots. |
| `Nexer.Extensions.Hosting` | Running applications on the .NET generic host with dependency injection (`builder.AddNexer<TApp>()`). |
| `Nexer.Xaml.Loader` | Loading XAML text at runtime. |
| `Nexer.Terminal` | Embedding interactive programs (bash, cmd, vim, ...) in a window: PTY + xterm-compatible emulator + `<Terminal>` control. |

The underlying VT layers (cell surfaces, input decoder, diffing renderer, console host and a headless terminal
emulator) are separate packages with no dependencies, so you can use them on their own. See [docs/core.md](docs/core.md).

## Learn more

- [Controls](docs/controls.md), [XAML](docs/xaml.md), [data binding](docs/binding.md)
- [Architecture and repository map](docs/architecture.md), [backend: input, rendering and hosting](docs/backend.md),
  [VT layers](docs/core.md), [terminal compatibility](COMPATIBILITY.md)
- [Contributing: build, test, CI and releases](CONTRIBUTING.md)

## License

MIT (see [LICENSE](LICENSE)). The ported Jexer code is MIT © Autumn Lamonte. See `THIRD-PARTY-NOTICES.txt` for the Unicode data.
