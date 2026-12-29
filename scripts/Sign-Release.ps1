param([Parameter(Mandatory)][string]$Path, [Parameter(Mandatory)][ValidatePattern('^[0-9A-Fa-f]{40}$')][string]$Signer)
$ErrorActionPreference = 'Stop'
$certificate = Get-Item -LiteralPath "Cert:\CurrentUser\My\$Signer"
if (!$certificate.HasPrivateKey) { throw 'Code signing key is not available.' }
$result = Set-AuthenticodeSignature -LiteralPath $Path -Certificate $certificate -HashAlgorithm SHA256 -TimestampServer 'http://timestamp.digicert.com'
$verified = Get-AuthenticodeSignature -LiteralPath $Path
if ($result.Status -ne 'Valid' -or $verified.Status -ne 'Valid' -or !$verified.TimeStamperCertificate -or
    $verified.SignerCertificate.Thumbprint -ne $Signer) { throw "Signature verification failed for $Path" }
