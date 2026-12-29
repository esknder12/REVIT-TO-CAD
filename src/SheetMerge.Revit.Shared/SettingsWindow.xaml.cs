using System;
using System.IO;
using System.Windows;
using SheetMerge.Core;

namespace SheetMerge.Revit.Shared
{
    /// <summary>Settings dialog: defaults, AutoCAD location, licence (office build: check off), about.</summary>
    public partial class SettingsWindow : Window
    {
        public AppSettings Settings { get; private set; }
        public AutoCadInfo AutoCadInfo { get; private set; }

        private readonly AppSettings _original;

        public SettingsWindow(AppSettings current, AutoCadInfo autoCad, Window owner)
        {
            InitializeComponent();
            Owner = owner;
            _original = current ?? new AppSettings();
            AutoCadInfo = autoCad;

            FolderTextBox.Text = _original.LastFolder ?? string.Empty;
            TemplateTextBox.Text = string.IsNullOrWhiteSpace(_original.FileNameTemplate) ? "{project}_{preset}_{date}" : _original.FileNameTemplate;
            TimeoutTextBox.Text = (_original.MergeTimeoutMinutes < 1 ? 20 : _original.MergeTimeoutMinutes).ToString();
            DwgVersionCombo.Items.Add(DwgVersionInfo.DisplayName(DwgFileVersion.DWG2007));
            DwgVersionCombo.Items.Add(DwgVersionInfo.DisplayName(DwgFileVersion.DWG2010));
            DwgVersionCombo.Items.Add(DwgVersionInfo.DisplayName(DwgFileVersion.DWG2013));
            DwgVersionCombo.Items.Add(DwgVersionInfo.DisplayName(DwgFileVersion.DWG2018));
            DwgVersionCombo.SelectedItem = DwgVersionInfo.DisplayName(_original.DefaultDwgVersion);
            KeepTempCheckBox.IsChecked = _original.KeepTempFilesAlways;
            NumberPrefixCheckBox.IsChecked = _original.LayoutsUseSheetNumberPrefix;
            ConsolePathTextBox.Text = _original.AutoCadConsolePath ?? string.Empty;
            LicenceKeyTextBox.Text = _original.LicenceKey ?? string.Empty;
            LicenceKeyTextBox.IsEnabled = _original.LicenceCheckEnabled;
            LicenceStatusText.Text = _original.LicenceCheckEnabled
                ? "Licence check is enabled in this build. Enter your key below."
                : "This is the office build of SheetMerge: the licence check is switched off, so no key is needed. (The check sits behind its own interface for the commercial release.)";

            string version = "unknown";
            try { version = typeof(SettingsWindow).Assembly.GetName().Version.ToString(); } catch { }
            AboutTextBlock.Text = "SheetMerge — Revit sheets to one merged DWG." + Environment.NewLine + "Version " + version;

            RefreshDetectedText();
        }

        private void RefreshDetectedText()
        {
            if (AutoCadInfo != null && AutoCadInfo.IsFound)
            {
                DetectedTextBox.Text = AutoCadInfo.VersionLabel + Environment.NewLine + AutoCadInfo.ConsolePath;
            }
            else
            {
                DetectedTextBox.Text = "Not found. " + AutoCadLocator.DescribeNotFound();
            }
        }

        private void BrowseFolder_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                using (System.Windows.Forms.FolderBrowserDialog dialog = new System.Windows.Forms.FolderBrowserDialog())
                {
                    dialog.Description = "Choose the default output folder";
                    dialog.ShowNewFolderButton = true;
                    string current = FolderTextBox.Text.Trim();
                    if (!string.IsNullOrEmpty(current) && Directory.Exists(current)) dialog.SelectedPath = current;
                    if (dialog.ShowDialog(new Win32Owner(this)) == System.Windows.Forms.DialogResult.OK)
                    {
                        FolderTextBox.Text = dialog.SelectedPath;
                    }
                }
            }
            catch (Exception ex)
            {
                Log.Error("SettingsWindow: folder browse failed.", ex);
            }
        }

        private void BrowseConsole_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                Microsoft.Win32.OpenFileDialog dialog = new Microsoft.Win32.OpenFileDialog();
                dialog.Title = "Select accoreconsole.exe";
                dialog.Filter = "AutoCAD core console (accoreconsole.exe)|accoreconsole.exe|Executable files (*.exe)|*.exe";
                dialog.CheckFileExists = true;
                if (dialog.ShowDialog(this) == true)
                {
                    ConsolePathTextBox.Text = dialog.FileName;
                    AutoCadInfo = AutoCadLocator.Locate(dialog.FileName);
                    RefreshDetectedText();
                }
            }
            catch (Exception ex)
            {
                Log.Error("SettingsWindow: console browse failed.", ex);
            }
        }

        private void Locate_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                AutoCadInfo = AutoCadLocator.Locate(ConsolePathTextBox.Text.Trim());
                RefreshDetectedText();
            }
            catch (Exception ex)
            {
                Log.Error("SettingsWindow: locate failed.", ex);
            }
        }

        private void Cancel_Click(object sender, RoutedEventArgs e)
        {
            DialogResult = false;
            Close();
        }

        private void Save_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                AppSettings settings = new AppSettings();
                // Preserve fields this dialog does not edit.
                settings.LastPresetName = _original.LastPresetName;
                settings.LastExportSetupName = _original.LastExportSetupName;
                settings.DefaultDwgVersion = DwgVersionInfo.Parse(DwgVersionCombo.SelectedItem == null ? null : DwgVersionCombo.SelectedItem.ToString(), _original.DefaultDwgVersion);
                settings.LicenceCheckEnabled = _original.LicenceCheckEnabled;
                settings.WindowWidth = _original.WindowWidth;
                settings.WindowHeight = _original.WindowHeight;

                settings.LastFolder = FolderTextBox.Text.Trim();
                settings.FileNameTemplate = string.IsNullOrWhiteSpace(TemplateTextBox.Text) ? "{project}_{preset}_{date}" : TemplateTextBox.Text.Trim();
                int timeout;
                if (int.TryParse(TimeoutTextBox.Text.Trim(), out timeout) && timeout >= 1)
                {
                    settings.MergeTimeoutMinutes = Math.Min(timeout, 240);
                }
                else
                {
                    settings.MergeTimeoutMinutes = 20;
                }
                settings.KeepTempFilesAlways = KeepTempCheckBox.IsChecked == true;
                settings.LayoutsUseSheetNumberPrefix = NumberPrefixCheckBox.IsChecked == true;
                settings.AutoCadConsolePath = ConsolePathTextBox.Text.Trim();
                settings.LicenceKey = LicenceKeyTextBox.Text.Trim();

                Settings = settings;
                SettingsStore.SaveSettings(settings);
                DialogResult = true;
                Close();
            }
            catch (Exception ex)
            {
                Log.Error("SettingsWindow: save failed.", ex);
                MessageBox.Show(this, "Settings could not be saved: " + ex.Message, "SheetMerge", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }
    }
}
