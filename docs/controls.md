# Nexer.Ui controls

Port of Jexer's widget/window system (MIT, © Autumn Lamonte) to .NET with a XAML-first API.

## Progress

| Milestone | Status |
|---|---|
| a-core (Widget, WidgetCollection, DrawContext, Rect/Thickness/KeyGesture/Command, ColorTheme, HeadlessHost) | done |
| a-windowing (Window, Desktop, Application loop, z-order, modal) | done |
| a-menus (MenuBar/Menu/MenuItem/SubMenu/StatusBar/accelerators) | done |
| a-controls (Label, Button, CheckBox, RadioGroup/RadioButton, Field, PasswordField, Spinner, ProgressBar, Text, HScroller/VScroller) | done |
| a-scrolling (ScrollableWindow, Panel, SplitPane) | done |
| a-lists (List, ComboBox, TreeView, DirectoryList) | done |
| a-dialogs (MessageBox, InputBox, FileOpenBox, exit confirmation) | done |
| a-translucence (window/menu alpha blending, blended shadows) | done |

## Public API overview (for XAML authors)

All types are in XML namespace `https://nexer.dev/ui`.

### Nexer.Ui

- `Widget` — base of every element. `[Content] Children` (WidgetCollection), `Name`, `Tag`, `X`, `Y`, `Width`,
  `Height`, `Bounds` (`Rect`), `Enabled`, `Visible`, `TabStop`, `Layout` (LayoutManager), `Resources`
  (`ResourceDictionary`, `IResourceProvider` lookups walk parent → window → application). Implements
  `ISupportInitialize`: layout is suspended until the outermost `EndInit`.
- `Window` (non-sealed, XAML root) — `Title`, `Resizable`, `Modal`, `Centered`, `CloseBox`, `ZoomBox`,
  `HideOnClose`, `AbsolutePosition`, `Minimum/MaximumWidth/Height`, border styles, `OwnTheme`, `StatusBar`,
  `DialogResult`. Events `Closing` (cancelable), `Closed`, `Activated`, `Deactivated`. `Show()`, `Hide()`,
  `Close()`, `Close(result)`, `Task<object?> ShowModalAsync()`, `Task<T?> ShowModalAsync<T>()`, `Maximize()`,
  `Restore()`, `Center()`.
- `Desktop` — background behind all windows (`Application.Desktop`); can host widgets.
- `Application` — `Windows` (add to show), `Menus`, `Desktop`, `Theme`, `Resources`, `HideMenuBar`,
  `HideStatusBar`, `SmartPlacement`, `ConfirmExit`, `FocusFollowsMouse`, `DoubleClickTime`. Run with
  `app.Run(host)` (blocks) or `await app.RunAsync(host)` (dedicated UI thread). `Exit()`, `Post`, `Invoke`,
  `InvokeAsync`, `AddTimer`, `PostCommand`/`ExecuteCommand`, `OpenContextMenu`, `TileWindows`,
  `CascadeWindows`, `CloseAllWindows`. `Application.Current` is the last created/attached application.
- `DrawContext` — clip/offset drawing over a `CellSurface` (PutChar, PutString, HLine, VLine, Fill, DrawBox,
  DrawBoxShadow). Override `Widget.Draw(DrawContext)` for custom widgets.
- `ColorTheme` — all Jexer default keys (generated from `bits/ColorTheme.java` by
  `Themes/generate_theme_defaults.py`), `SetColor(key, "bold white on blue")`, `Load(TextReader)`. In XAML a theme takes `ThemeColor` children
  (`<Window.OwnTheme><ColorTheme><ThemeColor Key="tlabel" Style="bold yellow on blue" /></ColorTheme></Window.OwnTheme>`;
  `Style` is converted at compile time); a new `ColorTheme` starts from the defaults.
- Parse-able value types: `Rect` (`"x,y,w,h"`), `Thickness` (`"1"`, `"h,v"`, `"l,t,r,b"`), `KeyGesture`
  (`"Ctrl+Q"`, `"Alt+F"`, `"F10"`, `"Shift+Tab"`, `"Ctrl+Plus"`), `Command` (`"Exit"`, `"Tile"`, any name),
  `BorderStyle` (`"Single"`, `"Double"`, `"SingleVDoubleH"`, `"SingleHDoubleV"`, `"Round"`, `"None"`).
- Mnemonics: `"&File"` underlines/accelerates `F`; write `&&` for a literal ampersand (`"Save && &Quit"`).
  `MnemonicString` exposes the parsed result for custom widgets.
