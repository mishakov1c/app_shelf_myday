using System;
using System.IO;
using System.Globalization;
using AppShelf;
using AppShelf.MyDay;
internal static class DayStateTests
{
    static void Assert(bool value,string name){if(!value)throw new Exception(name);}
    static string Today {get{return DateTime.Now.ToString("yyyy-MM-dd",CultureInfo.InvariantCulture);}}
    static PluginReminderRow Row(int n){return new PluginReminderRow{Id="id"+n,Title="Task "+n,DueLocal=Today+"T12:00:00",Repeat="once",Scheduled=true};}
    static PluginReminderPage Page(string rev,int offset,int total,bool available)
    {
        PluginReminderRow[] rows=new PluginReminderRow[Math.Min(16,total-offset)];
        for(int i=0;i<rows.Length;i++)rows[i]=Row(offset+i);
        return new PluginReminderPage{Revision=rev,Date=Today,Offset=offset,Total=total,Available=available,Rows=rows};
    }
    static void Reject(Action action){try{action();}catch(InvalidDataException){return;}throw new Exception("Invalid page accepted");}
    static int Main(){
        DayState s=new DayState();
        Assert(!s.Ready,"initial readiness");
        Assert(!s.Accept(Page("a",0,17,true))&&!s.Ready&&s.Rows.Length==0,"partial snapshot published");
        Assert(s.Accept(Page("a",16,17,true))&&s.Ready&&s.Rows.Length==17,"complete snapshot");
        Assert(!s.Accept(Page("b",0,32,true))&&!s.Ready&&s.Rows.Length==17,"old snapshot replaced early");
        Reject(delegate{s.Accept(Page("c",16,32,true));});
        Assert(s.Accept(Page("c",0,1,true))&&s.Ready&&s.Rows.Length==1,"revision restart");
        PluginReminderAction a=new PluginReminderAction{Action="complete",Ids=new[]{"id0"}};
        Assert(s.Queue(a)&&a.Sequence==1&&a.Revision=="c"&&!s.Ready,"queue sequence");
        Assert(!s.Queue(new PluginReminderAction{Action="restore"}),"parallel action");
        Assert(Object.ReferenceEquals(s.Poll("c",null),a),"pending retransmission");
        Assert(s.Poll("c",new PluginReminderResult{Sequence=1,Status="rejected"})==null&&s.Ready,"rejection unlock");
        Assert(s.Queue(new PluginReminderAction{Action="restore"})&&s.Pending.Sequence==2,"second sequence");
        Assert(s.Accept(Page("d",0,1,true))&&!s.Ready,"new revision before result");
        Assert(s.Poll("d",new PluginReminderResult{Sequence=2,Status="ok"})==null&&s.Ready,"acknowledged result");
        Assert(s.Queue(new PluginReminderAction{Action="complete"}),"third action");
        Assert(s.Poll("e",new PluginReminderResult{Sequence=3,Status="stale"})==null&&!s.Ready,"stale blocks writes");
        Assert(s.Accept(Page("e",0,0,true))&&s.Ready&&s.Rows.Length==0,"empty recovery");
        Assert(s.Accept(Page("f",0,0,false))&&!s.Ready,"unavailable");
        PluginReminderPage yesterday=Page("g",0,0,true);yesterday.Date=DateTime.Now.AddDays(-1).ToString("yyyy-MM-dd");
        Assert(s.Accept(yesterday)&&!s.Ready,"yesterday cannot mutate");
        PluginReminderPage duplicate=Page("h",0,2,true);duplicate.Rows[1].Id=duplicate.Rows[0].Id;
        Reject(delegate{s.Accept(duplicate);});
        Console.WriteLine("PASS: atomic paging, revision restart, duplicate rejection, sequence, retransmission, stale result, unavailable and day boundary");
        var h=new HistoryState();
        DateTime day=new DateTime(2026,12,1);
        Assert(h.Begin(day,day.AddDays(2))&&!h.Begin(day,day.AddDays(1)),"single pending history query");
        var page=new PluginHistoryResult {Sequence=h.Pending.Sequence,Status="ok",Revision="7",HistoryStartedLocal="2026-12-01T08:00:00",
            ReconciledUntil="2026-12-03",Completed=3,Skipped=1,
            Days=new[]{new PluginHistoryCount{Key="2026-12-01",Completed=3,Skipped=1}},
            Series=new PluginHistoryCount[0],Rows=new PluginHistoryRow[0]};
        Assert(h.Accept(page)&&h.Result==page&&HistoryState.Percentage(3,1)==75,"history totals");
        Assert(!HistoryState.Percentage(0,0).HasValue&&!HistoryState.Covered(page,day)&&HistoryState.Covered(page,day.AddDays(1))&&
            !HistoryState.Covered(page,day.AddDays(2)),"history coverage and zero denominator");
        Assert(h.Begin(day,day.AddDays(2)),"new history query");
        page.Sequence=h.Pending.Sequence;page.Completed=4;
        Reject(delegate{h.Accept(page);});
        page.Completed=3;page.Rows=new PluginHistoryRow[8];
        for(int i=0;i<8;i++)page.Rows[i]=new PluginHistoryRow {Id="h"+i,Title="Task",DueLocal="2026-12-01T12:00:00"};
        page.MoreRows=true;
        Assert(h.Accept(page)&&h.Next(true,false)&&h.Pending.RowOffset==8&&h.Pending.Revision=="7","revision-bound page");
        page.Sequence=h.Pending.Sequence;page.Revision="8";
        Reject(delegate{h.Accept(page);});
        Assert(!h.Accept(new PluginHistoryResult{Sequence=h.Pending.Sequence,Status="stale"})&&h.Result==null&&h.Status=="stale","stale result clears history");
        Assert(!h.Begin(day,day.AddDays(367)),"bounded history period");
        Console.WriteLine("PASS: history request correlation, coverage, totals, paging and stale result");
        var period=new StatisticsPeriod(new DateTime(2026,12,3));
        Assert(period.From==new DateTime(2026,11,27)&&period.Until==new DateTime(2026,12,4),"seven day window");
        period.Move(-1,new DateTime(2026,12,3));
        Assert(period.From==new DateTime(2026,11,20)&&period.CanMoveNext(new DateTime(2026,12,3)),"previous week");
        period.Move(1,new DateTime(2026,12,3));
        Assert(!period.CanMoveNext(new DateTime(2026,12,3)),"current period boundary");
        period.Select(1,new DateTime(2024,2,29));
        Assert(period.From==new DateTime(2024,2,1)&&period.Until==new DateTime(2024,3,1),"calendar leap month");
        period.Select(2,new DateTime(2026,1,5));
        Assert(period.From==new DateTime(2025,11,1)&&period.Until==new DateTime(2026,2,1),"three calendar months across year");
        Console.WriteLine("PASS: statistics periods, navigation and leap month");
        period.Select(3,new DateTime(2024,2,29));
        Assert(period.From==new DateTime(2024,1,1)&&period.Until==new DateTime(2025,1,1)&&
            (period.Until-period.From).TotalDays==366,"leap year period");
        period.Move(-1,new DateTime(2024,2,29));
        Assert(period.From==new DateTime(2023,1,1)&&period.CanMoveNext(new DateTime(2024,2,29)),"previous year");
        Assert(ActivityCalendar.Weekday(new DateTime(2024,1,1))==0&&ActivityCalendar.Columns(2024)==53&&
            ActivityCalendar.Columns(2012)==54,"calendar week alignment");
        var calendarResult=new PluginHistoryResult {HistoryStartedLocal="2024-01-02T00:00:00",ReconciledUntil="2024-02-29"};
        Assert(ActivityCalendar.Band(calendarResult,new DateTime(2024,1,1),new DateTime(2024,2,29),0,0)==-2&&
            ActivityCalendar.Band(calendarResult,new DateTime(2024,1,2),new DateTime(2024,2,29),0,0)==-1&&
            ActivityCalendar.Band(calendarResult,new DateTime(2024,3,1),new DateTime(2024,2,29),0,0)==-3,"distinct calendar empty states");
        Assert(ActivityCalendar.Band(calendarResult,new DateTime(2024,1,2),new DateTime(2024,2,29),0,3)==0&&
            ActivityCalendar.Band(calendarResult,new DateTime(2024,1,2),new DateTime(2024,2,29),1,3)==1&&
            ActivityCalendar.Band(calendarResult,new DateTime(2024,1,2),new DateTime(2024,2,29),2,2)==2&&
            ActivityCalendar.Band(calendarResult,new DateTime(2024,1,2),new DateTime(2024,2,29),3,0)==3,"completion bands");
        Console.WriteLine("PASS: calendar years, leap days, weekly columns and distinct coverage states");
        var detail=new HistoryState();
        Assert(detail.Begin(day,day.AddDays(1),null,"7")&&detail.Pending.Revision=="7","day query bound to calendar revision");
        Assert(!detail.Accept(new PluginHistoryResult{Sequence=detail.Pending.Sequence,Status="stale"})&&
            detail.Result==null&&detail.Status=="stale","changed calendar revision cannot supply day detail");
        var names=new System.Collections.Generic.Dictionary<string,string>(StringComparer.Ordinal);
        var namePage=new PluginHistoryResult{Rows=new[]{
            new PluginHistoryRow {SeriesId="series-a",Title="Same"},
            new PluginHistoryRow {SeriesId="series-b",Title="Same"},
            new PluginHistoryRow {SeriesId="series-a",Title="Renamed"},
            new PluginHistoryRow {Title="Independent"}}};
        SeriesStatistics.RememberNames(names,namePage);
        Assert(names.Count==2&&names["series-a"]=="Same"&&names["series-b"]=="Same","series identity independent of title");
        string uiDir=Path.Combine(Path.GetTempPath(),"MyDayUi-"+Guid.NewGuid().ToString("N"));
        try {
            DateTime today=new DateTime(2026,12,4);
            var settings=MyDayUiSettings.Load(uiDir,today);
            Assert(settings.Width==560&&settings.CurrentPeriod,"missing settings use defaults");
            period.Restore(settings,today);period.Select(3,today);period.Move(-1,today);
            period.Capture(settings,today);settings.SeriesExpanded=true;settings.CompletedExpanded=true;settings.SkippedExpanded=true;settings.Width=777;
            Assert(settings.Save(uiDir),"settings saved");
            var loaded=MyDayUiSettings.Load(uiDir,today.AddDays(1));
            period.Restore(loaded,today.AddDays(1));
            Assert(period.Mode==3&&period.Anchor.Year==2025&&loaded.SeriesExpanded&&loaded.CompletedExpanded&&loaded.SkippedExpanded&&loaded.Width==777,"historical period and layout roundtrip");
            period.Select(0,today);period.Capture(loaded,today);Assert(loaded.Save(uiDir),"atomic settings replacement");
            period.Restore(MyDayUiSettings.Load(uiDir,today.AddDays(1)),today.AddDays(1));
            Assert(period.Anchor==today.AddDays(1),"current period advances on reopen");
            File.WriteAllText(Path.Combine(uiDir,MyDayUiSettings.FileName),"not json");
            Assert(MyDayUiSettings.Load(uiDir,today).Width==560,"corrupt settings fallback");
            Assert(Directory.GetFiles(uiDir).Length==1,"temporary settings file cleaned");
        } finally {if(Directory.Exists(uiDir))Directory.Delete(uiDir,true);}
        Console.WriteLine("PASS: settings defaults, atomic roundtrip, historical/current anchor and corrupt fallback");
        var auto=MyDayUiSettings.Defaults();
        var schedule=new AutoOpenSchedule();
        DateTime morning=new DateTime(2026,12,4,8,59,0);
        Assert(!schedule.IsDue(auto,morning)&&!auto.AutoOpenEnabled&&auto.AutoOpenMinute==540&&auto.AutoOpenAfterMissedTime==true,"legacy defaults disabled and 09:00");
        auto.AutoOpenEnabled=true;
        Assert(!schedule.IsDue(auto,morning),"not yet due");
        Assert(schedule.IsDue(auto,morning.AddMinutes(1)),"due at selected local minute");
        AutoOpenSchedule.MarkOpened(auto,morning.AddMinutes(1));
        Assert(!schedule.IsDue(auto,morning.AddHours(3)),"only one opening today");
        Assert(!new AutoOpenSchedule().IsDue(auto,morning.AddHours(3)),"restart retains opened day");
        Assert(schedule.IsDue(auto,morning.AddDays(1).AddMinutes(1)),"next local day");
        AutoOpenSchedule.MarkOpened(auto,morning.AddDays(2));
        Assert(!schedule.IsDue(auto,morning.AddDays(2).AddHours(1)),"manual open before due suppresses auto");
        auto.LastOpenedLocalDay=null;auto.AutoOpenAfterMissedTime=false;
        var late=new AutoOpenSchedule();
        Assert(!late.IsDue(auto,morning.AddHours(2))&&!late.IsDue(auto,morning.AddHours(3)),"late launch disabled for whole day");
        Assert(late.IsDue(auto,morning.AddDays(1).AddMinutes(1)),"following day not suppressed");
        var resume=new AutoOpenSchedule();
        Assert(!resume.IsDue(auto,morning)&&resume.IsDue(auto,morning.AddHours(2)),"running scheduler catches up after sleep");
        auto.AutoOpenAfterMissedTime=true;
        Assert(new AutoOpenSchedule().IsDue(auto,morning.AddHours(2)),"late launch allowed");
        auto.AutoOpenMinute=1500;auto.LastOpenedLocalDay="invalid";auto.Normalize(morning.Date);
        Assert(auto.AutoOpenMinute==540&&auto.LastOpenedLocalDay==null,"invalid time and stamp normalized");
        auto.AutoOpenMinute=0;
        Assert(new AutoOpenSchedule().IsDue(auto,morning.Date),"midnight valid");
        string autoDir=Path.Combine(Path.GetTempPath(),"MyDayAuto-"+Guid.NewGuid().ToString("N"));
        try {
            auto.AutoOpenMinute=615;auto.AutoOpenAfterMissedTime=false;
            AutoOpenSchedule.MarkOpened(auto,morning);
            Assert(auto.Save(autoDir),"auto settings saved");
            var reopened=MyDayUiSettings.Load(autoDir,morning.Date);
            Assert(reopened.AutoOpenEnabled&&reopened.AutoOpenMinute==615&&reopened.AutoOpenAfterMissedTime==false&&
                !new AutoOpenSchedule().IsDue(reopened,morning.AddHours(3)),"auto settings and day roundtrip");
        }finally{if(Directory.Exists(autoDir))Directory.Delete(autoDir,true);}
        Console.WriteLine("PASS: daily automatic opening policy, disabled, manual suppression, late launch, resume, restart and settings");
        return 0;
    }
}
