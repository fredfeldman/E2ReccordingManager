using System.Text;

namespace E2ReccordingManager.Utilities
{
    /// <summary>
    /// Parser for Enigma2 EIT (Event Information Table) files, which hold the program
    /// information for a recording: a 12-byte event header followed by DVB descriptors.
    /// </summary>
    public static class EITParser
    {
        private const int HeaderLength = 12;
        private const byte ShortEventDescriptor = 0x4D;
        private const byte ExtendedEventDescriptor = 0x4E;

        public class EITData
        {
            public string Title { get; set; } = string.Empty;
            public string ShortDescription { get; set; } = string.Empty;
            public string ExtendedDescription { get; set; } = string.Empty;
            public DateTime StartTime { get; set; }
            public int DurationSeconds { get; set; }
        }

        static EITParser()
        {
            Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        }

        /// <summary>
        /// Returns null if the data does not contain a program title.
        /// </summary>
        public static EITData? ParseEIT(byte[]? data)
        {
            if (data == null || data.Length < HeaderLength)
            {
                return null;
            }

            var result = ParseDescriptors(data, HeaderLength);
            if (result != null)
            {
                ReadHeader(data, result);
                return result;
            }

            // Unusual header: look for the first descriptor that can be read
            for (int offset = 0; offset < data.Length - 10; offset++)
            {
                if (data[offset] == ShortEventDescriptor && ParseDescriptors(data, offset) is { } found)
                {
                    return found;
                }
            }

            return null;
        }

        private static EITData? ParseDescriptors(byte[] data, int offset)
        {
            EITData? result = null;
            var extendedText = new List<byte>();
            string? extendedLanguage = null;

            while (offset + 2 <= data.Length)
            {
                byte tag = data[offset];
                int length = data[offset + 1];
                offset += 2;
                if (offset + length > data.Length)
                {
                    break;
                }

                var body = data.AsSpan(offset, length);
                offset += length;

                if (tag == ShortEventDescriptor && result == null)
                {
                    // Language (3), title length, title, text length, text
                    if (length < 5 || 4 + body[3] >= length) continue;
                    var title = DecodeText(body.Slice(4, body[3]));
                    var rest = body[(4 + body[3])..];
                    var text = rest.Length > rest[0] ? DecodeText(rest.Slice(1, rest[0])) : string.Empty;

                    if (title.Length > 0)
                    {
                        result = new EITData { Title = title, ShortDescription = text };
                    }
                }
                else if (tag == ExtendedEventDescriptor && length >= 6)
                {
                    // Number (1), language (3), items length, items, text length, text.
                    // Long texts are split over several descriptors.
                    var language = Encoding.ASCII.GetString(body.Slice(1, 3));
                    extendedLanguage ??= language;
                    int textStart = 5 + body[4];
                    if (language != extendedLanguage || textStart >= length || textStart + 1 + body[textStart] > length) continue;

                    var part = body.Slice(textStart + 1, body[textStart]);
                    int marker = CharsetMarkerLength(part);
                    if (extendedText.Count > 0 && marker > 0 && extendedText[0] == part[0])
                    {
                        part = part[marker..];
                    }
                    extendedText.AddRange(part);
                }
            }

            if (result != null)
            {
                result.ExtendedDescription = DecodeText(extendedText.ToArray());
            }
            return result;
        }

        /// <summary>
        /// Start time is a modified Julian date plus BCD time in UTC; duration is BCD.
        /// </summary>
        private static void ReadHeader(byte[] data, EITData result)
        {
            if (TryReadBcdTime(data, 7, out int duration))
            {
                result.DurationSeconds = duration;
            }

            int julianDate = (data[2] << 8) | data[3];
            if (julianDate is > 0 and < 0xFFFF && TryReadBcdTime(data, 4, out int time))
            {
                result.StartTime = new DateTime(1858, 11, 17, 0, 0, 0, DateTimeKind.Utc)
                    .AddDays(julianDate).AddSeconds(time).ToLocalTime();
            }
        }

        private static bool TryReadBcdTime(byte[] data, int offset, out int seconds)
        {
            seconds = 0;
            for (int i = 0; i < 3; i++)
            {
                int high = data[offset + i] >> 4, low = data[offset + i] & 0x0F;
                if (high > 9 || low > 9) return false;
                seconds = seconds * 60 + high * 10 + low;
            }
            return true;
        }

        private static int CharsetMarkerLength(ReadOnlySpan<byte> text)
        {
            if (text.Length == 0 || text[0] >= 0x20) return 0;
            return text[0] switch { 0x10 => Math.Min(3, text.Length), 0x1F => Math.Min(2, text.Length), _ => 1 };
        }

        /// <summary>
        /// Decodes DVB text (EN 300 468 annex A): an optional leading marker selects the character set.
        /// </summary>
        private static string DecodeText(ReadOnlySpan<byte> text)
        {
            var content = text[CharsetMarkerLength(text)..];
            string? charset = text.Length == 0 ? null : text[0] switch
            {
                0x01 => "iso-8859-5",
                0x02 => "iso-8859-6",
                0x03 => "iso-8859-7",
                0x04 => "iso-8859-8",
                0x05 => "iso-8859-9",
                0x07 => "windows-874",
                0x09 => "iso-8859-13",
                0x0B => "iso-8859-15",
                0x10 when text.Length >= 3 => $"iso-8859-{text[2]}",
                0x11 => "utf-16BE",
                0x13 => "gb2312",
                0x14 => "big5",
                0x15 => "utf-8",
                _ => null
            };

            if (charset != null)
            {
                try
                {
                    return Clean(Encoding.GetEncoding(charset).GetString(content));
                }
                catch (ArgumentException)
                {
                    // Character set not supported by .NET
                }
            }

            return Clean(DecodeUnmarked(content));
        }

        /// <summary>
        /// Text without a marker should be ISO 6937, but receivers and broadcasters also use UTF-8 and Latin-1.
        /// </summary>
        private static string DecodeUnmarked(ReadOnlySpan<byte> text)
        {
            try
            {
                return new UTF8Encoding(false, throwOnInvalidBytes: true).GetString(text);
            }
            catch (DecoderFallbackException)
            {
                // Not UTF-8
            }

            // ISO 6937 writes an accent before its letter
            const string accents = "\u0300\u0301\u0302\u0303\u0304\u0306\u0307\u0308\0\u030A\u0327\0\u030B\u0328\u030C";
            var result = new StringBuilder();
            for (int i = 0; i < text.Length; i++)
            {
                if (text[i] is >= 0xC1 and <= 0xCF && i + 1 < text.Length && char.IsAsciiLetter((char)text[i + 1]))
                {
                    char accent = accents[text[i] - 0xC1];
                    var combined = accent == '\0' ? "" : $"{(char)text[i + 1]}{accent}".Normalize(NormalizationForm.FormC);
                    if (combined.Length == 1)
                    {
                        result.Append(combined);
                        i++;
                        continue;
                    }
                }
                result.Append((char)text[i]);
            }
            return result.ToString();
        }

        private static string Clean(string input)
        {
            var cleaned = new StringBuilder();
            foreach (char c in input)
            {
                if (c is '\n' or '\u008A' or '\uE08A') // DVB line break
                {
                    cleaned.Append('\n');
                }
                else if (!char.IsControl(c) && c is not (>= '\uE080' and <= '\uE09F'))
                {
                    cleaned.Append(c);
                }
            }
            return cleaned.ToString().Trim();
        }
    }
}
