using E2ReccordingManager.Utilities;
using System.Text;

namespace E2ReccordingManager.Models
{
    public class Recording
    {
        public string Title { get; set; } = string.Empty;
        public string ServiceName { get; set; } = string.Empty;
        public string ServiceReference { get; set; } = string.Empty;
        public string Description { get; set; } = string.Empty;
        public string DescriptionExtended { get; set; } = string.Empty;
        public DateTime RecordingDate { get; set; }
        public int DurationSeconds { get; set; }
        public string FileName { get; set; } = string.Empty;
        public long FileSizeBytes { get; set; }

        public string EITTitle { get; set; } = string.Empty;
        public string EITShortDescription { get; set; } = string.Empty;
        public string EITExtendedDescription { get; set; } = string.Empty;
        public int EITDuration { get; set; }

        /// <summary>The program information as stored by the receiver, or null if there is none.</summary>
        public byte[]? EitBytes { get; private set; }
        public bool HasEITData => EitBytes != null;

        /// <summary>True once the receiver has been asked for program information.</summary>
        public bool EitChecked { get; set; }

        public bool IsLocalFile { get; set; }
        public string? LocalFilePath { get; set; }

        public int EffectiveDurationSeconds => DurationSeconds > 0 ? DurationSeconds : EITDuration;
        public string FormattedSize => FormatSize(FileSizeBytes);
        public string FormattedDate => RecordingDate == DateTime.MinValue ? "-" : $"{RecordingDate:yyyy-MM-dd HH:mm}";

        public string FormattedDuration
        {
            get
            {
                var ts = TimeSpan.FromSeconds(EffectiveDurationSeconds);
                if (ts == TimeSpan.Zero)
                    return "-";
                return ts.TotalHours >= 1
                    ? $"{(int)ts.TotalHours}h {ts.Minutes}m"
                    : $"{ts.Minutes}m {ts.Seconds}s";
            }
        }

        public void ApplyEit(byte[]? data)
        {
            var info = EITParser.ParseEIT(data);
            if (info == null) return;

            EitBytes = data;
            EITTitle = info.Title;
            EITShortDescription = info.ShortDescription;
            EITExtendedDescription = info.ExtendedDescription;
            EITDuration = info.DurationSeconds;

            if (RecordingDate == DateTime.MinValue)
            {
                RecordingDate = info.StartTime;
            }
        }

        public string GetToolTip()
        {
            return !HasEITData ? string.Empty : string.Join("\n\n",
                new[] { EITTitle, EITShortDescription, EITExtendedDescription }.Where(s => s.Length > 0));
        }

        public string GetDetails()
        {
            var text = new StringBuilder();
            text.AppendLine($"Title: {Title}");
            if (ServiceName.Length > 0) text.AppendLine($"Channel: {ServiceName}");
            text.AppendLine($"Date: {FormattedDate}");
            text.AppendLine($"Duration: {FormattedDuration}");
            text.AppendLine($"Size: {FormattedSize}");
            text.AppendLine($"File: {(IsLocalFile ? LocalFilePath : FileName)}");

            var program = HasEITData
                ? new[] { "--- EPG Information ---", EITTitle, EITShortDescription, EITExtendedDescription }
                : new[] { Description, DescriptionExtended };
            foreach (var line in program.Where(s => s.Length > 0))
            {
                text.AppendLine().AppendLine(line);
            }

            return text.ToString().ReplaceLineEndings("\r\n");
        }

        public static string FormatSize(long bytes)
        {
            if (bytes < 1024)
                return $"{bytes} B";
            else if (bytes < 1024 * 1024)
                return $"{bytes / 1024.0:F2} KB";
            else if (bytes < 1024 * 1024 * 1024)
                return $"{bytes / (1024.0 * 1024.0):F2} MB";
            else
                return $"{bytes / (1024.0 * 1024.0 * 1024.0):F2} GB";
        }
    }
}
