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
using AppShelf;

[assembly: System.Runtime.Versioning.TargetFramework(".NETFramework,Version=v4.8")]
[assembly: AssemblyTitle("MyDayPlugin")]
[assembly: AssemblyVersion("0.1.0.0")]
[assembly: AssemblyFileVersion("0.1.0.0")]

namespace AppShelf.MyDay
{
    internal static class MyDayPlugin
    {
        private const string Id = "appshelf.myday";
        private const string Version = "0.1.0";
        private static Dispatcher dispatcher;
        private static readonly DayState state = new DayState();
        private static Window window;
        private static ListBox active, done;
        private static TextBlock status;
        private static Button complete, restore, create, edit, move;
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
                        try {dispatcher.Invoke(new Action(delegate {Handle(request,reply);}));}
                        catch(Exception) {reply=new PluginResponse {ApiVersion=1,Id=request.Id,Ok=false,Error="MyDay operation rejected."};}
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

        private static void Handle(PluginRequest request,PluginResponse reply)
        {
            switch(request.Method)
            {
                case "hello":
                    if(request.PluginId!=Id || request.PluginVersion!=Version || String.IsNullOrEmpty(request.Locale) ||
                        String.IsNullOrEmpty(request.DataDirectory) || !Path.IsPathRooted(request.DataDirectory))
                        throw new InvalidDataException("Handshake mismatch.");
                    ru=request.Locale.StartsWith("ru",StringComparison.OrdinalIgnoreCase);
                    reply.PluginId=Id;reply.PluginVersion=Version;
                    reply.Commands=new[]{new PluginCommand {Id="open",Label=T("Мой день","My Day")}};
                    break;
                case "startBackground": case "ping": case "shutdown": break;
                case "invoke": if(request.CommandId!="open")throw new InvalidOperationException();Open();break;
                case "syncReminders": bool published=state.Accept(request.ReminderPage);
                    reply.ReminderRevision=request.ReminderPage.Revision;
                    if(published) Refresh();else UpdateControls();break;
                case "pollReminderActions": reply.ReminderAction=state.Poll(request.ReminderRevision,request.ReminderResult);UpdateControls();break;
                default:throw new InvalidOperationException();
            }
        }

        private static void Open()
        {
            if(window!=null){if(window.WindowState==WindowState.Minimized)window.WindowState=WindowState.Normal;window.Activate();return;}
            window=new Window {Title=T("Мой день","My Day"),Width=630,Height=700,MinWidth=380,MinHeight=400,
                Background=new SolidColorBrush(Color.FromRgb(19,25,33)),Foreground=Brushes.White,WindowStartupLocation=WindowStartupLocation.CenterScreen};
            DockPanel layout=new DockPanel {Margin=new Thickness(20)};window.Content=layout;
            status=new TextBlock {Margin=new Thickness(0,0,0,12),TextWrapping=TextWrapping.Wrap};
            DockPanel.SetDock(status,Dock.Top);layout.Children.Add(status);
            WrapPanel buttons=new WrapPanel {Margin=new Thickness(0,10,0,0)};
            complete=new Button {Content=T("Готово","Complete"),Padding=new Thickness(12,6,12,6)};
            restore=new Button {Content=T("Восстановить","Restore"),Padding=new Thickness(12,6,12,6),Margin=new Thickness(8,0,0,0)};
            complete.Click+=delegate {Queue(active,"complete");};restore.Click+=delegate {Queue(done,"restore");};
            create=new Button {Content=T("Добавить","Add"),Padding=new Thickness(12,6,12,6),Margin=new Thickness(0,0,8,0)};
            edit=new Button {Content=T("Изменить","Edit"),Padding=new Thickness(12,6,12,6),Margin=new Thickness(8,0,0,0)};
            move=new Button {Content=T("Перенести","Move"),Padding=new Thickness(12,6,12,6),Margin=new Thickness(8,0,0,0)};
            create.Click+=delegate {OpenEditor(null,false);};
            edit.Click+=delegate {OpenEditor(SelectedRow(),false);};
            move.Click+=delegate {OpenEditor(SelectedRow(),true);};
            buttons.Children.Add(create);buttons.Children.Add(complete);buttons.Children.Add(restore);buttons.Children.Add(edit);buttons.Children.Add(move);DockPanel.SetDock(buttons,Dock.Bottom);layout.Children.Add(buttons);
            Grid grid=new Grid();grid.RowDefinitions.Add(new RowDefinition());grid.RowDefinitions.Add(new RowDefinition {Height=new GridLength(1,GridUnitType.Star)});
            active=new ListBox {Background=Brushes.White};done=new ListBox {Background=Brushes.White};
            active.SelectionChanged+=delegate {if(active.SelectedItem!=null)done.SelectedItem=null;UpdateControls();};done.SelectionChanged+=delegate {if(done.SelectedItem!=null)active.SelectedItem=null;UpdateControls();};
            grid.Children.Add(active);
            Expander expander=new Expander {Header=T("Выполненные","Completed"),Foreground=Brushes.White,Content=done,IsExpanded=false,Margin=new Thickness(0,12,0,0)};
            Grid.SetRow(expander,1);grid.Children.Add(expander);layout.Children.Add(grid);
            window.Closed+=delegate {window=null;active=null;done=null;status=null;complete=null;restore=null;create=null;edit=null;move=null;};
            Refresh();window.Show();
        }

