using E2ReccordingManager.Dialogs;
using E2ReccordingManager.Models;
using E2ReccordingManager.Utilities;

namespace E2ReccordingManager
{
    public partial class Form1 : Form
    {
        private const int ProgramInfoConnections = 3;

        private readonly ConnectionProfileManager profileManager;
        private readonly AppSettings appSettings;
        private readonly RecordingList deviceList;
        private readonly RecordingList localList;
        private readonly Dictionary<string, string> conversionFailures = new(StringComparer.OrdinalIgnoreCase);
        private readonly List<(string From, string To)> organizedFiles = new();
        private readonly List<string> organizedFolders = new();

        private ConnectionProfile? currentProfile;
        private EnigmaClient? client;
        private CancellationTokenSource? connectCancellation;
        private CancellationTokenSource? programInfoCancellation;
        private bool deviceRefreshing;
        private bool deviceBusy;
        private bool localBusy;
        private bool localLoaded;
        private bool conversionBusy;
        private bool closeWhenIdle;
        private bool actionButtonUpdateQueued;

        public Form1()
        {
            InitializeComponent();
            profileManager = new ConnectionProfileManager();
            appSettings = AppSettings.Load();

            var lastProfileName = profileManager.GetLastUsedProfile();
            if (!string.IsNullOrEmpty(lastProfileName))
            {
                currentProfile = profileManager.GetProfile(lastProfileName);
            }

            txtLocalFolderPath.Text = appSettings.LocalFolderPath;
            txtConversionFolder.Text = appSettings.ConversionFolderPath;

            deviceList = new RecordingList(listViewRecordings);
            localList = new RecordingList(listViewLocalRecordings);
            deviceList.Changed += QueueActionButtonUpdate;
            localList.Changed += QueueActionButtonUpdate;
            listViewLocalFiles.ItemChecked += (_, _) => QueueActionButtonUpdate();

            SetUpFileListSorting();
            UpdateActionButtons();
        }

        #region Shared

        private void SetStatus(string text) => toolStripStatusLabel.Text = text;

        private void ShowError(string title, string message)
        {
            MessageBox.Show(this, message, title, MessageBoxButtons.OK, MessageBoxIcon.Error);
        }

        private void QueueActionButtonUpdate()
        {
            // Coalesce the many events raised while filling a list or ticking everything
            if (actionButtonUpdateQueued || !IsHandleCreated) return;

            actionButtonUpdateQueued = true;
            BeginInvoke(() =>
            {
                actionButtonUpdateQueued = false;
                UpdateActionButtons();
            });
        }

        private void UpdateActionButtons()
        {
            var connecting = connectCancellation != null;
            btnConnect.Enabled = client == null && !connecting;
            btnDisconnect.Enabled = connecting || (client != null && !deviceBusy);
            btnDisconnect.Text = connecting ? "Cancel" : "Disconnect";

            var canActOnDevice = client != null && !deviceBusy && !deviceRefreshing;
            btnRefreshRecordings.Enabled = canActOnDevice;
            btnDownloadRecording.Enabled = btnDeleteRecording.Enabled = canActOnDevice && deviceList.HasTargets;
            menuItemDownload.Enabled = menuItemDelete.Enabled = btnDownloadRecording.Enabled;
            menuItemView.Enabled = listViewRecordings.SelectedItems.Count > 0;
            btnSelectAllRecordings.Enabled = btnSelectNoneRecordings.Enabled = deviceList.HasRows;
            lblDeviceSummary.Text = client == null ? "" : deviceList.Summary;

            btnRefreshLocalRecordings.Enabled = btnBrowseLocalFolder.Enabled = txtLocalFolderPath.Enabled = !localBusy;
            btnDownloadLocalRecording.Enabled = menuItemLocalDownload.Enabled = !localBusy && localList.HasTargets;
            menuItemLocalView.Enabled = listViewLocalRecordings.SelectedItems.Count > 0;
            btnSelectAllLocalRecordings.Enabled = btnSelectNoneLocalRecordings.Enabled = localList.HasRows;
            lblLocalSummary.Text = localLoaded ? localList.Summary : "";

            btnBrowseFolder.Enabled = btnRefreshFiles.Enabled = txtConversionFolder.Enabled = btnOrganizeMp4Files.Enabled = !conversionBusy;
            btnConvertSelected.Enabled = !conversionBusy && listViewLocalFiles.CheckedItems.Count > 0;
            btnSelectAll.Enabled = btnSelectNone.Enabled = !conversionBusy && listViewLocalFiles.Items.Count > 0;
            btnUndoOrganize.Enabled = !conversionBusy && organizedFiles.Count > 0;
        }

        /// <summary>
        /// Call when a download, copy, conversion or move has ended.
        /// </summary>
        private void OperationEnded()
        {
            UpdateActionButtons();
            if (closeWhenIdle && !deviceBusy && !localBusy && !conversionBusy)
            {
                BeginInvoke(Close);
            }
        }

        private void Form1_FormClosing(object? sender, FormClosingEventArgs e)
        {
            // An open progress dialog has already asked the user, and can keep the app open
            if (e.Cancel) return;

            if ((deviceBusy || localBusy || conversionBusy) && e.CloseReason != CloseReason.WindowsShutDown)
            {
                // Let running work stop and remove its temporary files first
                e.Cancel = true;
                closeWhenIdle = true;
                SetStatus("Closing when the current work has stopped...");
                return;
            }

            connectCancellation?.Cancel();
            programInfoCancellation?.Cancel();
            client?.Dispose();
        }

