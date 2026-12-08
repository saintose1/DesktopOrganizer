param(
    [string]$OutputDir = "$PSScriptRoot\bin",
    [string]$Compiler = ""
)
$ErrorActionPreference = "Stop"
New-Item -ItemType Directory -Force -Path $OutputDir | Out-Null
$outDll = Join-Path $OutputDir "DesktopOrganizer.ShellHook.dll"
$src = Join-Path $PSScriptRoot "ShellHook.cpp"

if (-not $Compiler) {
    foreach ($candidate in @("C:\msys64\ucrt64\bin\g++.exe", "C:\msys64\mingw64\bin\g++.exe")) {
        if (Test-Path $candidate) { $Compiler = $candidate; break }
    }
    if (-not $Compiler) {
        $cl = Get-Command cl.exe -ErrorAction SilentlyContinue
        if ($cl) { $Compiler = $cl.Source }
    }
    if (-not $Compiler) {
        $gpp = Get-Command g++ -ErrorAction SilentlyContinue
        if ($gpp) { $Compiler = $gpp.Source }
    }
}

if (-not $Compiler) {
    throw "No C++ compiler found (expected MSVC cl.exe or MSYS2/MinGW g++.exe)."
}

if ([System.IO.Path]::GetFileName($Compiler).Equals("cl.exe", [System.StringComparison]::OrdinalIgnoreCase)) {
    $obj = Join-Path $OutputDir "ShellHook.obj"
    $lib = Join-Path $OutputDir "DesktopOrganizer.ShellHook.lib"
    $exp = Join-Path $OutputDir "DesktopOrganizer.ShellHook.exp"
    & $Compiler /nologo /O2 /LD /MT /GR- /DUNICODE /D_UNICODE /W4 /WX `
        "/Fo:$obj" "/Fe:$outDll" $src user32.lib gdi32.lib comctl32.lib kernel32.lib `
        /link "/IMPLIB:$lib"
    if ($LASTEXITCODE -ne 0) { throw "Failed to compile DesktopOrganizer.ShellHook.dll with MSVC" }
    Remove-Item -Force -ErrorAction SilentlyContinue $obj, $lib, $exp
} else {
    & $Compiler -shared -O2 -s -Wall -Wextra -Werror -fno-exceptions -fno-rtti -DUNICODE -D_UNICODE `
        -static-libgcc "-Wl,--kill-at" `
        $src -o $outDll -luser32 -lgdi32 -lcomctl32 -lkernel32
    if ($LASTEXITCODE -ne 0) { throw "Failed to compile DesktopOrganizer.ShellHook.dll with g++" }
}
Write-Host "Built $outDll ($((Get-Item $outDll).Length) bytes)"
