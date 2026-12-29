param(
    [Parameter(Mandatory)][string]$Path,
    [Parameter(Mandatory)][ValidateSet("cl.exe","g++.exe")][string]$Tool,
    [string]$ExpectedHash = "",
    [string]$Signer = ""
)
$ErrorActionPreference = 'Stop'
$file = Get-Item -LiteralPath $Path
$bytes = [IO.File]::ReadAllBytes($file.FullName)
$pe = [BitConverter]::ToInt32($bytes, 60)
if ($pe -lt 64 -or $pe -gt $bytes.Length - 96 -or [BitConverter]::ToUInt16($bytes,0) -ne 0x5A4D -or
    [BitConverter]::ToUInt32($bytes,$pe) -ne 0x4550 -or [BitConverter]::ToUInt16($bytes,$pe+4) -ne 0x8664 -or
    [BitConverter]::ToUInt16($bytes,$pe+24) -ne 0x20B -or !([BitConverter]::ToUInt16($bytes,$pe+22) -band 0x2000)) {
    throw 'Expected an AMD64 PE32+ DLL.'
}
$flags = [BitConverter]::ToUInt16($bytes,$pe+94)
if (($flags -band 0x160) -ne 0x160) { throw 'NX, high entropy and ASLR required.' }
if ($Tool -eq 'cl.exe') {
    if (!($flags -band 0x4000)) { throw 'MSVC CFG required.' }
    $table = & dumpbin.exe /nologo /dependents /exports $file.FullName
} else {
    $bin = Split-Path -Parent (Get-Command $Tool).Source
    Push-Location -LiteralPath $file.DirectoryName
    try { $table = & (Join-Path $bin 'objdump.exe') -p $file.Name }
    finally { Pop-Location }
}
if ($LASTEXITCODE) { throw 'PE inspection failed.' }
$imports = @()
foreach ($line in $table) {
    if ($line -match '^\s*(?:DLL Name:\s*)?([a-z0-9._-]+\.dll)\s*$') {
        $name = $Matches[1]
        if ($name -notmatch '^(?:KERNEL32|USER32|GDI32|COMCTL32|ADVAPI32|bcrypt|msvcrt|ucrtbase|api-ms-win-crt-[a-z0-9-]+)\.dll$') {
            throw "Unexpected native dependency: $name"
        }
        $imports += $name
    }
}
foreach ($name in 'KERNEL32.dll','USER32.dll','GDI32.dll','COMCTL32.dll') {
    if ($imports -notcontains $name) { throw "Required import missing: $name" }
}
foreach ($name in 'DO_AttachV2','DO_DetachV2','DO_RefreshV2') {
    if (!($table -match ('\s' + $name + '\s*$'))) { throw "Required export missing: $name" }
}
$sha = [Security.Cryptography.SHA256]::Create()
try { $hash = [BitConverter]::ToString($sha.ComputeHash($bytes)).Replace('-', '') }
finally { $sha.Dispose() }
if ($ExpectedHash -and $hash -ne $ExpectedHash) { throw 'Unexpected ShellHook hash.' }
if ($Signer) {
    $signature = Get-AuthenticodeSignature -LiteralPath $file.FullName
    if ($signature.Status -ne 'Valid' -or $signature.SignerCertificate.Thumbprint -ne $Signer) { throw 'Untrusted native signature.' }
}
$hash
