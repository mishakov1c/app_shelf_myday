using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using AppShelf;

namespace AppShelf.MyDay
{
    internal sealed class DayState
    {
        private readonly List<PluginReminderRow> staging = new List<PluginReminderRow>();
        private readonly HashSet<string> ids = new HashSet<string>(StringComparer.Ordinal);
        private string stagedRevision, stagedDate;
        private int total, sequence;
        private bool stagedAvailable, stagedSupportsSkip, syncing, awaitingSnapshot;
        internal PluginReminderRow[] Rows = new PluginReminderRow[0];
        internal string Revision, Date, Status;
        internal bool Available, SupportsSkip;
        internal PluginReminderAction Pending;
        internal bool Ready { get { return Available && !syncing && !awaitingSnapshot && Pending == null &&
            Date == DateTime.Now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture); } }

        internal bool Accept(PluginReminderPage page)
        {
            if (page == null || String.IsNullOrEmpty(page.Revision) || page.Rows == null ||
                page.Total < 0 || page.Offset < 0 || page.Offset > page.Total ||
                page.Rows.Length != Math.Min(16, page.Total-page.Offset) ||
                (!page.Available && page.Total != 0))
                throw new InvalidDataException("Invalid reminder page.");
            DateTime day;
            if (!DateTime.TryParseExact(page.Date,"yyyy-MM-dd",CultureInfo.InvariantCulture,DateTimeStyles.None,out day))
                throw new InvalidDataException("Invalid reminder date.");
            if (page.Offset == 0)
            {
                staging.Clear(); ids.Clear(); stagedRevision=page.Revision; stagedDate=page.Date;
                total=page.Total; stagedAvailable=page.Available; stagedSupportsSkip=page.SupportsSkip; syncing=true;
            }
            if (!syncing || stagedRevision!=page.Revision || stagedDate!=page.Date ||
                stagedAvailable!=page.Available || stagedSupportsSkip!=page.SupportsSkip || total!=page.Total || staging.Count!=page.Offset)
                throw new InvalidDataException("Inconsistent reminder page.");
            foreach (PluginReminderRow row in page.Rows)
            {
                if (row==null || (row.Skipped && (row.Completed || row.Scheduled || row.Projected || !page.SupportsSkip)) || String.IsNullOrWhiteSpace(row.Id) || !ids.Add(row.Id))
                    throw new InvalidDataException("Invalid reminder identity.");
                staging.Add(row);
            }
            if (staging.Count != total) return false;
            Rows=staging.ToArray(); Revision=stagedRevision; Date=stagedDate; Available=stagedAvailable; SupportsSkip=stagedSupportsSkip;
            syncing=false; awaitingSnapshot=false; return true;
        }

        internal bool HasOtherSeriesTasksToday(PluginReminderRow selected)
        {
            if (!SupportsSkip || selected==null || selected.Completed || selected.Skipped || String.IsNullOrEmpty(selected.SeriesId)) return false;
            return Array.Exists(Rows, delegate(PluginReminderRow row) {
                return row.Id!=selected.Id && row.SeriesId==selected.SeriesId && !row.Completed && !row.Skipped;
            });
        }

        internal bool Queue(PluginReminderAction action)
        {
            if (!Ready || action==null || (!SupportsSkip && (action.Action=="skip" || action.Action=="skipDay"))) return false;
            action.Sequence=checked(++sequence); action.Revision=Revision; Pending=action; Status=null;
            return true;
        }

