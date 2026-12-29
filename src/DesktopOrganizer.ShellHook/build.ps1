param(
    [string]$OutputDir = "$PSScriptRoot\bin",
    [string]$Compiler = "",
    [string]$Signer = ""
)
$ErrorActionPreference = "Stop"
if (!$Compiler) {
    if (Get-Command cl.exe -ErrorAction SilentlyContinue) { $Compiler = 'cl.exe' }
    elseif (Test-Path 'C:\msys64\ucrt64\bin\g++.exe') { $Compiler = 'C:\msys64\ucrt64\bin\g++.exe' }
    else { $Compiler = 'g++.exe' }
}
$exe = (Get-Command $Compiler -CommandType Application | Select-Object -First 1).Source
$tool = [IO.Path]::GetFileName($exe)
if ($tool -notin 'cl.exe','g++.exe') { throw 'Expected MSVC cl.exe or UCRT64 g++.exe.' }
$src = Join-Path $PSScriptRoot 'ShellHook.cpp'
New-Item -ItemType Directory -Force -Path $OutputDir | Out-Null
$oldPath = $env:PATH
Push-Location -LiteralPath $OutputDir
try {
    $env:PATH = (Split-Path -Parent $exe) + ';' + $oldPath
    $id = [Guid]::NewGuid().ToString('N')
    $dll = "DesktopOrganizer.ShellHook.dll"
    $final = Join-Path $PWD $dll
    $stage = New-Item -ItemType Directory -Path $id
    Push-Location -LiteralPath $stage.FullName
    try {
        if ($tool -eq 'cl.exe') {
            & $exe /nologo /O2 /LD /MT /GS /guard:cf /GR- /DUNICODE /D_UNICODE /W4 /WX /utf-8 /std:c++17 "/Fo$id.obj" "/Fe$dll" $src user32.lib gdi32.lib comctl32.lib kernel32.lib /link /MACHINE:X64 /DYNAMICBASE /HIGHENTROPYVA /NXCOMPAT /GUARD:CF /Brepro "/IMPLIB:$id.lib"
        } else {
            & $exe -std=c++17 -shared -O2 -s -Wall -Wextra -Werror -fno-exceptions -fno-rtti -DUNICODE -D_UNICODE -static -fstack-protector-strong "-Wl,--kill-at,--dynamicbase,--high-entropy-va,--nxcompat,--no-insert-timestamp" $src -o $dll -luser32 -lgdi32 -lcomctl32 -lkernel32
        }
        if ($LASTEXITCODE) { throw "ShellHook $tool compilation failed." }
        $item = Get-Item -LiteralPath $dll
        if ($Signer) { & "$PSScriptRoot\..\..\scripts\Sign-Release.ps1" $item.FullName $Signer }
        $hash = & "$PSScriptRoot\..\..\scripts\Test-ShellHook.ps1" -Path $item.FullName -Tool $tool -Signer $Signer
        Move-Item -LiteralPath $item.FullName -Destination $final -Force
        [IO.File]::WriteAllText("$final.sha256", $hash)
        Write-Host "Built win-x64 ShellHook ($exe, $hash)"
    } finally {
        foreach ($file in $dll,"$id.obj","$id.lib","$id.exp") {
            if (Test-Path -LiteralPath $file) { Remove-Item -LiteralPath $file -Force }
        }
        Pop-Location
        if (!(Get-ChildItem -LiteralPath $stage.FullName -Force)) { Remove-Item -LiteralPath $stage.FullName }
    }
} finally {
    $env:PATH = $oldPath
    Pop-Location
}
