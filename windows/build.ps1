# Builds dist\iCloudSyncStatus.exe with the C# compiler that is part of Windows. Nothing to install.
#   build.ps1          app
#   build.ps1 -Test    app + tests, and runs the tests (about 15 seconds)
param([switch]$Test)
$ErrorActionPreference = 'Stop'
$here = Split-Path -Parent $MyInvocation.MyCommand.Path
$repo = Split-Path -Parent $here
$dist = Join-Path $repo 'dist'
$csc = "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
New-Item -ItemType Directory -Force $dist | Out-Null

$common = @('/nologo', '/optimize+', '/codepage:65001', '/utf8output', '/warn:4',
  '/r:System.dll', '/r:System.Core.dll', '/r:System.Drawing.dll', '/r:System.Windows.Forms.dll', '/r:System.Web.Extensions.dll',
  "/win32manifest:$here\app.manifest")
Get-ChildItem "$repo\locales\*.json" | ForEach-Object { $common += "/resource:$($_.FullName),$($_.Name)" }
$src = Get-ChildItem "$here\src\*.cs" | ForEach-Object { $_.FullName }

# The manifest and the icon are combined by the compiler
& $csc @common /target:winexe "/win32icon:$here\app.ico" "/out:$dist\iCloudSyncStatus.exe" $src
if ($LASTEXITCODE -ne 0) { throw 'build failed' }
"built $dist\iCloudSyncStatus.exe"

if ($Test) {
  & $csc @common /target:exe /main:ICloudSyncStatus.Tests "/out:$dist\Tests.exe" $src "$here\tests\Tests.cs"
  if ($LASTEXITCODE -ne 0) { throw 'test build failed' }
  # The groups use separate folders, so they can run side by side
  $jobs = @('compose locales util rename log folder ui', 'watch', 'names', 'reupload recover trash', 'race download hang') | ForEach-Object {
    $out = [IO.Path]::GetTempFileName()
    $p = Start-Process "$dist\Tests.exe" $_ -NoNewWindow -PassThru -RedirectStandardOutput $out
    $null = $p.Handle # keeps the exit code available
    [pscustomobject]@{ P = $p; Out = $out }
  }
  $bad = 0
  foreach ($j in $jobs) { $j.P.WaitForExit(); Get-Content $j.Out -Encoding UTF8; Remove-Item $j.Out; if ($j.P.ExitCode -ne 0) { $bad++ } }
  if ($bad) { throw 'tests failed' }
}
