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
}
