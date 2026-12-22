namespace E2ReccordingManager.Utilities
{
    /// <summary>
    /// Helpers for writing recordings without overwriting existing files or
    /// leaving incomplete files under their final name.
    /// </summary>
    public static class SafeFile
    {
        /// <summary>
        /// Yields the preferred path, then variants with the recording date, then numbered variants.
        /// </summary>
        public static IEnumerable<string> CandidatePaths(string preferredPath, DateTime recordingDate)
        {
            yield return preferredPath;

            var folder = Path.GetDirectoryName(preferredPath) ?? string.Empty;
            var name = Path.GetFileNameWithoutExtension(preferredPath);
            var extension = Path.GetExtension(preferredPath);

            if (recordingDate != DateTime.MinValue)
            {
                name = $"{name} ({recordingDate:yyyy-MM-dd HHmm})";
                yield return Path.Combine(folder, name + extension);
            }

            for (int i = 2; ; i++)
            {
                yield return Path.Combine(folder, $"{name} ({i}){extension}");
            }
        }

        /// <summary>
        /// True if nothing would be overwritten by this recording, its in-progress file,
        /// its program information, or the MP4 it may later be converted to.
        /// </summary>
        public static bool IsFree(string path)
        {
            return !File.Exists(path)
                && !File.Exists(PartPath(path))
                && !File.Exists(Path.ChangeExtension(path, ".eit"))
                && !File.Exists(Path.ChangeExtension(path, ".mp4"));
        }

        public static string GetUniquePath(string preferredPath, DateTime recordingDate)
        {
            return CandidatePaths(preferredPath, recordingDate).First(IsFree);
        }

        public static string PartPath(string path) => path + ".part";

        /// <summary>
        /// Writes to a temporary ".part" file and renames it to destPath only if the write succeeds.
        /// Never overwrites an existing file. The temporary file is removed on failure or cancellation.
        /// </summary>
        public static async Task WriteAsync(string destPath, int bufferSize, FileOptions options, Func<FileStream, Task> write)
        {
            var partPath = PartPath(destPath);
            var stream = new FileStream(partPath, FileMode.CreateNew, FileAccess.Write, FileShare.None, bufferSize, options);

            try
            {
                await using (stream)
                {
                    await write(stream);
                }

                File.Move(partPath, destPath);
            }
            catch
            {
                TryDelete(partPath);
                throw;
            }
        }

        public static void TryDelete(string path)
        {
            try
            {
                File.Delete(path);
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Could not delete {path}: {ex.Message}");
            }
        }
    }
}