- Mouse: widgets receive `UiMouseEvent` (`MouseAction`, button, local and absolute coordinates) already re-based
  into their local coordinates; double-clicks are synthesized by the application.
- Timers: `Application.AddTimer(interval, action, recurring)` returns a `UiTimer` (dispose to cancel).

### Nexer.Ui.Controls

- `Label` — `Text` (mnemonic; sets width), `MaxWidth` (cuts the text; 0 = no limit), `UseMnemonic` (default true, false
  in a data template: whether `&` marks a mnemonic), `ColorKey`, `MatchWindowBackground`, `Command`, `Click` (raised by
  Alt+mnemonic). Never focused.
- `Button` — `Text` (mnemonic; width = label + 3, height 2 incl. shadow), `ShowShadow`, `Command`, `Click`.
  Mouse release, Enter, Space or Alt+mnemonic.
- `CheckBox` — `Text`, `Checked`, `MatchWindowBackground`, `Command`, `Changed`.
- `RadioGroup` — `Text` (caption), content = `RadioButton`s (placed automatically, ids 1..n), `Selected`
  (id, 0 = none), `SelectedButton`, `RequiresSelection`, `SelectionChanged`. `RadioButton` — `Text`,
  `IsSelected` (settable before adding), `Id`.
- `Field` — `Text`, `Fixed`, `InsertMode`, `BackgroundChar`, `ActiveColorKey`/`InactiveColorKey`, `Changed`
  (every edit), `Submitted` (Enter), `LostFocus` (leaves the focus path). Bracketed paste is inserted as typed text. `PasswordField` shows `*` when
  unfocused.
- `Spinner` — `SpinUp`/`SpinDown` events. `ProgressBar` — `Minimum`, `Maximum`, `Value`, glyph properties.
- `Text` — read-only word-wrapped scrolling text: `Content` (paragraphs separated by a blank line),
  `Justification` (None/Left/Center/Right/Full), `LineSpacing`, `ColorKey`, `AddLine`. (The class is named
  `Text`, so the string property is `Content`.)
- `HScroller`/`VScroller` (`Minimum`, `Maximum`, `Value`, `SmallChange`, `BigChange`, `ValueChanged`) and the
  `ScrollableWidget` base (internal scrollers on the right/bottom edges). Scrollers are never focused.
- `ScrollableWindow` (non-sealed window) — `HasVerticalScroller`/`HasHorizontalScroller` put scrollers on the
  right/bottom border; `VerticalValue`, `HorizontalValue`, `ToHome`/`ToEnd`; override `ReflowData` to update
  ranges on resize.
- `Panel` — `Title`, `TitlePosition` (TopLeft/Top/TopRight/BottomLeft/Bottom/BottomRight), `BorderStyle`
  (default None); fills its area with `tpanel.border`.
- `SplitPane` — `Vertical` (default true), `Split`, `Left`/`Right` (= `Top`/`Bottom`), `FocusFollowsMouse`;
  content = up to two panes. The divider is dragged with the mouse; nested split panes draw ┤ ├ ┬ ┴ ┼ junctions.
  A Panel/SplitPane that is a window's only child fills the client area (also when added unsized); the border
  scrollers of a `ScrollableWindow` do not count as children for this rule. Custom widgets opt in by overriding
  `Widget.FillsWindow`.
- `List` — `[Content] Items` (strings; `ReplaceAll`) or `ItemsSource` + `DisplayMemberBinding`, `ItemTemplate` (a
  `DataTemplate`: rows of widgets, display only, see [binding.md](binding.md)), `SelectedIndex`,
  `SelectedItem` (`object?`: the string, or the source item), `SelectedText`, events `SelectionChanged`,
  `ItemActivated` (Enter/double-click), `ItemClicked`.
- `ComboBox` — `[Content] Items` or `ItemsSource` + `DisplayMemberBinding`, `Text`, `SelectedIndex`, `SelectedItem`,
  `LimitToListValue` (default true), `MaxValuesHeight`, `ShowList`/`HideList`, `Changed` event. Alt+Down or a
  click on the arrow opens the list.
- `TreeView` — `[Content] Root` (a `TreeItem`) or `ItemsSource` + `DisplayMemberBinding` + `ChildrenBinding`,
  `SelectedItem` (`object?`: the `TreeItem`, or the source item), `SelectedTreeItem`, `Select(item, center)`, `VisibleItems`, events
  `SelectionChanged`/`ItemActivated`. `TreeItem` is a model object (not a widget): `Text`, `[Content] Items`,
  `IsExpanded`, `IsExpandable`, `IsSelectable`, `Tag`, virtual `OnExpand` for lazy loading.
