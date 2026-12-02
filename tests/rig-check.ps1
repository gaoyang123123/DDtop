param([switch]$Frames)
$ErrorActionPreference = 'Stop'
$scratch = Join-Path ([IO.Path]::GetTempPath()) ('DDtop-rig-' + [Guid]::NewGuid().ToString('N'))
[IO.Directory]::CreateDirectory($scratch) | Out-Null
$compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
if (-not (Test-Path -LiteralPath $compiler)) {
    $compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework\v4.0.30319\csc.exe'
}
$project = Split-Path $PSScriptRoot
$exe = Join-Path $scratch 'RigCheck.exe'
& $compiler /nologo /optimize+ /codepage:65001 /warn:4 /r:System.Drawing.dll "/out:$exe" (Join-Path $project 'PetAnimator.cs') (Join-Path $project 'RigRaster.cs') (Join-Path $PSScriptRoot 'rig-check.cs')
if ($LASTEXITCODE -ne 0) { throw 'Renderer compile failed.' }
if ($Frames) { & $exe $scratch frames } else { & $exe $scratch }
if ($LASTEXITCODE -ne 0) { throw 'Renderer checks failed.' }
