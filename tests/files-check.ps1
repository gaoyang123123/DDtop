$ErrorActionPreference = 'Stop'
$scratch = Join-Path ([IO.Path]::GetTempPath()) ('DDtop-files-' + [Guid]::NewGuid().ToString('N'))
[IO.Directory]::CreateDirectory($scratch) | Out-Null
$compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
if (-not (Test-Path -LiteralPath $compiler)) {
    $compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework\v4.0.30319\csc.exe'
}
$library = (Resolve-Path (Join-Path $PSScriptRoot '..\FileWorkspace.cs')).Path
$tests = Join-Path $PSScriptRoot 'files-check.cs'
$exe = Join-Path $scratch 'FileChecks.exe'
$baseAssembly = (Get-ChildItem (Join-Path $env:WINDIR 'Microsoft.NET\assembly\GAC_MSIL\WindowsBase') -Recurse -Filter WindowsBase.dll | Select-Object -First 1).FullName
& $compiler /nologo /codepage:65001 /warn:4 /r:System.Drawing.dll /r:System.IO.Compression.dll /r:System.Xml.Linq.dll "/r:$baseAssembly" "/out:$exe" $library $tests
if ($LASTEXITCODE -ne 0) { throw 'File workspace test compilation failed.' }
& $exe
if ($LASTEXITCODE -ne 0) { throw 'File workspace checks failed.' }
