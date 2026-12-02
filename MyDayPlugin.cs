using System;
using System.IO;
using System.Reflection;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using System.Globalization;
using AppShelf;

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
        private static Button complete, restore;
        private static bool ru;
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
            catch(Exception) {exitCode=1;}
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
            StackPanel buttons=new StackPanel {Orientation=Orientation.Horizontal,Margin=new Thickness(0,10,0,0)};
            complete=new Button {Content=T("Готово","Complete"),Padding=new Thickness(12,6,12,6)};
            restore=new Button {Content=T("Восстановить","Restore"),Padding=new Thickness(12,6,12,6),Margin=new Thickness(8,0,0,0)};
            complete.Click+=delegate {Queue(active,"complete");};restore.Click+=delegate {Queue(done,"restore");};
            buttons.Children.Add(complete);buttons.Children.Add(restore);DockPanel.SetDock(buttons,Dock.Bottom);layout.Children.Add(buttons);
            Grid grid=new Grid();grid.RowDefinitions.Add(new RowDefinition());grid.RowDefinitions.Add(new RowDefinition {Height=new GridLength(1,GridUnitType.Star)});
            active=new ListBox {Background=Brushes.White};done=new ListBox {Background=Brushes.White};
            active.SelectionChanged+=delegate {UpdateControls();};done.SelectionChanged+=delegate {UpdateControls();};
            grid.Children.Add(active);
            Expander expander=new Expander {Header=T("Выполненные","Completed"),Foreground=Brushes.White,Content=done,IsExpanded=false,Margin=new Thickness(0,12,0,0)};
            Grid.SetRow(expander,1);grid.Children.Add(expander);layout.Children.Add(grid);
            window.Closed+=delegate {window=null;active=null;done=null;status=null;complete=null;restore=null;};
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
        }
    }
}
