function Set-NexerJobKeyHandler {
    <#
    .SYNOPSIS
    Binds a PSReadLine key that opens the Nexer job viewer from the prompt.
    .DESCRIPTION
    The line being edited is kept. Add this to your profile to have the key in every session.
    .PARAMETER Chord
    The key to bind, in PSReadLine's format. The default is Alt+j.
    .EXAMPLE
    Set-NexerJobKeyHandler -Chord F12
    #>
    [CmdletBinding()]
    param(
        [Parameter(Position = 0)]
        [ValidateNotNullOrEmpty()]
        [string[]] $Chord = 'Alt+j'
    )

    Set-PSReadLineKeyHandler -Chord $Chord -BriefDescription 'ShowNexerJob' -Description 'Show background jobs and their live output' -ScriptBlock {
        $before = $Host.UI.RawUI.WindowSize
        Show-NexerJob
        # The alternate screen restores the prompt as it was, which is wrong if the terminal was resized meanwhile.
        if ($Host.UI.RawUI.WindowSize -ne $before) { [Microsoft.PowerShell.PSConsoleReadLine]::InvokePrompt() }
    }
}

Export-ModuleMember -Function Set-NexerJobKeyHandler -Cmdlet Show-NexerJob
