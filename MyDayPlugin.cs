using System;
using System.IO;
using System.Reflection;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Automation;
using System.Windows.Media;
using System.Windows.Threading;
using System.Globalization;
using System.Collections.Generic;
using System.Windows.Input;
using AppShelf;

[assembly: System.Runtime.Versioning.TargetFramework(".NETFramework,Version=v4.8")]
[assembly: AssemblyTitle("MyDayPlugin")]
[assembly: AssemblyVersion("0.2.4.0")]
[assembly: AssemblyFileVersion("0.2.4.0")]

namespace AppShelf.MyDay
{
    internal static class MyDayPlugin
    {
        private const string Id = "appshelf.myday";
        private const string Version = "0.2.4";
        private static Dispatcher dispatcher;
        private static readonly DayState state = new DayState();
        private static readonly HistoryState history = new HistoryState();
        private static readonly HistoryState dayHistory = new HistoryState();
        private static readonly HistoryState seriesHistory=new HistoryState();
        private static readonly HistoryState seriesNameHistory=new HistoryState();
        private static readonly Dictionary<string,string> seriesNames=new Dictionary<string,string>(StringComparer.Ordinal);
        private static readonly HashSet<string> attemptedSeriesNames=new HashSet<string>(StringComparer.Ordinal);
        private static Expander seriesSection;
        private static StackPanel seriesBody;
        private static int seriesOffset;
        private static bool seriesStale;
        private static string resolvingSeries;
        private static StackPanel dayDetails;
        private static DateTime? selectedDay;
        private static int detailOffset;
        private static bool HistoryBusy { get { return history.Pending!=null||dayHistory.Pending!=null||seriesHistory.Pending!=null||seriesNameHistory.Pending!=null; } }
        private static StackPanel historyLayout;
        private static TextBlock historyStatus;
        private static bool showingHistory;
        private static readonly StatisticsPeriod period = new StatisticsPeriod(DateTime.Today);
        private static StackPanel statisticsBody;
        private static TextBlock periodLabel;
        private static Button weekButton,monthButton,quarterButton,yearButton,previousPeriod,nextPeriod,refreshPeriod;
        private static string dataDirectory;
        private static MyDayUiSettings uiSettings=MyDayUiSettings.Defaults();
        private static bool restoringSeries,uiReady;
        private static DispatcherTimer saveUiTimer;
        private static DispatcherTimer autoOpenTimer;
        private static readonly AutoOpenSchedule autoOpenSchedule=new AutoOpenSchedule();
        private static Window settingsWindow;
        private static Window window;
        private static StackPanel active, done, skipped;
        private static TextBlock status, heading, activeHeading;
        private static Button create;
        private static Expander completed, skippedSection;
        private static readonly List<Button> taskActions = new List<Button>();
        private static readonly List<MenuItem> menuActions = new List<MenuItem>();
        private static string renderedRevision, renderedDate;
        private static bool renderedAvailable;
        private static bool ru;
        private static Window editor;
        private static string editorRevision;
        private static int exitCode;
        private static string T(string r,string e) { return ru?r:e; }

        [STAThread]
        private static int Main()
        {
            Application app=new Application {ShutdownMode=ShutdownMode.OnExplicitShutdown};
            dispatcher=Dispatcher.CurrentDispatcher;
            Thread worker=new Thread(RunProtocol) {IsBackground=true};
            worker.Start(); app.Run(); worker.Join(1000); return exitCode;
        }

        private static void RunProtocol()
        {
            try
            {
                using(Stream input=Console.OpenStandardInput())
                using(Stream output=Console.OpenStandardOutput())
                {
                    bool ready=false; int previous=0;
                    while(true)
                    {
                        PluginRequest request=PluginFrame.Read<PluginRequest>(input);
                        if(request.ApiVersion!=1 || request.Id<=previous || (!ready && request.Method!="hello") ||
                            (ready && request.Method=="hello")) throw new InvalidDataException("Invalid request.");
                        previous=request.Id;
                        PluginResponse reply=new PluginResponse {ApiVersion=1,Id=request.Id,Ok=true};
                        // Availability and UI readiness are separate: ping proves that
                        // the process and protocol thread are alive even while the WPF
                        // dispatcher is building or activating a window. Business
                        // commands keep their strict dispatcher ordering.
                        if(!ProtocolThreadReply(request,reply))
                        {
                            try {dispatcher.Invoke(new Action(delegate {Handle(request,reply);}));}
                            catch(Exception) {reply=new PluginResponse {ApiVersion=1,Id=request.Id,Ok=false,Error="MyDay operation rejected."};}
                        }
                        PluginFrame.Write(output,reply);
                        if(request.Method=="hello") {if(!reply.Ok)break;ready=true;}
                        if(request.Method=="shutdown")break;
                    }
                }
            }
            catch(EndOfStreamException) {}
            catch(Exception ex) {exitCode=1;try {Console.Error.WriteLine("MyDay IPC terminated: "+ex.GetType().Name);}catch(IOException){}}
            finally {try {dispatcher.BeginInvoke(new Action(delegate {Application.Current.Shutdown();}));}catch(InvalidOperationException){}}
        }

        private static bool ProtocolThreadReply(PluginRequest request,PluginResponse reply)
        {
            if(request.Method!="ping")return false;
            // Ping carries no state and must never wait for the UI dispatcher.
            return true;
        }

        private static void Handle(PluginRequest request,PluginResponse reply)
        {
            switch(request.Method)
            {
                case "hello":
                    if(request.PluginId!=Id || request.PluginVersion!=Version || String.IsNullOrEmpty(request.Locale) ||
                        String.IsNullOrEmpty(request.DataDirectory) || !Path.IsPathRooted(request.DataDirectory))
                        throw new InvalidDataException("Handshake mismatch.");
                    ru=request.Locale.StartsWith("ru",StringComparison.OrdinalIgnoreCase);
                    dataDirectory=request.DataDirectory;
                    uiSettings=MyDayUiSettings.Load(dataDirectory,DateTime.Today);
                    period.Restore(uiSettings,DateTime.Today);
                    reply.PluginId=Id;reply.PluginVersion=Version;
                    reply.Commands=new[]{new PluginCommand {Id="open",Label=T("Мой день","My Day")}};
                    break;
                case "startBackground": StartAutoOpen();break;
                case "ping": break;
                case "settings": OpenSettings();break;
                case "shutdown":
                    if(autoOpenTimer!=null)autoOpenTimer.Stop();
                    SaveUiSettings();break;
                case "getWidgets": reply.Widgets=Indicator(); break;
                case "invoke": if(request.CommandId!="open")throw new InvalidOperationException();Open();break;
                case "syncReminders": bool published=state.Accept(request.ReminderPage);
                    reply.ReminderRevision=request.ReminderPage.Revision;
                    if(published) Refresh();else UpdateControls();break;
                case "pollReminderActions": reply.ReminderAction=state.Poll(request.ReminderRevision,request.ReminderResult);UpdateControls();break;
                case "pollReminderHistory":
                    reply.HistoryQuery=history.Pending??dayHistory.Pending??seriesHistory.Pending??seriesNameHistory.Pending;
                    break;
                case "deliverReminderHistory":
                    if(history.Pending!=null){history.Accept(request.HistoryResult);RenderHistoryStatus();}
                    else if(dayHistory.Pending!=null){dayHistory.Accept(request.HistoryResult);UpdatePeriodControls();RenderDayDetails();TryResolveSeriesNames();}
                    else if(seriesHistory.Pending!=null){
                        seriesHistory.Accept(request.HistoryResult);
                        if(seriesHistory.Status=="stale")seriesStale=true;
                        SeriesStatistics.RememberNames(seriesNames,seriesHistory.Result);
                        RenderSeries();TryResolveSeriesNames();UpdatePeriodControls();
                    }
                    else if(seriesNameHistory.Pending!=null){
                        seriesNameHistory.Accept(request.HistoryResult);
                        if(seriesNameHistory.Status=="stale")seriesStale=true;
                        SeriesStatistics.RememberNames(seriesNames,seriesNameHistory.Result);
                        resolvingSeries=null;RenderSeries();TryResolveSeriesNames();UpdatePeriodControls();
                    }
                    else throw new InvalidDataException("Unexpected history result.");
                    break;
                default:throw new InvalidOperationException();
            }
        }

        private static PluginWidget[] Indicator()
        {
            bool current=state.Available && state.Date==DateTime.Now.ToString("yyyy-MM-dd",CultureInfo.InvariantCulture);
            int remaining=Array.FindAll(state.Rows,delegate(PluginReminderRow row){return !row.Completed && !row.Skipped;}).Length;
            return new[]{new PluginWidget {Id="today",Title=T("Мой день","My Day"),Kind="indicator",
                Elements=new[]{new PluginWidgetElement {Type="text",Label=current?T("Дел: ","Tasks: ")+remaining:T("Нет данных","No data")},
                    new PluginWidgetElement {Type="action",Label=T("Открыть","Open"),CommandId="open"}}}};
        }

        private static TextBlock Label(string text,double size,bool muted=false)
        {
            return PluginTheme.Label(text,size,muted);
        }

        private static Button ActionButton(string glyph,string label,bool primary=false)
        {
            Button b=PluginTheme.Button(glyph,primary);b.Margin=new Thickness(0);
            b.ToolTip=label;AutomationProperties.SetName(b,label);
            return b;
        }

        private static void SaveUiSettings()
        {
            if(window==null||!uiReady||dataDirectory==null)return;
            Rect bounds=window.RestoreBounds;
            if(window.WindowState==WindowState.Normal){
                uiSettings.Width=window.ActualWidth;uiSettings.Height=window.ActualHeight;
            }else if(!bounds.IsEmpty){
                uiSettings.Width=bounds.Width;uiSettings.Height=bounds.Height;
            }
            if(completed!=null)uiSettings.CompletedExpanded=completed.IsExpanded;
            if(skippedSection!=null)uiSettings.SkippedExpanded=skippedSection.IsExpanded;
            period.Capture(uiSettings,DateTime.Today);
            uiSettings.Normalize(DateTime.Today);
            uiSettings.Save(dataDirectory);
        }

        private static void ScheduleUiSave()
        {
            if(!uiReady||saveUiTimer==null)return;
            saveUiTimer.Stop();saveUiTimer.Start();
        }