- `DirectoryTreeItem` (`Path`; static `OpenPath(view, path)`) and `DirectoryList` (`Path`, `Filter` = regexes
  separated by ';', `Filters`, `Files`, `SelectedFile`, `Refresh`).
- Dialogs (modal, centred; all results via `Task`):
  - `MessageBox` — `Title`, `Message` (lines split on `\n`), `Buttons` (`MessageBoxButtons` Ok/OkCancel/YesNo/
    YesNoCancel), `Result` (`MessageBoxResult`); `await box.ShowAsync()` or
    `MessageBox.ShowAsync(app, title, message, buttons)`. Letters o/c/y/n (plain or Alt) pick a button.
  - `InputBox : MessageBox` — `Text`; `InputBox.ShowAsync(app, title, message, text, buttons)` returns the text,
    or null for Cancel/No. Enter in the field chooses OK/Yes.
  - `FileOpenBox` — `Path`, `Type` (`FileOpenBoxType` Open/Save/Select), `Filter`, `FileName`;
    `FileOpenBox.ShowAsync(app, path, type, filter)` returns the file name or null (Esc/Cancel).
  - `Command.Exit` with `Application.ConfirmExit` (default true) asks "Exit application?" (Yes/No).
  - Dialog windows build their content in `Window.OnAddedToApplication` (so they can fit the screen).

### Nexer.Ui.Layout

