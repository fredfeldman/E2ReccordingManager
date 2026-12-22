using E2ReccordingManager.Models;
using E2ReccordingManager.Utilities;
using System;
using System.IO;
using System.Windows.Forms;

namespace E2ReccordingManager.Dialogs
{
    public partial class SettingsDialog : Form
    {
        private readonly AppSettings settings;

        public SettingsDialog(AppSettings settings)
        {
            this.settings = settings;
            InitializeComponent();
            LoadSettings();
        }

        private void LoadSettings()
        {
            txtFFmpegPath.Text = settings.FFmpegPath;
            checkBoxAutoConvert.Checked = settings.AutoConvertToMp4;
            checkBoxDeleteAfterConversion.Checked = settings.DeleteTsAfterConversion;
            checkBoxUseHardwareAcceleration.Checked = settings.UseHardwareAcceleration;
            numericMaxBitrate.Value = settings.MaxBitrateMbps;

            switch (settings.ConversionQuality)
            {
                case "High":
                    radioHigh.Checked = true;
                    break;
                case "Low":
                    radioLow.Checked = true;
                    break;
                default:
                    radioBalanced.Checked = true;
                    break;
            }
        }

        private void BtnBrowseFFmpeg_Click(object? sender, EventArgs e)
        {
            using var openFileDialog = new OpenFileDialog
            {
                Filter = "FFmpeg Executable|ffmpeg.exe|All Files|*.*",
                Title = "Select FFmpeg Executable"
            };

            if (openFileDialog.ShowDialog() == DialogResult.OK)
            {
                txtFFmpegPath.Text = openFileDialog.FileName;
            }
        }

        private async void BtnTestFFmpeg_Click(object? sender, EventArgs e)
        {
            var ffmpegPath = txtFFmpegPath.Text;
            if (string.IsNullOrWhiteSpace(ffmpegPath))
            {
                MessageBox.Show(this, "Please specify FFmpeg path first.", "Test FFmpeg",
                    MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            btnTestFFmpeg.Enabled = false;
            string message;
            var icon = MessageBoxIcon.Information;
            try
            {
                message = $"FFmpeg found.\n\n{await FFmpegTool.GetVersionAsync(ffmpegPath)}";
                if (checkBoxUseHardwareAcceleration.Checked)
                {
                    var hasNvenc = await FFmpegTool.CanUseNvencAsync(ffmpegPath);
                    message += hasNvenc
                        ? "\n\nNVIDIA encoding works."
                        : "\n\nNVIDIA encoding does not work on this computer. Slower software encoding will be used instead.";
                    icon = hasNvenc ? MessageBoxIcon.Information : MessageBoxIcon.Warning;
                }
            }
            catch (IOException ex)
            {
                message = ex.Message;
                icon = MessageBoxIcon.Error;
            }

            if (IsDisposed) return;
            btnTestFFmpeg.Enabled = true;
            MessageBox.Show(this, message, "Test FFmpeg", MessageBoxButtons.OK, icon);
        }

        private void BtnOK_Click(object? sender, EventArgs e)
        {
            settings.FFmpegPath = txtFFmpegPath.Text;
            settings.AutoConvertToMp4 = checkBoxAutoConvert.Checked;
            settings.DeleteTsAfterConversion = checkBoxDeleteAfterConversion.Checked;
            settings.UseHardwareAcceleration = checkBoxUseHardwareAcceleration.Checked;
            settings.MaxBitrateMbps = (int)numericMaxBitrate.Value;

            if (radioHigh.Checked)
                settings.ConversionQuality = "High";
            else if (radioLow.Checked)
                settings.ConversionQuality = "Low";
            else
                settings.ConversionQuality = "Balanced";

            try
            {
                settings.Save();
                DialogResult = DialogResult.OK;
                Close();
            }
            catch (Exception ex)
            {
                MessageBox.Show($"Error saving settings:\n\n{ex.Message}", "Save Settings",
                    MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }

        private void BtnCancel_Click(object? sender, EventArgs e)
        {
            DialogResult = DialogResult.Cancel;
            Close();
        }
    }
}
