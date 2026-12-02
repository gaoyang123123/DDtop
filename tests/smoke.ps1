# Execute with Windows PowerShell 5.1 -STA on an interactive Windows desktop.
param([string]$Executable = (Join-Path $PSScriptRoot '..\dist\DDtop-v3.exe'))
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Windows.Forms
[Windows.Forms.Application]::EnableVisualStyles()
$exe = (Resolve-Path $Executable).Path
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
    $private = [Reflection.BindingFlags]'Instance,NonPublic'
    $mouse = New-Object Windows.Forms.MouseEventArgs([Windows.Forms.MouseButtons]::Left,1,5,5,0)
    $pet.GetType().GetMethod('OnMouseEnter', $private).Invoke($pet,@([EventArgs]::Empty))
    [Windows.Forms.Application]::DoEvents()
    $preview = @([Windows.Forms.Application]::OpenForms | Where-Object { $_.Text -eq '奶娃的对话' -and $_.Visible })
    Assert-True ($preview.Count -eq 1) 'Hover did not show the preview.'
    Assert-True (@([Windows.Forms.Application]::OpenForms | Where-Object { $_.Text -eq '与奶娃对话' -and $_.Visible }).Count -eq 0) 'Hover activated a text editor.'
    $pet.GetType().GetMethod('OnMouseUp', $private).Invoke($pet,@($mouse.psobject.BaseObject))
    [Windows.Forms.Application]::DoEvents()
    $actions = [Windows.Forms.Application]::OpenForms | Where-Object { $_.Text -eq '奶娃工具' -and $_.Visible } | Select-Object -First 1
    Assert-True ($null -ne $actions) 'Single click did not show pet actions.'
    $actions.GetType().GetMethod('OnMouseClick',$private).Invoke($actions,@($mouse.psobject.BaseObject))
    $deadline = [DateTime]::UtcNow.AddSeconds(4)
    do {
        [Windows.Forms.Application]::DoEvents(); Start-Sleep -Milliseconds 20
        $overlay = Find-Form 'SnipWindow'
    } until ($overlay -or [DateTime]::UtcNow -gt $deadline)
    Assert-True ($null -ne $overlay) 'Scissors action did not start screenshot selection.'
    $overlay.Close()
    [Windows.Forms.Application]::DoEvents()

    [IO.Directory]::CreateDirectory($testFolder) | Out-Null
    $sample = Join-Path $testFolder 'example.txt'
    [IO.File]::WriteAllText($sample,'Synthetic document for the pet drop test.')
    $data = New-Object Windows.Forms.DataObject
    $data.SetData([Windows.Forms.DataFormats]::FileDrop,[string[]]@($sample.psobject.BaseObject))
    $drop = New-Object Windows.Forms.DragEventArgs($data,1,0,0,[Windows.Forms.DragDropEffects]::Copy,[Windows.Forms.DragDropEffects]::None)
    $pet.GetType().GetMethod('OnDragEnter',$private).Invoke($pet,@($drop.psobject.BaseObject))
    Assert-True ($drop.Effect -eq [Windows.Forms.DragDropEffects]::Copy) 'File drop rejected.'
    $pet.GetType().GetMethod('OnDragDrop',$private).Invoke($pet,@($drop.psobject.BaseObject))
    [Windows.Forms.Application]::DoEvents()
    Assert-True (@([Windows.Forms.Application]::OpenForms | Where-Object { $_.Text -eq '与奶娃对话' -and $_.Visible }).Count -eq 1) 'Dropping a file did not open the composer.'
    $editor = [Windows.Forms.Application]::OpenForms | Where-Object { $_.Text -eq '与奶娃对话' } | Select-Object -First 1
    $textField = $editor.Controls | Where-Object { $_ -is [Windows.Forms.TextBox] } | Select-Object -First 1
    Assert-True ($null -ne $textField -and $textField.Multiline -and $textField.ScrollBars -eq 'None') 'Composer should be one wrapping input.'
    Assert-True (@($editor.Controls | Where-Object { $_ -is [Windows.Forms.Button] }).Count -eq 0) 'Toolbar appeared in minimal composer.'
    $before = $editor.Height
    $textField.Text = '这一段长草稿应该自然换行并将历史消息向上顶。' * 9
    [Windows.Forms.Application]::DoEvents()
    Assert-True ($editor.Height -gt $before) 'Composer did not grow with a long draft.'
    $surfaces = $pet.GetType().GetField('surfaces',$private).GetValue($pet)
    $surfaceType = $surfaces.GetType()
    $draft = $textField.Text * 3
    $textField.Text = $draft
    $textField.Select($draft.Length, 0)
    [Windows.Forms.Application]::DoEvents()
    $surfaceType.GetMethod('ScrollConversation',$private).Invoke($surfaces,@(120))
    Assert-True ($surfaceType.GetField('readingDraft',$private).GetValue($surfaces)) 'Long draft did not scroll with the conversation.'
    $surfaceType.GetMethod('ResumeEditor',$private).Invoke($surfaces,@())
    $surfaceType.GetMethod('CloseEditor',$private).Invoke($surfaces,@())
    $surfaceType.GetMethod('OpenEditor',$private).Invoke($surfaces,@())
    Assert-True ($textField.Text -eq $draft) 'Collapsing the composer lost its draft.'
    Assert-True ($pet.GetType().GetField('hasDocument',$private).GetValue($pet)) 'Belly indicator not active after drop.'
    $pet.GetType().GetMethod('OnArtifact',$private).Invoke($pet,@($sample.psobject.BaseObject))
    [Windows.Forms.Application]::DoEvents()
    $until = [DateTime]::UtcNow.AddMilliseconds(1200)
    do { [Windows.Forms.Application]::DoEvents(); Start-Sleep -Milliseconds 20 } until ([DateTime]::UtcNow -gt $until)
    Assert-True (@([Windows.Forms.Application]::OpenForms | Where-Object { $_.Text -eq '奶娃生成的文件' -and $_.Visible }).Count -eq 1) 'Output handoff not visible.'
    $age = $surfaceType.GetProperty('OutputAge',$private)
    $surfaceType.GetMethod('OfferArtifact',$private).Invoke($surfaces,@($sample.psobject.BaseObject))
    Assert-True ($age.GetValue($surfaces,$null) -ge 1.05) 'A queued file interrupted the current card.'
    $surfaceType.GetMethod('NextOutput',$private).Invoke($surfaces,@())
    Assert-True ($age.GetValue($surfaces,$null) -lt 0.3) 'The next card did not restart the spit animation.'
    $work = [Windows.Forms.Screen]::FromControl($pet).WorkingArea
    $pet.Left = $work.Left + [int](($work.Width-$pet.Width)/2)
    $initialX = $pet.Left
    $request = $pet.GetType().GetMethod('RequestGesture',$private)
    $null = $request.Invoke($pet,@('run','left')).GetAwaiter().GetResult()
    $deadline = [DateTime]::UtcNow.AddSeconds(2)
    do { [Windows.Forms.Application]::DoEvents(); Start-Sleep -Milliseconds 15 } until ([DateTime]::UtcNow -gt $deadline)
    Assert-True ($pet.Left -lt $initialX -and $pet.Left -ge $work.Left) 'Running action did not move the real pet window inside its screen.'
    'PASS: startup, menus, capture, hover, head actions, shared draft scroll and recovery, file drop and handoff, and real desktop movement.'
} finally {
    if ($null -ne $pet) { $pet.Dispose() }
    $env:DDTOP_DATA_DIR = $previous
}
