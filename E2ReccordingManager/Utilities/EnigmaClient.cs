using E2ReccordingManager.Models;
using System.Globalization;
using System.Net;
using System.Xml.Linq;

namespace E2ReccordingManager.Utilities
{
    /// <summary>
    /// Talks to one Enigma2 receiver through OpenWebif.
    /// </summary>
    public sealed class EnigmaClient : IDisposable
    {
        private static readonly TimeSpan ConnectTimeout = TimeSpan.FromSeconds(10);
        private static readonly TimeSpan StallTimeout = TimeSpan.FromSeconds(60);

        private readonly HttpClient httpClient;
        private readonly string baseUrl;

        public EnigmaClient(ConnectionProfile profile)
        {
            baseUrl = $"http://{profile.Host}:{profile.Port}";
            httpClient = new HttpClient(new HttpClientHandler
            {
                Credentials = new NetworkCredential(profile.Username, profile.Password)
            })
            {
                Timeout = TimeSpan.FromSeconds(60)
            };
        }

        public void Dispose() => httpClient.Dispose();

        public async Task ConnectAsync(CancellationToken cancellationToken)
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(ConnectTimeout);
            await httpClient.GetStringAsync($"{baseUrl}/web/about", timeout.Token);
        }

        public async Task<List<Recording>> GetRecordingsAsync()
        {
            var xml = XDocument.Parse(await httpClient.GetStringAsync($"{baseUrl}/web/movielist"));
            var recordings = new List<Recording>();

            foreach (var movie in xml.Descendants("e2movie"))
            {
                var recording = new Recording
                {
                    Title = movie.Element("e2title")?.Value ?? "Unknown",
                    ServiceName = movie.Element("e2servicename")?.Value ?? "",
                    ServiceReference = movie.Element("e2servicereference")?.Value ?? "",
                    Description = movie.Element("e2description")?.Value ?? "",
                    DescriptionExtended = movie.Element("e2descriptionextended")?.Value ?? "",
                    FileName = movie.Element("e2filename")?.Value ?? "",
                    DurationSeconds = ParseLength(movie.Element("e2length")?.Value)
                };

                if (long.TryParse(movie.Element("e2filesize")?.Value, out long fileSize))
                {
                    recording.FileSizeBytes = fileSize;
                }

                if (long.TryParse(movie.Element("e2time")?.Value, out long unixTime)
                    && unixTime > 0 && unixTime <= uint.MaxValue)
                {
                    recording.RecordingDate = DateTimeOffset.FromUnixTimeSeconds(unixTime).LocalDateTime;
                }

                recordings.Add(recording);
            }

            return recordings;
        }

        /// <summary>
        /// Parses "mm:ss", "h:mm:ss" or plain seconds. Returns 0 if the length is unknown.
        /// </summary>
        public static int ParseLength(string? value)
        {
            int total = 0;
            foreach (var part in (value ?? "").Trim().Split(':'))
            {
                if (!int.TryParse(part, NumberStyles.None, CultureInfo.InvariantCulture, out int number))
                {
                    return 0;
                }
                total = total * 60 + number;
            }
            return total;
        }

        /// <summary>
        /// Loads the program information stored next to the recording. Missing information is not an error.
        /// </summary>
        public async Task LoadProgramInfoAsync(Recording recording, CancellationToken cancellationToken)
        {
            try
            {
                var eitFile = Path.ChangeExtension(recording.FileName, ".eit");
                using var response = await httpClient.GetAsync(FileUrl(eitFile), cancellationToken);
                if (response.IsSuccessStatusCode)
                {
                    recording.ApplyEit(await response.Content.ReadAsByteArrayAsync(cancellationToken));
                }
                recording.EitChecked = true;
            }
            catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
            {
                System.Diagnostics.Debug.WriteLine($"Error loading EIT data: {ex.Message}");
            }
        }

        /// <summary>
        /// Downloads to a temporary file that is renamed once complete. Returns the number of bytes received.
        /// </summary>
        public async Task<long> DownloadAsync(Recording recording, string destPath, Action<long, long> progress, CancellationToken cancellationToken)
        {
            // Restarted on every read, so only a connection that stops sending data is given up on
            using var stall = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            stall.CancelAfter(StallTimeout);

            try
            {
                using var response = await httpClient.GetAsync(FileUrl(recording.FileName), HttpCompletionOption.ResponseHeadersRead, stall.Token);
                response.EnsureSuccessStatusCode();

                long expected = response.Content.Headers.ContentLength ?? 0;
                long received = 0;
                var buffer = new byte[128 * 1024];

                await using var source = await response.Content.ReadAsStreamAsync(stall.Token);
                await SafeFile.WriteAsync(destPath, buffer.Length, FileOptions.Asynchronous, async file =>
                {
                    int count;
                    while ((count = await source.ReadAsync(buffer, stall.Token)) > 0)
                    {
                        stall.CancelAfter(StallTimeout);
                        await file.WriteAsync(buffer.AsMemory(0, count), cancellationToken);
                        received += count;
                        progress(received, expected > 0 ? expected : recording.FileSizeBytes);
                    }

                    if (received == 0 || (expected > 0 && received != expected))
                    {
                        throw new IOException($"The download was incomplete ({received} of {expected} bytes).");
                    }
                });

                return received;
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                throw new IOException("The receiver stopped sending data.");
            }
        }

        /// <summary>
        /// Deletes a recording from the receiver. Throws if the receiver refuses.
        /// </summary>
        public async Task DeleteAsync(Recording recording)
        {
            var answer = await httpClient.GetStringAsync(
                $"{baseUrl}/web/moviedelete?sRef={Uri.EscapeDataString(recording.ServiceReference)}");

            XDocument xml;
            try
            {
                xml = XDocument.Parse(answer);
            }
            catch (System.Xml.XmlException)
            {
                throw new IOException("The receiver gave an unexpected answer, so the delete could not be confirmed.");
            }

            var state = xml.Descendants("e2state").FirstOrDefault()?.Value.Trim();
            if (!string.Equals(state, "true", StringComparison.OrdinalIgnoreCase))
            {
                var reason = xml.Descendants("e2statetext").FirstOrDefault()?.Value.Trim();
                throw new IOException(string.IsNullOrEmpty(reason)
                    ? "The receiver refused to delete it."
                    : $"The receiver refused to delete it: {reason}");
            }
        }

        /// <summary>
        /// Turns an exception into a message that tells the user what to check.
        /// </summary>
        public static string Describe(Exception ex) => ex switch
        {
            HttpRequestException { StatusCode: HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden }
                => "The receiver did not accept the username or password.",
            HttpRequestException { StatusCode: HttpStatusCode.NotFound }
                => "The receiver could not find what was requested. Check that OpenWebif is installed and the file still exists.",
            HttpRequestException { StatusCode: { } status }
                => $"The receiver answered with error {(int)status}.",
            HttpRequestException { HttpRequestError: HttpRequestError.NameResolutionError }
                => "The host name could not be found. Check the address.",
            HttpRequestException { HttpRequestError: HttpRequestError.ConnectionError }
                => "The receiver could not be reached. Check that it is switched on and that the address and port are correct.",
            OperationCanceledException or TimeoutException
                => "The receiver did not respond in time.",
            System.Xml.XmlException
                => "The receiver gave an unexpected answer. Check that OpenWebif is running on this port.",
            _ => ex.Message
        };

        private string FileUrl(string path) => $"{baseUrl}/file?file={Uri.EscapeDataString(path)}";
    }
}
