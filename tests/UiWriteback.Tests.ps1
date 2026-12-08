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
        Console.WriteLine("TRACE MyDay UI: seed and isolated configuration"); Console.Out.Flush();
        ConfigStore.Save(new AppConfig { ShowWeather=false, ShowNetwork=false, ShowPomodoro=false, MinimizeToTray=false });
        DateTime day=DateTime.Now.Date;
        ReminderDocument seed=new ReminderDocument();
        seed.Reminders.Add(new ReminderItem{Id="ui-task",Title="Initial task",Repeat="once",Active=true,DueLocal=ReminderStore.ToValue(day.AddHours(23).AddMinutes(59))});
        foreach(string key in new[]{"later","tomorrow","monday","custom","stale"})
            seed.Reminders.Add(new ReminderItem{Id="ui-"+key,Title="Preset "+key,Repeat="once",Active=true,DueLocal=ReminderStore.ToValue(day.AddHours(23).AddMinutes(59))});
        seed.Reminders.Add(new ReminderItem{Id="ui-series",Title="Recurring task",Repeat="hourly",RepeatHours=2,Active=true,DueLocal=ReminderStore.ToValue(day.AddHours(23).AddMinutes(50))});
        seed.HistoryStartedLocal=ReminderStore.ToValue(day.AddDays(-10));
        seed.Reminders.Add(new ReminderItem{Id="history-completed",Title="Historical task",Repeat="once",Active=false,TaskCompleted=true,
            DueLocal=ReminderStore.ToValue(day.AddDays(-1).AddHours(12)),CompletedLocal=ReminderStore.ToValue(day.AddDays(-1).AddHours(13))});
        seed.Reminders.Add(new ReminderItem{Id="history-series-done",ParentId="ui-series",Title="Historical recurring task",
            Repeat="once",OccurrenceRepeat="hourly",Active=false,TaskCompleted=true,
            DueLocal=ReminderStore.ToValue(day.AddDays(-1).AddHours(14)),CompletedLocal=ReminderStore.ToValue(day.AddDays(-1).AddHours(15))});
        seed.Reminders.Add(new ReminderItem{Id="history-series-skip",ParentId="ui-series",Title="Historical recurring task",
            Repeat="once",OccurrenceRepeat="hourly",Active=false,TaskCompleted=false,TaskSkipped=true,SkipReason="manual",
            DueLocal=ReminderStore.ToValue(day.AddDays(-1).AddHours(16))});
        Console.WriteLine("TRACE MyDay UI: save synthetic history"); Console.Out.Flush();
        foreach(ReminderItem item in seed.Reminders)
            Assert(ReminderStore.IsValid(item),"Invalid synthetic reminder: "+item.Id);
        ReminderStore.Save(seed);
        IReminderStore oldBackend=ReminderStore.SelectBackend(SqliteProfileReminderStore.ForStartup(ConfigStore.DirectoryPath));
        Console.WriteLine("TRACE MyDay UI: open host"); Console.Out.Flush();
        string loadWarning; bool safeToSave;
        ReminderDocument migrated=ReminderStore.Load(out loadWarning,out safeToSave);
        if(!safeToSave||!String.IsNullOrEmpty(loadWarning)||migrated.Reminders.Count!=seed.Reminders.Count){
            ReminderStore.SelectBackend(oldBackend);
            throw new InvalidOperationException("SQLite fixture preflight failed: "+loadWarning);
        }
        MainWindow w=Open();
        try
        {
            MethodInfo capture=typeof(MainWindow).GetMethod("CreatePluginReminderSnapshot",Private);
            MethodInfo apply=typeof(MainWindow).GetMethod("ApplyPluginReminderAction",Private);
            MethodInfo historyMethod=typeof(MainWindow).GetMethod("CreatePluginHistoryResult",Private);
            MethodInfo reconcile=typeof(MainWindow).GetMethod("ReconcileReminderHistory",Private);
            Console.WriteLine("TRACE MyDay UI: reconcile SQLite history"); Console.Out.Flush();
            Assert((bool)reconcile.Invoke(w,new object[]{DateTime.Now}),"SQLite history reconciliation");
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
                int historyQueries=0;
                Func<PluginHistoryQuery,System.Threading.CancellationToken,PluginHistoryResult> historical=
                    delegate(PluginHistoryQuery query,System.Threading.CancellationToken cancel) {
                        return (PluginHistoryResult)w.Dispatcher.Invoke(new Func<PluginHistoryResult>(delegate{
                            historyQueries++;
                            return (PluginHistoryResult)historyMethod.Invoke(w,new object[]{query,DateTime.Now});
                        }));
                    };
                Action sync=delegate {
                    PluginReminderSnapshot snapshot=(PluginReminderSnapshot)capture.Invoke(w,new object[]{DateTime.Now});
                    Wait(runtime.SyncReminderReadersAsync(snapshot,handler,historical));
                    Assert(runtime.State(id).Status=="running","MyDay runtime failure");
                };
                Console.WriteLine("TRACE MyDay UI: initial sync and open MyDay"); Console.Out.Flush();
                sync();
                Wait(runtime.InvokeAsync(id,"0.2.4","open"));
                System.Windows.Automation.AutomationElement desktop=System.Windows.Automation.AutomationElement.RootElement;
                System.Windows.Automation.AutomationElement form=Find(desktop,System.Windows.Automation.AutomationElement.NameProperty,"My Day",System.Windows.Automation.TreeScope.Children);
                Assert(form!=null,"MyDay window missing");
                Assert(historyQueries==0,"History queried without user opening statistics");
                Console.WriteLine("TRACE MyDay UI: overview"); Console.Out.Flush();
                Assert(ById(form,"tab-today").Current.ItemStatus=="Selected","Today tab selection missing");
                Click(form,"Statistics");sync();
                Assert(ById(form,"tab-statistics").Current.ItemStatus=="Selected"&&ById(form,"tab-today").Current.ItemStatus!="Selected",
                    "Statistics tab selection missing");
                Assert(ById(form,"period-0").Current.ItemStatus=="Selected","Week segment selection missing");
                Assert(ById(form,"period-refresh").Current.Name=="Refresh statistics","Refresh icon accessibility name missing");
                Assert(historyQueries==1,"Historical request did not reach active SQLite host");
                Assert(Find(form,System.Windows.Automation.AutomationElement.NameProperty,"Completed: 2; Skipped: 1",System.Windows.Automation.TreeScope.Descendants)!=null,
                    "Actual SQLite history result not displayed");
                Click(form,"Month");sync();
                Assert(ById(form,"period-1").Current.ItemStatus=="Selected"&&ById(form,"period-0").Current.ItemStatus!="Selected",
                    "Month segment selection missing");
                var narrow=(System.Windows.Automation.TransformPattern)form.GetCurrentPattern(System.Windows.Automation.TransformPattern.Pattern);
                narrow.Resize(380,620);System.Threading.Thread.Sleep(300);
                var firstSegment=ById(form,"period-0").Current.BoundingRectangle;
                var lastSegment=ById(form,"period-3").Current.BoundingRectangle;
                var rangeBounds=ById(form,"period-range").Current.BoundingRectangle;
                var refreshBounds=ById(form,"period-refresh").Current.BoundingRectangle;
                Assert(!firstSegment.IsEmpty&&!lastSegment.IsEmpty&&Math.Abs(firstSegment.Top-lastSegment.Top)<3&&
                    lastSegment.Right<=form.Current.BoundingRectangle.Right,"Period segments clipped or wrapped at minimum width");
                Assert(!rangeBounds.IsEmpty&&!refreshBounds.IsEmpty&&refreshBounds.Right<=form.Current.BoundingRectangle.Right&&
                    rangeBounds.Right<=refreshBounds.Left,"Period navigation clipped or overlapping");
                narrow.Resize(560,620);System.Threading.Thread.Sleep(300);
                Assert(historyQueries==2,"Month statistics did not request data");
                Assert(Find(form,System.Windows.Automation.AutomationElement.NameProperty,"By day",System.Windows.Automation.TreeScope.Descendants)!=null,
                    "Daily chart missing");
                Click(form,"3 months");sync();
                Assert(historyQueries==3,"Three-month statistics did not request data");
                Click(form,"Previous period");sync();
                Assert(historyQueries==4,"Previous period did not request data");
                Click(form,"Next period");sync();
                Assert(historyQueries==5,"Next period did not request data");
                Console.WriteLine("TRACE MyDay UI: calendar"); Console.Out.Flush();
                Click(form,"Year");sync();
                Assert(historyQueries==6,"Year statistics did not request data");
                Assert(Find(form,System.Windows.Automation.AutomationElement.NameProperty,"Activity calendar",System.Windows.Automation.TreeScope.Descendants)!=null,
                    "Activity calendar missing");
                Click(form,"Previous period");sync();
                Assert(historyQueries==7,"Previous year did not request data");
                Click(form,"Next period");sync();
                Assert(historyQueries==8,"Next year did not request data");
                if(day.AddDays(-1).Year!=day.Year){Click(form,"Previous period");sync();}
                int beforeDetail=historyQueries;
                Console.WriteLine("TRACE MyDay UI: day detail"); Console.Out.Flush();
                var dayCell=ById(form,"activity-"+day.AddDays(-1).ToString("yyyy-MM-dd",System.Globalization.CultureInfo.InvariantCulture));
                ((System.Windows.Automation.InvokePattern)dayCell.GetCurrentPattern(System.Windows.Automation.InvokePattern.Pattern)).Invoke();
                System.Threading.Thread.Sleep(200);sync();
                Assert(historyQueries==beforeDetail+1,"Calendar day did not request detail");
                Assert(Find(form,System.Windows.Automation.AutomationElement.NameProperty,"Historical task",System.Windows.Automation.TreeScope.Descendants)!=null,
                    "Historical task not displayed in day details");
                Console.WriteLine("TRACE MyDay UI: find recurring expander"); Console.Out.Flush();
                var recurring=Find(form,System.Windows.Automation.AutomationElement.NameProperty,"Recurring tasks",System.Windows.Automation.TreeScope.Descendants);
                Assert(recurring!=null,"Recurring statistics section missing");
                Console.WriteLine("TRACE MyDay UI: expand recurring"); Console.Out.Flush();
                ((System.Windows.Automation.ExpandCollapsePattern)recurring.GetCurrentPattern(System.Windows.Automation.ExpandCollapsePattern.Pattern)).Expand();
                System.Threading.Thread.Sleep(200);sync();
                Console.WriteLine("TRACE MyDay UI: assert recurring data"); Console.Out.Flush();
                Assert(historyQueries==beforeDetail+2,"Series statistics did not request data");
                Assert(ById(form,"series-ui-series").Current.Name=="Historical recurring task","Historical series name not displayed");
                // Windows PowerShell 5.1 reads scripts without a BOM using the ANSI code page.
                // Use the C# escape to check the exact Unicode text from the UTF-8 plugin source.
                string expectedProgress="Completed: 1 / 2 \u00b7 50%";
                var progress=Find(form,System.Windows.Automation.AutomationElement.NameProperty,expectedProgress,System.Windows.Automation.TreeScope.Descendants);
                if(progress==null){
                    foreach(System.Windows.Automation.AutomationElement element in recurring.FindAll(
                        System.Windows.Automation.TreeScope.Descendants,System.Windows.Automation.Condition.TrueCondition))
                        Console.WriteLine("TRACE series UI: "+element.Current.ControlType.ProgrammaticName+" "+element.Current.Name);
                    Console.Out.Flush();
                }
                Assert(progress!=null,"Series progress not displayed: "+expectedProgress);
                Console.WriteLine("TRACE MyDay UI: return to Today"); Console.Out.Flush();
                Click(form,"Today");sync();
                Assert(historyQueries==beforeDetail+2,"History polling continued on Today tab");
                Console.WriteLine("TRACE MyDay UI: ordinary writeback"); Console.Out.Flush();
                ClickTask(form,"Initial task","Complete");
                sync();sync();
                Assert(ReminderStore.IsTaskCompleted(Load().Reminders[0]),"UI complete did not persist");
                System.Windows.Automation.AutomationElement completed=Find(form,System.Windows.Automation.AutomationElement.NameProperty,"Completed",System.Windows.Automation.TreeScope.Descendants);
                Assert(completed!=null,"Completed section missing");
                ((System.Windows.Automation.ExpandCollapsePattern)completed.GetCurrentPattern(System.Windows.Automation.ExpandCollapsePattern.Pattern)).Expand();
                ClickTask(form,"Initial task","Restore");
                sync();sync();
                Assert(!ReminderStore.IsTaskCompleted(Load().Reminders[0]),"UI restore did not persist");
                ClickTask(form,"Initial task","Skip");
                sync();sync();
                Assert(Load().Reminders[0].TaskSkipped && !ReminderStore.IsTaskCompleted(Load().Reminders[0]),"UI skip did not persist");
                System.Windows.Automation.AutomationElement skipped=Find(form,System.Windows.Automation.AutomationElement.NameProperty,"Skipped",System.Windows.Automation.TreeScope.Descendants);
                Assert(skipped!=null,"Skipped section missing");
                ((System.Windows.Automation.ExpandCollapsePattern)skipped.GetCurrentPattern(System.Windows.Automation.ExpandCollapsePattern.Pattern)).Expand();
                ClickTask(form,"Initial task","Restore");
                sync();sync();
                Assert(!Load().Reminders[0].TaskSkipped && !ReminderStore.IsTaskCompleted(Load().Reminders[0]),"UI restore skipped task failed");
                Click(form,"Add");
                System.Windows.Automation.AutomationElement editor=FindEditor(desktop,form,"New task");
                Assert(editor!=null,"New task editor missing");
                System.Windows.Automation.AutomationElement box=ById(editor,"TaskTitle");
                Assert(box!=null,"Title input missing");
                ((System.Windows.Automation.ValuePattern)box.GetCurrentPattern(System.Windows.Automation.ValuePattern.Pattern)).SetValue("Created from MyDay");
                DateTime expectedCreated=DateTime.Now.Date.AddDays(1).AddHours(9);
                Click(editor,"Tomorrow 09:00");
                Click(editor,"Save");
                sync();sync();
                ReminderItem created=Load().Reminders.Find(delegate(ReminderItem item){return item.Title=="Created from MyDay";});
                DateTime createdDue;
                Assert(created!=null && ReminderStore.TryParse(created.DueLocal,out createdDue) &&
                    createdDue==expectedCreated,"UI create with quick time did not persist");
                ClickTask(form,"Initial task","Edit");
                editor=FindEditor(desktop,form,"Edit task");
                Assert(editor!=null,"Edit task editor missing");
                box=ById(editor,"TaskTitle");
                Assert(box!=null,"Edit title input missing");
                ((System.Windows.Automation.ValuePattern)box.GetCurrentPattern(System.Windows.Automation.ValuePattern.Pattern)).SetValue("Renamed from MyDay");
                Click(editor,"Save");
                sync();sync();
                ReminderItem edited=Load().Reminders.Find(delegate(ReminderItem item){return item.Id=="ui-task";});
                Assert(edited!=null && edited.Title=="Renamed from MyDay","UI edit did not persist");
                ClickTask(form,"Renamed from MyDay","Move");
                editor=FindEditor(desktop,form,"Move task");
                Assert(editor!=null,"Move editor missing");
                Click(editor,"Save");
                sync();sync();
                ReminderItem moved=Load().Reminders.Find(delegate(ReminderItem item){return item.Id=="ui-task";});
                DateTime movedDue;
                Assert(moved!=null && ReminderStore.TryParse(moved.DueLocal,out movedDue) &&
                    Math.Abs((movedDue-DateTime.Now.AddHours(1)).TotalMinutes)<2,"UI move did not persist expected due time");
                Console.WriteLine("PASS: complete, restore, create, edit and one-hour move");
                string[] keys={"later","tomorrow","monday","custom"};
                string[] presets={"Later today","Tomorrow","Next Monday","Custom date and time"};
                for(int i=0;i<keys.Length;i++)
                {
                    ClickTask(form,"Preset "+keys[i],"Move");
                    editor=FindEditor(desktop,form,"Move task");
                    Assert(editor!=null,"Preset editor missing: "+keys[i]);
                    Choose(editor,"MovePreset",presets[i]);
                    DateTime now=DateTime.Now;
                    DateTime expected=i==0?(now.Date.AddHours(20)>now?now.Date.AddHours(20):now.Date.AddHours(23).AddMinutes(59)):
                        i==1?now.AddDays(1):i==2?now.Date.AddDays(7-((int)now.DayOfWeek+6)%7).Add(now.TimeOfDay):now.Date.AddDays(1).AddHours(13).AddMinutes(17);
                    if(i==0 && expected<=now)
                    {
                        // No future minute remains today; validation must reject it.
                        Click(editor,"Save");
                        Assert(FindEditor(desktop,form,"Move task")!=null,"Past time accepted");
                        CloseEditor(editor);
                        continue;
                    }
                    if(i==3){SetValue(editor,"TaskDate",expected.Date.ToString("d",System.Globalization.CultureInfo.CurrentCulture));SetValue(editor,"TaskHours","13");SetValue(editor,"TaskMinutes","17");}
                    Click(editor,"Save");sync();sync();
                    ReminderItem item=Load().Reminders.Find(delegate(ReminderItem candidate){return candidate.Id=="ui-"+keys[i];});
                    DateTime actual;
                    Assert(item!=null && ReminderStore.TryParse(item.DueLocal,out actual) &&
                        Math.Abs((actual-expected).TotalMinutes)<2,"Incorrect move preset: "+keys[i]);
                    Console.WriteLine("PASS: move "+keys[i]);
                }
                Console.WriteLine("TRACE MyDay UI: edit recurring task"); Console.Out.Flush();
                ClickTask(form,"Recurring task","Edit");
                editor=FindEditor(desktop,form,"Edit task");
                Assert(editor!=null,"Series editor missing");
                SetValue(editor,"TaskTitle","Edited recurring task");
                SetValue(editor,"RepeatHours","3");
                Toggle(editor,"QuietHours");
                SetValue(editor,"QuietStart","22");SetValue(editor,"QuietEnd","7");
                Click(editor,"Save");sync();sync();
                ReminderItem series=Load().Reminders.Find(delegate(ReminderItem item){return item.Id=="ui-series";});
                Assert(series!=null && series.Title=="Edited recurring task" && series.Repeat=="hourly" &&
                    series.RepeatHours==3 && series.QuietStartHour==22 && series.QuietEndHour==7,"Series edit did not persist");
                Console.WriteLine("PASS: series editing with interval and quiet hours");
                Click(form,"Add");editor=FindEditor(desktop,form,"New task");
                Assert(editor!=null,"Validation editor missing");
                Click(editor,"Save");
                Assert(FindEditor(desktop,form,"New task")!=null,"Empty title accepted");
                SetValue(editor,"TaskTitle","Custom weekdays");
                Choose(editor,"RepeatMode","Selected weekdays");
                Click(editor,"Save");
                Assert(FindEditor(desktop,form,"New task")!=null,"Empty weekday mask accepted");
                Toggle(editor,"Weekday0");Toggle(editor,"Weekday2");
                Click(editor,"Save");sync();sync();
                ReminderItem custom=Load().Reminders.Find(delegate(ReminderItem item){return item.Title=="Custom weekdays";});
                Assert(custom!=null && custom.Repeat=="custom_weekdays" && custom.RepeatWeekdays==5,"Weekday mask did not persist");
                Console.WriteLine("PASS: editor validation and custom weekdays");
                Console.WriteLine("TRACE MyDay UI: automatic opening settings"); Console.Out.Flush();
                Wait(runtime.OpenSettingsAsync(id,"0.2.4"));
                var settingsForm=FindEditor(desktop,form,"My Day settings");
                Assert(settingsForm!=null,"MyDay settings window missing");
                var enableAuto=ById(settingsForm,"AutoOpenEnabled");
                Assert(((System.Windows.Automation.TogglePattern)enableAuto.GetCurrentPattern(System.Windows.Automation.TogglePattern.Pattern)).Current.ToggleState==System.Windows.Automation.ToggleState.Off,
                    "Auto opening must be disabled by default");
                Toggle(settingsForm,"AutoOpenEnabled");
                SetValue(settingsForm,"TaskHours","08");SetValue(settingsForm,"TaskMinutes","15");
                Click(settingsForm,"Save");
                string autoFile=Path.Combine(store.GetDataDirectory(id),"myday-ui.json");
                Assert(File.Exists(autoFile)&&File.ReadAllText(autoFile).Contains("\u0022AutoOpenMinute\u0022:495"),"Auto opening settings not persisted");
                Console.WriteLine("PASS: auto-open settings, default disabled, time persisted");
                Console.WriteLine("TRACE MyDay UI: persist layout and restart"); Console.Out.Flush();
                var transform=(System.Windows.Automation.TransformPattern)form.GetCurrentPattern(System.Windows.Automation.TransformPattern.Pattern);
                transform.Resize(700,650);
                System.Threading.Thread.Sleep(600);
                CloseEditor(form);
                string uiFile=Path.Combine(store.GetDataDirectory(id),"myday-ui.json");
                Assert(File.Exists(uiFile),"UI settings file not saved");
                Wait(runtime.SetEnabledAsync(id,false));
                Wait(runtime.SetEnabledAsync(id,true));
                Wait(runtime.StartBackgroundsAsync());
                sync();
                int beforeReopen=historyQueries;
                Wait(runtime.InvokeAsync(id,"0.2.4","open"));
                form=Find(desktop,System.Windows.Automation.AutomationElement.NameProperty,"My Day",System.Windows.Automation.TreeScope.Children);
                Assert(form!=null,"MyDay window missing after restart");
                Assert(Math.Abs(form.Current.BoundingRectangle.Width-700)<60&&Math.Abs(form.Current.BoundingRectangle.Height-650)<60,
                    "Saved window dimensions not restored");
                Assert(historyQueries==beforeReopen,"History queried on reopen before statistics");
                var completedAfter=Find(form,System.Windows.Automation.AutomationElement.NameProperty,"Completed",System.Windows.Automation.TreeScope.Descendants);
                Assert(completedAfter!=null&&((System.Windows.Automation.ExpandCollapsePattern)completedAfter.GetCurrentPattern(
                    System.Windows.Automation.ExpandCollapsePattern.Pattern)).Current.ExpandCollapseState==System.Windows.Automation.ExpandCollapseState.Expanded,
                    "Completed expander not restored");
                Click(form,"Statistics");sync();sync();
                Assert(Find(form,System.Windows.Automation.AutomationElement.NameProperty,"Activity calendar",System.Windows.Automation.TreeScope.Descendants)!=null,
                    "Selected year period not restored");
                var restoredSeries=Find(form,System.Windows.Automation.AutomationElement.NameProperty,"Recurring tasks",System.Windows.Automation.TreeScope.Descendants);
                Assert(restoredSeries!=null&&((System.Windows.Automation.ExpandCollapsePattern)restoredSeries.GetCurrentPattern(
                    System.Windows.Automation.ExpandCollapsePattern.Pattern)).Current.ExpandCollapseState==System.Windows.Automation.ExpandCollapseState.Expanded,
                    "Recurring expander not restored");
                Console.WriteLine("PASS: UI layout persisted across plugin restart");
                CloseEditor(form);
                Wait(runtime.SetEnabledAsync(id,false));
                // Isolated fixture: overdue enabled schedule, no manual opening stamp.
                // Never alter the system clock or the real user profile.
                File.WriteAllText(uiFile,"{\"AutoOpenEnabled\":true,\"AutoOpenMinute\":0,\"AutoOpenAfterMissedTime\":true,\"Width\":560,\"Height\":620}");
                Wait(runtime.SetEnabledAsync(id,true));
                Wait(runtime.StartBackgroundsAsync());
                Assert(Find(desktop,System.Windows.Automation.AutomationElement.NameProperty,"My Day",System.Windows.Automation.TreeScope.Children)==null,
                    "Auto opening before current snapshot");
                sync();
                DateTime autoDeadline=DateTime.UtcNow.AddSeconds(25);
                do {
                    form=Find(desktop,System.Windows.Automation.AutomationElement.NameProperty,"My Day",System.Windows.Automation.TreeScope.Children);
                }while(form==null&&DateTime.UtcNow<autoDeadline);
                Assert(form!=null,"Scheduled opening did not show a real window");
                Assert(ById(form,"tab-today").Current.ItemStatus=="Selected","Automatic opening must show Today");
                string openedStamp="\"LastOpenedLocalDay\":\""+DateTime.Today.ToString("yyyy-MM-dd",System.Globalization.CultureInfo.InvariantCulture)+"\"";
                Assert(File.ReadAllText(uiFile).Contains(openedStamp),"Automatic opening stamp not persisted");
                CloseEditor(form);
                System.Threading.Thread.Sleep(11000);
                Assert(Find(desktop,System.Windows.Automation.AutomationElement.NameProperty,"My Day",System.Windows.Automation.TreeScope.Children)==null,
                    "Automatic window reopened on same day");
                Wait(runtime.SetEnabledAsync(id,false));
                Wait(runtime.SetEnabledAsync(id,true));
                Wait(runtime.StartBackgroundsAsync());
                sync();
                System.Threading.Thread.Sleep(11000);
                Assert(Find(desktop,System.Windows.Automation.AutomationElement.NameProperty,"My Day",System.Windows.Automation.TreeScope.Children)==null,
                    "Automatic window reopened after same-day restart");
                Console.WriteLine("PASS: actual auto opening after snapshot, persisted stamp, no repeats or restart duplicate");
                Wait(runtime.SetEnabledAsync(id,false));
                Assert(!runtime.HasReminderReaders(),"Reader still enabled");
            }
        }
        finally {w.Close();ReminderStore.SelectBackend(oldBackend);}
        Console.WriteLine("PASS: real MyDay WPF writeback scenarios through native IPC and persisted host reminder store");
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
    private static System.Windows.Automation.AutomationElement ById(System.Windows.Automation.AutomationElement parent,string id)
    {
        var item=Find(parent,System.Windows.Automation.AutomationElement.AutomationIdProperty,id,System.Windows.Automation.TreeScope.Descendants);
        Assert(item!=null,"Missing UI control: "+id);return item;
    }
    private static void SetValue(System.Windows.Automation.AutomationElement parent,string id,string value)
    {
        var item=ById(parent,id);
        object pattern;
        if(!item.TryGetCurrentPattern(System.Windows.Automation.ValuePattern.Pattern,out pattern))
        {
            item=Find(item,System.Windows.Automation.AutomationElement.ControlTypeProperty,System.Windows.Automation.ControlType.Edit,System.Windows.Automation.TreeScope.Descendants);
            Assert(item!=null,"Missing editable field: "+id);pattern=item.GetCurrentPattern(System.Windows.Automation.ValuePattern.Pattern);
        }
        ((System.Windows.Automation.ValuePattern)pattern).SetValue(value);
    }
    private static void Toggle(System.Windows.Automation.AutomationElement parent,string id)
    {
        ((System.Windows.Automation.TogglePattern)ById(parent,id).GetCurrentPattern(System.Windows.Automation.TogglePattern.Pattern)).Toggle();
    }
    private static void Choose(System.Windows.Automation.AutomationElement parent,string id,string name)
    {
        var combo=ById(parent,id);
        var expand=(System.Windows.Automation.ExpandCollapsePattern)combo.GetCurrentPattern(System.Windows.Automation.ExpandCollapsePattern.Pattern);
        expand.Expand();
        var item=Find(combo,System.Windows.Automation.AutomationElement.NameProperty,name,System.Windows.Automation.TreeScope.Descendants);
        Assert(item!=null,"Missing combo option: "+name);
        ((System.Windows.Automation.SelectionItemPattern)item.GetCurrentPattern(System.Windows.Automation.SelectionItemPattern.Pattern)).Select();
        if(expand.Current.ExpandCollapseState==System.Windows.Automation.ExpandCollapseState.Expanded)expand.Collapse();
    }
    private static void CloseEditor(System.Windows.Automation.AutomationElement editor)
    {
        ((System.Windows.Automation.WindowPattern)editor.GetCurrentPattern(System.Windows.Automation.WindowPattern.Pattern)).Close();
        System.Threading.Thread.Sleep(200);
    }
    private static void ClickTask(System.Windows.Automation.AutomationElement form,string title,string action)
    {
        Click(form,action+": "+title);
    }

'@
$fixture=$fixture.Replace($marker,$scenario+$marker)
$fixture=$fixture.Replace("'WPF\PresentationCore.dll','WPF\PresentationFramework.dll'","'WPF\PresentationCore.dll','WPF\PresentationFramework.dll','WPF\UIAutomationClient.dll','WPF\UIAutomationTypes.dll'")
$fixture=$fixture.Replace(".GetMethod('Run').Invoke(", ".GetMethod('MyDayWriteback').Invoke(")
$env:MYDAY_TEST_HOST=[IO.Path]::GetFullPath($HostSourceDirectory)
$env:MYDAY_TEST_PACKAGE=Join-Path $root 'dist\MyDayPlugin-0.2.4.asplugin'
try { & ([scriptblock]::Create($fixture)) } finally { Remove-Item Env:MYDAY_TEST_HOST,Env:MYDAY_TEST_PACKAGE -ErrorAction SilentlyContinue }
