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
        return 0;
    }
}