        private static void StartAutoOpen()
        {
            if(autoOpenTimer!=null)return;
            autoOpenTimer=new DispatcherTimer(DispatcherPriority.Background) {Interval=TimeSpan.FromSeconds(10)};
            autoOpenTimer.Tick+=delegate { CheckAutoOpen(); };
            autoOpenTimer.Start();
            CheckAutoOpen();
        }

        private static void CheckAutoOpen()
        {
            // Wait for a complete current-day snapshot; do not open an empty or
            // stale view during startup or the midnight synchronization.
            DateTime now=DateTime.Now;
            bool due=autoOpenSchedule.IsDue(uiSettings,now);
            if(!due||!state.Available||state.Date!=now.ToString("yyyy-MM-dd",CultureInfo.InvariantCulture))return;
            // Reserve the day before showing a window. Fail closed if the stamp
            // cannot be persisted, so a restart cannot cause repeated popups.
            string previous=uiSettings.LastOpenedLocalDay;
            AutoOpenSchedule.MarkOpened(uiSettings,now);
            if(!uiSettings.Save(dataDirectory)){uiSettings.LastOpenedLocalDay=previous;return;}
            Open(false);
        }

        private static void RecordManualOpening()
        {
            string day=DateTime.Now.ToString("yyyy-MM-dd",CultureInfo.InvariantCulture);
            if(uiSettings.LastOpenedLocalDay==day)return;
            AutoOpenSchedule.MarkOpened(uiSettings,DateTime.Now);
            uiSettings.Save(dataDirectory);
        }

        private static void OpenSettings()
        {
            if(settingsWindow!=null){
                if(settingsWindow.WindowState==WindowState.Minimized)settingsWindow.WindowState=WindowState.Normal;
                settingsWindow.Activate();return;
            }
            uiSettings.Normalize(DateTime.Today);
            Window form=new Window {Title=T("Настройки — Мой день","My Day settings"),Width=440,MinWidth=360,
                SizeToContent=SizeToContent.Height,WindowStartupLocation=window==null?WindowStartupLocation.CenterScreen:WindowStartupLocation.CenterOwner};
            if(window!=null)form.Owner=window;
            PluginTheme.Prepare(form);settingsWindow=form;
            StackPanel panel=new StackPanel {Margin=new Thickness(22)};form.Content=panel;
            TextBlock caption=Label(T("Автоматическое открытие","Automatic opening"),20);caption.FontWeight=FontWeights.SemiBold;caption.Margin=new Thickness(0,0,0,14);panel.Children.Add(caption);
            CheckBox enabled=new CheckBox {Content=T("Открывать «Мой день» автоматически","Open My Day automatically"),
                IsChecked=uiSettings.AutoOpenEnabled,Margin=new Thickness(0,0,0,12)};
            AutomationProperties.SetAutomationId(enabled,"AutoOpenEnabled");panel.Children.Add(enabled);
            panel.Children.Add(Label(T("Время открытия","Opening time"),13,true));
            MyDayTimePicker clock=new MyDayTimePicker(DateTime.Today.AddMinutes(uiSettings.AutoOpenMinute.Value),ru){Margin=new Thickness(0,4,0,12)};
            AutomationProperties.SetAutomationId(clock,"AutoOpenTime");panel.Children.Add(clock);
            CheckBox late=new CheckBox {Content=T("Открывать после пропущенного времени","Open after missed time"),
                IsChecked=uiSettings.AutoOpenAfterMissedTime,Margin=new Thickness(0,0,0,12)};
            AutomationProperties.SetAutomationId(late,"AutoOpenAfterMissedTime");panel.Children.Add(late);
            TextBlock description=Label(T("Не более одного автоматического открытия в сутки. Ручное открытие отменяет повторное. Не пробуждает компьютер и не запускает AppShelf.",
                "At most one automatic opening per day. Manual opening prevents a repeat. Does not wake the computer or launch AppShelf."),12,true);
            description.TextWrapping=TextWrapping.Wrap;panel.Children.Add(description);
            Action update=delegate {clock.IsEnabled=late.IsEnabled=enabled.IsChecked==true;};
            enabled.Checked+=delegate{update();};enabled.Unchecked+=delegate{update();};update();
            TextBlock error=Label("",12);error.Foreground=PluginTheme.Amber;error.TextWrapping=TextWrapping.Wrap;panel.Children.Add(error);
            DockPanel footer=new DockPanel {Margin=new Thickness(0,14,0,0)};
            Button cancel=ActionButton(T("Отмена","Cancel"),T("Отмена","Cancel"));
            cancel.Click+=delegate{form.Close();};DockPanel.SetDock(cancel,Dock.Right);footer.Children.Add(cancel);
            Button save=ActionButton(T("Сохранить","Save"),T("Сохранить","Save"),true);save.IsDefault=true;save.Margin=new Thickness(0,0,10,0);footer.Children.Add(save);panel.Children.Add(footer);
            save.Click+=delegate {
                TimeSpan chosen;
                if(!clock.TryGetTime(out chosen)){error.Text=T("Укажите корректное время.","Choose a valid time.");return;}
                bool oldEnabled=uiSettings.AutoOpenEnabled;int? oldMinute=uiSettings.AutoOpenMinute;bool? oldLate=uiSettings.AutoOpenAfterMissedTime;
                uiSettings.AutoOpenEnabled=enabled.IsChecked==true;
                uiSettings.AutoOpenMinute=(int)chosen.TotalMinutes;
                uiSettings.AutoOpenAfterMissedTime=late.IsChecked==true;
                if(!uiSettings.Save(dataDirectory)){
                    uiSettings.AutoOpenEnabled=oldEnabled;uiSettings.AutoOpenMinute=oldMinute;uiSettings.AutoOpenAfterMissedTime=oldLate;
                    error.Text=T("Не удалось сохранить настройки.","Could not save settings.");return;
                }
                form.Close();
                if(autoOpenTimer!=null)CheckAutoOpen();
            };
            form.Closed+=delegate {settingsWindow=null;};form.Show();
        }

        private static void Open(bool manual=true)
        {
            if(window!=null){
                if(manual){
                    RecordManualOpening();
                    if(window.WindowState==WindowState.Minimized)window.WindowState=WindowState.Normal;
                    window.Activate();
                }
                return;
            }
            period.Restore(uiSettings,DateTime.Today);
            Rect work=SystemParameters.WorkArea;
            window=new Window {Title=T("Мой день","My Day"),
                Width=Math.Max(380,Math.Min(uiSettings.Width,work.Width)),Height=Math.Max(320,Math.Min(uiSettings.Height,work.Height)),MinWidth=380,MinHeight=320,
                WindowStartupLocation=WindowStartupLocation.CenterScreen};
            PluginTheme.Prepare(window);
            DockPanel outer=new DockPanel {Margin=new Thickness(22,20,22,16)};window.Content=outer;
            StackPanel navigation=new StackPanel {Orientation=Orientation.Horizontal};
            Button todayButton=PluginTheme.NavigationButton(T("Сегодня","Today"),true);
            Button statisticsButton=PluginTheme.NavigationButton(T("Статистика","Statistics"),true);
            AutomationProperties.SetName(todayButton,T("Сегодня","Today"));
            AutomationProperties.SetName(statisticsButton,T("Статистика","Statistics"));
            AutomationProperties.SetAutomationId(todayButton,"tab-today");
            AutomationProperties.SetAutomationId(statisticsButton,"tab-statistics");
            Action updateTabs=delegate {
                PluginTheme.SelectNavigation(todayButton,!showingHistory,true,ru);
                PluginTheme.SelectNavigation(statisticsButton,showingHistory,true,ru);
            };
            navigation.Children.Add(todayButton);navigation.Children.Add(statisticsButton);
            Border tabs=new Border {Child=navigation,BorderBrush=PluginTheme.BorderColor,
                BorderThickness=new Thickness(0,0,0,1),Margin=new Thickness(0,0,0,12)};
            DockPanel.SetDock(tabs,Dock.Top);outer.Children.Add(tabs);
            Grid views=new Grid();outer.Children.Add(views);
            DockPanel layout=new DockPanel();views.Children.Add(layout);
            historyLayout=new StackPanel {Visibility=Visibility.Collapsed};
            BuildStatistics(historyLayout);
            ScrollViewer historyScroll=new ScrollViewer {Content=historyLayout,
                VerticalScrollBarVisibility=ScrollBarVisibility.Auto,HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled,
                Visibility=Visibility.Collapsed};
            historyLayout.Visibility=Visibility.Visible;
            views.Children.Add(historyScroll);showingHistory=false;updateTabs();
            todayButton.Click+=delegate {showingHistory=false;layout.Visibility=Visibility.Visible;historyScroll.Visibility=Visibility.Collapsed;updateTabs();};
            statisticsButton.Click+=delegate {
                showingHistory=true;layout.Visibility=Visibility.Collapsed;historyScroll.Visibility=Visibility.Visible;updateTabs();
                RequestStatistics();
            };
            DockPanel header=new DockPanel {Margin=new Thickness(0,0,0,18)};
            create=ActionButton(T("+ Добавить","+ Add"),T("Добавить","Add"),true);
            create.VerticalAlignment=VerticalAlignment.Center;create.Click+=delegate {OpenEditor(null,false);};
            DockPanel.SetDock(create,Dock.Right);header.Children.Add(create);
            StackPanel dates=new StackPanel {Margin=new Thickness(0,0,12,0)};
            heading=Label("",23);heading.FontWeight=FontWeights.SemiBold;dates.Children.Add(heading);
            status=Label("",12,true);status.Margin=new Thickness(0,4,0,0);dates.Children.Add(status);
            header.Children.Add(dates);DockPanel.SetDock(header,Dock.Top);layout.Children.Add(header);
            ScrollViewer scroll=new ScrollViewer {VerticalScrollBarVisibility=ScrollBarVisibility.Auto,HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled};
            StackPanel body=new StackPanel {Margin=new Thickness(0,0,4,0)};scroll.Content=body;layout.Children.Add(scroll);
            activeHeading=Label(T("Дела на сегодня","Today's tasks"),13,true);activeHeading.Margin=new Thickness(0,0,0,8);body.Children.Add(activeHeading);
            active=new StackPanel();body.Children.Add(active);
            done=new StackPanel();
            completed=new Expander {Header=T("Выполненные","Completed"),Foreground=PluginTheme.Secondary,
                Content=done,IsExpanded=uiSettings.CompletedExpanded,Margin=new Thickness(0,16,0,0)};
            AutomationProperties.SetName(completed,T("Выполненные","Completed"));body.Children.Add(completed);
            skipped=new StackPanel();
            skippedSection=new Expander {Header=T("Пропущенные","Skipped"),Foreground=PluginTheme.Secondary,
                Content=skipped,IsExpanded=uiSettings.SkippedExpanded,Margin=new Thickness(0,16,0,0)};
            AutomationProperties.SetName(skippedSection,T("Пропущенные","Skipped"));body.Children.Add(skippedSection);
            saveUiTimer=new DispatcherTimer {Interval=TimeSpan.FromMilliseconds(400)};
            saveUiTimer.Tick+=delegate {saveUiTimer.Stop();SaveUiSettings();};
            window.Loaded+=delegate {uiReady=true;};
            window.SizeChanged+=delegate {ScheduleUiSave();};
            completed.Expanded+=delegate {ScheduleUiSave();};completed.Collapsed+=delegate {ScheduleUiSave();};
            skippedSection.Expanded+=delegate {ScheduleUiSave();};skippedSection.Collapsed+=delegate {ScheduleUiSave();};
            window.Closing+=delegate {if(saveUiTimer!=null)saveUiTimer.Stop();SaveUiSettings();};
            window.Closed+=delegate {uiReady=false;if(saveUiTimer!=null)saveUiTimer.Stop();saveUiTimer=null;showingHistory=false;historyLayout=null;historyStatus=null;statisticsBody=null;dayDetails=null;selectedDay=null;seriesSection=null;seriesBody=null;periodLabel=null;weekButton=null;monthButton=null;quarterButton=null;yearButton=null;previousPeriod=null;nextPeriod=null;refreshPeriod=null;window=null;active=null;done=null;skipped=null;skippedSection=null;status=null;heading=null;activeHeading=null;completed=null;create=null;taskActions.Clear();menuActions.Clear();renderedRevision=null;renderedDate=null;};
            window.ShowActivated=manual;
            Refresh();window.Show();
            if(manual)RecordManualOpening();
        }