- `StretchLayout`, `BoxLayout` (`Orientation`), `AnchorLayout` with the attached property
  `AnchorLayout.Anchor` (`GetAnchor`/`SetAnchor`, `AnchorEdges` flags Left/Top/Right/Bottom). Set as
  `Window.Layout` (any widget's `Layout`).

### Nexer.Ui.Menus

- `Menu` (`Title` with mnemonic; content = items), `MenuItem` (`Text`, `Shortcut` KeyGesture, `Checkable`,
  `Checked`, `Icon`, `Command` (`ICommand`), `CommandParameter`, `Click` event), `MenuSeparator`, `SubMenu` (content = nested items).
  Add menus to `Application.Menus`. Alt+mnemonic or F10 opens the menu bar; accelerators work whenever no menu
  is open and no modal window is shown.
- `StatusBar` (`Text`, `[Content] Keys`) of `StatusKey` (`Key`, `Text`, `Command`, `Click`); set
  `Window.StatusBar` (the desktop's status bar is shown when there are no windows).

### Nexer.Terminal (separate package)

Runs an interactive program on a pseudo-terminal and shows it in a window. The control is in the default XAML
namespace (`https://nexer.dev/ui`) once the assembly is referenced.

- `Terminal` (widget) — `Session` (a `TerminalSession`; bind it to let a view model own the process) or
  `Command` / `Arguments` (split like a shell) / `WorkingDirectory` to start a process when the control is attached
  (disposed on detach). `ScrollbackLines` (2000), `CloseOnExit`, `AllowClipboardWrite` (OSC 52, off). Read-only:
  `Title` (OSC 0/2), `IsRunning`, `ExitCode`, `ScrollOffset`, `SelectedText`. Events (UI thread): `Exited`,
  `StartFailed`, `TextSelected`, `ClipboardWrite`. `Send(string)` types text into the child.
  Input: keys/paste/focus are encoded as xterm sequences (honouring cursor-key/keypad modes and bracketed paste);
  the mouse is forwarded when the child enables tracking, otherwise drag selects text and the wheel scrolls back.
  Shift+PgUp/PgDn/Home/End scroll back; typing snaps to the bottom. The PTY is resized with the control.
  While the child runs and the control has focus, every key goes to it, even in an ordinary `Window` (Tab,
  Alt+letter, F-keys, Ctrl+W, menu accelerators); `EscapeKey` (default Shift+F10) opens the menu bar. Host focus
  changes (`Application.HostFocused`) are reported to the child when it enables mode 1004.
- `TerminalWindow` — a window holding one `Terminal` that fills it, with the same key capture and `EscapeKey`.
  Title is `"{BaseTitle} - {osc title}"` plus `" [exited N]"`. `OwnsSession`, `CloseOnExit`. Can be a XAML root.
- `TerminalSession` — connection + emulator + I/O loops, usable without UI: `StartAsync(PtyStartInfo)`,
  `new TerminalSession(ITerminalConnection, cols, rows)` + `Start()`, `Send`, `Resize`, `GetText()`,
  `WaitForTextAsync(text, timeout)`, `Completion` (exit code), events `Updated`, `TitleChanged`, `Bell`, `Exited`.
- Connections: `PtyConnection` (Porta.Pty; sets `TERM=xterm-256color`, `COLORTERM=truecolor`) and
  `StreamConnection` (any stream pair: tests, sockets).
- `VtEmulator` (`Nexer.Terminal.Emulation`) works headless on its own: `Feed(bytes)`, `Complete()` at EOF,
  `Screen` (an `IReadOnlyCellSurface` of the visible primary/alternate screen), `GetText()`, `Respond` for replies.
  It replaced `Nexer.Emulation` and is the oracle for the renderer fidelity tests. See `COMPATIBILITY.md`.
- Resizing: when the width changes, soft-wrapped lines of the primary screen and its scrollback are re-wrapped, and
  the cursor, a scrolled-back view and the selection stay on their text. The alternate screen is not re-wrapped
  (full-screen programs repaint it). Turn this off with `VtEmulatorOptions.ReflowOnResize`. See `COMPATIBILITY.md`.
- Not supported yet: left/right margins (DECSLRM), sixel/inline images, VT52, 132-column mode.

```xml
<TerminalWindow xmlns="https://nexer.dev/ui" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                x:Class="MyApp.ShellWindow" BaseTitle="Shell" Width="82" Height="26" Centered="True" />
<!-- or inside any window -->
<Terminal Command="bash" Arguments="-l" Width="80" Height="24" />
```

### Testing (Nexer.Ui.Testing)

- `HeadlessHost : ITerminalHost` with `ManualTimeProvider`, scripted input (`EnqueueKey`, `EnqueueGesture`,
  `EnqueueText`, `EnqueueClick`, `EnqueueDrag`, `EnqueuePaste`, `Resize`), captured `Frame` (`ScreenSnapshot`).
- `UiDriver` — attaches an application and pumps until idle after each step (`Press("Alt+F")`, `Type`,
  `Click`, `Drag`, `Advance(TimeSpan)`, `Text()`, `Row(y)`, `Style(x, y)`).
- `ScreenDump.Text` / `ScreenDump.Attributes`; `ScreenSnapshot` cell accessors `GetText`, `GetStyle`, `GetRole`,
  `GetRowText`.
- `ScreenDump.Svg(frame, SvgOptions?)` renders a frame (or region) as a deterministic SVG. Indexed colours use Jexer's
  VGA palette, with bold meaning bright. Box-drawing and block characters are drawn as shapes so borders join in any
  font. The README screenshots are made with it (`Nexer.Demo -- --screenshots docs\images`).

## Data binding support (controls side)

See [binding.md](binding.md) for the binding feature as a whole; this is what the controls provide.

- **Change notification**: `Widget` implements `INotifyPropertyChanged`. Authorable properties of all widgets
  raise `PropertyChanged` when their value changes (setters use `SetProperty`), including changes made by the
  user: typing/deleting/pasting in a `Field` (`Text`), toggling a `CheckBox` (`Checked`), choosing a radio button
  (`RadioGroup.Selected`, `RadioButton.IsSelected`), moving a `List`/`ComboBox`/`TreeView` selection
  (`SelectedIndex`/`SelectedItem`, `ComboBox.Text`), scroller clicks/drags (`Value`, `VerticalValue`,
  `HorizontalValue`), dragging a `SplitPane` divider (`Split`) and focus changes (`IsActive`). Existing events
  (`Changed`, `SelectionChanged`, `ValueChanged`…) still fire as before.
- `[BindsTwoWayByDefault]`: `Field.Text`, `CheckBox.Checked`, `RadioGroup.Selected`, `List.SelectedIndex`/`SelectedItem`,
  `ComboBox.Text`/`SelectedIndex`/`SelectedItem`, `TreeView.SelectedItem`, scroller `Value`,
  `ScrollableWidget`/`ScrollableWindow` `VerticalValue`/`HorizontalValue` and `SplitPane.Split` (not
  `ProgressBar.Value`). A test checks every attributed property notifies on simulated input.
- **Lifecycle**: `IsAttachedToTree` is true while a widget's window belongs to an application (windows, the desktop
  and menu-bar menus are attached when added; context menus only while open). `AttachedToTree` is raised parent
  first, `DetachedFromTree` children first; inserting/removing a subtree into/from an attached parent raises them
  for the subtree; repeated calls are no-ops. A `SubMenu`'s nested menu follows its item. Override
  `OnAttachedToTree`/`OnDetachedFromTree` for subscriptions that must not outlive the tree.
- **DataContext**: local value, else the parent's, else (for windows/the desktop/menus) `Application.DataContext`;
  a `SubMenu`'s nested menu inherits from the item. `DataContextChanged` is raised across the subtree on local
  changes of an ancestor, on re-parenting, on attaching to an application and on `Application.DataContext` changes.
  Setting `DataContext = null` reverts to the inherited value.
- **Commands**: `Command` on `Button`, `MenuItem`, `CheckBox`, `Label` and `StatusKey` is an `ICommand` with a
  `CommandParameter`. A named `Command` (`Command="Exit"`) is dispatched through `Application.ExecuteCommand`; other
  commands run `Execute(CommandParameter)` when `CanExecute` is true (after the `Click` event). While attached a
  widget subscribes to `CanExecuteChanged` (marshalled to the UI thread); `IsEffectivelyEnabled` =
  `Enabled && CanExecute(CommandParameter)` drives drawing, focus, mnemonics and accelerators without changing
  `Enabled`. `StatusKey` (not a widget) checks `CanExecute` when pressed.
- **ItemsSource**: `List`, `ComboBox` and `TreeView` accept any `IEnumerable`; `DisplayMemberBinding` (an
  `IBinding`, evaluated per item with `BindingOperations.Evaluate`) or `ToString()` gives the text. An
  `INotifyCollectionChanged` source is observed while attached (Add/Remove/Replace/Move update incrementally and keep
  the selected item; Reset and off-thread changes resynchronise) and re-read on attach. `Items` and `ItemsSource`
  (`Root` and `ItemsSource` for `TreeView`) are mutually exclusive: the other throws `InvalidOperationException`
  while one is in use. `SelectedItem` is the source item and can be set to one (a value set before the items arrive
  is applied when they do). `TreeView` shows the source items as the top level (no root row); `ChildrenBinding`
  gives each item's children, read when the item is first expanded (the expander shows when the collection is
  non-empty, or for non-`ICollection` children), observed while attached; generated items are reused by identity
  so expansion survives changes. Items render as text, or in a `List` through an `ItemTemplate`. While attached, `List` and `TreeView`
  re-read an item's text when the item raises `PropertyChanged` for the first segment of `DisplayMemberBinding`
  (`ComboBox` and deeper segments are not observed: raise a Reset/Replace to refresh).