        private string? AskForFolder(string description, string startFolder, bool allowNew)
        {
            using var dialog = new FolderBrowserDialog
            {
                Description = description,
                UseDescriptionForTitle = true,
                ShowNewFolderButton = allowNew
            };

            if (Directory.Exists(startFolder))
            {
                dialog.SelectedPath = startFolder;
            }

            return dialog.ShowDialog(this) == DialogResult.OK ? dialog.SelectedPath : null;
        }

        private void RememberSetting(Action<AppSettings> change)
        {
            change(appSettings);
            try
            {
                appSettings.Save();
            }
            catch (Exception ex)
            {
                SetStatus($"The folder could not be remembered: {ex.Message}");
            }
        }

        private void BtnSettings_Click(object? sender, EventArgs e)
        {
            using var dialog = new SettingsDialog(appSettings);
            if (dialog.ShowDialog(this) == DialogResult.OK)
            {
                SetStatus("Settings saved");
            }
        }

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            var tab = tabControl.SelectedTab;
            switch (keyData)
            {
                case Keys.F5:
                    (tab == tabPageRecordings ? btnRefreshRecordings
                        : tab == tabPageLocalRecordings ? btnRefreshLocalRecordings : btnRefreshFiles).PerformClick();
                    return true;
                case Keys.Control | Keys.F when tab == tabPageRecordings:
                    txtDeviceSearch.Focus();
                    return true;
                case Keys.Control | Keys.F when tab == tabPageLocalRecordings:
                    txtLocalSearch.Focus();
                    return true;
                case Keys.Escape when txtDeviceSearch.Focused || txtLocalSearch.Focused:
                    ((TextBox)(txtDeviceSearch.Focused ? txtDeviceSearch : txtLocalSearch)).Clear();
                    return true;
                case Keys.Enter when txtLocalFolderPath.Focused:
                    btnRefreshLocalRecordings.PerformClick();
                    return true;
                case Keys.Enter when txtConversionFolder.Focused:
                    btnRefreshFiles.PerformClick();
                    return true;
                case Keys.Control | Keys.A when ActiveList() != null:
                    (tab == tabPageRecordings ? btnSelectAllRecordings
                        : tab == tabPageLocalRecordings ? btnSelectAllLocalRecordings : btnSelectAll).PerformClick();
                    return true;
                case Keys.Control | Keys.Shift | Keys.A when ActiveList() != null:
                    (tab == tabPageRecordings ? btnSelectNoneRecordings
                        : tab == tabPageLocalRecordings ? btnSelectNoneLocalRecordings : btnSelectNone).PerformClick();
                    return true;
                case Keys.Delete when listViewRecordings.Focused:
                    btnDeleteRecording.PerformClick();
                    return true;
            }

            return base.ProcessCmdKey(ref msg, keyData);
        }

        private ListView? ActiveList()
        {
            return new[] { listViewRecordings, listViewLocalRecordings, listViewLocalFiles }.FirstOrDefault(l => l.Focused);
        }

        /// <summary>
        /// Runs a download or copy for each recording, converts the results if that is switched on,
        /// and reports every problem in the progress dialog.
        /// </summary>
        /// <param name="transfer">Processes one recording and returns the path of the new file.
        /// Problems that do not make the recording fail can be added to the list.</param>
        private async Task RunTransfers(string operation, List<Recording> recordings,
            Func<Recording, Action<string>, DownloadProgressDialog, List<string>, Task<string>> transfer)
        {
            var dialog = new DownloadProgressDialog(operation);
            dialog.Show(this);
            var token = dialog.CancellationToken;

            var files = new List<string>();
            var problems = new List<string>();
            var notes = new List<string>();
            int failed = 0;

            for (int i = 0; i < recordings.Count && !token.IsCancellationRequested; i++)
            {
                var recording = recordings[i];
                int number = i + 1;
                try
                {
                    files.Add(await transfer(recording, name => dialog.StartFile(name, number, recordings.Count), dialog, problems));
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested)
                {
                    break;
                }
                catch (Exception ex)
                {
                    failed++;
                    problems.Add($"{recording.Title}: {EnigmaClient.Describe(ex)}");
                }
            }

            var summary = Summarize(operation, files.Count, failed, recordings.Count - files.Count - failed);
            string? conversionSummary = null;
            if (appSettings.AutoConvertToMp4 && files.Count > 0 && !token.IsCancellationRequested)
            {
                conversionSummary = await ConvertFiles(files, dialog, problems, notes);
            }

            dialog.SetComplete(problems.Count == 0 && !token.IsCancellationRequested, summary, conversionSummary, problems.Concat(notes).ToList());
            SetStatus(conversionSummary == null ? summary : $"{summary}. {conversionSummary}");
        }

        private static string Summarize(string operation, int succeeded, int failed, int canceled)
        {
            var text = $"{operation} {(canceled > 0 ? "canceled" : "finished")}: {succeeded} successful, {failed} failed";
            return canceled > 0 ? $"{text}, {canceled} canceled" : text;
        }

