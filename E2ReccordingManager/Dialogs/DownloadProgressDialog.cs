using E2ReccordingManager.Models;

namespace E2ReccordingManager.Dialogs
{
    /// <summary>
    /// Shows the progress and outcome of a download, copy or conversion. Safe to update from any thread.
    /// </summary>
    public partial class DownloadProgressDialog : Form
    {
        private readonly CancellationTokenSource cancellation = new();
        private readonly string operation;
        private long lastFileUpdate;
        private bool completed;

        /// <summary>Canceled when the user cancels or closes the dialog while work is running.</summary>
        public CancellationToken CancellationToken { get; }

        public DownloadProgressDialog(string operation, bool conversionOnly = false)
        {
            InitializeComponent();
            this.operation = operation;
            CancellationToken = cancellation.Token;
            Text = $"{operation} Progress";
            tabPageDownload.Text = operation;
            lblStatus.Text = "Preparing...";

            if (conversionOnly)
            {
                tabControl.TabPages.Remove(tabPageDownload);
            }
        }

        private void OnUi(Action action)
        {
            if (IsDisposed || !IsHandleCreated) return;

            if (!InvokeRequired)
            {
                action();
                return;
            }

            try
            {
                BeginInvoke(() =>
                {
                    if (!IsDisposed) action();
                });
            }
            catch (InvalidOperationException)
            {
                // Closed in the meantime
            }
        }

        /// <summary>Shows which file is being processed and resets its progress.</summary>
        public void StartFile(string fileName, int index, int total) => OnUi(() =>
        {
            if (!cancellation.IsCancellationRequested) lblStatus.Text = $"{operation} in progress...";
            lblCurrentFile.Text = $"Current: {fileName}";
            lblProgress.Text = $"File {index} of {total}";
            progressBarTotal.Maximum = total;
            progressBarTotal.Value = index - 1;
            progressBarCurrent.Value = 0;
            lblFileProgress.Text = "";
        });

        public void UpdateFileProgress(long bytes, long totalBytes)
        {
            var now = Environment.TickCount64;
            if (bytes < totalBytes && now - Interlocked.Read(ref lastFileUpdate) < 100) return;
            Interlocked.Exchange(ref lastFileUpdate, now);

            OnUi(() =>
            {
                int percentage = totalBytes > 0 ? (int)Math.Min(bytes * 100 / totalBytes, 100) : 0;
                progressBarCurrent.Value = percentage;
                lblFileProgress.Text = totalBytes > 0
                    ? $"{Recording.FormatSize(bytes)} / {Recording.FormatSize(totalBytes)} ({percentage}%)"
                    : Recording.FormatSize(bytes);
            });
        }

        public void StartConversion(string fileName, int index, int total) => OnUi(() =>
        {
            tabControl.SelectedTab = tabPageConversion;
            if (!cancellation.IsCancellationRequested) lblConversionStatus.Text = "Converting...";
            lblConversionFile.Text = $"Current: {fileName}";
            lblConversionProgress.Text = $"File {index} of {total}";
            progressBarConversionTotal.Maximum = total;
            progressBarConversionTotal.Value = index - 1;
            progressBarConversionCurrent.Value = 0;
            lblConversionFileProgress.Text = "";
        });

        public void UpdateConversionFileProgress(int percentage, string timeInfo) => OnUi(() =>
        {
            progressBarConversionCurrent.Value = Math.Clamp(percentage, 0, 100);
            lblConversionFileProgress.Text = $"{percentage}% ({timeInfo})";
        });

        /// <summary>
        /// Shows the final result. Either summary may be null if that step did not run.
        /// </summary>
        public void SetComplete(bool success, string? transferSummary, string? conversionSummary, IReadOnlyCollection<string> details) => OnUi(() =>
        {
            completed = true;
            btnCancel.Text = "Close";
            btnCancel.Enabled = true;
            btnCancel.Focus();

            var color = success ? Color.Green : Color.Firebrick;
            lblStatus.Text = transferSummary ?? "";
            lblStatus.ForeColor = color;
            lblConversionStatus.Text = conversionSummary ?? "Nothing was converted.";
            lblConversionStatus.ForeColor = conversionSummary == null ? SystemColors.ControlText : color;

            if (!cancellation.IsCancellationRequested)
            {
                progressBarTotal.Value = progressBarTotal.Maximum;
                progressBarConversionTotal.Value = progressBarConversionTotal.Maximum;
            }

            if (details.Count > 0)
            {
                txtDetails.Text = string.Join(Environment.NewLine, details);
                if (!txtDetails.Visible)
                {
                    int extra = txtDetails.Height + txtDetails.Margin.Vertical;
                    btnCancel.Top += extra;
                    ClientSize = new Size(ClientSize.Width, ClientSize.Height + extra);
                    txtDetails.Visible = true;
                }
            }
        });

        private void RequestCancel()
        {
            btnCancel.Enabled = false;
            lblStatus.Text = lblConversionStatus.Text = "Canceling...";
            lblStatus.ForeColor = lblConversionStatus.ForeColor = Color.DarkOrange;
            cancellation.Cancel();
        }

        private void BtnCancel_Click(object sender, EventArgs e)
        {
            if (completed)
            {
                Close();
            }
            else
            {
                RequestCancel();
            }
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (!completed && !cancellation.IsCancellationRequested && e.CloseReason != CloseReason.WindowsShutDown)
            {
                var result = MessageBox.Show(this,
                    $"{operation} is still in progress. Do you want to cancel it?",
                    $"Cancel {operation}",
                    MessageBoxButtons.YesNo,
                    MessageBoxIcon.Question);

                // The work may have finished while the question was open
                if (!completed)
                {
                    if (result == DialogResult.Yes)
                    {
                        RequestCancel();
                    }

                    // Stay open to show the outcome, unless the whole app is closing
                    if (result != DialogResult.Yes || e.CloseReason == CloseReason.UserClosing)
                    {
                        e.Cancel = true;
                    }
                }
            }
            else if (!completed)
            {
                cancellation.Cancel();
            }

            base.OnFormClosing(e);
        }
    }
}
