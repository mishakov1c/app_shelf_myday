param([Parameter(Mandatory=$true)][string]$HostSourceDirectory)
$ErrorActionPreference='Stop'
$root=Split-Path $PSScriptRoot -Parent
$temp=Join-Path ([IO.Path]::GetTempPath()) ('MyDayHost-'+[Guid]::NewGuid().ToString('N'))
[void][IO.Directory]::CreateDirectory($temp)
$provider=New-Object Microsoft.CSharp.CSharpCodeProvider
try {
    $sources=@()
    foreach($name in @('PluginProtocol.cs','PluginPackages.cs','PluginRuntime.cs')){
        $sources += [IO.File]::ReadAllText((Join-Path $HostSourceDirectory $name))
    }
    $sources += @'
using System;
using System.IO;
using System.Threading;
using System.Globalization;
using AppShelf;
public static class MyDayHostTests
{
    static void Assert(bool ok,string name){if(!ok)throw new Exception(name);}
    static void Running(PluginRuntime runtime,string id)
    {
        PluginRuntimeState state=runtime.State(id);
        Assert(state.Status=="running","Host runtime: "+state.Status+" "+state.Error);
    }
    static PluginReminderSnapshot Snapshot(string revision,int count,bool available)
    {
        string day=DateTime.Now.ToString("yyyy-MM-dd",CultureInfo.InvariantCulture);
        PluginReminderRow[] rows=new PluginReminderRow[count];
        for(int i=0;i<count;i++)rows[i]=new PluginReminderRow{
            Id="occ-"+i,Title="Task "+i,DueLocal=day+"T12:00:00",Repeat="once",Scheduled=true};
        return new PluginReminderSnapshot{Revision=revision,Date=day,Available=available,Rows=rows};
    }
    public static void Run(string root,string package)
    {
        string id="appshelf.myday";
        PluginPackageStore store=new PluginPackageStore(root);
        store.Install(package,delegate(PluginManifest manifest){return manifest.Id==id;});
        store.SetEnabled(id,true);
        using(PluginRuntime runtime=new PluginRuntime(store,10000,"ru-RU"))
        {
            runtime.StartBackgroundsAsync().GetAwaiter().GetResult();
            Running(runtime,id);
            Assert(runtime.HasReminderReaders(),"Reader not activated");
            int writes=0;
            Func<PluginReminderAction,CancellationToken,PluginReminderResult> apply=delegate(PluginReminderAction a,CancellationToken c){
                writes++;return new PluginReminderResult{Sequence=a.Sequence,Status="rejected"};};
            PluginReminderSnapshot first=Snapshot("host-rev1",33,true);
            for(int i=0;i<5;i++){runtime.SyncReminderReadersAsync(first,apply).GetAwaiter().GetResult();Running(runtime,id);}
            PluginReminderSnapshot second=Snapshot("host-rev2",17,true);
            for(int i=0;i<3;i++){runtime.SyncReminderReadersAsync(second,apply).GetAwaiter().GetResult();Running(runtime,id);}
            PluginWidget[] widgets=runtime.GetWidgetsAsync(id,"0.2.4").GetAwaiter().GetResult();
            Assert(widgets.Length==1 && widgets[0].Kind=="indicator" && widgets[0].Elements[0].Label.EndsWith("17") && widgets[0].Elements[1].CommandId=="open","Indicator not exposed by host");
            runtime.InvokeAsync(id,"0.2.4","open").GetAwaiter().GetResult();
            Running(runtime,id);
            runtime.SyncReminderReadersAsync(Snapshot("host-rev3",0,true),apply).GetAwaiter().GetResult();
            Running(runtime,id);
            runtime.SyncReminderReadersAsync(Snapshot("host-rev4",0,false),apply).GetAwaiter().GetResult();
            Running(runtime,id);
            Assert(writes==0,"Unexpected mutation on read/open");
            runtime.SetEnabledAsync(id,false).GetAwaiter().GetResult();
            Assert(!runtime.HasReminderReaders(),"Disabled reader still active");
            runtime.SyncReminderReadersAsync(first,apply).GetAwaiter().GetResult();
            Assert(writes==0,"Disabled plugin mutated data");
        }
        Console.WriteLine("PASS: actual AppShelf package store, native transport, MyDay process, paged revisions, window command, unavailable snapshot and disable");
    }
}
'@
    $options=New-Object CodeDom.Compiler.CompilerParameters
    $options.GenerateInMemory=$true
    $options.TreatWarningsAsErrors=$true
    foreach($ref in @('System.dll','System.Core.dll','System.Runtime.Serialization.dll','System.Xml.dll','System.IO.Compression.dll')){
        [void]$options.ReferencedAssemblies.Add($ref)
    }
    $result=$provider.CompileAssemblyFromSource($options,[string[]]$sources)
    if($result.Errors.Count){throw ($result.Errors | Out-String)}
    $package=Join-Path $root 'dist\MyDayPlugin-0.2.4.asplugin'
    $result.CompiledAssembly.GetType('MyDayHostTests').GetMethod('Run').Invoke($null,[object[]]@([string]$temp,[string]$package))
} finally {
    $provider.Dispose()
    if(Test-Path $temp){Remove-Item -LiteralPath $temp -Recurse -Force}
}
