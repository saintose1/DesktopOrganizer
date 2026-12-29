# Local unsigned builds or a release signed with a CurrentUser Code Signing certificate.
param(
    [string]$Version = "",
    [ValidateSet("cl.exe","g++.exe")][string]$Compiler = "g++.exe",
    [string]$Signer = "",
    [string]$Iscc = "",
    [switch]$RequireInstaller,
    [string]$ArtifactRoot = "artifacts"
)
$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $PSScriptRoot
Push-Location -LiteralPath $root
$oldPath = $env:PATH
try {
    $projectVersion = ([xml](Get-Content 'Directory.Build.props')).Project.PropertyGroup.Version
    if (!$Version) { $Version = $projectVersion }
    if ($Version -cne $projectVersion -or $Version -cnotmatch '^(0|[1-9]\d*)\.(0|[1-9]\d*)\.(0|[1-9]\d*)$') { throw 'Version must match Directory.Build.props.' }
    if ($Signer -and $Signer -notmatch '^[a-f0-9]{40}$') { throw 'Invalid certificate thumbprint.' }
    if (Test-Path '.tools/dotnet/dotnet.exe') { $env:PATH = "$root\.tools\dotnet;$env:PATH" }
    if ($Compiler -eq 'g++.exe' -and !(Get-Command $Compiler -ErrorAction SilentlyContinue) -and (Test-Path 'C:\msys64\ucrt64\bin\g++.exe')) {
        $env:PATH = "C:\msys64\ucrt64\bin;$env:PATH"
    }
    $exe = Get-Item -LiteralPath (Get-Command $Compiler -CommandType Application | Select-Object -First 1).Source
    $artifacts = (New-Item -ItemType Directory -Path $ArtifactRoot -Force).FullName
    $build = Join-Path $artifacts 'astra'
    if ((Split-Path -Leaf $artifacts) -eq 'astra') { $build = $artifacts }
    $stage = New-Item -ItemType Directory -Path (Join-Path $build ("packages\" + [guid]::NewGuid().ToString('N')))
    $out = Join-Path $stage.FullName 'DesktopOrganizer'
    $properties = @('--artifacts-path',$build,'-c','Release','-warnaserror',"-p:ShellHookCompiler=$Compiler")
    if ($Signer) { $properties += "-p:ReleaseSigner=$Signer" }
    & dotnet test DesktopOrganizer.sln @properties
    if ($LASTEXITCODE) { throw "Tests failed." }
    & dotnet publish src/DesktopOrganizer.App/DesktopOrganizer.App.csproj @properties -r win-x64 --self-contained true -p:DebugType=none -o $out
    if ($LASTEXITCODE) { throw "Publish failed." }
    $dll = 'DesktopOrganizer.ShellHook.dll'
    $hash = [IO.File]::ReadAllText((Join-Path $build "obj\DesktopOrganizer.Infrastructure\native\Release\net10.0\win-x64\$dll.sha256"))
    $hook = Join-Path $out $dll
    & "$PSScriptRoot\Test-ShellHook.ps1" -Path $hook -Tool $Compiler -ExpectedHash $hash -Signer $Signer
    & "$PSScriptRoot\Test-NativeFailures.ps1" -Dll $hook -Tool $Compiler
    $required = @('DesktopOrganizer.App.exe','DesktopOrganizer.App.dll','DesktopOrganizer.Core.dll','DesktopOrganizer.Infrastructure.dll')
    foreach ($binary in $required) {
        $file = Get-Item -LiteralPath (Join-Path $out $binary)
        if ($Signer) { & "$PSScriptRoot\Sign-Release.ps1" $file.FullName $Signer }
    }
    $branding = Join-Path $root 'src/DesktopOrganizer.App/Assets/Branding'
    $icon = Join-Path $branding 'application.ico'
    foreach ($image in 'DesktopOrganizer.App.exe','DesktopOrganizer.App.dll') {
        & "$PSScriptRoot\Test-Branding.ps1" -Image (Join-Path $out $image) -Icon $icon
    }
    $tray = 'Assets/Branding/tray.ico'
    if ((Get-FileHash (Join-Path $out $tray)).Hash -ne (Get-FileHash (Join-Path $branding 'tray.ico')).Hash) {
        throw 'Unexpected tray icon.'
    }
    Copy-Item -LiteralPath 'LICENSE','docs/RECOVERY.md' -Destination $out
    $zip = Join-Path $stage.FullName "DesktopOrganizer-$Version-win-x64.zip"
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    [IO.Compression.ZipFile]::CreateFromDirectory($out, $zip)
    $archive = [IO.Compression.ZipFile]::OpenRead($zip)
    try {
        $expected = $required + $dll + $tray + @('LICENSE','RECOVERY.md','DesktopOrganizer.App.deps.json',
            'DesktopOrganizer.App.runtimeconfig.json','coreclr.dll','PresentationFramework.dll')
        $names = [Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
        foreach ($entry in $archive.Entries) {
            $name = $entry.FullName.Replace('\','/')
            if (!$names.Add($name) -or ($name -notin $expected -and $name -ne 'createdump.exe' -and
                $name -notmatch '^(?:[\w-]+/)?[\w.+-]+\.dll$')) { throw "Unexpected or duplicate entry $name" }
            $stream = $entry.Open()
            try { $actual = (Get-FileHash -InputStream $stream -Algorithm SHA256).Hash }
            finally { $stream.Dispose() }
            if ($actual -ne (Get-FileHash -LiteralPath (Join-Path $out $name)).Hash) { throw "Invalid packaged file $name" }
        }
        foreach ($name in $expected) {
            if (!$names.Contains($name)) { throw "Missing packaged file $name" }
        }
    } finally { $archive.Dispose() }
    $files = @($zip)
    if (!$Iscc) {
        $Iscc = @("${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe", "$env:ProgramFiles\Inno Setup 6\ISCC.exe", "$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe") |
            Where-Object { Test-Path -LiteralPath $_ } | Select-Object -First 1
    }
    if ($Iscc) {
        & $Iscc "/Qp" "/DAppVersion=$Version" "/DSourceDir=$out" "/O$($stage.FullName)" 'installer\DesktopOrganizer.iss'
        if ($LASTEXITCODE) { throw "Installer build failed." }
        $setup = Join-Path $stage.FullName "DesktopOrganizer-$Version-setup.exe"
        if ($Signer) { & "$PSScriptRoot\Sign-Release.ps1" $setup $Signer }
        & "$PSScriptRoot\Test-Branding.ps1" -Image $setup -Icon $icon
        $files += $setup
    } elseif ($RequireInstaller) { throw "Inno Setup 6 required." }
    else { Write-Host "Inno Setup 6 unavailable, portable only." }
    $commit = git rev-parse HEAD
    if ($LASTEXITCODE) { throw 'Cannot determine source revision.' }
    $sdk = dotnet --version
    $provenance = Join-Path $stage.FullName "DesktopOrganizer-$Version-provenance.json"
    $compilerVersion = if ($Compiler -eq 'g++.exe') { & $Compiler -dumpfullversion } else { $exe.VersionInfo.FileVersion }
    [ordered]@{
        version = $Version; revision = $commit; sdk = $sdk; tool = $Compiler; toolVersion = $compilerVersion
        toolSha256 = (Get-FileHash $exe.FullName).Hash; signer = $Signer; platform = 'win-x64'
        hook = $hash; dependencies = (Get-FileHash (Join-Path $out 'DesktopOrganizer.App.deps.json')).Hash
        packages = @((Get-Content -Raw (Join-Path $out 'DesktopOrganizer.App.deps.json') | ConvertFrom-Json).libraries.PSObject.Properties.Name | Sort-Object)
        installerCompiler = if ($Iscc) { (Get-FileHash $Iscc).Hash } else { $null }
        dirty = [bool](git diff --name-only HEAD -- src scripts installer Directory.Build.props global.json LICENSE docs/RECOVERY.md)
        files = @($files | ForEach-Object { @{ name = (Split-Path -Leaf $_); sha256 = (Get-FileHash $_).Hash } })
    } | ConvertTo-Json -Depth 4 | Set-Content -LiteralPath $provenance -Encoding UTF8
    foreach ($file in ($files + $provenance)) {
        Copy-Item -LiteralPath $file -Destination $artifacts -Force
        Write-Host "Packaged $(Split-Path -Leaf $file)"
    }
} finally {
    $env:PATH = $oldPath
    Pop-Location
}
