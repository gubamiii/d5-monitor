#requires -Version 7.4
# Called by Build-Release only after the standalone application and ZIP have passed tests.
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$Exe,
    [Parameter(Mandatory)][string]$Zip,
    [Parameter(Mandatory)][string]$Output
)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$private = Join-Path $root '.private\update-key.dpapi'
$public = Join-Path $root 'src\D5Monitor.Core\UpdatePublicKey.txt'
if (!(Test-Path -LiteralPath $private -PathType Leaf)) { throw 'Signing requires the original local update key.' }
$info = [Diagnostics.FileVersionInfo]::GetVersionInfo($Exe)
$version = "$($info.FileMajorPart).$($info.FileMinorPart).$($info.FileBuildPart)"
$expected = ([xml](Get-Content -Raw -LiteralPath (Join-Path $root 'Directory.Build.props'))).SelectSingleNode('//Version').InnerText
if ($expected -cne $version -or $info.FilePrivatePart -ne 0) { throw 'Unexpected release version' }
$data = [ordered]@{
    format = 1
    product = 'D5Monitor-win-x64'
    version = $version
    size = (Get-Item -LiteralPath $Zip).Length
    sha256 = (Get-FileHash -LiteralPath $Zip -Algorithm SHA256).Hash
    exeSize = (Get-Item -LiteralPath $Exe).Length
    exeSha256 = (Get-FileHash -LiteralPath $Exe -Algorithm SHA256).Hash
}
if ($data.size -gt 192MB -or $data.exeSize -gt 256MB) { throw 'Package exceeds updater limits' }
$payload = [Text.Encoding]::UTF8.GetBytes(($data | ConvertTo-Json -Compress))
$key = [Security.Cryptography.ECDsa]::Create()
try {
    $clear = [Security.Cryptography.ProtectedData]::Unprotect([IO.File]::ReadAllBytes($private), $null, 'CurrentUser')
    try {
        $used = 0
        $key.ImportPkcs8PrivateKey($clear, [ref]$used)
        if ($used -ne $clear.Length) { throw 'Invalid key file' }
    } finally { [Array]::Clear($clear, 0, $clear.Length) }
    if ($key.KeySize -ne 256 -or [Convert]::ToBase64String($key.ExportSubjectPublicKeyInfo()) -cne
        [IO.File]::ReadAllText($public).Trim()) { throw 'Signer does not match the pinned public key' }
    $signature = $key.SignData($payload, [Security.Cryptography.HashAlgorithmName]::SHA256,
        [Security.Cryptography.DSASignatureFormat]::IeeeP1363FixedFieldConcatenation)
    $proof = [ordered]@{payload=[Convert]::ToBase64String($payload); signature=[Convert]::ToBase64String($signature)}
    $bytes = [Text.Encoding]::UTF8.GetBytes(($proof | ConvertTo-Json -Compress))
    $stream = [IO.File]::Open($Output, 'CreateNew', 'Write', 'None')
    try { $stream.Write($bytes, 0, $bytes.Length) } finally { $stream.Dispose() }
} finally { $key.Dispose() }
