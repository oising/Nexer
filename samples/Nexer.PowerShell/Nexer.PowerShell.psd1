@{
    RootModule           = 'Nexer.PowerShell.psm1'
    NestedModules        = @('Nexer.PowerShell.dll')
    ModuleVersion        = '1.0.0'
    GUID                 = '6f0b1c1e-6d0a-4b57-9a35-0e3f5f6f2c71'
    Author               = 'Oisin Grehan'
    Copyright            = 'Copyright (c) 2026 Oisin Grehan'
    Description          = 'Shows background jobs and their live output in a full-screen Nexer viewer.'
    PowerShellVersion    = '7.6'
    CompatiblePSEditions = @('Core')
    FunctionsToExport    = @('Set-NexerJobKeyHandler')
    CmdletsToExport      = @('Show-NexerJob')
    VariablesToExport    = @()
    AliasesToExport      = @()
    PrivateData          = @{ PSData = @{ Prerelease = 'preview3'; ProjectUri = 'https://github.com/oising/Nexer' } }
}
