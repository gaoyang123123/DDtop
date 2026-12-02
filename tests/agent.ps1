$ErrorActionPreference = 'Stop'
$root = (Get-Item (Join-Path $PSScriptRoot '..')).FullName
$testRoot = Join-Path ([IO.Path]::GetTempPath()) ('DDtop-agent-' + [Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $testRoot | Out-Null
$previousData = $env:DDTOP_DATA_DIR
try {
    $env:DDTOP_DATA_DIR = Join-Path $testRoot 'data'
    $csc = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
    if (!(Test-Path $csc)) { $csc = Join-Path $env:WINDIR 'Microsoft.NET\Framework\v4.0.30319\csc.exe' }
    $src = @('Assistant.cs','AgentAssistant.cs','AgentSwarm.cs','CompanionMemory.cs','GestureCommand.cs','TaskBook.cs','FileWorkspace.cs','tests\agent.cs') | ForEach-Object { Join-Path $root $_ }
    $exe = Join-Path $testRoot 'agent-test.exe'
    & $csc /nologo /codepage:65001 /r:System.Drawing.dll /r:System.Windows.Forms.dll /r:System.Security.dll /r:System.Net.Http.dll /r:System.Web.Extensions.dll /r:System.Xml.Linq.dll /r:System.IO.Compression.dll "/out:$exe" $src
    if ($LASTEXITCODE -ne 0) { throw 'Test harness compilation failed' }
    & $exe
    if ($LASTEXITCODE -ne 0) { throw 'Agent integration test failed' }
} finally {
    $env:DDTOP_DATA_DIR = $previousData
}
