param([Parameter(Mandatory)][string]$Dll, [Parameter(Mandatory)][string]$Tool)
$ErrorActionPreference = 'Stop'
$dir = New-Item -ItemType Directory -Path (Join-Path (Split-Path -Parent $Dll) ([guid]::NewGuid().ToString('N')))
$bad = Join-Path $dir.FullName 'negative.dll'
try {
    $expected = & "$PSScriptRoot\Test-ShellHook.ps1" -Path $Dll -Tool $Tool
    $bytes = [IO.File]::ReadAllBytes((Get-Item -LiteralPath $Dll).FullName)
    $index = [Text.Encoding]::ASCII.GetString($bytes).IndexOf("DO_AttachV2", [StringComparison]::Ordinal)
    if ($index -lt 0) { throw 'No export name for negative test.' }
    $bytes[$index] = 88
    [IO.File]::WriteAllBytes($bad, $bytes)
    foreach ($case in 'missing','stale','export') {
        $rejected = $false
        try {
            switch ($case) {
                'missing' { & "$PSScriptRoot\Test-ShellHook.ps1" -Path "$bad.missing" -Tool $Tool }
                'stale'   { & "$PSScriptRoot\Test-ShellHook.ps1" -Path $Dll -Tool $Tool -ExpectedHash ('0' * 64) }
                'export'  { & "$PSScriptRoot\Test-ShellHook.ps1" -Path $bad -Tool $Tool }
            }
        } catch { $rejected = $true }
        if (!$rejected) { throw "Negative DLL test failed: $case" }
    }
} finally {
    if (Test-Path -LiteralPath $bad) { Remove-Item -LiteralPath $bad }
    Remove-Item -LiteralPath $dir.FullName
}