        private static void Queue(ListBox list,string action)
        {
            ListBoxItem item=list.SelectedItem as ListBoxItem;
            if(item==null)return;
            state.Queue(new PluginReminderAction {Action=action,Ids=new[]{(string)item.Tag}});UpdateControls();
        }

        private static void Refresh()
        {
            if(window==null)return;
            string a=Selected(active),d=Selected(done);active.Items.Clear();done.Items.Clear();
            foreach(PluginReminderRow row in state.Rows)
            {
                DateTime due;string time=DateTime.TryParse(row.DueLocal,CultureInfo.InvariantCulture,DateTimeStyles.None,out due)?due.ToString("HH:mm"):row.DueLocal;
                ListBoxItem item=new ListBoxItem {Content=time+"  "+row.Title,Tag=row.Id};
                ListBox list=row.Completed?done:active;list.Items.Add(item);
                if(row.Id==(row.Completed?d:a))list.SelectedItem=item;
            }
            UpdateControls();
        }

        private static PluginReminderRow SelectedRow()
        {
            string id=Selected(active)??Selected(done);
            return Array.Find(state.Rows,delegate(PluginReminderRow row){return row.Id==id;});
        }

        private static void OpenEditor(PluginReminderRow row,bool moving)
        {
            if(!state.Ready || (moving && row==null))return;
            if(editor!=null){editor.Activate();return;}
            editorRevision=state.Revision;
            DateTime initial=DateTime.Now.AddHours(1);
            DateTime parsed;
            if(row!=null && DateTime.TryParse(row.DueLocal,CultureInfo.InvariantCulture,DateTimeStyles.None,out parsed))initial=parsed;
            if(moving)initial=DateTime.Now.AddHours(1);
            bool rename=row!=null && row.Schedule==null && !moving;
            Window form=new Window {Title=moving?T("Перенос дела","Move task"):row==null?T("Новое дело","New task"):T("Редактирование","Edit task"),
                Width=440,SizeToContent=SizeToContent.Height,MaxHeight=780,Owner=window,WindowStartupLocation=WindowStartupLocation.CenterOwner};
            editor=form;
            StackPanel panel=new StackPanel {Margin=new Thickness(18)};form.Content=panel;
            TextBox title=new TextBox {Text=row==null?"":row.Title,MaxLength=200,Margin=new Thickness(0,4,0,10)};
            AutomationProperties.SetAutomationId(title,"TaskTitle");
            if(!moving){panel.Children.Add(new TextBlock {Text=T("Название","Title")});panel.Children.Add(title);}
            DatePicker date=new DatePicker {SelectedDate=initial.Date,Margin=new Thickness(0,4,0,8)};
            AutomationProperties.SetAutomationId(date,"TaskDate");
            TextBox time=new TextBox {Text=initial.ToString("HH:mm"),Margin=new Thickness(0,4,0,8)};
            AutomationProperties.SetAutomationId(time,"TaskTime");
            if(!rename)
            {
                panel.Children.Add(new TextBlock {Text=T("Дата","Date")});panel.Children.Add(date);
                panel.Children.Add(new TextBlock {Text=T("Время (ЧЧ:ММ)","Time (HH:mm)")});panel.Children.Add(time);
            }
            if(moving)
            {
                ComboBox quick=new ComboBox {Margin=new Thickness(0,4,0,8)};
            AutomationProperties.SetAutomationId(quick,"MovePreset");
                foreach(string label in new[]{T("Через час","In one hour"),T("Позже сегодня","Later today"),T("Завтра","Tomorrow"),T("Следующий понедельник","Next Monday"),T("Выбрать дату и время","Custom date and time")})quick.Items.Add(label);
                quick.SelectionChanged+=delegate {
                    DateTime now=DateTime.Now, target=now.AddHours(1);
                    if(quick.SelectedIndex==1)target=now.Date.AddHours(20)>now?now.Date.AddHours(20):now.Date.AddHours(23).AddMinutes(59);
                    if(quick.SelectedIndex==2)target=now.AddDays(1);
                    if(quick.SelectedIndex==3)target=now.Date.AddDays(7-((int)now.DayOfWeek+6)%7).Add(now.TimeOfDay);
                    if(quick.SelectedIndex>=0 && quick.SelectedIndex<4){date.SelectedDate=target.Date;time.Text=target.ToString("HH:mm");}
                };panel.Children.Add(quick);quick.SelectedIndex=0;
            }
            string[] modes={"once","hourly","daily","weekly","monthly","yearly","weekdays","weekends","custom_weekdays"};
            ComboBox repeat=new ComboBox {Margin=new Thickness(0,4,0,8)};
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
            TextBlock error=new TextBlock {Foreground=Brushes.Firebrick,TextWrapping=TextWrapping.Wrap};panel.Children.Add(error);
            Button save=new Button {Content=T("Сохранить","Save"),Margin=new Thickness(0,12,0,0),Padding=new Thickness(12,6,12,6)};panel.Children.Add(save);
            save.Click+=delegate {
                if(!state.Ready || state.Revision!=editorRevision){error.Text=T("Данные изменились. Закройте окно и повторите.","Data changed. Close and reopen the editor.");return;}
                DateTime due=DateTime.MinValue;TimeSpan clock;
                if(!rename && (!date.SelectedDate.HasValue || !TimeSpan.TryParseExact(time.Text.Trim(),@"hh\:mm",CultureInfo.InvariantCulture,out clock) || (due=date.SelectedDate.Value.Date.Add(clock))<=DateTime.Now))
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

        private static string Selected(ListBox list)
        {
            ListBoxItem item=list.SelectedItem as ListBoxItem;return item==null?null:(string)item.Tag;
        }

        private static void UpdateControls()
        {
            if(window==null)return;
            status.Text=state.Ready?T("Дела на ","Tasks for ")+state.Date:
                T("Синхронизация или ожидание ответа AppShelf…","Synchronizing or waiting for AppShelf…");
            if(state.Status!=null && state.Status!="ok")status.Text+=T(" · Операция отклонена: "," · Operation rejected: ")+state.Status;
            complete.IsEnabled=state.Ready && Selected(active)!=null;
            restore.IsEnabled=state.Ready && Selected(done)!=null;
            PluginReminderRow row=SelectedRow();
            create.IsEnabled=state.Ready;edit.IsEnabled=state.Ready && row!=null && (row.Schedule!=null || !row.Projected && row.Repeat=="once");
            move.IsEnabled=state.Ready && row!=null && !row.Completed;
        }
    }
}
