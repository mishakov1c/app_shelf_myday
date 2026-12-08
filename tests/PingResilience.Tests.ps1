param([Parameter(Mandatory=$true)][string]$HostSourceDirectory)
# Deterministic regression: the protocol thread must answer ping while the WPF
# dispatcher is blocked by the automatic My Day window opening.
$ErrorActionPreference='Stop'
$root=Split-Path $PSScriptRoot -Parent
$temp=Join-Path ([IO.Path]::GetTempPath()) ('MyDayPing-'+[Guid]::NewGuid().ToString('N'))
$stage=Join-Path $temp 'stage'
$data=Join-Path $temp 'data'
[void][IO.Directory]::CreateDirectory((Join-Path $stage 'bin'))
[void][IO.Directory]::CreateDirectory($data)
try {
    $manifest=Get-Content (Join-Path $root 'plugin.json') -Raw -Encoding UTF8 | ConvertFrom-Json
    $version=$manifest.version
    if($version -ne '0.2.4'){throw "Unexpected manifest version $version"}

    $source=[IO.File]::ReadAllText((Join-Path $root 'MyDayPlugin.cs'),[Text.Encoding]::UTF8)
    $checkAnchor="private static void CheckAutoOpen()`r`n        {"
    if(-not $source.Contains($checkAnchor)){throw 'CheckAutoOpen anchor missing'}
    $source=$source.Replace($checkAnchor,$checkAnchor+@"
            if(!File.Exists(Path.Combine(dataDirectory,"ui-arm")))return;
"@)
    $openAnchor="private static void Open(bool manual=true)`r`n        {"
    if(-not $source.Contains($openAnchor)){throw 'Open anchor missing'}
    $source=$source.Replace($openAnchor,$openAnchor+@"
            if(File.Exists(Path.Combine(dataDirectory,"ui-block"))){
                File.WriteAllText(Path.Combine(dataDirectory,"ui-blocked"),"yes");
                Thread.Sleep(10000);
                File.WriteAllText(Path.Combine(dataDirectory,"ui-finished"),"yes");
            }
"@)
    [IO.File]::WriteAllText((Join-Path $stage 'MyDayPlugin.cs'),$source,(New-Object Text.UTF8Encoding($false)))

    $framework=Join-Path $env:SystemRoot 'Microsoft.NET\Framework64\v4.0.30319'
    $csc=Join-Path $framework 'csc.exe'
    if(-not (Test-Path $csc)){throw '.NET Framework compiler missing'}
    $targeting=Join-Path ${env:ProgramFiles(x86)} 'Reference Assemblies\Microsoft\Framework\.NETFramework\v4.8'
    if(Test-Path (Join-Path $targeting 'mscorlib.dll')){
        $mscorlib=$targeting
        $wpf=$targeting
    } else {
        # Developer machines may have only the runtime, not the targeting pack.
        $mscorlib=$framework
        $wpf=Join-Path $framework 'WPF'
        if(-not (Test-Path (Join-Path $wpf 'PresentationFramework.dll'))){throw 'WPF runtime assemblies missing'}
    }
    $exe=Join-Path $stage 'bin\MyDayPlugin.exe'
    & $csc /nologo /noconfig /nostdlib+ /codepage:65001 /target:winexe /platform:anycpu /optimize+ /warnaserror+ "/out:$exe" `
        "/reference:$mscorlib\mscorlib.dll" "/reference:$mscorlib\System.dll" "/reference:$mscorlib\System.Core.dll" `
        "/reference:$mscorlib\System.Xml.dll" "/reference:$mscorlib\System.Runtime.Serialization.dll" `
        "/reference:$wpf\WindowsBase.dll" "/reference:$wpf\PresentationCore.dll" `
        "/reference:$wpf\PresentationFramework.dll" "/reference:$mscorlib\System.Xaml.dll" `
        (Join-Path $stage 'MyDayPlugin.cs') (Join-Path $root 'PluginProtocol.cs') `
        (Join-Path $root 'DayState.cs') (Join-Path $root 'PluginTheme.cs')
    if($LASTEXITCODE -ne 0){throw 'Modified plugin compilation failed'}
    if((Get-Item $exe).VersionInfo.FileVersion -ne ($version+'.0')){throw 'Modified plugin version mismatch'}

    Add-Type -AssemblyName System.IO.Compression
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    $package=Join-Path $temp "MyDayPlugin-$version.asplugin"
    $archive=[IO.Compression.ZipFile]::Open($package,[IO.Compression.ZipArchiveMode]::Create)
    try {
        foreach($entry in @(
            @{path=(Join-Path $root 'plugin.json');name='plugin.json'},
            @{path=$exe;name='bin/MyDayPlugin.exe'},
            @{path=(Join-Path $root 'LICENSE');name='bin/LICENSE'},
            @{path=(Join-Path $root 'NOTICE.md');name='bin/NOTICE.md'})) {
            [void][IO.Compression.ZipFileExtensions]::CreateEntryFromFile($archive,$entry.path,$entry.name)
        }
    } finally { $archive.Dispose() }

    $today=Get-Date
    $pluginData=Join-Path $temp 'Plugins\Data\appshelf.myday'
    [void][IO.Directory]::CreateDirectory($pluginData)
    $uiSettings=[ordered]@{
        Mode=0
        Anchor=$today.ToString('yyyy-MM-dd')
        CurrentPeriod=$true
        SeriesExpanded=$true
        CompletedExpanded=$true
        SkippedExpanded=$true
        Width=560
        Height=620
        AutoOpenEnabled=$true
        AutoOpenMinute=[Math]::Max(0,($today.Hour*60+$today.Minute)-1)
        AutoOpenAfterMissedTime=$true
        LastOpenedLocalDay=$today.AddDays(-1).ToString('yyyy-MM-dd')
    }
    [IO.File]::WriteAllText((Join-Path $pluginData 'myday-ui.json'),($uiSettings | ConvertTo-Json -Compress),(New-Object Text.UTF8Encoding($false)))

    $provider=New-Object Microsoft.CSharp.CSharpCodeProvider
    try {
        $sources=@()
        foreach($name in @('PluginProtocol.cs','PluginPackages.cs','PluginRuntime.cs')){
            $sources += [IO.File]::ReadAllText((Join-Path $HostSourceDirectory $name))
        }
        $harness=@'
using System;
using System.Diagnostics;
using System.IO;
using System.Threading;
using AppShelf;
public static class MyDayPingTests {
    static void Assert(bool ok,string name){if(!ok)throw new Exception(name);}
    static void WaitFile(string path,int milliseconds){
        Stopwatch watch=Stopwatch.StartNew();
        while(watch.ElapsedMilliseconds<milliseconds){
            if(File.Exists(path))return;
            Thread.Sleep(20);
        }
        throw new Exception("Timed out waiting for "+Path.GetFileName(path)+" files="+string.Join(",",Directory.GetFiles(Path.GetDirectoryName(path))));
    }
    static void WaitDayStamp(string path,string day,int milliseconds){
        Stopwatch watch=Stopwatch.StartNew();
        while(watch.ElapsedMilliseconds<milliseconds){
            try { if(File.ReadAllText(path).Contains(day))return; } catch(IOException){ }
            Thread.Sleep(50);
        }
        throw new Exception("Timed out waiting for the automatic opening");
    }
    public static void Run(string root,string package,string data,string version){
        string id="appshelf.myday";
        PluginPackageStore store=new PluginPackageStore(root);
        store.Install(package,delegate(PluginManifest manifest){return manifest.Id==id;});
        store.SetEnabled(id,true);
        using(PluginRuntime runtime=new PluginRuntime(store,3000,"en-US")){
            runtime.StartAsync(id).GetAwaiter().GetResult();
            Assert(runtime.State(id).Status=="running","MyDay did not start");
            int pluginPid=runtime.State(id).ProcessId;
            string day=DateTime.Now.ToString("yyyy-MM-dd",System.Globalization.CultureInfo.InvariantCulture);
            PluginReminderSnapshot snapshot=new PluginReminderSnapshot{Revision="ping-rev",Date=day,Available=true,
                Rows=new[]{new PluginReminderRow{Id="ping-row",Title="Ping task",
                    DueLocal=day+"T12:00:00",Repeat="once",Scheduled=true}}};
            runtime.SyncReminderReadersAsync(snapshot).GetAwaiter().GetResult();
            Assert(runtime.State(id).Status=="running","reminder sync failed");
            File.WriteAllText(Path.Combine(data,"ui-arm"),"yes");
            File.WriteAllText(Path.Combine(data,"ui-block"),"yes");
            WaitFile(Path.Combine(data,"ui-blocked"),15000);
            Stopwatch clock=Stopwatch.StartNew();
            runtime.CheckHealthAsync().GetAwaiter().GetResult();
            PluginRuntimeState state=runtime.State(id);
            Assert(state.Status=="running","ping failed while the UI dispatcher was blocked: "+state.Error);
            Assert(clock.ElapsedMilliseconds<2500,"ping waited for the blocked UI dispatcher");
            File.Delete(Path.Combine(data,"ui-block"));
            WaitDayStamp(Path.Combine(data,"myday-ui.json"),DateTime.Now.ToString("yyyy-MM-dd"),20000);
            WaitFile(Path.Combine(data,"ui-finished"),20000);
            Thread.Sleep(2000);
            try { runtime.SetEnabledAsync(id,false).GetAwaiter().GetResult(); }
            catch(TimeoutException) { }
            Stopwatch stopWatch=Stopwatch.StartNew();
            while(stopWatch.ElapsedMilliseconds<8000){
                if(runtime.State(id).Status=="idle")break;
                Thread.Sleep(50);
            }
            Assert(runtime.State(id).Status=="idle","MyDay did not stop");
            try { using(Process plugin=Process.GetProcessById(pluginPid)) plugin.WaitForExit(5000); }
            catch(ArgumentException) { }
        }
        Console.WriteLine("PASS: ping survives a blocked My Day UI dispatcher");
    }
}
'@
        $sources += $harness
        $options=New-Object CodeDom.Compiler.CompilerParameters
        $options.GenerateInMemory=$true
        $options.TreatWarningsAsErrors=$true
        foreach($ref in @('System.dll','System.Core.dll','System.Runtime.Serialization.dll','System.Xml.dll','System.IO.Compression.dll')){
            [void]$options.ReferencedAssemblies.Add($ref)
        }
        $result=$provider.CompileAssemblyFromSource($options,[string[]]$sources)
        if($result.Errors.Count){throw ($result.Errors | ForEach-Object { "$($_.FileName):$($_.Line):$($_.ErrorText)" } | Out-String)}
        if($null -eq $result.CompiledAssembly){throw 'Compiled assembly is null'}
        $result.CompiledAssembly.GetType('MyDayPingTests').GetMethod('Run').Invoke($null,[object[]]@([string]$temp,[string]$package,[string]$pluginData,[string]$version))
    } finally { $provider.Dispose() }
} finally {
    for($attempt=0;$attempt -lt 12;$attempt++){
        Get-Process -Name MyDayPlugin -ErrorAction SilentlyContinue | ForEach-Object { try { if($_.Path -like "$temp*"){ Stop-Process -Id $_.Id -Force } } catch {} }
        try { if(Test-Path $temp){Remove-Item -LiteralPath $temp -Recurse -Force}; break } catch { Start-Sleep -Milliseconds 250 }
    }
}
