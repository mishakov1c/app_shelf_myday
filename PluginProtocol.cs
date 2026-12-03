// Language-independent plugin RPC over a child process's redirected binary streams.
// No listener, network connection, assembly loading or process launch in this layer.
using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace AppShelf
{
    [DataContract]
    internal sealed class PluginCommand
    {
        [DataMember(Name = "id", IsRequired = true)] public string Id { get; set; }
        [DataMember(Name = "label", IsRequired = true)] public string Label { get; set; }
    }

    [DataContract]
    internal sealed class PluginNotice
    {
        [DataMember(Name = "title", IsRequired = true)] public string Title { get; set; }
        [DataMember(Name = "message", IsRequired = true)] public string Message { get; set; }
    }

    // Declarative snapshots only: the host owns layout and renders plain text.
    [DataContract]
    internal sealed class PluginWidget
    {
        [DataMember(Name = "id", IsRequired = true)] public string Id { get; set; }
        [DataMember(Name = "title", IsRequired = true)] public string Title { get; set; }
        [DataMember(Name = "kind", IsRequired = true)] public string Kind { get; set; }
        [DataMember(Name = "elements", IsRequired = true)] public PluginWidgetElement[] Elements { get; set; }
        [DataMember(Name = "layouts", EmitDefaultValue = false)] public PluginWidgetLayout[] Layouts { get; set; }
        [DataMember(Name = "defaultSize", EmitDefaultValue = false)] public string DefaultSize { get; set; }

        internal string PreferredSize { get { return DefaultSize ?? (Kind == "tile" ? "quarter" : "full"); } }
        internal bool SupportsSize(string size)
        {
            return Kind != "indicator" && IsGroupSize(size) &&
                (Layouts == null || Array.Exists(Layouts, delegate(PluginWidgetLayout layout) { return layout.Size == size; }));
        }
        internal static bool IsGroupSize(string size)
        {
            return size == "full" || size == "half-horizontal" || size == "half-vertical" || size == "quarter";
        }
        internal PluginWidget ForSize(string size)
        {
            if (!SupportsSize(size)) throw new ArgumentException("Unsupported widget size.", "size");
            PluginWidgetLayout layout = Layouts == null ? null : Array.Find(Layouts,
                delegate(PluginWidgetLayout item) { return item.Size == size; });
            return new PluginWidget { Id = Id, Title = Title, Kind = size == "quarter" ? "tile" : "card",
                Elements = layout == null ? Elements : layout.Elements };
        }
    }

    [DataContract]
    internal sealed class PluginWidgetLayout
    {
        [DataMember(Name = "size", IsRequired = true)] public string Size { get; set; }
        [DataMember(Name = "elements", IsRequired = true)] public PluginWidgetElement[] Elements { get; set; }
    }

    [DataContract]
    internal sealed class PluginWidgetElement
    {
        [DataMember(Name = "type", IsRequired = true)] public string Type { get; set; }
        [DataMember(Name = "label", IsRequired = true)] public string Label { get; set; }
        [DataMember(Name = "value", EmitDefaultValue = false)] public string Value { get; set; }
        [DataMember(Name = "percent", EmitDefaultValue = false)] public double? Percent { get; set; }
        [DataMember(Name = "commandId", EmitDefaultValue = false)] public string CommandId { get; set; }
    }

    [DataContract]
    internal sealed class PluginReminderSchedule
    {
        [DataMember(Name = "repeat", IsRequired = true)] public string Repeat { get; set; }
        [DataMember(Name = "repeatHours", EmitDefaultValue = false)] public int? RepeatHours { get; set; }
        [DataMember(Name = "repeatWeekdays", EmitDefaultValue = false)] public int? RepeatWeekdays { get; set; }
        [DataMember(Name = "quietStartHour", EmitDefaultValue = false)] public int? QuietStartHour { get; set; }
        [DataMember(Name = "quietEndHour", EmitDefaultValue = false)] public int? QuietEndHour { get; set; }
    }

    // Bounded snapshot of stored occurrences for the current local day.
    // Series editing is explicit; detached occurrences have no editable schedule.
    [DataContract]
    internal sealed class PluginReminderRow
    {
        [DataMember(Name = "id", IsRequired = true)] public string Id { get; set; }
        [DataMember(Name = "title", IsRequired = true)] public string Title { get; set; }
        [DataMember(Name = "dueLocal", IsRequired = true)] public string DueLocal { get; set; }
        [DataMember(Name = "repeat", IsRequired = true)] public string Repeat { get; set; }
        [DataMember(Name = "completed", IsRequired = true)] public bool Completed { get; set; }
        [DataMember(Name = "skipped", EmitDefaultValue = false)] public bool Skipped { get; set; }
        [DataMember(Name = "scheduled", IsRequired = true)] public bool Scheduled { get; set; }
        [DataMember(Name = "schedule", EmitDefaultValue = false)] public PluginReminderSchedule Schedule { get; set; }
        [DataMember(Name = "seriesId", EmitDefaultValue = false)] public string SeriesId { get; set; }
        [DataMember(Name = "projected", EmitDefaultValue = false)] public bool Projected { get; set; }
    }

    [DataContract]
    internal sealed class PluginReminderPage
    {
        internal const int PageSize = 16;
        [DataMember(Name = "revision", IsRequired = true)] public string Revision { get; set; }
        [DataMember(Name = "date", IsRequired = true)] public string Date { get; set; }
        [DataMember(Name = "available", IsRequired = true)] public bool Available { get; set; }
        [DataMember(Name = "supportsSkip", EmitDefaultValue = false)] public bool SupportsSkip { get; set; }
        [DataMember(Name = "offset", IsRequired = true)] public int Offset { get; set; }
        [DataMember(Name = "total", IsRequired = true)] public int Total { get; set; }
        [DataMember(Name = "rows", IsRequired = true)] public PluginReminderRow[] Rows { get; set; }
    }

    internal sealed class PluginReminderSnapshot
    {
        internal string Revision { get; set; }
        internal string Date { get; set; }
        internal bool Available { get; set; }
        internal PluginReminderRow[] Rows { get; set; }

        internal PluginReminderPage Page(int offset)
        {
            if (offset < 0 || offset > Rows.Length) throw new ArgumentOutOfRangeException("offset");
            int count = Math.Min(PluginReminderPage.PageSize, Rows.Length - offset);
            PluginReminderRow[] page = new PluginReminderRow[count];
            Array.Copy(Rows, offset, page, 0, count);
            return new PluginReminderPage { Revision = Revision, Date = Date, Available = Available,
                Offset = offset, Total = Rows.Length, Rows = page };
        }
    }

    [DataContract]
    internal sealed class PluginReminderAction
    {
        [DataMember(Name = "sequence", IsRequired = true)] public int Sequence { get; set; }
        [DataMember(Name = "revision", IsRequired = true)] public string Revision { get; set; }
        [DataMember(Name = "action", IsRequired = true)] public string Action { get; set; }
        [DataMember(Name = "ids", EmitDefaultValue = false)] public string[] Ids { get; set; }
        [DataMember(Name = "title", EmitDefaultValue = false)] public string Title { get; set; }
        [DataMember(Name = "dueLocal", EmitDefaultValue = false)] public string DueLocal { get; set; }
        [DataMember(Name = "schedule", EmitDefaultValue = false)] public PluginReminderSchedule Schedule { get; set; }
    }

    [DataContract]
    internal sealed class PluginReminderResult
    {
        [DataMember(Name = "sequence", IsRequired = true)] public int Sequence { get; set; }
        [DataMember(Name = "status", IsRequired = true)] public string Status { get; set; }
        [DataMember(Name = "createdId", EmitDefaultValue = false)] public string CreatedId { get; set; }
    }

    [DataContract]
    internal sealed class PluginHistoryQuery
    {
        internal const int PageSize=8;
        [DataMember(Name="sequence",IsRequired=true)] public int Sequence { get; set; }
        [DataMember(Name="from",IsRequired=true)] public string From { get; set; }
        [DataMember(Name="until",IsRequired=true)] public string Until { get; set; }
        [DataMember(Name="seriesId",EmitDefaultValue=false)] public string SeriesId { get; set; }
        [DataMember(Name="rowOffset",EmitDefaultValue=false)] public int RowOffset { get; set; }
        [DataMember(Name="seriesOffset",EmitDefaultValue=false)] public int SeriesOffset { get; set; }
        [DataMember(Name="revision",EmitDefaultValue=false)] public string Revision { get; set; }
    }

    [DataContract]
    internal sealed class PluginHistoryCount
    {
        [DataMember(Name="key")] public string Key { get; set; }
        [DataMember(Name="completed")] public long Completed { get; set; }
        [DataMember(Name="skipped")] public long Skipped { get; set; }
    }

    [DataContract]
    internal sealed class PluginHistoryRow
    {
        [DataMember(Name="id")] public string Id { get; set; }
        [DataMember(Name="title")] public string Title { get; set; }
        [DataMember(Name="dueLocal")] public string DueLocal { get; set; }
        [DataMember(Name="originalDueLocal",EmitDefaultValue=false)] public string OriginalDueLocal { get; set; }
        [DataMember(Name="completedLocal",EmitDefaultValue=false)] public string CompletedLocal { get; set; }
        [DataMember(Name="skipReason",EmitDefaultValue=false)] public string SkipReason { get; set; }
        [DataMember(Name="seriesId",EmitDefaultValue=false)] public string SeriesId { get; set; }
        [DataMember(Name="occurrenceRepeat",EmitDefaultValue=false)] public string OccurrenceRepeat { get; set; }
        [DataMember(Name="skipped")] public bool Skipped { get; set; }
    }

    [DataContract]
    internal sealed class PluginHistoryResult
    {
        [DataMember(Name="sequence")] public int Sequence { get; set; }
        [DataMember(Name="status")] public string Status { get; set; }
        [DataMember(Name="revision",EmitDefaultValue=false)] public string Revision { get; set; }
        [DataMember(Name="historyStartedLocal",EmitDefaultValue=false)] public string HistoryStartedLocal { get; set; }
        [DataMember(Name="reconciledUntil",EmitDefaultValue=false)] public string ReconciledUntil { get; set; }
        [DataMember(Name="completed")] public long Completed { get; set; }
        [DataMember(Name="skipped")] public long Skipped { get; set; }
        [DataMember(Name="days",EmitDefaultValue=false)] public PluginHistoryCount[] Days { get; set; }
        [DataMember(Name="series",EmitDefaultValue=false)] public PluginHistoryCount[] Series { get; set; }
        [DataMember(Name="rows",EmitDefaultValue=false)] public PluginHistoryRow[] Rows { get; set; }
        [DataMember(Name="moreRows")] public bool MoreRows { get; set; }
        [DataMember(Name="moreSeries")] public bool MoreSeries { get; set; }
    }

    [DataContract]
    internal sealed class PluginRequest
    {
        [DataMember(Name = "apiVersion", IsRequired = true)] public int ApiVersion { get; set; }
        [DataMember(Name = "id", IsRequired = true)] public int Id { get; set; }
        [DataMember(Name = "method", IsRequired = true)] public string Method { get; set; }
        [DataMember(Name = "pluginId", EmitDefaultValue = false)] public string PluginId { get; set; }
        [DataMember(Name = "pluginVersion", EmitDefaultValue = false)] public string PluginVersion { get; set; }
        [DataMember(Name = "locale", EmitDefaultValue = false)] public string Locale { get; set; }
        [DataMember(Name = "dataDirectory", EmitDefaultValue = false)] public string DataDirectory { get; set; }
        [DataMember(Name = "commandId", EmitDefaultValue = false)] public string CommandId { get; set; }
        [DataMember(Name = "reminderPage", EmitDefaultValue = false)] public PluginReminderPage ReminderPage { get; set; }
        [DataMember(Name = "reminderRevision", EmitDefaultValue = false)] public string ReminderRevision { get; set; }
        [DataMember(Name="historyResult",EmitDefaultValue=false)] public PluginHistoryResult HistoryResult { get; set; }
        [DataMember(Name = "reminderResult", EmitDefaultValue = false)] public PluginReminderResult ReminderResult { get; set; }
    }

    [DataContract]
    internal sealed class PluginResponse
    {
        [DataMember(Name = "apiVersion", IsRequired = true)] public int ApiVersion { get; set; }
        [DataMember(Name = "id", IsRequired = true)] public int Id { get; set; }
        [DataMember(Name = "ok", IsRequired = true)] public bool Ok { get; set; }
        [DataMember(Name = "pluginId", EmitDefaultValue = false)] public string PluginId { get; set; }
        [DataMember(Name = "pluginVersion", EmitDefaultValue = false)] public string PluginVersion { get; set; }
        [DataMember(Name = "commands", EmitDefaultValue = false)] public PluginCommand[] Commands { get; set; }
        [DataMember(Name = "notifications", EmitDefaultValue = false)] public PluginNotice[] Notifications { get; set; }
        [DataMember(Name = "widgets", EmitDefaultValue = false)] public PluginWidget[] Widgets { get; set; }
        [DataMember(Name = "error", EmitDefaultValue = false)] public string Error { get; set; }
        [DataMember(Name = "reminderRevision", EmitDefaultValue = false)] public string ReminderRevision { get; set; }
        [DataMember(Name="historyQuery",EmitDefaultValue=false)] public PluginHistoryQuery HistoryQuery { get; set; }
        [DataMember(Name = "reminderAction", EmitDefaultValue = false)] public PluginReminderAction ReminderAction { get; set; }
    }

    internal static class PluginFrame
    {
        internal const int MaxPayload = 64 * 1024;
        private static readonly UTF8Encoding StrictUtf8 = new UTF8Encoding(false, true);

        private static void ReadExact(Stream stream, byte[] bytes)
        {
            int offset = 0;
            while (offset < bytes.Length)
            {
                int read = stream.Read(bytes, offset, bytes.Length - offset);
                if (read <= 0) throw new EndOfStreamException("Plugin connection closed.");
                offset += read;
            }
        }

        internal static T Read<T>(Stream stream) where T : class
        {
            byte[] header = new byte[4];
            ReadExact(stream, header);
            uint size = (uint)header[0] | ((uint)header[1] << 8) |
                ((uint)header[2] << 16) | ((uint)header[3] << 24);
            if (size == 0 || size > MaxPayload) throw new InvalidDataException("Invalid plugin frame length.");
            byte[] payload = new byte[(int)size];
            ReadExact(stream, payload);
            try
            {
                string json = StrictUtf8.GetString(payload).Trim();
                if (json.Length < 2 || json[0] != '{' || json[json.Length - 1] != '}')
                    throw new InvalidDataException("Plugin frame must be a JSON object.");
                using (MemoryStream input = new MemoryStream(payload, false))
                {
                    T value = (T)new DataContractJsonSerializer(typeof(T)).ReadObject(input);
                    if (value == null) throw new InvalidDataException("Empty plugin message.");
                    return value;
                }
            }
            catch (DecoderFallbackException error) { throw new InvalidDataException("Invalid plugin UTF-8.", error); }
            catch (SerializationException error) { throw new InvalidDataException("Invalid plugin JSON.", error); }
        }

        internal static void Write<T>(Stream stream, T message) where T : class
        {
            byte[] payload;
            using (MemoryStream output = new MemoryStream())
            {
                new DataContractJsonSerializer(typeof(T)).WriteObject(output, message);
                if (output.Length == 0 || output.Length > MaxPayload)
                    throw new InvalidDataException("Invalid outgoing plugin frame length.");
                payload = output.ToArray();
            }
            int size = payload.Length;
            byte[] header = { (byte)size, (byte)(size >> 8), (byte)(size >> 16), (byte)(size >> 24) };
            stream.Write(header, 0, header.Length);
            stream.Write(payload, 0, payload.Length);
            stream.Flush();
        }
    }

}
