param([Parameter(Mandatory=$true)][string]$HostSourceDirectory)
$ErrorActionPreference='Stop'
$root=Split-Path $PSScriptRoot -Parent
$fixture=[IO.File]::ReadAllText((Join-Path $HostSourceDirectory 'tests/DueReminders.Tests.ps1'))
# Reuse the pinned host's isolated WPF fixture, but invoke only the new scenario.
$fixture=$fixture.Replace('$root = Split-Path $PSScriptRoot -Parent', '$root = $env:MYDAY_TEST_HOST')
$marker='    public static void Run()'
if(-not $fixture.Contains($marker)){throw 'Pinned host fixture changed'}
$scenario=@'
    public static void MyDayWriteback()
    {
        ConfigStore.Save(new AppConfig { ShowWeather=false, ShowNetwork=false, ShowPomodoro=false, MinimizeToTray=false });
        DateTime day=DateTime.Now.Date;
        ReminderDocument seed=new ReminderDocument();
        seed.Reminders.Add(new ReminderItem{Id="ui-task",Title="Initial task",Repeat="once",Active=true,DueLocal=ReminderStore.ToValue(day.AddHours(23).AddMinutes(59))});
        ReminderStore.Save(seed);
        MainWindow w=Open();
        try
        {
            MethodInfo capture=typeof(MainWindow).GetMethod("CreatePluginReminderSnapshot",Private);
            MethodInfo apply=typeof(MainWindow).GetMethod("ApplyPluginReminderAction",Private);
            PluginPackageStore store=new PluginPackageStore(ConfigStore.DirectoryPath);
            string id="appshelf.myday";
            store.Install(Environment.GetEnvironmentVariable("MYDAY_TEST_PACKAGE"),delegate{return true;});
            store.SetEnabled(id,true);
            using(PluginRuntime runtime=new PluginRuntime(store,10000,"en-US"))
            {
                Wait(runtime.StartBackgroundsAsync());
                Assert(runtime.State(id).Status=="running","MyDay did not start");
                Func<PluginReminderAction,System.Threading.CancellationToken,PluginReminderResult> handler=
                    delegate(PluginReminderAction request,System.Threading.CancellationToken cancel) {
                        return (PluginReminderResult)w.Dispatcher.Invoke(new Func<PluginReminderResult>(
                            delegate{return (PluginReminderResult)apply.Invoke(w,new object[]{request});}));
                    };
                Action sync=delegate {
                    PluginReminderSnapshot snapshot=(PluginReminderSnapshot)capture.Invoke(w,new object[]{DateTime.Now});
                    Wait(runtime.SyncReminderReadersAsync(snapshot,handler));
                    Assert(runtime.State(id).Status=="running","MyDay runtime failure");
                };
                sync();
                Wait(runtime.InvokeAsync(id,"0.1.0","open"));
                System.Windows.Automation.AutomationElement desktop=System.Windows.Automation.AutomationElement.RootElement;
                System.Windows.Automation.AutomationElement form=Find(desktop,System.Windows.Automation.AutomationElement.NameProperty,"My Day",System.Windows.Automation.TreeScope.Children);
                Assert(form!=null,"MyDay window missing");
                Select(form,"Initial task");
                Click(form,"Complete");
                sync();sync();
                Assert(ReminderStore.IsTaskCompleted(Load().Reminders[0]),"UI complete did not persist");
                System.Windows.Automation.AutomationElement completed=Find(form,System.Windows.Automation.AutomationElement.NameProperty,"Completed",System.Windows.Automation.TreeScope.Descendants);
                Assert(completed!=null,"Completed section missing");
                ((System.Windows.Automation.ExpandCollapsePattern)completed.GetCurrentPattern(System.Windows.Automation.ExpandCollapsePattern.Pattern)).Expand();
                Select(form,"Initial task");
                Click(form,"Restore");
                sync();sync();
                Assert(!ReminderStore.IsTaskCompleted(Load().Reminders[0]),"UI restore did not persist");
                Click(form,"Add");
                System.Windows.Automation.AutomationElement editor=FindEditor(desktop,form,"New task");
                Assert(editor!=null,"New task editor missing");
                System.Windows.Automation.AutomationElement box=Find(editor,System.Windows.Automation.AutomationElement.ControlTypeProperty,System.Windows.Automation.ControlType.Edit,System.Windows.Automation.TreeScope.Descendants);
                Assert(box!=null,"Title input missing");
                ((System.Windows.Automation.ValuePattern)box.GetCurrentPattern(System.Windows.Automation.ValuePattern.Pattern)).SetValue("Created from MyDay");
                Click(editor,"Save");
                sync();sync();
                Assert(Load().Reminders.Exists(delegate(ReminderItem item){return item.Title=="Created from MyDay";}),"UI create did not persist");
                Select(form,"Initial task");
                Click(form,"Edit");
                editor=FindEditor(desktop,form,"Edit task");
                Assert(editor!=null,"Edit task editor missing");
                box=Find(editor,System.Windows.Automation.AutomationElement.ControlTypeProperty,System.Windows.Automation.ControlType.Edit,System.Windows.Automation.TreeScope.Descendants);
                Assert(box!=null,"Edit title input missing");
                ((System.Windows.Automation.ValuePattern)box.GetCurrentPattern(System.Windows.Automation.ValuePattern.Pattern)).SetValue("Renamed from MyDay");
                Click(editor,"Save");
                sync();sync();
                ReminderItem edited=Load().Reminders.Find(delegate(ReminderItem item){return item.Id=="ui-task";});
                Assert(edited!=null && edited.Title=="Renamed from MyDay","UI edit did not persist");
                Select(form,"Renamed from MyDay");
                Click(form,"Move");
                editor=FindEditor(desktop,form,"Move task");
                Assert(editor!=null,"Move editor missing");
                Click(editor,"Save");
                sync();sync();
                ReminderItem moved=Load().Reminders.Find(delegate(ReminderItem item){return item.Id=="ui-task";});
                DateTime movedDue;
                Assert(moved!=null && ReminderStore.TryParse(moved.DueLocal,out movedDue) &&
                    Math.Abs((movedDue-DateTime.Now.AddHours(1)).TotalMinutes)<2,"UI move did not persist expected due time");
                Wait(runtime.SetEnabledAsync(id,false));
                Assert(!runtime.HasReminderReaders(),"Reader still enabled");
            }
        }
        finally {w.Close();}
        Console.WriteLine("PASS: real MyDay WPF complete, restore, create, edit and move through native IPC and persisted host reminder store");
    }
    private static void Wait(System.Threading.Tasks.Task task)
    {
        DateTime deadline=DateTime.UtcNow.AddSeconds(20);
        while(!task.IsCompleted)
        {
            if(DateTime.UtcNow>deadline)throw new TimeoutException("Host integration timed out");
            DispatcherFrame frame=new DispatcherFrame();
            Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.Background,new Action(delegate{frame.Continue=false;}));
            Dispatcher.PushFrame(frame);
            System.Threading.Thread.Sleep(10);
        }
        task.GetAwaiter().GetResult();
    }
    private static System.Windows.Automation.AutomationElement Find(System.Windows.Automation.AutomationElement parent,System.Windows.Automation.AutomationProperty property,object value,System.Windows.Automation.TreeScope scope)
    {
        DateTime deadline=DateTime.UtcNow.AddSeconds(5);
        do {
            System.Windows.Automation.AutomationElement item=parent.FindFirst(scope,new System.Windows.Automation.PropertyCondition(property,value));
            if(item!=null)return item;
            System.Threading.Thread.Sleep(50);
        }while(DateTime.UtcNow<deadline);
        return null;
    }
    private static System.Windows.Automation.AutomationElement FindEditor(System.Windows.Automation.AutomationElement desktop,System.Windows.Automation.AutomationElement owner,string title)
    {
        // Owned WPF windows may be exposed under their owner rather than desktop.
        DateTime deadline=DateTime.UtcNow.AddSeconds(8);
        int pid=owner.Current.ProcessId;
        var condition=new System.Windows.Automation.AndCondition(
            new System.Windows.Automation.PropertyCondition(System.Windows.Automation.AutomationElement.NameProperty,title),
            new System.Windows.Automation.PropertyCondition(System.Windows.Automation.AutomationElement.ProcessIdProperty,pid),
            new System.Windows.Automation.PropertyCondition(System.Windows.Automation.AutomationElement.ControlTypeProperty,System.Windows.Automation.ControlType.Window));
        do {
            var item=owner.FindFirst(System.Windows.Automation.TreeScope.Descendants,condition);
            if(item!=null)return item;
            item=desktop.FindFirst(System.Windows.Automation.TreeScope.Children,condition);
            if(item!=null)return item;
            System.Threading.Thread.Sleep(100);
        }while(DateTime.UtcNow<deadline);
        foreach(var parent in new[]{desktop,owner})
        {
            foreach(System.Windows.Automation.AutomationElement item in parent.FindAll(
                parent==desktop?System.Windows.Automation.TreeScope.Children:System.Windows.Automation.TreeScope.Descendants,
                new System.Windows.Automation.PropertyCondition(System.Windows.Automation.AutomationElement.ProcessIdProperty,pid)))
                Console.WriteLine("MyDay UIA: "+item.Current.ControlType.ProgrammaticName+" "+item.Current.Name);
        }
        return null;
    }
    private static void Click(System.Windows.Automation.AutomationElement parent,string name)
    {
        System.Windows.Automation.AutomationElement button=parent.FindFirst(System.Windows.Automation.TreeScope.Descendants,
            new System.Windows.Automation.AndCondition(new System.Windows.Automation.PropertyCondition(System.Windows.Automation.AutomationElement.NameProperty,name),
                new System.Windows.Automation.PropertyCondition(System.Windows.Automation.AutomationElement.ControlTypeProperty,System.Windows.Automation.ControlType.Button)));
        Assert(button!=null && button.Current.IsEnabled,"Button unavailable: "+name);
        ((System.Windows.Automation.InvokePattern)button.GetCurrentPattern(System.Windows.Automation.InvokePattern.Pattern)).Invoke();
        System.Threading.Thread.Sleep(200);
    }
    private static void Select(System.Windows.Automation.AutomationElement form,string title)
    {
        System.Windows.Automation.AutomationElementCollection items=form.FindAll(System.Windows.Automation.TreeScope.Descendants,
            new System.Windows.Automation.PropertyCondition(System.Windows.Automation.AutomationElement.ControlTypeProperty,System.Windows.Automation.ControlType.ListItem));
        foreach(System.Windows.Automation.AutomationElement item in items)
        {
            if(item.Current.Name.IndexOf(title,StringComparison.Ordinal)<0)continue;
            ((System.Windows.Automation.SelectionItemPattern)item.GetCurrentPattern(System.Windows.Automation.SelectionItemPattern.Pattern)).Select();
            return;
        }
        throw new Exception("Task not found: "+title);
    }

'@
$fixture=$fixture.Replace($marker,$scenario+$marker)
$fixture=$fixture.Replace("'WPF\PresentationCore.dll','WPF\PresentationFramework.dll'","'WPF\PresentationCore.dll','WPF\PresentationFramework.dll','WPF\UIAutomationClient.dll','WPF\UIAutomationTypes.dll'")
$fixture=$fixture.Replace(".GetMethod('Run').Invoke(", ".GetMethod('MyDayWriteback').Invoke(")
$env:MYDAY_TEST_HOST=[IO.Path]::GetFullPath($HostSourceDirectory)
$env:MYDAY_TEST_PACKAGE=Join-Path $root 'dist\MyDayPlugin-0.1.0.asplugin'
try { & ([scriptblock]::Create($fixture)) } finally { Remove-Item Env:MYDAY_TEST_HOST,Env:MYDAY_TEST_PACKAGE -ErrorAction SilentlyContinue }