        private static Button PeriodAction(string geometry,string name)
        {
            Button button=PluginTheme.NavigationButton("",false);
            button.Background=PluginTheme.Surface;button.BorderBrush=PluginTheme.BorderColor;
            button.Width=32;button.Height=30;button.ToolTip=name;
            var icon=new System.Windows.Shapes.Path {Data=Geometry.Parse(geometry),Width=16,Height=16,
                Stretch=Stretch.Uniform,StrokeThickness=1.6,StrokeStartLineCap=PenLineCap.Round,StrokeEndLineCap=PenLineCap.Round};
            icon.SetBinding(System.Windows.Shapes.Shape.StrokeProperty,new System.Windows.Data.Binding("Foreground"){Source=button});
            button.Content=icon;AutomationProperties.SetName(button,name);return button;
        }

        private static void BuildStatistics(StackPanel panel)
        {
            Grid modes=new Grid();
            weekButton=PluginTheme.NavigationButton(T("Неделя","Week"),false);
            monthButton=PluginTheme.NavigationButton(T("Месяц","Month"),false);
            quarterButton=PluginTheme.NavigationButton(T("3 месяца","3 months"),false);
            yearButton=PluginTheme.NavigationButton(T("Год","Year"),false);
            Button[] buttons={weekButton,monthButton,quarterButton,yearButton};
            for(int i=0;i<buttons.Length;i++){
                int mode=i;Button b=buttons[i];
                AutomationProperties.SetName(b,(string)b.Content);
                AutomationProperties.SetAutomationId(b,"period-"+i);
                modes.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(i==2?1.3:1,GridUnitType.Star)});
                b.Click+=delegate {if(!HistoryBusy){period.Select(mode,DateTime.Today);RequestStatistics();}};
                modes.Children.Add(b);Grid.SetColumn(b,i);
            }
            Grid modeHost=new Grid {Margin=new Thickness(0,0,0,10)};
            modeHost.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(1,GridUnitType.Star),MaxWidth=320});
            modeHost.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(1,GridUnitType.Star),MaxWidth=0});
            // Align to the left and shrink to the viewport, not the sum of fixed button widths.
            modeHost.ColumnDefinitions[1].Width=new GridLength(0);
            modeHost.Children.Add(new Border {Child=modes,Background=PluginTheme.Surface,BorderBrush=PluginTheme.BorderColor,
                BorderThickness=new Thickness(1),CornerRadius=new CornerRadius(8),Padding=new Thickness(2)});
            panel.Children.Add(modeHost);
            Grid navigation=new Grid {Margin=new Thickness(0,0,0,10),MaxWidth=420,HorizontalAlignment=HorizontalAlignment.Left};
            previousPeriod=PeriodAction("M10,3 L5,8 L10,13",T("Предыдущий период","Previous period"));
            nextPeriod=PeriodAction("M6,3 L11,8 L6,13",T("Следующий период","Next period"));
            refreshPeriod=PeriodAction("M13,6 A5,5 0 0 0 4,4 L2,6 M2,2 L2,6 L6,6 M3,10 A5,5 0 0 0 12,12 L14,10 M10,10 L14,10 L14,14",T("Обновить статистику","Refresh statistics"));
            periodLabel=Label("",13);periodLabel.VerticalAlignment=VerticalAlignment.Center;periodLabel.TextAlignment=TextAlignment.Center;
            periodLabel.Margin=new Thickness(6,0,6,0);
            AutomationProperties.SetAutomationId(periodLabel,"period-range");
            AutomationProperties.SetAutomationId(refreshPeriod,"period-refresh");
            foreach(double width in new[]{32.0,0.0,32.0,13.0,32.0})
                navigation.ColumnDefinitions.Add(new ColumnDefinition {Width=width==0?new GridLength(1,GridUnitType.Star):new GridLength(width)});
            Border separator=new Border {Width=1,Height=20,Background=PluginTheme.BorderColor,HorizontalAlignment=HorizontalAlignment.Center,VerticalAlignment=VerticalAlignment.Center};
            UIElement[] controls={previousPeriod,periodLabel,nextPeriod,separator,refreshPeriod};
            for(int i=0;i<controls.Length;i++){navigation.Children.Add(controls[i]);Grid.SetColumn(controls[i],i);}
            previousPeriod.Click+=delegate {if(!HistoryBusy){period.Move(-1,DateTime.Today);RequestStatistics();}};
            nextPeriod.Click+=delegate {if(!HistoryBusy){period.Move(1,DateTime.Today);RequestStatistics();}};
            refreshPeriod.Click+=delegate {RequestStatistics();};
            panel.Children.Add(navigation);
            historyStatus=Label("",13,true);historyStatus.Margin=new Thickness(0,0,0,10);panel.Children.Add(historyStatus);
            statisticsBody=new StackPanel();panel.Children.Add(statisticsBody);
            dayDetails=new StackPanel {Visibility=Visibility.Collapsed,Margin=new Thickness(0,14,0,0)};
            panel.Children.Add(dayDetails);
            seriesBody=new StackPanel();
            seriesSection=new Expander {Header=T("Регулярные дела","Recurring tasks"),Foreground=PluginTheme.Secondary,
                Content=seriesBody,IsExpanded=false,IsEnabled=false,Margin=new Thickness(0,16,0,0)};
            AutomationProperties.SetName(seriesSection,T("Регулярные дела","Recurring tasks"));
            seriesSection.Expanded+=delegate {if(!restoringSeries){uiSettings.SeriesExpanded=true;ScheduleUiSave();OpenSeries();}};
            seriesSection.Collapsed+=delegate {if(!restoringSeries){uiSettings.SeriesExpanded=false;ScheduleUiSave();}};
            panel.Children.Add(seriesSection);
        }

        private static void RequestStatistics()
        {
            if(!HistoryBusy){
                selectedDay=null;detailOffset=0;
                seriesOffset=0;seriesStale=false;resolvingSeries=null;
                seriesNames.Clear();attemptedSeriesNames.Clear();
                if(seriesSection!=null){
                    restoringSeries=true;
                    try{seriesSection.IsExpanded=false;seriesSection.IsEnabled=false;seriesBody.Children.Clear();}
                    finally{restoringSeries=false;}
                }
                if(dayDetails!=null){dayDetails.Children.Clear();dayDetails.Visibility=Visibility.Collapsed;}
                history.Begin(period.From,period.Until);
                ScheduleUiSave();
            }
            RenderHistoryStatus();
        }

        private static Border StatCard(string caption,string value,Brush color)
        {
            StackPanel box=new StackPanel();
            box.Children.Add(Label(caption,12,true));
            TextBlock figure=Label(value,22);figure.Foreground=color;figure.FontWeight=FontWeights.SemiBold;
            box.Children.Add(figure);
            return new Border {Background=PluginTheme.Surface,BorderBrush=PluginTheme.BorderColor,BorderThickness=new Thickness(1),
                CornerRadius=new CornerRadius(8),Padding=new Thickness(12),Margin=new Thickness(0,0,6,6),Child=box};
        }

        private static Grid CompletionBar(long done,long skipped,double height)
        {
            Grid bar=new Grid{Height=height,Background=PluginTheme.SurfaceRaised,ClipToBounds=true};
            if(done+skipped==0)return bar;
            bar.ColumnDefinitions.Add(new ColumnDefinition {Width=new GridLength((double)done,GridUnitType.Star)});
            bar.ColumnDefinitions.Add(new ColumnDefinition {Width=new GridLength((double)skipped,GridUnitType.Star)});
            Border good=new Border {Background=PluginTheme.Green};Border missed=new Border {Background=PluginTheme.Amber};
            bar.Children.Add(good);Grid.SetColumn(missed,1);bar.Children.Add(missed);return bar;
        }

        private static void UpdatePeriodControls()
        {
            if(window==null||periodLabel==null)return;
            bool ready=!HistoryBusy;
            CultureInfo culture=CultureInfo.GetCultureInfo(ru?"ru-RU":"en-US");
            periodLabel.Text=period.Label(culture);
            Button[] modes={weekButton,monthButton,quarterButton,yearButton};
            for(int i=0;i<modes.Length;i++){
                modes[i].IsEnabled=ready;
                PluginTheme.SelectNavigation(modes[i],period.Mode==i,false,ru);
            }
            previousPeriod.IsEnabled=ready&&period.CanMovePrevious;
            refreshPeriod.IsEnabled=ready;
            nextPeriod.IsEnabled=ready&&period.CanMoveNext(DateTime.Today);
            if(seriesSection!=null)seriesSection.IsEnabled=history.Result!=null&&
                (seriesSection.IsExpanded||ready);
        }

        private static void RenderHistoryStatus()
        {
            if(window==null||!showingHistory||historyStatus==null)return;
            UpdatePeriodControls();
            bool ready=history.Pending==null;
            CultureInfo culture=CultureInfo.GetCultureInfo(ru?"ru-RU":"en-US");
            statisticsBody.Children.Clear();
            if(!ready){historyStatus.Text=T("Загрузка статистики…","Loading statistics…");return;}
            PluginHistoryResult result=history.Result;
            if(result==null){historyStatus.Text=history.Status=="stale"?T("История изменилась. Обновите статистику.","History changed. Refresh statistics."):
                T("История недоступна. Обновите статистику.","History unavailable. Refresh statistics.");return;}
            SeriesStatistics.RememberNames(seriesNames,result);
            historyStatus.Text=T("Выполнено: ","Completed: ")+result.Completed+T("; Пропущено: ","; Skipped: ")+result.Skipped;
            double? percentage=HistoryState.Percentage(result.Completed,result.Skipped);
            var cards=new System.Windows.Controls.Primitives.UniformGrid {Columns=2};
            cards.Children.Add(StatCard(T("Всего учтено","Total recorded"),(result.Completed+result.Skipped).ToString("N0",culture),PluginTheme.Foreground));
            cards.Children.Add(StatCard(T("Выполнение","Completion"),percentage.HasValue?percentage.Value.ToString("0.#",culture)+"%":"—",PluginTheme.Accent));
            cards.Children.Add(StatCard(T("Выполнено","Completed"),result.Completed.ToString("N0",culture),PluginTheme.Green));
            cards.Children.Add(StatCard(T("Пропущено","Skipped"),result.Skipped.ToString("N0",culture),PluginTheme.Amber));
            statisticsBody.Children.Add(cards);
            Grid bar=CompletionBar(result.Completed,result.Skipped,10);bar.Margin=new Thickness(0,4,6,10);statisticsBody.Children.Add(bar);
            bool incomplete=false;
            for(DateTime day=period.From;day<period.Until&&day<=DateTime.Today;day=day.AddDays(1))
                if(!HistoryState.Covered(result,day)){incomplete=true;break;}
            if(incomplete){
                TextBlock warning=Label(T("Учёт неполный: показаны только известные завершённые дела. Сегодняшний день ещё не закрыт.",
                    "Coverage is incomplete: known closed tasks only. Today is not yet closed."),12,true);
                warning.TextWrapping=TextWrapping.Wrap;warning.Margin=new Thickness(0,0,0,12);statisticsBody.Children.Add(warning);
            }
            if(period.Mode==3){RenderActivityCalendar(result,culture);RestoreSeries();return;}
            TextBlock heading=Label(T("По дням","By day"),16);heading.FontWeight=FontWeights.SemiBold;statisticsBody.Children.Add(heading);
            statisticsBody.Children.Add(Label(T("Зелёный — выполнено · янтарный — пропущено · серый — неполный учёт",
                "Green — completed · amber — skipped · grey — incomplete coverage"),11,true));
            var days=new Dictionary<string,PluginHistoryCount>(StringComparer.Ordinal);
            long max=1;
            foreach(var item in result.Days){days.Add(item.Key,item);max=Math.Max(max,item.Completed+item.Skipped);}
            StackPanel columns=new StackPanel{Orientation=Orientation.Horizontal,Margin=new Thickness(0,8,0,6)};
            for(DateTime day=period.From;day<period.Until;day=day.AddDays(1)){
                PluginHistoryCount count;days.TryGetValue(day.ToString("yyyy-MM-dd",CultureInfo.InvariantCulture),out count);
                long done=count==null?0:count.Completed,skipped=count==null?0:count.Skipped;
                bool future=day>DateTime.Today,covered=HistoryState.Covered(result,day);
                string note=future?T("Будущий день","Future day"):covered?(done+skipped==0?T("Нет дел","No tasks"):""):T("Неполный учёт","Incomplete coverage");
                string tip=day.ToString("dd MMM yyyy",culture)+"\n"+T("Выполнено: ","Completed: ")+done+
                    T("; Пропущено: ","; Skipped: ")+skipped+(note.Length==0?"":"\n"+note);
                StackPanel column=new StackPanel {Width=32,Margin=new Thickness(0,0,4,0),ToolTip=tip};
                AutomationProperties.SetName(column,tip);
                Grid plot=new Grid {Height=94,Background=future?Brushes.Transparent:PluginTheme.Surface};
                if(done+skipped>0){
                    Grid stacked=new Grid {Height=Math.Max(3,88.0*(done+skipped)/max),VerticalAlignment=VerticalAlignment.Bottom};
                    stacked.RowDefinitions.Add(new RowDefinition {Height=new GridLength((double)done,GridUnitType.Star)});
                    stacked.RowDefinitions.Add(new RowDefinition {Height=new GridLength((double)skipped,GridUnitType.Star)});
                    Border completedBar=new Border {Background=PluginTheme.Green};
                    Border skippedBar=new Border {Background=PluginTheme.Amber};
                    stacked.Children.Add(completedBar);Grid.SetRow(skippedBar,1);stacked.Children.Add(skippedBar);plot.Children.Add(stacked);
                }
                if(!covered&&!future)plot.Children.Add(new Border {Height=3,Background=PluginTheme.Secondary,VerticalAlignment=VerticalAlignment.Top});
                column.Children.Add(plot);TextBlock label=Label(day.Day.ToString(culture),11,true);label.HorizontalAlignment=HorizontalAlignment.Center;column.Children.Add(label);
                columns.Children.Add(column);
            }
            statisticsBody.Children.Add(new ScrollViewer {Content=columns,HorizontalScrollBarVisibility=ScrollBarVisibility.Auto,
                VerticalScrollBarVisibility=ScrollBarVisibility.Disabled});
            RestoreSeries();
        }

        private static Brush ActivityColor(int band)
        {
            switch(band){
                case -3:return Brushes.Transparent;
                case -2:return PluginTheme.Background;
                case -1:return PluginTheme.SurfaceRaised;
                case 0:return PluginTheme.Amber;
                case 1:return new SolidColorBrush(Color.FromRgb(158,137,83));
                case 2:return new SolidColorBrush(Color.FromRgb(51,130,111));
                default:return PluginTheme.Green;
            }
        }

        private static void RenderActivityCalendar(PluginHistoryResult result,CultureInfo culture)
        {
            TextBlock title=Label(T("Календарь активности","Activity calendar"),16);
            title.FontWeight=FontWeights.SemiBold;statisticsBody.Children.Add(title);
            var days=new Dictionary<string,PluginHistoryCount>(StringComparer.Ordinal);
            foreach(var item in result.Days)days.Add(item.Key,item);
            DateTime first=period.From,today=DateTime.Today;
            Grid calendar=new Grid {Margin=new Thickness(0,10,6,6)};
            calendar.ColumnDefinitions.Add(new ColumnDefinition {Width=new GridLength(35)});
            int weeks=ActivityCalendar.Columns(first.Year);
            for(int i=0;i<weeks;i++)calendar.ColumnDefinitions.Add(new ColumnDefinition {Width=new GridLength(15)});
            calendar.RowDefinitions.Add(new RowDefinition {Height=new GridLength(24)});
            for(int i=0;i<7;i++){
                calendar.RowDefinitions.Add(new RowDefinition {Height=new GridLength(15)});
                TextBlock label=Label(culture.DateTimeFormat.AbbreviatedDayNames[(i+1)%7],10,true);
                label.VerticalAlignment=VerticalAlignment.Center;Grid.SetRow(label,i+1);calendar.Children.Add(label);
            }
            for(int month=1;month<=12;month++){
                DateTime start=new DateTime(first.Year,month,1);
                int col=ActivityCalendar.Column(first,start);
                TextBlock label=Label(start.ToString("MMM",culture),10,true);
                Grid.SetColumn(label,col+1);Grid.SetColumnSpan(label,Math.Min(4,weeks-col));
                calendar.Children.Add(label);
            }
            for(DateTime day=first;day<period.Until;day=day.AddDays(1)){
                string key=day.ToString("yyyy-MM-dd",CultureInfo.InvariantCulture);
                PluginHistoryCount count;days.TryGetValue(key,out count);
                long done=count==null?0:count.Completed,skipped=count==null?0:count.Skipped;
                int band=ActivityCalendar.Band(result,day,today,done,skipped);
                bool covered=HistoryState.Covered(result,day);
                string note=band==-3?T("Будущий день","Future day"):!covered?T("Неполный учёт","Incomplete coverage"):
                    band==-1?T("Нет дел","No tasks"):"";
                double? pct=HistoryState.Percentage(done,skipped);
                string tip=day.ToString("dd MMM yyyy",culture)+"\n"+T("Выполнено: ","Completed: ")+done+
                    T("; Пропущено: ","; Skipped: ")+skipped+
                    (pct.HasValue?" · "+pct.Value.ToString("0.#",culture)+"%":"")+(note.Length==0?"":"\n"+note);
                DateTime chosen=day;
                Button cell=new Button {Width=12,Height=12,MinWidth=0,MinHeight=0,Padding=new Thickness(0),Margin=new Thickness(0),
                    Background=ActivityColor(band),BorderThickness=new Thickness(1),
                    BorderBrush=band==-3?PluginTheme.SurfaceRaised:!covered?PluginTheme.Secondary:Brushes.Transparent,
                    ToolTip=tip,IsEnabled=band!=-3,Cursor=Cursors.Hand};
                cell.Template=CalendarCellTemplate();
                ToolTipService.SetShowOnDisabled(cell,true);
                cell.Click+=delegate {OpenDay(chosen);};
                AutomationProperties.SetName(cell,tip);
                AutomationProperties.SetAutomationId(cell,"activity-"+key);
                Grid.SetColumn(cell,ActivityCalendar.Column(first,day)+1);Grid.SetRow(cell,ActivityCalendar.Weekday(day)+1);
                calendar.Children.Add(cell);
            }
            var scroll=new ScrollViewer {Content=calendar,HorizontalScrollBarVisibility=ScrollBarVisibility.Auto,
                VerticalScrollBarVisibility=ScrollBarVisibility.Disabled};
            statisticsBody.Children.Add(scroll);
            WrapPanel legend=new WrapPanel {Margin=new Thickness(0,6,0,0)};
            string[] labels={T("Будущее","Future"),T("Нет данных","No data"),T("Нет дел","No tasks"),
                "0%",T("1–49%","1–49%"),T("50–99%","50–99%"),"100%"};
            for(int i=0;i<labels.Length;i++){
                StackPanel entry=new StackPanel {Orientation=Orientation.Horizontal,Margin=new Thickness(0,0,10,5)};
                entry.Children.Add(new Border {Width=12,Height=12,CornerRadius=new CornerRadius(2),
                    Background=ActivityColor(i-3),BorderThickness=new Thickness(1),BorderBrush=PluginTheme.BorderColor,
                    Margin=new Thickness(0,0,5,0),VerticalAlignment=VerticalAlignment.Center});
                entry.Children.Add(Label(labels[i],11,true));legend.Children.Add(entry);
            }
            statisticsBody.Children.Add(legend);
            statisticsBody.Children.Add(Label(T("Светлая рамка — неполный учёт. Нажмите на день, чтобы открыть список дел.",
                "Light outline — incomplete coverage. Select a day to see its tasks."),11,true));
        }

        private static ControlTemplate CalendarCellTemplate()
        {
            ControlTemplate template=new ControlTemplate(typeof(Button));
            FrameworkElementFactory border=new FrameworkElementFactory(typeof(Border));
            border.Name="DayCell";
            border.SetValue(Border.CornerRadiusProperty,new CornerRadius(2));
            foreach(var property in new[]{Border.BackgroundProperty,Border.BorderBrushProperty,Border.BorderThicknessProperty})
                border.SetBinding(property,new System.Windows.Data.Binding(property.Name){RelativeSource=System.Windows.Data.RelativeSource.TemplatedParent});
            template.VisualTree=border;
            foreach(var property in new[]{UIElement.IsMouseOverProperty,UIElement.IsKeyboardFocusedProperty}){
                Trigger trigger=new Trigger {Property=property,Value=true};
                trigger.Setters.Add(new Setter(Border.BorderBrushProperty,PluginTheme.Accent,"DayCell"));
                template.Triggers.Add(trigger);
            }
            return template;
        }

        private static void OpenDay(DateTime day)
        {
            if(!showingHistory||HistoryBusy||history.Result==null||day.Date>DateTime.Today)return;
            if(!dayHistory.Begin(day.Date,day.Date.AddDays(1),null,history.Result.Revision))return;
            selectedDay=day.Date;detailOffset=0;
            UpdatePeriodControls();RenderDayDetails();
        }

        private static void RenderDayDetails()
        {
            if(window==null||!showingHistory||dayDetails==null||!selectedDay.HasValue)return;
            DateTime day=selectedDay.Value;
            CultureInfo culture=CultureInfo.GetCultureInfo(ru?"ru-RU":"en-US");
            dayDetails.Children.Clear();dayDetails.Visibility=Visibility.Visible;
            TextBlock heading=Label(day.ToString("dd MMMM yyyy",culture),18);
            heading.FontWeight=FontWeights.SemiBold;dayDetails.Children.Add(heading);
            AutomationProperties.SetAutomationId(heading,"day-details-heading");
            if(dayHistory.Pending!=null){dayDetails.Children.Add(Label(T("Загрузка дел…","Loading tasks…"),13,true));dayDetails.BringIntoView();return;}
            PluginHistoryResult page=dayHistory.Result;
            if(page==null){
                dayDetails.Children.Add(Label(dayHistory.Status=="stale"?
                    T("История изменилась. Обновите статистику и выберите день снова.","History changed. Refresh statistics and select the day again."):
                    T("Данные дня недоступны.","Day data unavailable."),13,true));
                return;
            }
            TextBlock summary=Label(T("Выполнено: ","Completed: ")+page.Completed+T("; Пропущено: ","; Skipped: ")+page.Skipped,13,true);
            dayDetails.Children.Add(summary);
            if(!HistoryState.Covered(page,day))dayDetails.Children.Add(Label(
                T("Учёт неполный. Показаны только известные выполненные и пропущенные дела.",
                "Incomplete coverage. Only known completed and skipped tasks are shown."),12,true));
            if(page.Rows.Length==0)dayDetails.Children.Add(Label(HistoryState.Covered(page,day)?
                T("Нет учтённых дел.","No recorded tasks."):T("Нет известных записей.","No known records."),13,true));
            foreach(var item in page.Rows){
                StackPanel row=new StackPanel();
                TextBlock title=Label(item.Title,14);title.TextWrapping=TextWrapping.Wrap;title.FontWeight=FontWeights.SemiBold;row.Children.Add(title);
                TextBlock state=Label(item.Skipped?T("Пропущено","Skipped"):T("Выполнено","Completed"),12);
                state.Foreground=item.Skipped?PluginTheme.Amber:PluginTheme.Green;row.Children.Add(state);
                DateTime due=DateTime.ParseExact(item.DueLocal,"yyyy-MM-dd'T'HH:mm:ss",CultureInfo.InvariantCulture);
                string meta=T("Срок: ","Due: ")+due.ToString("HH:mm",culture);
                if(item.CompletedLocal!=null)meta+=" · "+T("Выполнено: ","Completed: ")+
                    DateTime.ParseExact(item.CompletedLocal,"yyyy-MM-dd'T'HH:mm:ss",CultureInfo.InvariantCulture).ToString("dd.MM HH:mm",culture);
                if(item.SkipReason!=null)meta+=" · "+(item.SkipReason=="manual"?T("Вручную","Manually"):T("День завершён","Day ended"));
                if(item.OriginalDueLocal!=null&&item.OriginalDueLocal!=item.DueLocal)meta+=" · "+
                    T("Первоначальный срок: ","Original due: ")+DateTime.ParseExact(item.OriginalDueLocal,"yyyy-MM-dd'T'HH:mm:ss",CultureInfo.InvariantCulture).ToString("dd.MM HH:mm",culture);
                row.Children.Add(Label(meta,12,true));
                dayDetails.Children.Add(new Border {Child=row,Background=PluginTheme.Surface,CornerRadius=new CornerRadius(8),
                    Padding=new Thickness(10),Margin=new Thickness(0,6,6,0)});
            }
            if(page.Rows.Length>0){
                WrapPanel paging=new WrapPanel {Margin=new Thickness(0,8,0,0)};
                paging.Children.Add(Label((detailOffset+1)+"–"+(detailOffset+page.Rows.Length)+" / "+(page.Completed+page.Skipped),12,true));
                if(detailOffset>0){
                    Button first=ActionButton(T("Сначала","First page"),T("Первая страница дел","First task page"));
                    first.Margin=new Thickness(8,0,0,0);
                    first.Click+=delegate {OpenDay(day);};paging.Children.Add(first);
                }
                if(page.MoreRows){
                    Button next=ActionButton(T("Далее","Next"),T("Следующая страница дел","Next task page"));
                    next.Margin=new Thickness(8,0,0,0);
                    next.Click+=delegate {
                        if(!HistoryBusy&&dayHistory.Next(true,false)){
                            detailOffset+=page.Rows.Length;UpdatePeriodControls();RenderDayDetails();
                        }
                    };paging.Children.Add(next);
                }
                dayDetails.Children.Add(paging);
            }
            dayDetails.BringIntoView();
        }

        private static void RestoreSeries()
        {
            if(!uiSettings.SeriesExpanded||HistoryBusy||seriesSection==null||seriesSection.IsExpanded)return;
            restoringSeries=true;
            try{seriesSection.IsExpanded=true;}
            finally{restoringSeries=false;}
            OpenSeries();
        }

        private static void OpenSeries()
        {
            if(!showingHistory||HistoryBusy||history.Result==null||seriesSection==null)return;
            seriesOffset=0;seriesStale=false;attemptedSeriesNames.Clear();
            if(seriesHistory.Begin(period.From,period.Until,null,history.Result.Revision)){
                RenderSeries();UpdatePeriodControls();
            }
        }

        private static void TryResolveSeriesNames()
        {
            if(!showingHistory||HistoryBusy||seriesStale||seriesSection==null||!seriesSection.IsExpanded||
                seriesHistory.Result==null||history.Result==null||
                seriesHistory.Result.Revision!=history.Result.Revision)return;
            foreach(var item in seriesHistory.Result.Series){
                if(seriesNames.ContainsKey(item.Key)||!attemptedSeriesNames.Add(item.Key))continue;
                if(seriesNameHistory.Begin(period.From,period.Until,item.Key,history.Result.Revision)){
                    resolvingSeries=item.Key;RenderSeries();return;
                }
            }
        }

        private static void RenderSeries()
        {
            if(window==null||!showingHistory||seriesBody==null||seriesSection==null||!seriesSection.IsExpanded)return;
            seriesBody.Children.Clear();
            if(seriesHistory.Pending!=null){seriesBody.Children.Add(Label(T("Загрузка серий…","Loading series…"),13,true));return;}
            var page=seriesHistory.Result;
            if(seriesStale||page==null||history.Result==null||page.Revision!=history.Result.Revision){
                TextBlock message=Label(seriesStale?T("История изменилась. Обновите статистику.","History changed. Refresh statistics."):
                    T("Статистика серий недоступна.","Series statistics unavailable."),13,true);
                message.TextWrapping=TextWrapping.Wrap;seriesBody.Children.Add(message);return;
            }
            if(page.Series.Length==0){seriesBody.Children.Add(Label(T("Нет учтённых регулярных дел.","No recorded recurring tasks."),13,true));return;}
            CultureInfo culture=CultureInfo.GetCultureInfo(ru?"ru-RU":"en-US");
            foreach(var item in page.Series){
                string name;
                if(!seriesNames.TryGetValue(item.Key,out name))name=(item.Key==resolvingSeries?
                    T("Загрузка названия…","Loading name…"):T("Серия","Series"))+" · "+item.Key.Substring(0,Math.Min(8,item.Key.Length));
                StackPanel row=new StackPanel();
                TextBlock title=Label(name,14);title.FontWeight=FontWeights.SemiBold;title.TextWrapping=TextWrapping.Wrap;
                title.ToolTip=T("Название из истории; ID серии: ","Name from history; series ID: ")+item.Key;
                AutomationProperties.SetAutomationId(title,"series-"+item.Key);
                row.Children.Add(title);
                double? pct=HistoryState.Percentage(item.Completed,item.Skipped);
                TextBlock counts=Label(T("Выполнено: ","Completed: ")+item.Completed.ToString("N0",culture)+" / "+
                    (item.Completed+item.Skipped).ToString("N0",culture)+" · "+(pct.HasValue?pct.Value.ToString("0.#",culture)+"%":"—"),13,true);
                counts.TextWrapping=TextWrapping.Wrap;row.Children.Add(counts);
                Grid bar=CompletionBar(item.Completed,item.Skipped,8);bar.Margin=new Thickness(0,6,0,0);row.Children.Add(bar);
                seriesBody.Children.Add(new Border {Child=row,Background=PluginTheme.Surface,CornerRadius=new CornerRadius(8),
                    Padding=new Thickness(10),Margin=new Thickness(0,6,6,0)});
            }
            WrapPanel paging=new WrapPanel {Margin=new Thickness(0,8,0,0)};
            paging.Children.Add(Label((seriesOffset+1)+"–"+(seriesOffset+page.Series.Length),12,true));
            if(seriesOffset>0){
                Button first=ActionButton(T("Сначала","First page"),T("Первая страница серий","First series page"));
                first.Margin=new Thickness(8,0,0,0);first.IsEnabled=!HistoryBusy;
                first.Click+=delegate {OpenSeries();};paging.Children.Add(first);
            }
            if(page.MoreSeries){
                Button next=ActionButton(T("Далее","Next"),T("Следующая страница серий","Next series page"));
                next.Margin=new Thickness(8,0,0,0);next.IsEnabled=!HistoryBusy;
                next.Click+=delegate {
                    if(!HistoryBusy&&seriesHistory.Next(false,true)){
                        seriesOffset+=page.Series.Length;RenderSeries();UpdatePeriodControls();
                    }
                };paging.Children.Add(next);
            }
            seriesBody.Children.Add(paging);
        }

        private static bool CanEdit(PluginReminderRow row)
        {
            return row.Schedule!=null || (!row.Projected && row.Repeat=="once");
        }
        private static string RepeatLabel(PluginReminderRow row)
        {
            switch(row.Repeat)
            {
                case "hourly": return T("Каждые N часов","Every N hours");
                case "daily": return T("Ежедневно","Daily");
                case "weekly": return T("Еженедельно","Weekly");
                case "monthly": return T("Ежемесячно","Monthly");
                case "yearly": return T("Ежегодно","Yearly");
                case "weekdays": return T("Будни","Weekdays");
                case "weekends": return T("Выходные","Weekends");
                case "custom_weekdays": return T("Выбранные дни","Selected weekdays");
                default: return row.SeriesId!=null?T("Срабатывание серии","Series occurrence"):"";
            }
        }

        private static void Queue(PluginReminderRow row,string action)
        {
            state.Queue(new PluginReminderAction {Action=action,Ids=new[]{row.Id}});UpdateControls();
        }

        private static Button RowAction(string glyph,string label,PluginReminderRow row,Action click)
        {
            Button button=ActionButton(glyph,label+": "+row.Title);
            button.Width=36;button.Height=36;button.Padding=new Thickness(0);button.FontSize=17;
            button.Margin=new Thickness(4,0,0,0);button.Click+=delegate {click();};
            taskActions.Add(button);return button;
        }

        private static Border TaskCard(PluginReminderRow row)
        {
            Border card=new Border {Background=PluginTheme.Surface,BorderBrush=PluginTheme.BorderColor,BorderThickness=new Thickness(1),
                CornerRadius=new CornerRadius(10),Padding=new Thickness(11,9,11,9),Margin=new Thickness(0,0,0,7)};
            AutomationProperties.SetName(card,row.Title);
            DockPanel line=new DockPanel {LastChildFill=true};card.Child=line;
            bool closed=row.Completed || row.Skipped;
            Button toggle=RowAction(row.Skipped?"↶":row.Completed?"✓":"○",closed?T("Восстановить","Restore"):T("Готово","Complete"),row,
                delegate {Queue(row,closed?"restore":"complete");});
            toggle.FontSize=23;toggle.Margin=new Thickness(0,0,10,0);toggle.Foreground=row.Skipped?PluginTheme.Amber:row.Completed?PluginTheme.Green:PluginTheme.Secondary;
            DockPanel.SetDock(toggle,Dock.Left);line.Children.Add(toggle);
            StackPanel actions=new StackPanel {Orientation=Orientation.Horizontal,VerticalAlignment=VerticalAlignment.Center};
            if(!closed)actions.Children.Add(RowAction("◷",T("Перенести","Move"),row,delegate {OpenEditor(row,true);}));
            if(!closed && state.SupportsSkip)
                actions.Children.Add(RowAction("⏭",T("Пропустить","Skip"),row,delegate {Queue(row,"skip");}));
            if(CanEdit(row))actions.Children.Add(RowAction("✎",T("Изменить","Edit"),row,delegate {OpenEditor(row,false);}));
            DockPanel.SetDock(actions,Dock.Right);line.Children.Add(actions);
            StackPanel details=new StackPanel {VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(0,0,6,0)};
            TextBlock title=Label(row.Title,14,closed);title.FontWeight=FontWeights.SemiBold;
            if(row.Completed)title.TextDecorations=TextDecorations.Strikethrough;
            details.Children.Add(title);
            DateTime due;string clock=DateTime.TryParse(row.DueLocal,CultureInfo.InvariantCulture,DateTimeStyles.None,out due)?due.ToString("HH:mm"):row.DueLocal;
            string repeat=RepeatLabel(row);
            TextBlock meta=Label(clock+(repeat.Length==0?"":"   ·   "+repeat),12,true);meta.Margin=new Thickness(0,4,0,0);details.Children.Add(meta);
            if(row.Skipped){meta.Text+=" · "+T("Пропущено","Skipped");meta.Foreground=PluginTheme.Amber;}
            else if(!closed && due!=DateTime.MinValue && due<DateTime.Now)meta.Foreground=PluginTheme.Amber;
            ContextMenu menu=new ContextMenu();
            if(CanEdit(row))
            {
                details.MouseLeftButtonDown+=delegate(object sender,MouseButtonEventArgs e){if(e.ClickCount==2)OpenEditor(row,false);};
                MenuItem item=new MenuItem {Header=T("Изменить","Edit")};
                item.Click+=delegate {OpenEditor(row,false);};menu.Items.Add(item);menuActions.Add(item);
            }
            if(!closed && state.SupportsSkip)
            {
                bool other=state.HasOtherSeriesTasksToday(row);
                MenuItem item=new MenuItem {Header=other?T("Пропустить срабатывание","Skip occurrence"):T("Пропустить","Skip")};
                item.Click+=delegate {Queue(row,"skip");};menu.Items.Add(item);menuActions.Add(item);
                if(other)
                {
                    MenuItem day=new MenuItem {Header=T("Пропустить до конца дня","Skip for rest of today")};
                    day.Click+=delegate {Queue(row,"skipDay");};menu.Items.Add(day);menuActions.Add(day);
                }
            }
            if(menu.Items.Count>0)card.ContextMenu=menu;
            line.Children.Add(details);return card;
        }

        private static void Refresh()
        {
            if(window==null)return;
            if(renderedRevision==state.Revision && renderedDate==state.Date && renderedAvailable==state.Available && active.Children.Count>0)
            {UpdateControls();return;}
            renderedRevision=state.Revision;renderedDate=state.Date;renderedAvailable=state.Available;
            active.Children.Clear();done.Children.Clear();skipped.Children.Clear();taskActions.Clear();menuActions.Clear();
            int remaining=0,finished=0,omitted=0;
            foreach(PluginReminderRow row in state.Rows)
            {
                (row.Skipped?skipped:row.Completed?done:active).Children.Add(TaskCard(row));
                if(row.Skipped)omitted++;else if(row.Completed)finished++;else remaining++;
            }
            if(remaining==0)active.Children.Add(Label(state.Available?T("На сегодня больше нет дел.","No remaining tasks today."):T("Данные пока недоступны.","Data is not available yet."),14,true));
            if(finished==0)done.Children.Add(Label(T("Пока нет выполненных дел.","No completed tasks yet."),13,true));
            completed.Header=T("Выполненные","Completed")+" ("+finished+")";
            skippedSection.Header=T("Пропущенные","Skipped")+" ("+omitted+")";
            skippedSection.Visibility=state.SupportsSkip || omitted>0?Visibility.Visible:Visibility.Collapsed;
            if(omitted==0)skipped.Children.Add(Label(T("Нет пропущенных дел.","No skipped tasks."),13,true));
            UpdateControls();
        }

        private static void OpenEditor(PluginReminderRow row,bool moving)
        {
            if(!state.Ready || (moving && row==null) || (row!=null && !moving && !CanEdit(row)))return;
            if(editor!=null){editor.Activate();return;}
            editorRevision=state.Revision;
            DateTime initial=DateTime.Now.AddHours(1);
            DateTime parsed;
            if(row!=null && DateTime.TryParse(row.DueLocal,CultureInfo.InvariantCulture,DateTimeStyles.None,out parsed))initial=parsed;
            if(moving)initial=DateTime.Now.AddHours(1);
            bool rename=row!=null && row.Schedule==null && !moving;
            Window form=new Window {Title=moving?T("Перенос дела","Move task"):row==null?T("Новое дело","New task"):T("Редактирование","Edit task"),
                Width=440,MinWidth=360,SizeToContent=SizeToContent.Height,MaxHeight=Math.Min(780,SystemParameters.WorkArea.Height-48),Owner=window,WindowStartupLocation=WindowStartupLocation.CenterOwner};
            PluginTheme.Prepare(form);editor=form;
            StackPanel panel=new StackPanel {Margin=new Thickness(22)};
            form.Content=new ScrollViewer {Content=panel,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled};
            TextBlock caption=Label(form.Title,22);caption.FontWeight=FontWeights.SemiBold;caption.Margin=new Thickness(0,0,0,16);panel.Children.Add(caption);
            if(moving){TextBlock subject=Label(row.Title,15);subject.Margin=new Thickness(0,0,0,14);panel.Children.Add(subject);}
            TextBox title=new TextBox {Text=row==null?"":row.Title,MaxLength=200,Margin=new Thickness(0,4,0,10)};
            AutomationProperties.SetAutomationId(title,"TaskTitle");
            if(!moving){panel.Children.Add(new TextBlock {Text=T("Название","Title")});panel.Children.Add(title);}
            DatePicker date=new DatePicker {SelectedDate=initial.Date,Margin=new Thickness(0,4,0,8),MinHeight=32};
            AutomationProperties.SetAutomationId(date,"TaskDate");
            MyDayTimePicker time=new MyDayTimePicker(initial,ru) {Margin=new Thickness(0,4,0,8)};
            AutomationProperties.SetAutomationId(time,"TaskTime");
            if(!rename)
            {
                panel.Children.Add(new TextBlock {Text=T("Дата","Date")});panel.Children.Add(date);
                panel.Children.Add(new TextBlock {Text=T("Время (ЧЧ:ММ)","Time (HH:mm)")});panel.Children.Add(time);
                panel.Children.Add(time.QuickChoices(date,delegate {return DateTime.Now;},null));
            }
            if(moving)
            {
                ComboBox quick=new ComboBox {Margin=new Thickness(0,4,0,8),MinHeight=36};
            AutomationProperties.SetAutomationId(quick,"MovePreset");
                foreach(string label in new[]{T("Через час","In one hour"),T("Позже сегодня","Later today"),T("Завтра","Tomorrow"),T("Следующий понедельник","Next Monday"),T("Выбрать дату и время","Custom date and time")})quick.Items.Add(label);
                quick.SelectionChanged+=delegate {
                    DateTime now=DateTime.Now, target=now.AddHours(1);
                    if(quick.SelectedIndex==1)target=now.Date.AddHours(20)>now?now.Date.AddHours(20):now.Date.AddHours(23).AddMinutes(59);
                    if(quick.SelectedIndex==2)target=now.AddDays(1);
                    if(quick.SelectedIndex==3)target=now.Date.AddDays(7-((int)now.DayOfWeek+6)%7).Add(now.TimeOfDay);
                    if(quick.SelectedIndex>=0 && quick.SelectedIndex<4){date.SelectedDate=target.Date;date.Text=target.ToString("d",CultureInfo.CurrentCulture);time.SetTime(target.TimeOfDay);}
                };panel.Children.Add(quick);quick.SelectedIndex=0;
            }
            string[] modes={"once","hourly","daily","weekly","monthly","yearly","weekdays","weekends","custom_weekdays"};
            ComboBox repeat=new ComboBox {Margin=new Thickness(0,4,0,8),MinHeight=36};
            AutomationProperties.SetAutomationId(repeat,"RepeatMode");
            foreach(string label in new[]{T("Однократно","Once"),T("Каждые N часов","Every N hours"),T("Ежедневно","Daily"),T("Еженедельно","Weekly"),T("Ежемесячно","Monthly"),T("Ежегодно","Yearly"),T("Будни","Weekdays"),T("Выходные","Weekends"),T("Выбранные дни","Selected weekdays")})repeat.Items.Add(label);
            PluginReminderSchedule original=row==null?null:row.Schedule;
            repeat.SelectedIndex=original==null?0:Array.IndexOf(modes,original.Repeat);
            if(repeat.SelectedIndex<0)repeat.SelectedIndex=0;
            TextBox hours=new TextBox {Text=original==null?"1":(original.RepeatHours??1).ToString(),Margin=new Thickness(0,4,0,8)};
            AutomationProperties.SetAutomationId(hours,"RepeatHours");
            WrapPanel days=new WrapPanel();CheckBox[] checks=new CheckBox[7];
            string[] names=ru?new[]{"Пн","Вт","Ср","Чт","Пт","Сб","Вс"}:new[]{"Mon","Tue","Wed","Thu","Fri","Sat","Sun"};
            for(int i=0;i<7;i++){checks[i]=new CheckBox {Content=names[i],Margin=new Thickness(0,0,8,0),IsChecked=original!=null && ((original.RepeatWeekdays??0)&(1<<i))!=0};AutomationProperties.SetAutomationId(checks[i],"Weekday"+i);days.Children.Add(checks[i]);}
            CheckBox quiet=new CheckBox {Content=T("Тихие часы","Quiet hours"),IsChecked=original!=null && original.QuietStartHour.HasValue};
            AutomationProperties.SetAutomationId(quiet,"QuietHours");
            TextBox start=new TextBox {Text=(original==null?22:original.QuietStartHour??22).ToString(),Width=70};
            AutomationProperties.SetAutomationId(start,"QuietStart");
            TextBox end=new TextBox {Text=(original==null?7:original.QuietEndHour??7).ToString(),Width=70};
            AutomationProperties.SetAutomationId(end,"QuietEnd");
            StackPanel quietPanel=new StackPanel {Orientation=Orientation.Horizontal,Margin=new Thickness(0,5,0,8)};
            quietPanel.Children.Add(start);quietPanel.Children.Add(new TextBlock {Text=" — "});quietPanel.Children.Add(end);
            if(!moving && !rename)
            {
                if(row!=null && row.Repeat!="once")panel.Children.Add(new TextBlock {Text=T("Изменяется расписание всей серии.","Changes apply to the entire series."),TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,0,0,8)});
                panel.Children.Add(new TextBlock {Text=T("Повтор","Repeat")});panel.Children.Add(repeat);
                panel.Children.Add(hours);panel.Children.Add(days);panel.Children.Add(quiet);panel.Children.Add(quietPanel);
                Action update=delegate {bool hourly=repeat.SelectedIndex==1;hours.Visibility=hourly?Visibility.Visible:Visibility.Collapsed;quiet.Visibility=hours.Visibility;quietPanel.Visibility=hourly&&quiet.IsChecked==true?Visibility.Visible:Visibility.Collapsed;days.Visibility=repeat.SelectedIndex==8?Visibility.Visible:Visibility.Collapsed;};
                repeat.SelectionChanged+=delegate {update();};quiet.Checked+=delegate {update();};quiet.Unchecked+=delegate {update();};update();
            }
            TextBlock error=new TextBlock {Foreground=PluginTheme.Amber,TextWrapping=TextWrapping.Wrap};panel.Children.Add(error);
            DockPanel footer=new DockPanel {Margin=new Thickness(0,14,0,0)};
            Button cancel=ActionButton(T("Отмена","Cancel"),T("Отмена","Cancel"));cancel.IsCancel=true;cancel.Click+=delegate {form.Close();};DockPanel.SetDock(cancel,Dock.Right);footer.Children.Add(cancel);
            Button save=ActionButton(T("Сохранить","Save"),T("Сохранить","Save"),true);save.IsDefault=true;save.Margin=new Thickness(0,0,10,0);footer.Children.Add(save);panel.Children.Add(footer);
            save.Click+=delegate {
                if(!state.Ready || state.Revision!=editorRevision){error.Text=T("Данные изменились. Закройте окно и повторите.","Data changed. Close and reopen the editor.");return;}
                DateTime due=DateTime.MinValue;TimeSpan clock;
                if(!rename && (!date.SelectedDate.HasValue || !time.TryGetTime(out clock) || (due=date.SelectedDate.Value.Date.Add(clock))<=DateTime.Now))
                {error.Text=T("Укажите будущие дату и время.","Choose a future date and time.");return;}
                if(!moving && String.IsNullOrWhiteSpace(title.Text)){error.Text=T("Введите название.","Enter a title.");return;}
                PluginReminderAction action=new PluginReminderAction {Action=moving?"reschedule":row==null?"create":rename?"rename":"editSchedule",
                    Ids=row==null?null:new[]{row.Id},Title=moving?null:title.Text.Trim(),DueLocal=rename?null:due.ToString("yyyy-MM-ddTHH:mm:ss",CultureInfo.InvariantCulture)};
                if(!moving && !rename)
                {
                    PluginReminderSchedule rule=new PluginReminderSchedule {Repeat=modes[repeat.SelectedIndex]};
                    int value,finish;
                    if(rule.Repeat=="hourly")
                    {
                        if(!Int32.TryParse(hours.Text,out value)||value<1||value>24){error.Text=T("Интервал: 1–24 часа.","Interval: 1–24 hours.");return;}rule.RepeatHours=value;
                        if(quiet.IsChecked==true)
                        {
                            if(!Int32.TryParse(start.Text,out value)||!Int32.TryParse(end.Text,out finish)||value<0||value>23||finish<0||finish>23||value==finish){error.Text=T("Некорректные тихие часы.","Invalid quiet hours.");return;}
                            rule.QuietStartHour=value;rule.QuietEndHour=finish;
                        }
                    }
                    if(rule.Repeat=="custom_weekdays"){int mask=0;for(int i=0;i<7;i++)if(checks[i].IsChecked==true)mask|=1<<i;if(mask==0){error.Text=T("Выберите дни недели.","Select weekdays.");return;}rule.RepeatWeekdays=mask;}
                    action.Schedule=rule;
                }
                if(state.Queue(action)){form.Close();UpdateControls();}
            };
            form.Closed+=delegate {editor=null;};form.Show();
        }

        private static void UpdateControls()
        {
            if(window==null)return;
            DateTime date;
            if(!DateTime.TryParseExact(state.Date,"yyyy-MM-dd",CultureInfo.InvariantCulture,DateTimeStyles.None,out date))date=DateTime.Now.Date;
            CultureInfo culture=CultureInfo.GetCultureInfo(ru?"ru-RU":"en-US");
            string day=date.ToString("dddd, d MMMM",culture);heading.Text=Char.ToUpper(day[0],culture)+day.Substring(1);
            int count=Array.FindAll(state.Rows,delegate(PluginReminderRow row){return !row.Completed && !row.Skipped;}).Length;
            status.Text=state.Ready?T("Осталось дел: ","Remaining tasks: ")+count:
                T("Синхронизация с AppShelf…","Synchronizing with AppShelf…");
            if(state.Status!=null && state.Status!="ok")status.Text+=T(" · Операция отклонена: "," · Operation rejected: ")+state.Status;
            create.IsEnabled=state.Ready;
            foreach(Button button in taskActions)button.IsEnabled=state.Ready;
            foreach(MenuItem item in menuActions)item.IsEnabled=state.Ready;
        }
    }

    // Adapted from the accepted AppShelf 2.29.0-beta.2 ReminderTimePicker.
    internal sealed class MyDayTimePicker : Grid
    {
        private readonly TextBox _hours;
        private readonly TextBox _minutes;
        private readonly bool russian;
        private string T(string r, string e) { return russian ? r : e; }

        public MyDayTimePicker(DateTime value, bool ru)
        {
            russian = ru;
            Name = "ReminderTime";
            MinWidth = 112;
            MinHeight = 36;
            ColumnDefinitions.Add(new ColumnDefinition());
            ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(10) });
            ColumnDefinitions.Add(new ColumnDefinition());
            _hours = AddPart("ReminderHours", T("Часы (00–23)", "Hours (00–23)"), value.Hour, 23, 0);
            TextBlock separator = new TextBlock { Text = ":", Foreground = PluginTheme.Foreground,
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            SetColumn(separator, 1); Children.Add(separator);
            _minutes = AddPart("ReminderMinutes", T("Минуты (00–59), шаг 1 минута", "Minutes (00–59), 1-minute step"), value.Minute, 59, 2);
        }

        public void SetTime(TimeSpan value)
        {
            _hours.Text = value.Hours.ToString("D2", CultureInfo.InvariantCulture);
            _minutes.Text = value.Minutes.ToString("D2", CultureInfo.InvariantCulture);
        }

        private bool TryPasteClock(string text)
        {
            if (String.IsNullOrEmpty(text)) return false;
            string[] parts = text.Trim().Split(':');
            int h, m;
            if (parts.Length != 2 || !TryPart(parts[0], 23, out h) || !TryPart(parts[1], 59, out m)) return false;
            SetTime(new TimeSpan(h, m, 0));
            return true;
        }

        // Fixed clock choices keep the selected date. Relative choices explicitly
        // set both date and clock, including a rollover at midnight.
        internal FrameworkElement QuickChoices(DatePicker date, Func<DateTime> now, Action dateReplaced)
        {
            StackPanel panel = new StackPanel { Margin = new Thickness(0, 0, 0, 10) };
            panel.Children.Add(new TextBlock { Text = T("Быстрый выбор времени", "Quick time"),
                Foreground = PluginTheme.Foreground, FontSize = 12, Margin = new Thickness(0, 0, 0, 4) });
            WrapPanel clocks = new WrapPanel();
            foreach (int hour in new int[] { 8, 9, 12, 18, 20, 22 })
            {
                int selected = hour;
                Button button = QuickButton(hour.ToString("D2", CultureInfo.InvariantCulture) + ":00",
                    "QuickTime" + hour.ToString(CultureInfo.InvariantCulture),
                    delegate { SetTime(TimeSpan.FromHours(selected)); });
                clocks.Children.Add(button);
            }
            panel.Children.Add(clocks);
            WrapPanel relative = new WrapPanel();
            foreach (int minutes in new int[] { 15, 30, 60 })
            {
                int selected = minutes;
                relative.Children.Add(QuickButton(minutes == 60 ? T("+1 час", "+1 hour") :
                    "+" + minutes.ToString(CultureInfo.InvariantCulture) + T(" мин", " min"),
                    "QuickAfter" + minutes.ToString(CultureInfo.InvariantCulture),
                    delegate { SetRelativeDate(date, now().AddMinutes(selected), dateReplaced); }));
            }
            relative.Children.Add(QuickButton(T("Завтра 09:00", "Tomorrow 09:00"), "QuickTomorrow",
                delegate { SetRelativeDate(date, now().Date.AddDays(1).AddHours(9), dateReplaced); }));
            panel.Children.Add(relative);
            return panel;
        }

        private void SetRelativeDate(DatePicker date, DateTime value, Action dateReplaced)
        {
            date.SelectedDate = value.Date;
            date.Text = value.ToString("d", CultureInfo.CurrentCulture);
            SetTime(value.TimeOfDay);
            if (dateReplaced != null) dateReplaced();
        }

        private static Button QuickButton(string label, string name, Action click)
        {
            Button button = new Button { Name = name, Content = label,
                Margin = new Thickness(0, 0, 5, 5), Padding = new Thickness(8, 3, 8, 3),
                MinHeight = 27, MinWidth = 0, FontSize = 12 };
            System.Windows.Automation.AutomationProperties.SetName(button, label);
            AutomationProperties.SetAutomationId(button, name);
            button.Click += delegate { click(); };
            return button;
        }

        private static bool TryPart(string text, int maximum, out int value)
        {
            value = 0;
            return text != null && text.Length >= 1 && text.Length <= 2 &&
                Int32.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out value) && value <= maximum;
        }

        public bool TryGetTime(out TimeSpan value)
        {
            value = TimeSpan.Zero;
            int hour, minute;
            if (!TryPart(_hours.Text, 23, out hour) || !TryPart(_minutes.Text, 59, out minute)) return false;
            _hours.Text = hour.ToString("D2", CultureInfo.InvariantCulture);
            _minutes.Text = minute.ToString("D2", CultureInfo.InvariantCulture);
            value = new TimeSpan(hour, minute, 0);
            return true;
        }

        private static bool Accepts(TextBox input, string text, int maximum)
        {
            if (text == null) return false;
            string candidate = input.Text.Remove(input.SelectionStart, input.SelectionLength).Insert(input.SelectionStart, text);
            int number;
            return candidate.Length == 0 || TryPart(candidate, maximum, out number);
        }

        private static void Step(TextBox input, int maximum, int delta)
        {
            int number;
            if (!TryPart(input.Text, maximum, out number)) return;
            input.Focus();
            input.Text = Math.Max(0, Math.Min(maximum, number + delta)).ToString("D2", CultureInfo.InvariantCulture);
            input.SelectAll();
        }

        private TextBox AddPart(string name, string label, int initial, int maximum, int column)
        {
            Grid part = new Grid();
            part.ColumnDefinitions.Add(new ColumnDefinition());
            part.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(20) });
            part.RowDefinitions.Add(new RowDefinition()); part.RowDefinitions.Add(new RowDefinition());
            SetColumn(part, column); Children.Add(part);
            TextBox input = new TextBox { Name = name, Text = initial.ToString("D2", CultureInfo.InvariantCulture),
                MinWidth = 0, MaxLength = 2, Padding = new Thickness(3, 4, 3, 4),
                VerticalContentAlignment = VerticalAlignment.Center, TextAlignment = TextAlignment.Center,
                ToolTip = label + T(". Стрелки и колесо изменяют поле; можно вставить ЧЧ:ММ целиком. Границы не меняют дату.", ". Use arrows or wheel; paste HH:mm to set both fields. Limits do not change the date.") };
            System.Windows.Automation.AutomationProperties.SetName(input, label);
            AutomationProperties.SetAutomationId(input, name == "ReminderHours" ? "TaskHours" : "TaskMinutes");
            SetRowSpan(input, 2); part.Children.Add(input);
            Button up = Arrow("▴", T("Увеличить: ", "Increase: ") + label, delegate { Step(input, maximum, 1); });
            Button down = Arrow("▾", T("Уменьшить: ", "Decrease: ") + label, delegate { Step(input, maximum, -1); });
            up.Name = name + "Up"; down.Name = name + "Down";
            SetColumn(up, 1); SetColumn(down, 1); SetRow(down, 1); part.Children.Add(up); part.Children.Add(down);
            Action update = delegate
            {
                int number; bool valid = TryPart(input.Text, maximum, out number);
                up.IsEnabled = valid && number < maximum; down.IsEnabled = valid && number > 0;
            };
            input.TextChanged += delegate { update(); };
            input.PreviewTextInput += delegate(object sender, TextCompositionEventArgs e)
            {
                if (name == "ReminderHours" && e.Text == ":")
                {
                    int hour;
                    if (TryPart(input.Text, maximum, out hour)) { _minutes.Focus(); _minutes.SelectAll(); }
                    e.Handled = true; return;
                }
                if (e.Text != null && e.Text.IndexOf(':') >= 0 && TryPasteClock(e.Text))
                { e.Handled = true; return; }
                e.Handled = !Accepts(input, e.Text, maximum);
            };
            DataObject.AddPastingHandler(input, delegate(object sender, DataObjectPastingEventArgs e)
            {
                string pasted = e.DataObject.GetDataPresent(DataFormats.UnicodeText)
                    ? e.DataObject.GetData(DataFormats.UnicodeText) as string : null;
                if (pasted != null && pasted.IndexOf(':') >= 0)
                {
                    TryPasteClock(pasted); e.CancelCommand(); return;
                }
                if (!Accepts(input, pasted, maximum)) e.CancelCommand();
            });
            input.GotKeyboardFocus += delegate { input.SelectAll(); };
            input.LostKeyboardFocus += delegate
            {
                int number;
                if (TryPart(input.Text, maximum, out number)) input.Text = number.ToString("D2", CultureInfo.InvariantCulture);
            };
            input.PreviewKeyDown += delegate(object sender, KeyEventArgs e)
            {
                if (e.Key != Key.Up && e.Key != Key.Down) return;
                Step(input, maximum, e.Key == Key.Up ? 1 : -1); e.Handled = true;
            };
            input.PreviewMouseWheel += delegate(object sender, MouseWheelEventArgs e)
            {
                int number;
                if (e.Delta == 0 || !TryPart(input.Text, maximum, out number)) return;
                Step(input, maximum, e.Delta > 0 ? 1 : -1);
                e.Handled = true;
            };
            update();
            return input;
        }

        private static Button Arrow(string text, string label, Action action)
        {
            Button button = new Button { Content = text, MinHeight = 0, MinWidth = 0, Padding = new Thickness(0),
                FontSize = 10, Focusable = false, Background = PluginTheme.SurfaceRaised, Foreground = PluginTheme.Foreground,
                BorderBrush = PluginTheme.BorderColor, ToolTip = label };
            System.Windows.Automation.AutomationProperties.SetName(button, label);
            ControlTemplate template = new ControlTemplate(typeof(Button));
            FrameworkElementFactory border = new FrameworkElementFactory(typeof(Border)); border.Name = "Chrome";
            border.SetValue(Border.CornerRadiusProperty, new CornerRadius(3));
            border.SetValue(Border.BorderThicknessProperty, new Thickness(1));
            border.SetBinding(Border.BackgroundProperty, new System.Windows.Data.Binding("Background") { RelativeSource = System.Windows.Data.RelativeSource.TemplatedParent });
            border.SetBinding(Border.BorderBrushProperty, new System.Windows.Data.Binding("BorderBrush") { RelativeSource = System.Windows.Data.RelativeSource.TemplatedParent });
            FrameworkElementFactory content = new FrameworkElementFactory(typeof(ContentPresenter));
            content.SetValue(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Center);
            content.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
            border.AppendChild(content); template.VisualTree = border;
            Trigger hover = new Trigger { Property = UIElement.IsMouseOverProperty, Value = true };
            hover.Setters.Add(new Setter(Border.BackgroundProperty, PluginTheme.SurfaceHover, "Chrome")); template.Triggers.Add(hover);
            Trigger disabled = new Trigger { Property = UIElement.IsEnabledProperty, Value = false };
            disabled.Setters.Add(new Setter(UIElement.OpacityProperty, 0.35)); template.Triggers.Add(disabled);
            button.Template = template; button.Click += delegate { action(); };
            return button;
        }
    }
}
