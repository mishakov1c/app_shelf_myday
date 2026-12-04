$ErrorActionPreference='Stop'
$root=Split-Path $PSScriptRoot -Parent
Add-Type -AssemblyName System.IO.Compression.FileSystem
$stage=Join-Path ([IO.Path]::GetTempPath()) ('MyDayTest-'+[Guid]::NewGuid().ToString('N'))
$p=$null
$originalEncoding=[Console]::InputEncoding
[Console]::InputEncoding=New-Object System.Text.UTF8Encoding($false)
try {
    [IO.Compression.ZipFile]::ExtractToDirectory((Join-Path $root 'dist\MyDayPlugin-0.2.2.asplugin'),$stage)
    $manifest=Get-Content (Join-Path $stage 'plugin.json') -Raw -Encoding UTF8 | ConvertFrom-Json
    if($manifest.id -ne 'appshelf.myday' -or $manifest.apiVersion -ne 1 -or $manifest.capabilities -notcontains 'reminders.read' -or $manifest.capabilities -notcontains 'reminders.write' -or $manifest.capabilities -notcontains 'reminders.history'){throw 'Manifest mismatch'}
    $p=New-Object System.Diagnostics.Process
    $p.StartInfo.FileName=Join-Path $stage 'bin\MyDayPlugin.exe'
    $p.StartInfo.UseShellExecute=$false
    $p.StartInfo.RedirectStandardInput=$true
    $p.StartInfo.RedirectStandardOutput=$true
    $p.StartInfo.RedirectStandardError=$true
    $p.StartInfo.CreateNoWindow=$true
    if(-not $p.Start()){throw 'Process did not start'}
    $stderr=$p.StandardError.ReadToEndAsync()
    $script:requestId=0
    function Assert($condition,$message){if(-not $condition){throw $message}}
    function Read-Exact([IO.Stream]$stream,[int]$count){
        $bytes=New-Object byte[] $count
        $offset=0
        while($offset -lt $count){
            $task=$stream.ReadAsync($bytes,$offset,$count-$offset)
            if(-not $task.Wait(10000)){throw 'IPC timeout'}
            if($task.Result -le 0){throw 'Unexpected EOF'}
            $offset+=$task.Result
        }
        return ,$bytes
    }
    function Exchange([string]$method,[hashtable]$fields){
        Write-Host "IPC $method"
        $script:requestId++
        $fields.apiVersion=1;$fields.id=$script:requestId;$fields.method=$method
        $bytes=[Text.Encoding]::UTF8.GetBytes(($fields | ConvertTo-Json -Depth 12 -Compress))
        $stream=$p.StandardInput.BaseStream
        $header=[BitConverter]::GetBytes([int]$bytes.Length)
        $stream.Write($header,0,4);$stream.Write($bytes,0,$bytes.Length);$stream.Flush()
        $reader=$p.StandardOutput.BaseStream
        $len=[BitConverter]::ToInt32((Read-Exact $reader 4),0)
        Assert ($len -gt 0 -and $len -le 65536) 'Bad response frame'
        $reply=[Text.Encoding]::UTF8.GetString((Read-Exact $reader $len)) | ConvertFrom-Json
        Assert ($reply.id -eq $script:requestId -and $reply.apiVersion -eq 1) 'Response correlation failed'
        return $reply
    }
    $hello=Exchange 'hello' @{pluginId='appshelf.myday';pluginVersion='0.2.2';locale='en-US';dataDirectory=$stage}
    Assert ($hello.ok -and $hello.commands[0].label -eq 'My Day') 'English handshake'
    Assert ($manifest.capabilities -contains 'settings') 'Settings capability missing'
    Assert ((Exchange 'startBackground' @{}).ok) 'Background'
    $day=[DateTime]::Now.ToString('yyyy-MM-dd')
    $rows=@(0..16 | ForEach-Object {@{id="r$_";title="Task $_";dueLocal=$day+'T12:00:00';repeat='once';completed=$false;scheduled=$true}})
    $first=Exchange 'syncReminders' @{reminderPage=@{revision='r1';date=$day;available=$true;offset=0;total=17;rows=@($rows[0..15])}}
    Assert ($first.ok -and $first.reminderRevision -eq 'r1') 'First page'
    $last=Exchange 'syncReminders' @{reminderPage=@{revision='r1';date=$day;available=$true;offset=16;total=17;rows=@($rows[16])}}
    Assert ($last.ok -and $last.reminderRevision -eq 'r1') 'Final page'
    $widget=Exchange 'getWidgets' @{}
    Assert ($widget.ok -and $widget.widgets[0].kind -eq 'indicator' -and $widget.widgets[0].elements[0].label -eq 'Tasks: 17' -and $widget.widgets[0].elements[1].commandId -eq 'open') 'Indicator snapshot'
    Assert ((Exchange 'pollReminderHistory' @{}).ok -and $null -eq (Exchange 'pollReminderHistory' @{}).historyQuery) 'No history without user request'
    $poll=Exchange 'pollReminderActions' @{reminderRevision='r1'}
    Assert ($poll.ok -and $null -eq $poll.reminderAction) 'Unexpected action'
    $skippedRow=@{id='skip';title='Skipped';dueLocal=$day+'T12:00:00';repeat='once';completed=$false;scheduled=$false;skipped=$true}
    $skip=Exchange 'syncReminders' @{reminderPage=@{revision='skip';date=$day;available=$true;supportsSkip=$true;offset=0;total=1;rows=@($skippedRow)}}
    Assert ($skip.ok -and (Exchange 'getWidgets' @{}).widgets[0].elements[0].label -eq 'Tasks: 0') 'Skipped indicator excluded'
    $bad=Exchange 'syncReminders' @{reminderPage=@{revision='r2';date=$day;available=$true;offset=16;total=17;rows=@($rows[16])}}
    Assert (-not $bad.ok) 'Unexpected continuation accepted'
    $empty=Exchange 'syncReminders' @{reminderPage=@{revision='r3';date=$day;available=$true;offset=0;total=0;rows=@()}}
    Assert ($empty.ok -and $empty.reminderRevision -eq 'r3') 'Empty day'
    Assert ((Exchange 'getWidgets' @{}).widgets[0].elements[0].label -eq 'Tasks: 0') 'Empty indicator'
    $unavailable=Exchange 'syncReminders' @{reminderPage=@{revision='r4';date=$day;available=$false;offset=0;total=0;rows=@()}}
    Assert ($unavailable.ok) 'Unavailable snapshot'
    Assert ((Exchange 'getWidgets' @{}).widgets[0].elements[0].label -eq 'No data') 'Unavailable indicator'
    Assert ((Exchange 'ping' @{}).ok) 'Ping'
    Assert ((Exchange 'shutdown' @{}).ok) 'Shutdown'
    Assert ($p.WaitForExit(10000) -and $p.ExitCode -eq 0) 'Process did not shut down cleanly'
    Write-Host 'PASS: packaged process handshake, framing, pagination, invalid continuation, empty/unavailable day, shutdown'
} catch {
    if($null -ne $p -and $p.HasExited){Write-Host "Child exit: $($p.ExitCode)";if($null -ne $stderr){Write-Host $stderr.Result}}
    throw
} finally {
    [Console]::InputEncoding=$originalEncoding
    if($null -ne $p){if(-not $p.HasExited){$p.Kill();$p.WaitForExit()};$p.Dispose()}
    if(Test-Path $stage){Remove-Item $stage -Recurse -Force}
}
