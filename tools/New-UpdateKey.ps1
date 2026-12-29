#requires -Version 7.4
# Run once for a new independent distribution, never for a normal release.
[CmdletBinding()]
param()
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$private = Join-Path $root '.private\update-key.dpapi'
$public = Join-Path $root 'src\D5Monitor.Core\UpdatePublicKey.txt'
if ((Test-Path -LiteralPath $private) -or (Test-Path -LiteralPath $public)) {
    throw 'An update key already exists. Do not rotate the trust root during a release.'
}
[void][IO.Directory]::CreateDirectory((Split-Path -Parent $private))
$key = [Security.Cryptography.ECDsa]::Create([Security.Cryptography.ECCurve+NamedCurves]::nistP256)
try {
    $clear = $key.ExportPkcs8PrivateKey()
    try {
        $encrypted = [Security.Cryptography.ProtectedData]::Protect($clear, $null, 'CurrentUser')
    } finally { [Array]::Clear($clear, 0, $clear.Length) }
    $stream = [IO.File]::Open($private, 'CreateNew', 'Write', 'None')
    try { $stream.Write($encrypted, 0, $encrypted.Length) } finally { $stream.Dispose() }
    $bytes = [Text.Encoding]::ASCII.GetBytes([Convert]::ToBase64String($key.ExportSubjectPublicKeyInfo()) + [char]10)
    $stream = [IO.File]::Open($public, 'CreateNew', 'Write', 'None')
    try { $stream.Write($bytes, 0, $bytes.Length) } finally { $stream.Dispose() }
} finally { $key.Dispose() }
