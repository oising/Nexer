# PowerShell job viewer

`Nexer.PowerShell` is a sample application of Nexer: a PowerShell module that shows background jobs and
their live output in a full-screen viewer. Open it from the prompt, look at what your jobs are doing, close it, and
carry on typing.

It works with every kind of job `Get-Job` lists: `Start-Job`, `Start-ThreadJob`, `command &` and
`Invoke-Command -AsJob`.

## Try it

Requires PowerShell 7.6 or later. The module is not published yet; build it and import it from the build output:

```powershell
dotnet build samples\Nexer.PowerShell -c Release
Import-Module .\samples\Nexer.PowerShell\bin\Release\net10.0\Nexer.PowerShell.psd1
Set-NexerJobKeyHandler          # Alt+J opens the viewer; use -Chord for another key
```

```powershell
Start-ThreadJob -Name ticker { 1..100 | % { Get-Date; Start-Sleep 1 } }
Show-NexerJob                   # or press Alt+J
Get-Job ticker | Show-NexerJob  # only these jobs
```

## Keys

| Key | Action |
|---|---|
| Up, Down | Select a job, or scroll the output |
| Tab, Shift+Tab | Switch between windows |
| PgUp, PgDn, Home, End | Page through the list or output; End follows new output again |
| 1 to 6 | Show or hide a stream: 1 output, 2 error, 3 warning, 4 verbose, 5 debug, 6 information. The status bar lists the streams shown, with a dot for each hidden one: `Streams 12·456` |
| Enter | Open the job in a window of its own |
| S | Stop the job |
| Del | Remove a finished job (asks first) |
| Esc | Close the window, or the viewer |
| Q, Ctrl+C | Close the viewer |

A job with several child jobs, such as a remote job on several computers, lists them below it. Selecting the
parent shows the output of all of them.

## Good to know

- **Output is not consumed.** `Receive-Job` still returns everything afterwards. The reverse does not hold: what
  you already received without `-Keep` is gone from the job, so the viewer cannot show it.
- **The prompt waits while the viewer is open.** Jobs carry on. The key only works at the prompt, not while a
  command is running.
- **Order between streams.** Output that arrives while the viewer is open is shown in arrival order. Earlier output
  is shown one stream after another, because PowerShell does not record the order between streams.
- **Formatting** uses PowerShell's own formatters in a separate runspace. Format data that you or a module added to
  your session is not loaded there, so such objects get the default layout.
- **Long output.** The viewer starts from the last 5,000 records and keeps 10,000 lines of scrollback.

## How it works

`Show-NexerJob` runs the Nexer application on the pipeline thread, over the alternate screen. PowerShell is waiting for
the cmdlet meanwhile, so nothing else reads keys or draws.

- `JobLog` takes note of each record as it is added to a job's streams, without removing anything from them.
- `JobFormatter` passes objects to `Out-String -Stream` on a thread and runspace of its own.
- `JobOutputView` feeds the resulting text to a `VtEmulator`, which handles colours, wrapping and scrollback.
- `JobListWindow` and `JobOutputWindow` are XAML windows around the two custom-drawn controls, `JobListView` and
  `JobOutputView`.