        internal PluginReminderAction Poll(string revision, PluginReminderResult result)
        {
            if (Pending!=null && result!=null && result.Sequence==Pending.Sequence)
            {
                Status=result.Status; Pending=null;
                awaitingSnapshot=revision!=Revision || result.Status=="stale" || result.Status=="ok";
                // The host polls only after acknowledging a complete snapshot. Its current
                // revision therefore also confirms a no-op or already delivered new snapshot.
                if (!syncing && revision==Revision) awaitingSnapshot=false;
            }
            if (Pending!=null) return Pending;
            return null;
        }
    }

    [System.Runtime.Serialization.DataContract]
    internal sealed class MyDayUiSettings
    {
        internal const string FileName="myday-ui.json";
        [System.Runtime.Serialization.DataMember] public int Mode;
        [System.Runtime.Serialization.DataMember] public string Anchor;
        [System.Runtime.Serialization.DataMember] public bool CurrentPeriod;
        [System.Runtime.Serialization.DataMember] public bool SeriesExpanded;
        [System.Runtime.Serialization.DataMember] public bool CompletedExpanded;
        [System.Runtime.Serialization.DataMember] public bool SkippedExpanded;
        [System.Runtime.Serialization.DataMember] public double Width;
        [System.Runtime.Serialization.DataMember] public double Height;
        // Nullable settings distinguish missing legacy fields from explicit choices.
        [System.Runtime.Serialization.DataMember(EmitDefaultValue=false)] public bool AutoOpenEnabled;
        [System.Runtime.Serialization.DataMember(EmitDefaultValue=false)] public int? AutoOpenMinute;
        [System.Runtime.Serialization.DataMember(EmitDefaultValue=false)] public bool? AutoOpenAfterMissedTime;
        [System.Runtime.Serialization.DataMember(EmitDefaultValue=false)] public string LastOpenedLocalDay;

        internal static MyDayUiSettings Defaults()
        {
            return new MyDayUiSettings{CurrentPeriod=true,Width=560,Height=620,AutoOpenEnabled=false,AutoOpenMinute=540,AutoOpenAfterMissedTime=true};
        }

        internal void Normalize(DateTime today)
        {
            DateTime anchor;
            if(Mode<0||Mode>3)Mode=0;
            if(CurrentPeriod||!HistoryState.Date(Anchor,out anchor)||anchor.Year<1900||anchor>today.Date){
                CurrentPeriod=true;Anchor=today.ToString("yyyy-MM-dd",CultureInfo.InvariantCulture);
            }
            Width=Dimension(Width,380,560);
            Height=Dimension(Height,320,620);
            if(!AutoOpenMinute.HasValue||AutoOpenMinute.Value<0||AutoOpenMinute.Value>=1440)AutoOpenMinute=540;
            if(!AutoOpenAfterMissedTime.HasValue)AutoOpenAfterMissedTime=true;
            DateTime opened;
            if(!HistoryState.Date(LastOpenedLocalDay,out opened)||opened.Date>today.Date)LastOpenedLocalDay=null;
        }

        private static double Dimension(double value,double minimum,double fallback)
        {
            return Double.IsNaN(value)||Double.IsInfinity(value)||value<minimum||value>8192?fallback:value;
        }

        internal static MyDayUiSettings Load(string directory,DateTime today)
        {
            MyDayUiSettings value=null;
            try {
                string path=Path.Combine(directory,FileName);
                if(File.Exists(path)){
                    using(FileStream stream=File.OpenRead(path)){
                        if(stream.Length>0&&stream.Length<=16384)value=(MyDayUiSettings)
                            new System.Runtime.Serialization.Json.DataContractJsonSerializer(typeof(MyDayUiSettings)).ReadObject(stream);
                    }
                }
            } catch(IOException){} catch(UnauthorizedAccessException){} catch(System.Runtime.Serialization.SerializationException){}
              catch(System.Xml.XmlException){} catch(ArgumentException){}
            if(value==null)value=Defaults();
            value.Normalize(today);return value;
        }

        internal bool Save(string directory)
        {
            string temp=null;
            try {
                Directory.CreateDirectory(directory);
                string path=Path.Combine(directory,FileName);
                temp=path+"."+Guid.NewGuid().ToString("N")+".tmp";
                using(FileStream stream=new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None)){
                    new System.Runtime.Serialization.Json.DataContractJsonSerializer(typeof(MyDayUiSettings)).WriteObject(stream,this);
                    stream.Flush(true);
                }
                if(File.Exists(path))File.Replace(temp,path,null);
                else File.Move(temp,path);
                return true;
            } catch(IOException){return false;} catch(UnauthorizedAccessException){return false;}
              catch(System.Runtime.Serialization.SerializationException){return false;} catch(ArgumentException){return false;}
            finally {if(temp!=null)try{File.Delete(temp);}catch(IOException){}catch(UnauthorizedAccessException){}}
        }
    }

    // Pure scheduling policy. Call only while the background plugin is running.
    // A first observation after the scheduled minute is a missed time; an
    // already running scheduler may catch up after sleep without waking the PC.
    internal sealed class AutoOpenSchedule
    {
        private DateTime? observedDay;
        private int observedMinute=-1;
        private bool suppressed;
        internal bool IsDue(MyDayUiSettings settings,DateTime now)
        {
            if(settings==null)throw new ArgumentNullException("settings");
            settings.Normalize(now.Date);
            int minute=now.Hour*60+now.Minute;
            int due=settings.AutoOpenMinute.Value;
            if(!settings.AutoOpenEnabled){
                observedDay=null;observedMinute=-1;suppressed=false;return false;
            }
            if(observedDay!=now.Date||observedMinute!=due){
                observedDay=now.Date;observedMinute=due;
                suppressed=minute>due&&!settings.AutoOpenAfterMissedTime.Value;
            }
            return !suppressed&&minute>=due&&settings.LastOpenedLocalDay!=DayKey(now);
        }
        internal static void MarkOpened(MyDayUiSettings settings,DateTime now)
        {
            if(settings==null)throw new ArgumentNullException("settings");
            settings.LastOpenedLocalDay=DayKey(now);
        }
        private static string DayKey(DateTime now)
        {
            return now.ToString("yyyy-MM-dd",CultureInfo.InvariantCulture);
        }
    }

    internal sealed class StatisticsPeriod
    {
        internal int Mode { get; private set; } // 0: seven days; 1: calendar month; 2: three calendar months; 3: calendar year
        internal DateTime Anchor { get; private set; }
        internal DateTime From { get { return Mode==0?Anchor.AddDays(-6):Mode==3?new DateTime(Anchor.Year,1,1):new DateTime(Anchor.Year,Anchor.Month,1).AddMonths(Mode==2?-2:0); } }
        internal DateTime Until { get { return Mode==0?Anchor.AddDays(1):Mode==3?new DateTime(Anchor.Year+1,1,1):new DateTime(Anchor.Year,Anchor.Month,1).AddMonths(1); } }
        internal StatisticsPeriod(DateTime today) { Anchor=today.Date; }
        internal void Select(int mode,DateTime today)
        {
            if(mode<0||mode>3)throw new ArgumentOutOfRangeException("mode");
            Mode=mode; Anchor=today.Date;
        }
        internal void Restore(MyDayUiSettings settings,DateTime today)
        {
            settings.Normalize(today);Mode=settings.Mode;
            DateTime anchor;
            Anchor=settings.CurrentPeriod||!HistoryState.Date(settings.Anchor,out anchor)?today.Date:anchor;
        }
        internal void Capture(MyDayUiSettings settings,DateTime today)
        {
            settings.Mode=Mode;settings.Anchor=Anchor.ToString("yyyy-MM-dd",CultureInfo.InvariantCulture);
            settings.CurrentPeriod=!CanMoveNext(today);
        }
        internal bool CanMovePrevious { get { return From.Year>1900; } }
        internal bool CanMoveNext(DateTime today)
        {
            return Mode==0?Anchor<today.Date: Mode==3?Anchor.Year<today.Year: new DateTime(Anchor.Year,Anchor.Month,1)<new DateTime(today.Year,today.Month,1);
        }
        internal void Move(int direction,DateTime today)
        {
            if(direction!=-1&&direction!=1)throw new ArgumentOutOfRangeException("direction");
            if((direction>0&&!CanMoveNext(today))||(direction<0&&!CanMovePrevious))return;
            DateTime next=Mode==0?Anchor.AddDays(direction*7):Anchor.AddMonths(direction*(Mode==3?12:Mode==2?3:1));
            Anchor=next>today.Date?today.Date:next;
        }
        internal string Label(CultureInfo culture)
        {
            return From.ToString("dd MMM yyyy",culture)+" — "+Until.AddDays(-1).ToString("dd MMM yyyy",culture);
        }
    }

    internal static class ActivityCalendar
    {
        internal static int Weekday(DateTime day) { return ((int)day.DayOfWeek+6)%7; }
        internal static int Column(DateTime first,DateTime day)
        {
            return ((day.Date-first.Date).Days+Weekday(first))/7;
        }
        internal static int Columns(int year)
        {
            return Column(new DateTime(year,1,1),new DateTime(year,12,31))+1;
        }
        // Future, incomplete with no known rows, covered empty, and four
        // completion bands. An incomplete day with rows keeps its known band.
        internal static int Band(PluginHistoryResult result,DateTime day,DateTime today,long done,long skipped)
        {
            if(day.Date>today.Date)return -3;
            if(done+skipped==0)return HistoryState.Covered(result,day)?-1:-2;
            double ratio=(double)done/(done+skipped);
            return ratio==0?0:ratio<0.5?1:ratio<1?2:3;
        }
    }

    internal static class SeriesStatistics
    {
        // Names are presentation only; IDs remain the grouping key.
        internal static void RememberNames(Dictionary<string,string> names,PluginHistoryResult page)
        {
            if(page==null||page.Rows==null)return;
            foreach(var row in page.Rows)
                if(row.SeriesId!=null&&!names.ContainsKey(row.SeriesId))names.Add(row.SeriesId,row.Title);
        }
    }

    // One explicit request at a time. Never merge pages from different revisions.
    // Overview, calendar and day-detail views can use separate instances later.
    internal sealed class HistoryState
    {
        private int sequence;
        internal PluginHistoryQuery Pending { get; private set; }
        internal PluginHistoryResult Result { get; private set; }
        internal string Status { get; private set; }
        internal static bool Date(string value,out DateTime date)
        {
            return DateTime.TryParseExact(value,"yyyy-MM-dd",CultureInfo.InvariantCulture,DateTimeStyles.None,out date);
        }
        private static string Day(DateTime date) {return date.ToString("yyyy-MM-dd",CultureInfo.InvariantCulture);}
        internal bool Begin(DateTime from,DateTime until,string seriesId=null,string revision=null)
        {
            if(Pending!=null || from.TimeOfDay!=TimeSpan.Zero || until.TimeOfDay!=TimeSpan.Zero ||
                until<=from || (until-from).TotalDays>366 ||
                (seriesId!=null&&(String.IsNullOrWhiteSpace(seriesId)||seriesId.Length>128||seriesId.IndexOf('\0')>=0)))return false;
            Result=null; Status="loading";
            Pending=new PluginHistoryQuery {Sequence=checked(++sequence),From=Day(from),Until=Day(until),SeriesId=seriesId,Revision=revision};
            return true;
        }
        private PluginHistoryQuery last;
        internal bool Next(bool rows,bool series)
        {
            if(Pending!=null||Result==null||last==null||(!rows&&!series)||
                (rows&&!Result.MoreRows)||(series&&!Result.MoreSeries))return false;
            Pending=new PluginHistoryQuery {Sequence=checked(++sequence),From=last.From,Until=last.Until,SeriesId=last.SeriesId,
                Revision=Result.Revision,RowOffset=checked(last.RowOffset+(rows?Result.Rows.Length:0)),
                SeriesOffset=checked(last.SeriesOffset+(series?Result.Series.Length:0))};
            Status="loading";return true;
        }
        private static bool Timestamp(string value,out DateTime date)
        {
            return DateTime.TryParseExact(value,"yyyy-MM-dd'T'HH:mm:ss",CultureInfo.InvariantCulture,DateTimeStyles.None,out date);
        }
        private static bool Text(string value,int max)
        {
            return !String.IsNullOrWhiteSpace(value)&&value.Length<=max&&value.IndexOf('\0')<0;
        }
        private static bool Counts(long completed,long skipped)
        {
            return completed>=0&&skipped>=0&&completed<=Int64.MaxValue-skipped;
        }
        internal bool Accept(PluginHistoryResult value)
        {
            if(Pending==null||value==null||value.Sequence!=Pending.Sequence)throw new InvalidDataException("Unexpected history result.");
            if(value.Status=="stale"||value.Status=="unavailable")
            {
                if(value.Rows!=null||value.Series!=null||value.Days!=null||value.Revision!=null)
                    throw new InvalidDataException("Unexpected history data on failure.");
                Status=value.Status;Pending=null;Result=null;last=null;return false;
            }
            long rev;DateTime from,until,coverage,boundary;
            if(value.Status!="ok"||!Int64.TryParse(value.Revision,NumberStyles.None,CultureInfo.InvariantCulture,out rev)||rev<=0||
                rev.ToString(CultureInfo.InvariantCulture)!=value.Revision||
                (Pending.Revision!=null&&Pending.Revision!=value.Revision)||
                !Date(Pending.From,out from)||!Date(Pending.Until,out until)||!Date(value.ReconciledUntil,out coverage)||
                (value.HistoryStartedLocal!=null&&!Timestamp(value.HistoryStartedLocal,out boundary))||
                !Counts(value.Completed,value.Skipped)||value.Days==null||value.Series==null||value.Rows==null||
                value.Days.Length>(until-from).TotalDays||value.Series.Length>PluginHistoryQuery.PageSize||
                value.Rows.Length>PluginHistoryQuery.PageSize||
                (value.MoreRows&&value.Rows.Length!=PluginHistoryQuery.PageSize)||
                (value.MoreSeries&&value.Series.Length!=PluginHistoryQuery.PageSize))
                throw new InvalidDataException("Invalid history page.");
            long completed=0,skipped=0;string previous=null;
            foreach(var day in value.Days)
            {
                DateTime date;
                if(day==null||!Date(day.Key,out date)||date<from||date>=until||
                    (previous!=null&&String.CompareOrdinal(previous,day.Key)>=0)||!Counts(day.Completed,day.Skipped)||
                    day.Completed>value.Completed-completed||day.Skipped>value.Skipped-skipped)
                    throw new InvalidDataException("Invalid daily aggregate.");
                completed+=day.Completed;skipped+=day.Skipped;previous=day.Key;
            }
            if(completed!=value.Completed||skipped!=value.Skipped)throw new InvalidDataException("Inconsistent totals.");
            previous=null;
            foreach(var series in value.Series)
            {
                if(series==null||!Text(series.Key,128)||(previous!=null&&String.CompareOrdinal(previous,series.Key)>=0)||
                    !Counts(series.Completed,series.Skipped)||series.Completed>completed||series.Skipped>skipped||
                    (Pending.SeriesId!=null&&series.Key!=Pending.SeriesId))
                    throw new InvalidDataException("Invalid series aggregate.");
                previous=series.Key;
            }
            var ids=new HashSet<string>(StringComparer.Ordinal);
            string previousDue=null,previousId=null;
            foreach(var row in value.Rows)
            {
                DateTime due,ignored;
                if(row==null||!Text(row.Id,128)||!ids.Add(row.Id)||!Text(row.Title,200)||
                    !Timestamp(row.DueLocal,out due)||due<from||due>=until||
                    (row.SeriesId!=null&&!Text(row.SeriesId,128))||(Pending.SeriesId!=null&&row.SeriesId!=Pending.SeriesId)||
                    (row.OriginalDueLocal!=null&&!Timestamp(row.OriginalDueLocal,out ignored))||
                    (row.CompletedLocal!=null&&(row.Skipped||!Timestamp(row.CompletedLocal,out ignored)))||
                    (row.SkipReason!=null&&(!row.Skipped||(row.SkipReason!="manual"&&row.SkipReason!="dayEnded")))||
                    (previousDue!=null&&(String.CompareOrdinal(previousDue,row.DueLocal)>0||
                    (previousDue==row.DueLocal&&String.CompareOrdinal(previousId,row.Id)>=0))))
                    throw new InvalidDataException("Invalid history row.");
                previousDue=row.DueLocal;previousId=row.Id;
            }
            last=Pending;Pending=null;Result=value;Status="ok";return true;
        }
        internal static double? Percentage(long completed,long skipped)
        {
            if(!Counts(completed,skipped)||completed+skipped==0)return null;
            return 100.0*completed/(completed+skipped);
        }
        internal static bool Covered(PluginHistoryResult result,DateTime day)
        {
            DateTime start,until;
            return result!=null&&Timestamp(result.HistoryStartedLocal,out start)&&Date(result.ReconciledUntil,out until)&&
                day.Date>=start&&day.Date<until;
        }
    }
}
