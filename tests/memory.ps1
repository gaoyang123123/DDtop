$ErrorActionPreference = 'Stop'
$root = (Get-Item (Join-Path $PSScriptRoot '..')).FullName
$folder = Join-Path ([IO.Path]::GetTempPath()) ('DDtop-memory-' + [Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $folder | Out-Null
$previous = $env:DDTOP_DATA_DIR
try {
    $env:DDTOP_DATA_DIR = $folder
    $csc = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
    if (!(Test-Path $csc)) { $csc = Join-Path $env:WINDIR 'Microsoft.NET\Framework\v4.0.30319\csc.exe' }
    $exe = Join-Path $folder 'memory-test.exe'
    & $csc /nologo /codepage:65001 /r:System.Web.Extensions.dll "/out:$exe" (Join-Path $root 'CompanionMemory.cs') (Join-Path $PSScriptRoot 'memory.cs')
    if ($LASTEXITCODE -ne 0) { throw 'Memory test compile failed' }
    & $exe
    if ($LASTEXITCODE -ne 0) { throw 'Memory tests failed' }
} finally { $env:DDTOP_DATA_DIR = $previous }
