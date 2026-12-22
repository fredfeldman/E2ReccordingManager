using E2ReccordingManager.Models;
using System.Globalization;
using System.Text.RegularExpressions;

namespace E2ReccordingManager.Utilities
{
    /// <summary>
    /// Reads recording details from file names and builds file and folder names from them.
    /// </summary>
    public static class RecordingNames
    {
        private const int MaxFileNameLength = 200;
        private const int MaxFolderNameLength = 100;

        /// <summary>
        /// Understands receiver names ("YYYYMMDD HHMM - Channel - Title", with or without the time)
        /// and names produced by this app ("Title - Description", optionally with a date suffix).
        /// </summary>
        public static (string Title, string ServiceName, string Description, DateTime? Date) Parse(string name)
        {
            DateTime? date = null;

            // Suffix added by SafeFile when a name was already taken
            var suffix = Regex.Match(name, @"\s\((\d{4}-\d{2}-\d{2} \d{4})\)(\s\(\d+\))?$");
            if (suffix.Success && TryParseDate(suffix.Groups[1].Value, "yyyy-MM-dd HHmm", out var suffixDate))
            {
                date = suffixDate;
                name = name[..suffix.Index];
            }

            var dated = Regex.Match(name, @"^(\d{8})(?:\s+(\d{4}))?\s+-\s+(.+)$");
            if (dated.Success)
            {
                var hasTime = dated.Groups[2].Success;
                if (TryParseDate(dated.Groups[1].Value + (hasTime ? dated.Groups[2].Value : "0000"), "yyyyMMddHHmm", out var parsed))
                {
                    var rest = dated.Groups[3].Value.Split(" - ", 2, StringSplitOptions.TrimEntries);
                    return rest.Length == 2
                        ? (rest[1], rest[0], string.Empty, parsed)
                        : (rest[0], string.Empty, string.Empty, parsed);
                }
            }

            var parts = name.Split(" - ", 2, StringSplitOptions.TrimEntries);
            if (parts.Length == 2 && parts[0].Length > 0)
            {
                return (parts[0], string.Empty, parts[1], date);
            }

            // No separators: look for a date anywhere in the name
            var title = name;
            var embedded = Regex.Match(name, @"(?<!\d)(\d{4})-?(\d{2})-?(\d{2})(?!\d)");
            if (embedded.Success && TryParseDate(
                embedded.Groups[1].Value + embedded.Groups[2].Value + embedded.Groups[3].Value, "yyyyMMdd", out var embeddedDate))
            {
                date ??= embeddedDate;
                title = name.Remove(embedded.Index, embedded.Length);
            }

            title = Regex.Replace(title.Replace('_', ' '), @"\s+", " ").Trim(' ', '-');
            return (title.Length > 0 ? title : name, string.Empty, string.Empty, date);
        }

        /// <summary>
        /// Builds "Title - Description" from the best information available, keeping the original extension.
        /// </summary>
        public static string BuildFileName(Recording recording)
        {
            var series = FirstNonEmpty(recording.EITTitle, recording.Title, Path.GetFileNameWithoutExtension(recording.FileName));
            var description = recording.HasEITData
                ? FirstNonEmpty(recording.EITExtendedDescription, recording.EITShortDescription)
                : FirstNonEmpty(recording.DescriptionExtended, recording.Description);

            var name = description.Length == 0 ? series : $"{series} - {description}";
            name = Sanitize(RemoveSeasonEpisode(name), MaxFileNameLength);
            return name + Path.GetExtension(recording.FileName);
        }

        /// <summary>
        /// The folder an MP4 belongs in when organizing by series.
        /// </summary>
        public static string GetSeriesFolder(string fileNameWithoutExtension)
        {
            var title = Parse(fileNameWithoutExtension).Title.Split(" - ", 2)[0];

            // "Show S01E02 Episode name" belongs in "Show"
            title = Regex.Replace(title, @"[\s.]+S\d{1,2}E\d{1,3}\b.*$", string.Empty, RegexOptions.IgnoreCase);

            // Windows drops trailing dots from folder names
            var folder = Sanitize(RemoveSeasonEpisode(title), MaxFolderNameLength).TrimEnd('.', ' ');
            return folder.Length > 0 ? folder : "Unknown Series";
        }

        private static bool TryParseDate(string text, string format, out DateTime date)
        {
            return DateTime.TryParseExact(text, format, CultureInfo.InvariantCulture, DateTimeStyles.None, out date);
        }

        private static string FirstNonEmpty(params string[] values)
        {
            return values.FirstOrDefault(v => !string.IsNullOrWhiteSpace(v)) ?? string.Empty;
        }

        private static string RemoveSeasonEpisode(string text)
        {
            var patterns = new[]
            {
                @"\s*[,\.\-_]\s*Season\s+\d+\s*,?\s*Episode\s+\d+\s*$",  // , Season 3, Episode 1
                @"\s*[,\.\-_]\s*S\d+E\d+\s*$",                            // -S03E01
                @"\s*[,\.\-_]\s*Season\s+\d+\s*$",                        // -Season 3
                @"\s*[,\.\-_]\s*Episode\s+\d+\s*$",                       // -Episode 1
                @"\s*[,\.\-_]\s*Ep\.\s*\d+\s*$",                          // -Ep. 1
                @"\s*\(\d+x\d+\)\s*$",                                    // (3x1)
            };

            foreach (var pattern in patterns)
            {
                text = Regex.Replace(text, pattern, string.Empty, RegexOptions.IgnoreCase);
            }

            return text.Trim();
        }

        private static string Sanitize(string name, int maxLength)
        {
            // Line breaks become spaces; other characters Windows does not allow become underscores
            name = Regex.Replace(name, @"\s+", " ").Trim();
            foreach (char c in Path.GetInvalidFileNameChars())
            {
                name = name.Replace(c, '_');
            }

            return name.Length > maxLength ? name[..maxLength].TrimEnd() : name;
        }
    }
}