- **Validation visuals**: Nexer extension theme keys (`ColorTheme.ExtensionColorSpecs`, applied after the
  generated Jexer defaults; not in Jexer): `tfield.error` (also `PasswordField` and a `ComboBox`'s field),
  `tcheckbox.error`, `tcombobox.error` (the arrow), `tlist.error` (unselected rows) and `tstatusbar.error`. Controls
  use them while `Validation.GetHasErrors(this)`. The first error of the focused widget (or its nearest ancestor
  with errors) replaces the status bar row of the active window, Jexer-style, until it is fixed or focus moves.

## Design notes

- Coordinates: Jexer's model. `X/Y` are relative to the parent's client origin; windows have a one-cell border
  (`ChildOffset` = 1), so children of a window at (0,0) draw at window column 1, row 1. Window positions are
  absolute screen positions once shown; positions authored before the window is added are desktop-relative
  (as Jexer's TWindow constructor adds the menu bar height).
- `Application.Windows[0]` is the front (active) window; drawing is back to front.
- Threading: one UI thread. `ProcessPending` drains input, posted work and timers, then draws if anything
  changed and calls `host.Present`. A `SynchronizationContext` posts continuations back to the loop, so
  `await` inside handlers resumes on the UI thread. Modal windows are just windows that capture input; there
  are no nested loops.
- Mnemonic passes for Alt+key inside windows: buttons, then labels, then radio buttons, then check boxes.

- Translucence (`Application.Translucence`, `Window.Alpha` 0–255, default 242 = 95%): each window/menu is drawn
  opaquely, then blended per channel over what was underneath (blank overlay cells let underlying glyphs show
  through, except hatch characters and glyphs that would be invisible), followed by a black shadow blended at
  30% of the alpha. Palette colours are resolved with Jexer's default VGA palette (bold brightens colours 0–7);
  blended cells are emitted as RGB. With translucence off, windows draw Jexer's classic opaque box shadow.

## Deviations from Jexer

- Initial focus: the first enabled tab stop added keeps the focus (Jexer activates the last added child).
- `Closing` can cancel a close; `Closed` fires afterwards and completes `ShowModalAsync`.
- F10 opens the first menu (Jexer only uses Alt+mnemonic).
- Cascade starts at the top of the desktop (Jexer starts at row 1 regardless of the menu bar).
- Smart placement: fixed the overlap-sum index bug (§9); the current position wins ties; windows not yet
  placed are ignored.
- `GetBorder`-style colour lookups have no side effects; mouse events are immutable records
  (`UiMouseEvent.RelativeTo`).
- Paste events go to the focused widget's `OnPaste` (Jexer sends them as keystrokes).
- A click that also moved the mouse still records the click time for double-click detection.
- Pressed close/zoom glyphs are drawn while the button is held (state cleared on release anywhere).
- `Field` is rune-aware (Jexer mixes UTF-16 indices and code points); `Spinner`/`Field`/`CheckBox` actions are
  CLR events. Scrollers clamp page steps the same way but expose `ValueChanged`.
- `RadioGroup.SelectionChanged` is new (Jexer has no group action).
- Button shadows use a black foreground over the existing background (Jexer: RGB black).
- `SplitPane` panes can be set through properties or as content, in any order; `Left`/`Top` and `Right`/`Bottom`
  are the same two slots (Jexer throws for the wrong orientation). The split stays centred until `Split` is set
  or the divider is dragged. `removeSplit`/`replaceWidget` are not ported (set the pane properties instead).
- Size changes invalidate the screen, so property-driven resizes repaint without an explicit refresh.
- `List.SelectionChanged` also fires for clicks and programmatic changes; a `SelectedIndex` set while the list
  is empty is applied when items arrive.
- `ComboBox` keeps its text when `Items` change (Jexer clears it).
- Tree items are model objects rather than widgets; Up/Down select the first row when nothing is selected
  (Jexer ignores them). Directory and file names are sorted ordinally (Jexer: unsorted file listing).
- Dialogs are awaited (`ShowAsync`) instead of blocking in a nested loop. `FileOpenBox` lays out its content in code
  instead of using an anchored layout manager; the tree view's selection (not only Enter) updates the file list.
- `Application.Translucence` is off by default (Jexer: on) because blended cells need a true-colour terminal.

## Known gaps

- Field clipboard commands (cut/copy/paste/clear) are not implemented (no clipboard abstraction yet);
  bracketed paste works.
- Buttons are square style only (Jexer's round/diamond/arrow styles need pixel images).

## XAML integration fixes

Found while compiling XAML against the real controls (`tests\Nexer.Ui.Xaml.Tests`):

- `List.Items`, `ComboBox.Items` and `TreeView.Root` are now `[Content]` properties (before, items written as content
  were routed to the inherited `Widget.Children` and failed to compile).
- `ColorTheme` implements `IAddChild<ThemeColor>` so themes (and therefore `CellStyle` values) can be authored in XAML.
- The "only child fills the window" rule ignores a `ScrollableWindow`'s border scrollers, and also applies when a
  scrollable window is resized.
- `Application` works as an `x:Class` XAML root (menus in `<Application.Menus>`, `<Application.Resources>`).

## Notes from the demo (integration)

- Key routing: the active window's shortcut keys (button mnemonics, `Alt+letter`) win over menu accelerators and
  `Alt+letter` menu mnemonics. Pick button mnemonics that do not clash with the menu bar titles (the demo's main
  window uses "Ope&n" because Alt+E opens the Edit menu). Menu accelerators are ignored while a modal window is active.
- Framework hooks are `protected internal virtual` (`Draw`, `OnKeypress`, `OnClosed`, `OnAddedToApplication`,
  `OnCommand`); app assemblies override them as `protected override`. `Application.OnCommand` is `protected virtual`.
- Windows that own timers should create them in `OnAddedToApplication` and dispose them in `OnClosed`
  (see `DemoMainWindow`).
- A `ScrollableWindow` with a virtual canvas overrides `Draw` (offsetting by `HorizontalValue`/`VerticalValue`),
  `ReflowData` (setting the scrollers' maximums) and `OnKeypress` (see `DemoScrollableWindow`).
- `TileWindows` follows Jexer's integer arithmetic: two windows on a 23-row desktop are 11 rows each, leaving one row
  uncovered.
- `PasswordField` draws `Width - 2` stars when inactive regardless of the text length (Jexer behaviour).
