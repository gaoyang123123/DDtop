param([string]$Executable = (Join-Path $PSScriptRoot '..\dist\DDtop-v3.exe'))
$ErrorActionPreference = 'Stop'
$folder = Join-Path ([IO.Path]::GetTempPath()) ('DDtop-motion-' + [Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $folder | Out-Null
$previous = $env:DDTOP_DATA_DIR
try {
    $env:DDTOP_DATA_DIR = $folder
    $csc = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
    if (!(Test-Path $csc)) { $csc = Join-Path $env:WINDIR 'Microsoft.NET\Framework\v4.0.30319\csc.exe' }
    $test = Join-Path $folder 'gestures.exe'
    & $csc /nologo /codepage:65001 /r:System.Windows.Forms.dll /r:System.Drawing.dll "/out:$test" (Join-Path $PSScriptRoot 'gesture-check.cs')
    if ($LASTEXITCODE -ne 0) { throw 'Gesture fixture compile failed.' }
    & $test (Resolve-Path $Executable).Path
    if ($LASTEXITCODE -ne 0) { throw 'Gesture fixture failed.' }
} finally { $env:DDTOP_DATA_DIR = $previous }
