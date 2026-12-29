# Uses a local-to-local junction, never a network target.
$ErrorActionPreference = 'Stop'
$library = Join-Path $PSScriptRoot '..\src\D5Monitor.Core\bin\Release\net10.0-windows\D5Monitor.Core.dll'
[void][Reflection.Assembly]::Load([IO.File]::ReadAllBytes((Resolve-Path -LiteralPath $library).Path))
$root = [D5Monitor.Core.Paths]::LocalOnly([IO.Path]::Combine([IO.Path]::GetTempPath(), 'D5Link-' + [Guid]::NewGuid().ToString('N')))
$target = Join-Path $root 'local'
$link = Join-Path $root 'link'
[void][IO.Directory]::CreateDirectory($target)
try {
  [void](New-Item -ItemType Junction -Path $link -Target $target -ErrorAction Stop)
  $blocked = $false
  try { [void][D5Monitor.Core.Paths]::LocalOnly((Join-Path $link 'test.json')) }
  catch { $blocked = ($_.Exception.GetBaseException() -is [D5Monitor.Core.InputException]) }
  if (!$blocked) { throw 'Local path through a junction was not refused' }
  if ([IO.Directory]::GetFiles($target).Count -ne 0) {throw 'Unexpected write'}
  'PASS Reparse point rejected before opening the target'
}
finally {
  # No recursion, only the three directories created by this test.
  if ([IO.Directory]::Exists($link)) { [IO.Directory]::Delete($link, $false) }
  [IO.Directory]::Delete($target, $false)
  [IO.Directory]::Delete($root, $false)
}
