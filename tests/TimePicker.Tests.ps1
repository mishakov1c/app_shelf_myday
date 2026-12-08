$ErrorActionPreference='Stop'
if([Threading.Thread]::CurrentThread.ApartmentState -ne 'STA'){throw 'Use Windows PowerShell 5.1 -STA'}
$root=Split-Path $PSScriptRoot -Parent
$stage=Join-Path ([IO.Path]::GetTempPath()) ('MyDay-Time-'+[Guid]::NewGuid().ToString('N'))
Add-Type -AssemblyName System.IO.Compression.FileSystem,WindowsBase,PresentationCore,PresentationFramework
try {
    [IO.Compression.ZipFile]::ExtractToDirectory((Join-Path $root 'dist\MyDayPlugin-0.2.4.asplugin'),$stage)
    $assembly=[Reflection.Assembly]::Load([IO.File]::ReadAllBytes((Join-Path $stage 'bin\MyDayPlugin.exe')))
    $type=$assembly.GetType('AppShelf.MyDay.MyDayTimePicker',$true)
    $source=@'
using System;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Automation;

public static class MyDayTimeTests
{
    static void Assert(bool condition,string message) { if(!condition) throw new Exception(message); }
    static T Find<T>(DependencyObject root,string name) where T:FrameworkElement
    {
        T element=root as T;
        if(element!=null && (element.Name==name || AutomationProperties.GetAutomationId(element)==name))return element;
        foreach(object child in LogicalTreeHelper.GetChildren(root))
        {
            DependencyObject node=child as DependencyObject;
            if(node==null)continue;
            T found=Find<T>(node,name);if(found!=null)return found;
        }
        return null;
    }
    static void Click(Button b) { Assert(b!=null&&b.IsEnabled,"Button not available");b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); }
    static void Paste(TextBox field,string text)
    {
        field.SelectAll();
        DataObject data=new DataObject(DataFormats.UnicodeText,text);
        DataObjectPastingEventArgs e=new DataObjectPastingEventArgs(data,false,DataFormats.UnicodeText){RoutedEvent=DataObject.PastingEvent};
        field.RaiseEvent(e);if(!e.CommandCancelled)field.SelectedText=text;
    }
    static void Wheel(TextBox field,int delta)
    {
        MouseWheelEventArgs e=new MouseWheelEventArgs(Mouse.PrimaryDevice,0,delta){RoutedEvent=UIElement.PreviewMouseWheelEvent};
        field.RaiseEvent(e);Assert(e.Handled,"Wheel not handled");
    }
    static string Clock(TextBox h,TextBox m){return h.Text+":"+m.Text;}
    public static void Run(Type type)
    {
        foreach(bool ru in new[]{false,true})
        {
            Grid picker=(Grid)Activator.CreateInstance(type,new object[]{new DateTime(2030,2,5,19,23,0),ru});
            TextBox h=Find<TextBox>(picker,"TaskHours"),m=Find<TextBox>(picker,"TaskMinutes");
            Assert(h!=null&&m!=null&&Clock(h,m)=="19:23","Initial time or automation ID");
            Assert(AutomationProperties.GetName(h).StartsWith(ru?"Часы":"Hours"),"Hour localization");
            DatePicker date=new DatePicker{SelectedDate=new DateTime(2030,2,5)};
            Func<DateTime> now=delegate{return new DateTime(2030,1,31,23,50,0);};
            FrameworkElement quick=(FrameworkElement)type.GetMethod("QuickChoices",BindingFlags.NonPublic|BindingFlags.Instance).Invoke(picker,new object[]{date,now,null});
            StackPanel panel=new StackPanel();panel.Children.Add(date);panel.Children.Add(picker);panel.Children.Add(quick);
            Window win=new Window{Content=panel,Width=380,Height=350,ShowInTaskbar=false};
            win.Show();try{
                Paste(h,"08:45");Assert(Clock(h,m)=="08:45","Full paste");
                Paste(m,"24:00");Assert(Clock(h,m)=="08:45","Invalid paste changed time");
                Wheel(m,120);Assert(Clock(h,m)=="08:46","Minute wheel");
                Click(Find<Button>(picker,"ReminderHoursUp"));Assert(Clock(h,m)=="09:46","Hour arrow");
                KeyEventArgs key=new KeyEventArgs(Keyboard.PrimaryDevice,PresentationSource.FromVisual(m),0,Key.Down){RoutedEvent=UIElement.PreviewKeyDownEvent};
                m.RaiseEvent(key);Assert(key.Handled&&Clock(h,m)=="09:45","Keyboard minute arrow");
                h.Text="23";m.Text="59";Wheel(h,120);Wheel(m,120);
                Assert(Clock(h,m)=="23:59"&&date.SelectedDate==new DateTime(2030,2,5),"Upper bounds changed date");
                h.Text="00";m.Text="00";Wheel(h,-120);Wheel(m,-120);
                Assert(Clock(h,m)=="00:00","Lower bounds");
                Click(Find<Button>(quick,"QuickTime8"));
                Assert(Clock(h,m)=="08:00"&&date.SelectedDate==new DateTime(2030,2,5),"Fixed preset changed date");
                Click(Find<Button>(quick,"QuickTomorrow"));
                Assert(Clock(h,m)=="09:00"&&date.SelectedDate==new DateTime(2030,2,1),"Tomorrow preset");
                Click(Find<Button>(quick,"QuickAfter15"));
                Assert(Clock(h,m)=="00:05"&&date.SelectedDate==new DateTime(2030,2,1),"Midnight rollover");
                MethodInfo get=type.GetMethod("TryGetTime");
                h.Text="9";m.Text="5";object[] args={TimeSpan.Zero};
                Assert((bool)get.Invoke(picker,args)&&Clock(h,m)=="09:05"&&(TimeSpan)args[0]==new TimeSpan(9,5,0),"Normalization");
                h.Text="";Assert(!(bool)get.Invoke(picker,args)&&!Find<Button>(picker,"ReminderHoursUp").IsEnabled,"Empty time accepted");
                h.Text="24";Assert(!(bool)get.Invoke(picker,args),"Out of range time accepted");
            }finally{win.Close();}
        }
        Console.WriteLine("PASS: MyDayTimePicker RU/EN, paste, bounds, arrows, wheel, presets, rollover and validation");
    }
}
'@
    $framework=[Runtime.InteropServices.RuntimeEnvironment]::GetRuntimeDirectory()
    $refs=@('System.dll','System.Core.dll','System.Xaml.dll','WPF\WindowsBase.dll','WPF\PresentationCore.dll','WPF\PresentationFramework.dll','WPF\UIAutomationTypes.dll') | ForEach-Object { Join-Path $framework $_ }
    Add-Type -TypeDefinition $source -ReferencedAssemblies $refs
    [MyDayTimeTests]::Run($type)
} finally { Remove-Item -LiteralPath $stage -Recurse -Force -ErrorAction SilentlyContinue }