        /// <summary>
        /// Converts files one by one and returns a summary. Never throws for a file that fails.
        /// </summary>
        private async Task<string> ConvertFiles(List<string> files, DownloadProgressDialog dialog,
            List<string> problems, List<string> notes, Action<string, string>? onStatus = null)
        {
            var token = dialog.CancellationToken;
            var tsFiles = files.Where(f => f.EndsWith(".ts", StringComparison.OrdinalIgnoreCase)).ToList();
            int converted = 0, failed = 0;

            var useNvenc = appSettings.UseHardwareAcceleration && tsFiles.Count > 0;
            if (useNvenc && !await FFmpegTool.CanUseNvencAsync(appSettings.FFmpegPath))
            {
                useNvenc = false;
                notes.Add("Note: NVIDIA encoding is not available, so slower software encoding was used.");
            }

            for (int i = 0; i < tsFiles.Count && !token.IsCancellationRequested; i++)
            {
                var tsPath = tsFiles[i];
                var name = Path.GetFileName(tsPath);
                dialog.StartConversion(name, i + 1, tsFiles.Count);
                onStatus?.Invoke(tsPath, "Converting...");

                try
                {
                    await Task.Run(() => FFmpegTool.ConvertAsync(tsPath, appSettings, useNvenc, dialog.UpdateConversionFileProgress, token));
                    converted++;
                    conversionFailures.Remove(tsPath);
                    onStatus?.Invoke(tsPath, "Converted");
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested)
                {
                    onStatus?.Invoke(tsPath, "Canceled");
                    break;
                }
                catch (Exception ex)
                {
                    failed++;
                    problems.Add($"{name}: {ex.Message}");
                    conversionFailures[tsPath] = ex.Message;
                    onStatus?.Invoke(tsPath, $"Failed: {ex.Message}");
                    continue;
                }

                if (appSettings.DeleteTsAfterConversion)
                {
                    try
                    {
                        File.Delete(tsPath);
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                    {
                        problems.Add($"{name}: converted, but the .ts file could not be deleted: {ex.Message}");
                    }
                }
            }

            return Summarize("Conversion", converted, failed, tsFiles.Count - converted - failed);
        }

        #endregion

        #region Connection

        private async void BtnConnect_Click(object? sender, EventArgs e)
        {
            using var dialog = new ConnectionDialog(profileManager, currentProfile);
            if (dialog.ShowDialog(this) == DialogResult.OK)
            {
                currentProfile = dialog.Profile;
                await ConnectToDevice(currentProfile);
            }
        }

        private async Task ConnectToDevice(ConnectionProfile profile)
        {
            using var cancellation = new CancellationTokenSource();
            var newClient = new EnigmaClient(profile);
            connectCancellation = cancellation;
            lblConnectionStatus.Text = $"Connecting to {profile.Host}...";
            SetStatus("Connecting...");
            UpdateActionButtons();

            string? error = null;
            try
            {
                await newClient.ConnectAsync(cancellation.Token);
                client = newClient;
            }
            catch (Exception ex)
            {
                newClient.Dispose();
                error = EnigmaClient.Describe(ex);
            }

            connectCancellation = null;
            lblConnectionStatus.Text = client != null ? $"Connected to {profile.Host}" : "Not Connected";
            UpdateActionButtons();

            if (client != null)
            {
                await RefreshDeviceRecordings();
            }
            else if (cancellation.IsCancellationRequested)
            {
                SetStatus("Connection canceled");
            }
            else
            {
                SetStatus("Connection failed");
                ShowError("Connection Failed", $"Could not connect to {profile.Host}:{profile.Port}.\n\n{error}");
            }
        }

        private void BtnDisconnect_Click(object? sender, EventArgs e)
        {
            if (connectCancellation != null)
            {
                connectCancellation.Cancel();
                return;
            }

            StopLoadingProgramInfo();
            client?.Dispose();
            client = null;
            deviceList.SetRecordings(Array.Empty<Recording>());
            txtDescription.Clear();
            lblConnectionStatus.Text = "Not Connected";
            SetStatus("Disconnected");
            UpdateActionButtons();
        }

        #endregion

        #region Device Recordings Tab

        private async void BtnRefreshRecordings_Click(object? sender, EventArgs e)
        {
            await RefreshDeviceRecordings();
        }

        private async Task RefreshDeviceRecordings()
        {
            if (client is not { } source || deviceRefreshing) return;

            StopLoadingProgramInfo();
            deviceRefreshing = true;
            SetStatus("Loading recordings...");
            UpdateActionButtons();

            try
            {
                var recordings = await source.GetRecordingsAsync();
                if (client != source) return; // Disconnected in the meantime

                // Program information does not change, so keep what is already known
                var known = deviceList.All.Where(r => r.HasEITData).GroupBy(r => r.FileName).ToDictionary(g => g.Key, g => g.First());
                foreach (var recording in recordings)
                {
                    if (known.TryGetValue(recording.FileName, out var old))
                    {
                        recording.ApplyEit(old.EitBytes);
                        recording.EitChecked = true;
                    }
                }

                deviceList.SetRecordings(recordings);
                SetStatus(recordings.Count == 0 ? "No recordings found on the device" : $"Loaded {recordings.Count} recordings");
            }
            catch (Exception ex)
            {
                if (client != source) return;
                SetStatus("Recordings could not be loaded");
                ShowError("Refresh Failed", $"The recordings could not be loaded.\n\n{EnigmaClient.Describe(ex)}");
                return;
            }
            finally
            {
                deviceRefreshing = false;
                UpdateActionButtons();
            }

            await LoadProgramInfo(source, deviceList.All.Where(r => !r.EitChecked).ToList());
        }

        /// <summary>
        /// Fills in program information in the background while the list is already usable.
        /// </summary>
        private async Task LoadProgramInfo(EnigmaClient source, List<Recording> recordings)
        {
            if (recordings.Count == 0) return;

            using var cancellation = new CancellationTokenSource();
            using var connections = new SemaphoreSlim(ProgramInfoConnections);
            var token = cancellation.Token;
            programInfoCancellation = cancellation;
            progressProgramInfo.Maximum = recordings.Count;
            progressProgramInfo.Value = 0;
            progressProgramInfo.Visible = lblStopProgramInfo.Visible = true;

            try
            {
                await Task.WhenAll(recordings.Select(async recording =>
                {
                    await connections.WaitAsync(token);
                    try
                    {
                        await source.LoadProgramInfoAsync(recording, token);
                    }
                    finally
                    {
                        connections.Release();
                    }

                    token.ThrowIfCancellationRequested();
                    deviceList.Refresh(recording);
                    progressProgramInfo.Value++;
                    if (listViewRecordings.SelectedItems.Count > 0 && listViewRecordings.SelectedItems[0].Tag == recording)
                    {
                        txtDescription.Text = recording.GetDetails();
                    }
                }));
            }
            catch (Exception) when (token.IsCancellationRequested)
            {
                // Stopped by the user, a refresh or a disconnect
            }
            finally
            {
                // A newer refresh may already have taken over the progress display
                if (programInfoCancellation == cancellation)
                {
                    programInfoCancellation = null;
                }
                if (programInfoCancellation == null)
                {
                    progressProgramInfo.Visible = lblStopProgramInfo.Visible = false;
                }
            }
        }

        private void StopLoadingProgramInfo()
        {
            programInfoCancellation?.Cancel();
            programInfoCancellation = null;
            progressProgramInfo.Visible = lblStopProgramInfo.Visible = false;
        }

        private void LblStopProgramInfo_Click(object? sender, EventArgs e) => StopLoadingProgramInfo();

        private async void BtnDownloadRecording_Click(object? sender, EventArgs e)
        {
            var recordings = deviceList.GetTargets(sender is ToolStripItem);
            if (recordings.Count == 0 || client == null || deviceBusy) return;

            var folder = AskForFolder("Select destination folder for recordings", appSettings.DownloadFolderPath, allowNew: true);
            if (folder == null) return;

            RememberSetting(s => s.DownloadFolderPath = folder);
            await DownloadRecordings(client, recordings, folder);
        }

        private async Task DownloadRecordings(EnigmaClient source, List<Recording> recordings, string folder)
        {
            var rename = checkBoxRenameFromEIT.Checked;
            var remove = checkBoxRemoveAfterDownload.Checked;
            var removed = new List<Recording>();

            deviceBusy = true;
            UpdateActionButtons();
            try
            {
                await RunTransfers("Download", recordings, async (recording, startFile, dialog, problems) =>
                {
                    var token = dialog.CancellationToken;
                    if (!recording.EitChecked)
                    {
                        await source.LoadProgramInfoAsync(recording, token);
                        deviceList.Refresh(recording);
                    }

                    var name = rename ? RecordingNames.BuildFileName(recording) : Path.GetFileName(recording.FileName);
                    var destPath = SafeFile.GetUniquePath(Path.Combine(folder, name), recording.RecordingDate);
                    startFile(Path.GetFileName(destPath));

                    var received = await Task.Run(() => source.DownloadAsync(recording, destPath, dialog.UpdateFileProgress, token));

                    if (recording.EitBytes != null)
                    {
                        try
                        {
                            await File.WriteAllBytesAsync(Path.ChangeExtension(destPath, ".eit"), recording.EitBytes);
                        }
                        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                        {
                            problems.Add($"{recording.Title}: downloaded, but its program information could not be saved: {ex.Message}");
                        }
                    }

                    if (remove)
                    {
                        // Only delete the original once the copy is known to be complete
                        if (received != recording.FileSizeBytes)
                        {
                            problems.Add($"{recording.Title}: downloaded, but kept on the device because the size differs " +
                                $"({received} bytes received, device lists {recording.FileSizeBytes}).");
                        }
                        else if (token.IsCancellationRequested)
                        {
                            problems.Add($"{recording.Title}: downloaded, but kept on the device because you canceled.");
                        }
                        else
                        {
                            try
                            {
                                await source.DeleteAsync(recording);
                                removed.Add(recording);
                            }
                            catch (Exception ex)
                            {
                                problems.Add($"{recording.Title}: downloaded, but not removed from the device. {EnigmaClient.Describe(ex)}");
                            }
                        }
                    }

                    return destPath;
                });
            }
            finally
            {
                deviceBusy = false;
                deviceList.Remove(removed);
                OperationEnded();
            }
        }

        private async void BtnDeleteRecording_Click(object? sender, EventArgs e)
        {
            var recordings = deviceList.GetTargets(sender is ToolStripItem);
            if (recordings.Count == 0 || client is not { } source || deviceBusy) return;

            const int maxListed = 10;
            var titles = recordings.Take(maxListed).Select(r => $"• {r.Title} ({r.FormattedDate})").ToList();
            if (recordings.Count > maxListed)
            {
                titles.Add($"...and {recordings.Count - maxListed} more");
            }

            var question = recordings.Count == 1
                ? "Delete this recording from the device?"
                : $"Delete these {recordings.Count} recordings from the device?";
            if (MessageBox.Show(this, $"{question}\n\n{string.Join("\n", titles)}", "Confirm Delete",
                MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes)
            {
                return;
            }

            var deleted = new List<Recording>();
            var problems = new List<string>();
            deviceBusy = true;
            UpdateActionButtons();
            try
            {
                foreach (var recording in recordings)
                {
                    SetStatus($"Deleting {deleted.Count + problems.Count + 1} of {recordings.Count}...");
                    try
                    {
                        await source.DeleteAsync(recording);
                        deleted.Add(recording);
                    }
                    catch (Exception ex)
                    {
                        problems.Add($"• {recording.Title}: {EnigmaClient.Describe(ex)}");
                    }
                }
            }
            finally
            {
                deviceBusy = false;
                deviceList.Remove(deleted);
                OperationEnded();
            }

            SetStatus($"Deleted {deleted.Count} of {recordings.Count} recordings");
            if (problems.Count > 0 && !closeWhenIdle)
            {
                if (problems.Count > maxListed)
                {
                    problems = problems.Take(maxListed).Append($"...and {problems.Count - maxListed} more").ToList();
                }
                ShowError("Some Recordings Were Not Deleted",
                    $"Deleted {deleted.Count} of {recordings.Count}. These were not deleted:\n\n{string.Join("\n", problems)}");
            }
        }

        private void ListViewRecordings_SelectedIndexChanged(object? sender, EventArgs e)
        {
            ShowDetails(listViewRecordings, txtDescription);
        }

        private void ShowDetails(ListView list, TextBox target)
        {
            target.Text = list.SelectedItems.Count > 0 ? ((Recording)list.SelectedItems[0].Tag!).GetDetails() : "";
            QueueActionButtonUpdate();
        }

        private void MenuItemView_Click(object? sender, EventArgs e) => ShowDetailsBox(listViewRecordings);

        private void ShowDetailsBox(ListView list)
        {
            if (list.SelectedItems.Count > 0)
            {
                MessageBox.Show(this, ((Recording)list.SelectedItems[0].Tag!).GetDetails(), "Recording Details",
                    MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
        }

        private void BtnSelectAllRecordings_Click(object? sender, EventArgs e) => deviceList.TickAll(true);

        private void BtnSelectNoneRecordings_Click(object? sender, EventArgs e) => deviceList.TickAll(false);

        private void TxtDeviceSearch_TextChanged(object? sender, EventArgs e) => deviceList.SetFilter(txtDeviceSearch.Text);

        #endregion

        #region Local Recordings Tab

        private async void TabControl_SelectedIndexChanged(object? sender, EventArgs e)
        {
            // Show remembered folders the first time their tab is opened
            if (tabControl.SelectedTab == tabPageLocalRecordings && !localLoaded && Directory.Exists(txtLocalFolderPath.Text))
            {
                await LoadLocalRecordings();
            }
            else if (tabControl.SelectedTab == tabPageConversion && !conversionBusy && Directory.Exists(txtConversionFolder.Text))
            {
                LoadLocalTSFiles();
            }
        }

        private async void BtnRefreshLocalRecordings_Click(object? sender, EventArgs e)
        {
            if (!Directory.Exists(txtLocalFolderPath.Text))
            {
                MessageBox.Show(this, "Please select a valid local folder first.", "No Folder Selected",
                    MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            await LoadLocalRecordings();
        }

        private async void BtnBrowseLocalFolder_Click(object? sender, EventArgs e)
        {
            var folder = AskForFolder("Select folder containing local recording files", txtLocalFolderPath.Text, allowNew: false);
            if (folder != null)
            {
                txtLocalFolderPath.Text = folder;
                await LoadLocalRecordings();
            }
        }

        private async Task LoadLocalRecordings()
        {
            if (localBusy) return;

            var folder = txtLocalFolderPath.Text;
            localBusy = true;
            SetStatus("Loading local recordings...");
            UpdateActionButtons();

            try
            {
                var recordings = await Task.Run(() => ReadLocalRecordings(folder));
                localLoaded = true;
                localList.SetRecordings(recordings);
                SetStatus(recordings.Count == 0 ? "No .ts files found in this folder" : $"Loaded {recordings.Count} local recordings");
                if (folder != appSettings.LocalFolderPath)
                {
                    RememberSetting(s => s.LocalFolderPath = folder);
                }
            }
            catch (Exception ex)
            {
                SetStatus("Local recordings could not be loaded");
                ShowError("Refresh Failed", $"The folder could not be read.\n\n{ex.Message}");
            }
            finally
            {
                localBusy = false;
                OperationEnded();
            }
        }

        private static List<Recording> ReadLocalRecordings(string folder)
        {
            var recordings = new List<Recording>();
            foreach (var path in Directory.GetFiles(folder, "*.ts", SearchOption.TopDirectoryOnly))
            {
                try
                {
                    var file = new FileInfo(path);
                    var (title, serviceName, description, date) = RecordingNames.Parse(Path.GetFileNameWithoutExtension(path));
                    var recording = new Recording
                    {
                        Title = title,
                        ServiceName = serviceName,
                        Description = description,
                        FileName = file.Name,
                        FileSizeBytes = file.Length,
                        RecordingDate = date ?? file.LastWriteTime,
                        IsLocalFile = true,
                        LocalFilePath = path,
                        EitChecked = true
                    };

                    var eitPath = Path.ChangeExtension(path, ".eit");
                    if (File.Exists(eitPath))
                    {
                        recording.ApplyEit(File.ReadAllBytes(eitPath));
                    }

                    recordings.Add(recording);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    System.Diagnostics.Debug.WriteLine($"Error processing local file {path}: {ex.Message}");
                }
            }
            return recordings;
        }

        private async void BtnDownloadLocalRecording_Click(object? sender, EventArgs e)
        {
            var recordings = localList.GetTargets(sender is ToolStripItem);
            if (recordings.Count == 0 || localBusy) return;

            var folder = AskForFolder("Select destination folder for the copies", appSettings.LocalCopyFolderPath, allowNew: true);
            if (folder == null) return;

            RememberSetting(s => s.LocalCopyFolderPath = folder);
            await CopyLocalRecordings(recordings, folder);
        }

        private async Task CopyLocalRecordings(List<Recording> recordings, string folder)
        {
            var rename = checkBoxLocalRenameFromEIT.Checked;

            localBusy = true;
            UpdateActionButtons();
            try
            {
                await RunTransfers("Copy", recordings, (recording, startFile, dialog, _) =>
                {
                    var name = rename ? RecordingNames.BuildFileName(recording) : recording.FileName;
                    startFile(name);
                    return Task.Run(() => CopyWithoutOverwrite(recording, Path.Combine(folder, name), startFile, dialog));
                });
            }
            finally
            {
                localBusy = false;
                OperationEnded();
            }
        }

        /// <summary>
        /// Copies a local recording, reusing an identical existing copy and otherwise choosing
        /// a name that does not overwrite anything. Returns the path of the copy.
        /// </summary>
        private static async Task<string> CopyWithoutOverwrite(Recording recording, string preferredPath,
            Action<string> startFile, DownloadProgressDialog dialog)
        {
            var source = new FileInfo(recording.LocalFilePath!);
            if (!source.Exists)
            {
                throw new FileNotFoundException("The file no longer exists.");
            }

            foreach (var destPath in SafeFile.CandidatePaths(preferredPath, recording.RecordingDate))
            {
                var alreadyCopied = IsSameFile(source, destPath);
                if (!alreadyCopied && !SafeFile.IsFree(destPath)) continue;

                startFile(Path.GetFileName(destPath));
                if (!alreadyCopied)
                {
                    await CopyFileWithProgress(source, destPath, dialog);
                }
                return destPath;
            }

            throw new IOException("No free file name was found.");
        }

        /// <summary>
        /// Checks size and timestamp, then compares samples from the start, middle and end.
        /// Comparing everything would take as long as copying.
        /// </summary>
        private static bool IsSameFile(FileInfo source, string path)
        {
            var other = new FileInfo(path);
            if (!other.Exists || other.Length != source.Length
                || Math.Abs((other.LastWriteTimeUtc - source.LastWriteTimeUtc).TotalSeconds) >= 2)
            {
                return false;
            }

            const int sampleSize = 1024 * 1024;
            using var a = source.OpenRead();
            using var b = other.OpenRead();
            var bufferA = new byte[sampleSize];
            var bufferB = new byte[sampleSize];
            foreach (var position in new[] { 0, source.Length / 2, Math.Max(0, source.Length - sampleSize) })
            {
                a.Position = b.Position = position;
                int countA = a.ReadAtLeast(bufferA, sampleSize, throwOnEndOfStream: false);
                int countB = b.ReadAtLeast(bufferB, sampleSize, throwOnEndOfStream: false);
                if (!bufferA.AsSpan(0, countA).SequenceEqual(bufferB.AsSpan(0, countB)))
                {
                    return false;
                }
            }
            return true;
        }

        private static async Task CopyFileWithProgress(FileInfo source, string destPath, DownloadProgressDialog dialog)
        {
            var token = dialog.CancellationToken;
            var buffer = new byte[1024 * 1024];

            await using var input = new FileStream(source.FullName, FileMode.Open, FileAccess.Read, FileShare.Read, 4096,
                FileOptions.Asynchronous | FileOptions.SequentialScan);
            await SafeFile.WriteAsync(destPath, 4096, FileOptions.Asynchronous | FileOptions.WriteThrough, async output =>
            {
                long copied = 0;
                int count;
                while ((count = await input.ReadAsync(buffer, token)) > 0)
                {
                    await output.WriteAsync(buffer.AsMemory(0, count), token);
                    copied += count;
                    dialog.UpdateFileProgress(copied, source.Length);
                }
            });

            try
            {
                // Lets IsSameFile recognize this copy next time
                File.SetLastWriteTimeUtc(destPath, source.LastWriteTimeUtc);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                System.Diagnostics.Debug.WriteLine($"Could not set timestamp on {destPath}: {ex.Message}");
            }
        }

        private void ListViewLocalRecordings_SelectedIndexChanged(object? sender, EventArgs e)
        {
            ShowDetails(listViewLocalRecordings, txtLocalDescription);
        }

        private void MenuItemLocalView_Click(object? sender, EventArgs e) => ShowDetailsBox(listViewLocalRecordings);

        private void BtnSelectAllLocalRecordings_Click(object? sender, EventArgs e) => localList.TickAll(true);

        private void BtnSelectNoneLocalRecordings_Click(object? sender, EventArgs e) => localList.TickAll(false);

        private void TxtLocalSearch_TextChanged(object? sender, EventArgs e) => localList.SetFilter(txtLocalSearch.Text);

        #endregion

        #region File Conversion Tab

        /// <summary>Sorts by the value stored in each cell's Tag, so sizes and dates sort correctly.</summary>
        private class CellComparer : System.Collections.IComparer
        {
            public int Column;
            public bool Descending;

            public int Compare(object? x, object? y)
            {
                var a = ((ListViewItem)x!).SubItems[Column];
                var b = ((ListViewItem)y!).SubItems[Column];
                var result = a.Tag is IComparable value && b.Tag != null
                    ? value.CompareTo(b.Tag)
                    : string.Compare(a.Text, b.Text, StringComparison.CurrentCultureIgnoreCase);
                return Descending ? -result : result;
            }
        }

        private void SetUpFileListSorting()
        {
            var titles = listViewLocalFiles.Columns.Cast<ColumnHeader>().Select(c => c.Text).ToArray();
            var comparer = new CellComparer { Column = -1 };
            listViewLocalFiles.ColumnClick += (_, e) =>
            {
                comparer.Descending = comparer.Column == e.Column && !comparer.Descending;
                comparer.Column = e.Column;
                for (int i = 0; i < titles.Length; i++)
                {
                    listViewLocalFiles.Columns[i].Text = i == e.Column ? $"{titles[i]} {(comparer.Descending ? "▼" : "▲")}" : titles[i];
                }
                listViewLocalFiles.ListViewItemSorter = comparer;
                listViewLocalFiles.Sort();
            };
        }

        private void BtnBrowseFolder_Click(object? sender, EventArgs e)
        {
            var folder = AskForFolder("Select folder containing .TS files", txtConversionFolder.Text, allowNew: false);
            if (folder != null)
            {
                txtConversionFolder.Text = folder;
                LoadLocalTSFiles();
            }
        }

        private void BtnRefreshFiles_Click(object? sender, EventArgs e)
        {
            conversionFailures.Clear();
            LoadLocalTSFiles();
        }

        private void LoadLocalTSFiles()
        {
            var folder = txtConversionFolder.Text;
            var ticked = listViewLocalFiles.CheckedItems.Cast<ListViewItem>().Select(i => (string)i.Tag!).ToHashSet();
            listViewLocalFiles.Items.Clear();

            if (!Directory.Exists(folder))
            {
                SetStatus("Please select a valid folder");
                UpdateActionButtons();
                return;
            }

            try
            {
                var files = new DirectoryInfo(folder).GetFiles("*.ts");
                listViewLocalFiles.BeginUpdate();
                foreach (var file in files)
                {
                    var item = new ListViewItem(file.Name) { Tag = file.FullName, Checked = ticked.Contains(file.FullName) };
                    item.SubItems.Add(Recording.FormatSize(file.Length)).Tag = file.Length;
                    item.SubItems.Add($"{file.LastWriteTime:yyyy-MM-dd HH:mm:ss}").Tag = file.LastWriteTime;
                    item.SubItems.Add("");
                    listViewLocalFiles.Items.Add(item);

                    if (conversionFailures.TryGetValue(file.FullName, out var reason))
                    {
                        SetFileStatus(item, $"Failed: {reason}");
                    }
                    else
                    {
                        SetFileStatus(item, HasMp4(file.FullName) ? "Already converted" : "Ready to convert");
                    }
                }
                SetStatus($"Found {files.Length} .TS file(s)");

                if (folder != appSettings.ConversionFolderPath)
                {
                    RememberSetting(s => s.ConversionFolderPath = folder);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                SetStatus("Error loading files");
                ShowError("Refresh Failed", $"The folder could not be read.\n\n{ex.Message}");
            }
            finally
            {
                listViewLocalFiles.EndUpdate();
                UpdateActionButtons();
            }
        }

        private static bool HasMp4(string tsPath) => File.Exists(Path.ChangeExtension(tsPath, ".mp4"));

        private static void SetFileStatus(ListViewItem item, string status)
        {
            item.SubItems[3].Text = status;
            item.ToolTipText = status.StartsWith("Failed") ? status : "";
            item.ForeColor = status switch
            {
                "Already converted" => Color.Gray,
                "Converted" => Color.Green,
                "Converting..." => Color.Blue,
                _ when status.StartsWith("Failed") => Color.Firebrick,
                _ => SystemColors.WindowText
            };
        }

        private void BtnSelectAll_Click(object? sender, EventArgs e)
        {
            int skipped = 0;
            foreach (ListViewItem item in listViewLocalFiles.Items)
            {
                // Files that already have an MP4 can still be ticked individually
                if (HasMp4((string)item.Tag!))
                {
                    skipped++;
                }
                else
                {
                    item.Checked = true;
                }
            }

            if (skipped > 0)
            {
                SetStatus($"{skipped} already converted file(s) not selected. Tick them individually to convert again.");
            }
        }

        private void BtnSelectNone_Click(object? sender, EventArgs e)
        {
            foreach (ListViewItem item in listViewLocalFiles.Items)
            {
                item.Checked = false;
            }
        }

        private async void BtnConvertSelected_Click(object? sender, EventArgs e)
        {
            var files = listViewLocalFiles.CheckedItems.Cast<ListViewItem>().Select(i => (string)i.Tag!).ToList();
            if (files.Count == 0 || conversionBusy) return;

            conversionBusy = true;
            UpdateActionButtons();
            try
            {
                await FFmpegTool.GetVersionAsync(appSettings.FFmpegPath);
            }
            catch (IOException ex)
            {
                conversionBusy = false;
                OperationEnded();
                if (MessageBox.Show(this, $"{ex.Message}\n\nDo you want to open Settings now?", "FFmpeg Not Found",
                    MessageBoxButtons.YesNo, MessageBoxIcon.Warning) == DialogResult.Yes)
                {
                    BtnSettings_Click(sender, e);
                }
                return;
            }

            await ConvertLocalFiles(files);
        }

        private async Task ConvertLocalFiles(List<string> files)
        {
            conversionBusy = true;
            UpdateActionButtons();
            var dialog = new DownloadProgressDialog("Conversion", conversionOnly: true);
            dialog.Show(this);

            try
            {
                var problems = new List<string>();
                var notes = new List<string>();
                var summary = await ConvertFiles(files, dialog, problems, notes, (path, status) =>
                {
                    var item = listViewLocalFiles.Items.Cast<ListViewItem>().FirstOrDefault(i => (string)i.Tag! == path);
                    if (item != null)
                    {
                        SetFileStatus(item, status);
                        if (status == "Converted") item.Checked = false;
                    }
                });

                dialog.SetComplete(problems.Count == 0 && !dialog.CancellationToken.IsCancellationRequested,
                    null, summary, problems.Concat(notes).ToList());
                LoadLocalTSFiles();
                SetStatus(summary);
            }
            finally
            {
                conversionBusy = false;
                OperationEnded();
            }
        }

        private async void BtnOrganizeMp4Files_Click(object? sender, EventArgs e)
        {
            var root = txtConversionFolder.Text;
            if (!Directory.Exists(root))
            {
                MessageBox.Show(this, "Please select a valid folder first.", "No Folder Selected",
                    MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            List<(string File, string Folder)> plan;
            try
            {
                plan = Directory.GetFiles(root, "*.mp4", SearchOption.TopDirectoryOnly)
                    .Select(f => (f, RecordingNames.GetSeriesFolder(Path.GetFileNameWithoutExtension(f)))).ToList();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                ShowError("Organize Failed", $"The folder could not be read.\n\n{ex.Message}");
                return;
            }

            if (plan.Count == 0)
            {
                SetStatus("No .MP4 files found in this folder");
                return;
            }

            const int maxListed = 15;
            var folders = plan.GroupBy(p => p.Folder, StringComparer.OrdinalIgnoreCase).OrderBy(g => g.Key).ToList();
            var preview = folders.Take(maxListed).Select(g => $"• {g.Key} ({g.Count()} file{(g.Count() == 1 ? "" : "s")})").ToList();
            if (folders.Count > maxListed)
            {
                preview.Add($"...and {folders.Count - maxListed} more folders");
            }

            if (MessageBox.Show(this,
                $"Move {plan.Count} MP4 file(s) into these folders?\n\n{string.Join("\n", preview)}\n\nYou can undo this until you close the app or organize again.",
                "Organize MP4 Files", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes)
            {
                return;
            }

            organizedFiles.Clear();
            organizedFolders.Clear();
            await MoveFiles("Organized", plan.Select(p => p.File).ToList(), async file =>
            {
                var folder = Path.Combine(root, plan.First(p => p.File == file).Folder);
                if (!Directory.Exists(folder))
                {
                    Directory.CreateDirectory(folder);
                    organizedFolders.Add(folder);
                }

                var name = Path.GetFileNameWithoutExtension(file);
                var destPath = Path.Combine(folder, Path.GetFileName(file));
                for (int i = 1; File.Exists(destPath); i++)
                {
                    destPath = Path.Combine(folder, $"{name}_{i}{Path.GetExtension(file)}");
                }

                await Task.Run(() => File.Move(file, destPath));
                organizedFiles.Add((file, destPath));
            });
        }

        private async void BtnUndoOrganize_Click(object? sender, EventArgs e)
        {
            var moves = organizedFiles.ToDictionary(m => m.To, m => m.From);
            await MoveFiles("Moved back", moves.Keys.ToList(), async file =>
            {
                await Task.Run(() => File.Move(file, moves[file]));
                organizedFiles.RemoveAll(m => m.To == file);
            });

            foreach (var folder in organizedFolders.ToList())
            {
                try
                {
                    // Fails, as intended, if anything is left in the folder
                    Directory.Delete(folder);
                    organizedFolders.Remove(folder);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    System.Diagnostics.Debug.WriteLine($"Folder kept: {ex.Message}");
                }
            }
        }

        private async Task MoveFiles(string verb, List<string> files, Func<string, Task> move)
        {
            var problems = new List<string>();
            conversionBusy = true;
            UpdateActionButtons();
            try
            {
                for (int i = 0; i < files.Count; i++)
                {
                    SetStatus($"Moving file {i + 1} of {files.Count}...");
                    try
                    {
                        await move(files[i]);
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                    {
                        problems.Add($"• {Path.GetFileName(files[i])}: {ex.Message}");
                    }
                }
                LoadLocalTSFiles();
                SetStatus($"{verb} {files.Count - problems.Count} of {files.Count} MP4 file(s)");
            }
            finally
            {
                conversionBusy = false;
                OperationEnded();
            }

            if (problems.Count > 0 && !closeWhenIdle)
            {
                ShowError("Some Files Were Not Moved", string.Join("\n", problems.Take(10)));
            }
        }

        #endregion
    }
}
