# Execute with Windows PowerShell 5.1 -STA on an interactive Windows desktop.
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Windows.Forms
[Windows.Forms.Application]::EnableVisualStyles()
$exe = (Resolve-Path (Join-Path $PSScriptRoot '..\dist\DDtop.exe')).Path
$assembly = [Reflection.Assembly]::LoadFrom($exe)
$testFolder = Join-Path ([IO.Path]::GetTempPath()) ('DDtop-smoke-' + [Guid]::NewGuid().ToString('N'))
$previous = $env:DDTOP_DATA_DIR
$env:DDTOP_DATA_DIR = $testFolder
function Assert-True($value, $reason) { if (-not $value) { throw $reason } }
function Find-Form($typeName) {
    [Windows.Forms.Application]::OpenForms | Where-Object { $_.GetType().Name -eq $typeName } | Select-Object -First 1
}
$pet = $null
try {
    $pet = [Activator]::CreateInstance($assembly.GetType('DDtop.PetWindow'), $true)
    $pet.Show()
    [Windows.Forms.Application]::DoEvents()
    Assert-True ($pet.Visible -and $pet.Width -gt 0) 'Pet window failed to start.'
    $pet.ContextMenuStrip.Items[0].PerformClick()
    Assert-True (@([Windows.Forms.Application]::OpenForms | Where-Object Text -like '*聊聊').Count -eq 1) 'Chat menu failed.'
    $pet.ContextMenuStrip.Items[1].PerformClick()
    Assert-True (@([Windows.Forms.Application]::OpenForms | Where-Object Text -like '*清单').Count -eq 1) 'Task menu failed.'
    $pet.ContextMenuStrip.Items[3].PerformClick()
    $deadline = [DateTime]::UtcNow.AddSeconds(4)
    do {
        [Windows.Forms.Application]::DoEvents()
        Start-Sleep -Milliseconds 25
        $overlay = Find-Form 'SnipWindow'
    } until ($null -ne $overlay -or [DateTime]::UtcNow -gt $deadline)
    Assert-True ($null -ne $overlay -and -not $pet.Visible) 'Screenshot overlay did not replace pet.'
    $overlay.Close()
    [Windows.Forms.Application]::DoEvents()
    Assert-True $pet.Visible 'Pet did not return after capture cancellation.'
    'PASS: pet startup, chat and task menu, desktop capture, cancel and restore.'
} finally {
    if ($null -ne $pet) { $pet.Dispose() }
    $env:DDTOP_DATA_DIR = $previous
}
