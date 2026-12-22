using E2ReccordingManager.Models;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Text.RegularExpressions;

namespace E2ReccordingManager.Utilities
{
    /// <summary>
    /// Runs FFmpeg to check its capabilities and convert recordings.
    /// </summary>
    public static class FFmpegTool
    {
        /// <summary>
        /// Returns the FFmpeg version line. Throws if FFmpeg cannot be run.
        /// </summary>
        public static async Task<string> GetVersionAsync(string ffmpegPath)
        {
            string? firstLine = null;
            var exitCode = await RunAsync(ffmpegPath, "-version", readStandardOutput: true, line => firstLine ??= line, CancellationToken.None);
            return exitCode == 0 && firstLine != null
                ? firstLine
                : throw new IOException($"'{ffmpegPath}' did not run correctly.");
        }

        /// <summary>
        /// Checks that NVENC works on this computer by encoding one frame.
        /// </summary>
        public static async Task<bool> CanUseNvencAsync(string ffmpegPath)
        {
            try
            {
                return await RunAsync(ffmpegPath,
                    "-hide_banner -nostdin -f lavfi -i color=s=256x256:d=0.1 -frames:v 1 -c:v h264_nvenc -f null -",
                    readStandardOutput: false, _ => { }, CancellationToken.None) == 0;
            }
            catch (IOException)
            {
                return false;
            }
        }

        /// <summary>
        /// Converts a .ts file to an .mp4 next to it. An existing MP4 is only replaced on success.
        /// Throws with FFmpeg's own explanation on failure; canceling stops FFmpeg.
        /// </summary>
        public static async Task<string> ConvertAsync(string tsPath, AppSettings settings, bool useNvenc,
            Action<int, string> progress, CancellationToken cancellationToken)
        {
            if (!File.Exists(tsPath))
            {
                throw new FileNotFoundException("The file no longer exists.");
            }

            var mp4Path = Path.ChangeExtension(tsPath, ".mp4");
            var tempPath = SafeFile.PartPath(mp4Path);
            var duration = TimeSpan.Zero;
            var lastUpdate = Stopwatch.StartNew();
            var recentLines = new Queue<string>();

            void OnLine(string line)
            {
                if (duration == TimeSpan.Zero && TryReadTime(line, "Duration: ", out var total))
                {
                    duration = total;
                }
                else if (TryReadTime(line, "time=", out var position))
                {
                    if (duration > TimeSpan.Zero && lastUpdate.ElapsedMilliseconds > 250)
                    {
                        var percent = (int)Math.Clamp(position / duration * 100, 0, 100);
                        progress(percent, $"{position:hh\\:mm\\:ss} / {duration:hh\\:mm\\:ss}");
                        lastUpdate.Restart();
                    }
                }
                else if (!string.IsNullOrWhiteSpace(line))
                {
                    recentLines.Enqueue(line);
                    if (recentLines.Count > 20) recentLines.Dequeue();
                }
            }

            try
            {
                var exitCode = await RunAsync(settings.FFmpegPath, BuildArguments(tsPath, tempPath, settings, useNvenc),
                    readStandardOutput: false, OnLine, cancellationToken);
                cancellationToken.ThrowIfCancellationRequested();

                var output = new FileInfo(tempPath);
                if (exitCode != 0 || !output.Exists || output.Length == 0)
                {
                    throw new IOException(FindReason(recentLines, exitCode));
                }

                File.Move(tempPath, mp4Path, overwrite: true);
                return mp4Path;
            }
            catch
            {
                SafeFile.TryDelete(tempPath);
                throw;
            }
        }

        private static string BuildArguments(string inputPath, string outputPath, AppSettings settings, bool useNvenc)
        {
            var quality = settings.GetQualityCQ();
            var video = useNvenc
                ? $"-c:v h264_nvenc -preset {settings.GetPresetName()} -cq {quality} -b:v 0"
                : $"-c:v libx264 -preset medium -crf {quality}";

            // The bitrate limit has no effect in libx264 without a buffer size
            return $"-hide_banner -nostdin -i \"{inputPath}\" {video} " +
                   $"-maxrate {settings.MaxBitrateMbps}M -bufsize {settings.MaxBitrateMbps * 2}M " +
                   $"-c:a copy -movflags +faststart -f mp4 -y \"{outputPath}\"";
        }

        private static async Task<int> RunAsync(string ffmpegPath, string arguments, bool readStandardOutput,
            Action<string> onLine, CancellationToken cancellationToken)
        {
            using var process = new Process
            {
                StartInfo = new ProcessStartInfo
                {
                    FileName = ffmpegPath,
                    Arguments = arguments,
                    UseShellExecute = false,
                    RedirectStandardOutput = readStandardOutput,
                    RedirectStandardError = !readStandardOutput,
                    CreateNoWindow = true
                }
            };

            try
            {
                process.Start();
            }
            catch (Exception ex) when (ex is Win32Exception or InvalidOperationException)
            {
                throw new IOException($"FFmpeg could not be started from '{ffmpegPath}'. Check the path in Settings.", ex);
            }

            using var registration = cancellationToken.Register(() =>
            {
                try
                {
                    process.Kill(entireProcessTree: true);
                }
                catch (Exception ex) when (ex is Win32Exception or InvalidOperationException)
                {
                    // Already finished
                }
            });

            var reader = readStandardOutput ? process.StandardOutput : process.StandardError;
            while (await reader.ReadLineAsync(CancellationToken.None) is { } line)
            {
                onLine(line);
            }

            await process.WaitForExitAsync(CancellationToken.None);
            return process.ExitCode;
        }

        private static bool TryReadTime(string line, string prefix, out TimeSpan time)
        {
            var match = Regex.Match(line, Regex.Escape(prefix) + @"(\d+:\d{2}:\d{2})");
            time = TimeSpan.Zero;
            return match.Success && TimeSpan.TryParse(match.Groups[1].Value, CultureInfo.InvariantCulture, out time);
        }

        private static string FindReason(IEnumerable<string> lines, int exitCode)
        {
            var reason = lines.LastOrDefault(l => Regex.IsMatch(l, "error|invalid|no such|failed|cannot|could not|unknown|unsupported|denied|no space", RegexOptions.IgnoreCase))
                ?? lines.LastOrDefault();

            return reason == null
                ? $"FFmpeg stopped with code {exitCode}."
                : "FFmpeg: " + Regex.Replace(reason, @"^(\[[^\]]*\]\s*)+", "").Trim();
        }
    }
}
