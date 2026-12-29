#requires -Version 7.0
[CmdletBinding()]
param([switch]$Test, [switch]$SignUpdate, [switch]$Versioned)

$ErrorActionPreference = 'Stop'
if ($SignUpdate) { $Test = $true }
$root = Split-Path -Parent $PSScriptRoot
$localSdk = Join-Path $root '.build\dotnet\dotnet.exe'
$dotnet = if (Test-Path -LiteralPath $localSdk) { $localSdk } else { (Get-Command dotnet.exe).Source }
$original = @{}
foreach ($name in @('DOTNET_CLI_HOME','DOTNET_CLI_TELEMETRY_OPTOUT','DOTNET_ROOT','DOTNET_NOLOGO',
    'DOTNET_GENERATE_ASPNET_CERTIFICATE','DOTNET_CLI_WORKLOAD_UPDATE_NOTIFY_DISABLE','NUGET_PACKAGES')) {
    $original[$name] = [Environment]::GetEnvironmentVariable($name,'Process')
}

function Invoke-MonitorDotNet {
    & $dotnet @args
    if ($LASTEXITCODE -ne 0) { throw "dotnet exited with $LASTEXITCODE" }
}

Push-Location -LiteralPath $root
try {
    $env:DOTNET_CLI_HOME = Join-Path $root '.build\home'
    $env:DOTNET_ROOT = Split-Path -Parent $dotnet
    $env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
    $env:DOTNET_CLI_WORKLOAD_UPDATE_NOTIFY_DISABLE = 'true'
    $env:DOTNET_GENERATE_ASPNET_CERTIFICATE = 'false'
    $env:DOTNET_NOLOGO = '1'
    $env:NUGET_PACKAGES = Join-Path $root '.build\packages'
    $dist = Join-Path $root 'dist'
    if ($Versioned) {
        $version = ([xml](Get-Content -Raw -LiteralPath 'Directory.Build.props')).SelectSingleNode('//Version').InnerText
        if ($version -notmatch '^[0-9]+\.[0-9]+\.[0-9]+$') { throw 'Unexpected release version' }
        $dist = Join-Path $dist ("v" + $version)
    }
    $publish = Join-Path $dist 'win-x64'
    [void][IO.Directory]::CreateDirectory($publish)
    # Test the candidate before replacing a working EXE. The archive is an explicit allow-list.
    $stage = Join-Path $dist ('stage-' + [Guid]::NewGuid().ToString('N'))
    [void][IO.Directory]::CreateDirectory($stage)
    $candidate = Join-Path $stage 'D5Monitor.exe'
    $exe = Join-Path $publish 'D5Monitor.exe'
    $zip = Join-Path $dist 'D5Monitor-win-x64.zip'
    $manifest = Join-Path $dist 'D5Monitor-update.json'
    $proof = Join-Path $stage 'D5Monitor-update.json'
    Invoke-MonitorDotNet build D5Monitor.slnx -c Release '-m:1' '-v:minimal' '-warnaserror'
    if ($Test) {
        Invoke-MonitorDotNet run --project tests\D5Monitor.Tests -c Release --no-build
        if ($PSVersionTable.PSVersion -ge [version]'7.6') { & .\tests\Test-LocalLink.ps1 }
        Invoke-MonitorDotNet run --project tests\D5Monitor.UiTests -c Release --no-build
    }
    Invoke-MonitorDotNet publish src\D5Monitor -r win-x64 -c Release --self-contained true '-m:1' '-v:minimal' '-warnaserror' --output $stage `
        '-p:PublishSingleFile=true' '-p:IncludeNativeLibrariesForSelfExtract=true' '-p:EnableCompressionInSingleFile=true' '-p:DebugType=None'
    if ($Test) { Invoke-MonitorDotNet run --project tests\D5Monitor.UiTests -c Release --no-build -- --release $candidate }

    # Use the resolved runtime pack versions, not a machine-specific SDK path or patch version.
    $assets = Get-Content -Raw -LiteralPath 'src\D5Monitor\obj\project.assets.json' | ConvertFrom-Json -AsHashtable
    function Find-MonitorPack([string]$name) {
        $version = $assets.project.frameworks.Values.downloadDependencies |
            Where-Object name -eq $name | Select-Object -First 1 -ExpandProperty version
        if ($version -notmatch '(\d+\.\d+\.\d+)') { throw "Runtime pack not in project.assets.json: $name" }
        return Join-Path $env:NUGET_PACKAGES ($name.ToLowerInvariant() + '\' + $Matches[1])
    }
    $core = Find-MonitorPack 'Microsoft.NETCore.App.Runtime.win-x64'
    $desktop = Find-MonitorPack 'Microsoft.WindowsDesktop.App.Runtime.win-x64'
    $files = [ordered]@{
        'D5Monitor.exe' = $candidate
        'START-RU.txt' = (Join-Path $root 'docs\START-RU.txt')
        'licenses/DOTNET.txt' = (Join-Path $core 'LICENSE.TXT')
        'licenses/WindowsDesktop.txt' = (Join-Path $desktop 'LICENSE')
        'licenses/THIRD-PARTY-NOTICES.txt' = (Join-Path $core 'THIRD-PARTY-NOTICES.TXT')
    }
    $tmp = Join-Path $dist ([Guid]::NewGuid().ToString('N') + '.tmp')
    $archive = [IO.Compression.ZipFile]::Open($tmp, [IO.Compression.ZipArchiveMode]::Create)
    try {
        foreach ($entry in $files.GetEnumerator()) {
            [void][IO.Compression.ZipFileExtensions]::CreateEntryFromFile($archive, $entry.Value, $entry.Key, [IO.Compression.CompressionLevel]::Fastest)
        }
    } finally { $archive.Dispose() }
    $inspect = [IO.Compression.ZipFile]::OpenRead($tmp)
    try {
        if ($inspect.Entries.Count -ne $files.Count) { throw 'Unexpected archive contents' }
        foreach ($pair in $files.GetEnumerator()) {
            $stream = $inspect.GetEntry($pair.Key).Open()
            try { $actual = (Get-FileHash -Algorithm SHA256 -InputStream $stream).Hash }
            finally { $stream.Dispose() }
            if ($actual -ne (Get-FileHash -Algorithm SHA256 -LiteralPath $pair.Value).Hash) { throw "Bad entry: $($pair.Key)" }
        }
    } finally { $inspect.Dispose() }
    if ($SignUpdate) {
        & .\tools\Sign-Update.ps1 -Exe $candidate -Zip $tmp -Output $proof
        Invoke-MonitorDotNet run --project tests\D5Monitor.Tests -c Release --no-build -- --verify-release $proof $tmp $candidate
    } elseif (Test-Path -LiteralPath $manifest) {
        # A local, unsigned rebuild must not leave the previous signature next to a different archive.
        [IO.File]::Move($manifest, (Join-Path $root ('.build\previous-' + [Guid]::NewGuid().ToString('N') + '.json')))
    }
    [IO.File]::Move($candidate, $exe, $true)
    [IO.File]::Move($tmp, $zip, $true)
    if ($SignUpdate) { [IO.File]::Move($proof, $manifest, $true) }
    if ([IO.Directory]::GetFileSystemEntries($stage).Length -eq 0) { [IO.Directory]::Delete($stage, $false) }
    $published = @($exe, $zip)
    if ($SignUpdate) { $published += $manifest }
    $sums = foreach ($file in $published) {
        $hash = (Get-FileHash -Algorithm SHA256 -LiteralPath $file).Hash
        $path = [IO.Path]::GetFileName($file)
        "$hash  $path"
    }
    $sums | Set-Content -LiteralPath (Join-Path $dist 'SHA256.txt') -Encoding ascii
    $sums
}
finally {
    Pop-Location
    foreach ($pair in $original.GetEnumerator()) {
        [Environment]::SetEnvironmentVariable($pair.Key, $pair.Value, 'Process')
    }
}
