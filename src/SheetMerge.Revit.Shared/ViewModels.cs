using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.Windows.Data;
using SheetMerge.Core;

namespace SheetMerge.Revit.Shared
{
    public class ViewModelBase : INotifyPropertyChanged
    {
        public event PropertyChangedEventHandler PropertyChanged;

        protected void Raise(string propertyName)
        {
            PropertyChangedEventHandler handler = PropertyChanged;
            if (handler != null) handler(this, new PropertyChangedEventArgs(propertyName));
        }

        protected bool Set<T>(ref T field, T value, string propertyName)
        {
            if (EqualityComparer<T>.Default.Equals(field, value)) return false;
            field = value;
            Raise(propertyName);
            return true;
        }
    }

    public class SheetRowViewModel : ViewModelBase
    {
        private bool _isChecked;

        public long ElementId { get; set; }
        public string SheetNumber { get; set; }
        public string SheetName { get; set; }
        public string DisciplineKey { get; set; }

        public event Action<SheetRowViewModel> CheckedChanged;

        public bool IsChecked
        {
            get { return _isChecked; }
            set
            {
                if (Set(ref _isChecked, value, "IsChecked"))
                {
                    Action<SheetRowViewModel> handler = CheckedChanged;
                    if (handler != null) handler(this);
                }
            }
        }

        public string DisplayText
        {
            get { return SheetNumber + "  " + SheetName; }
        }
    }

    public class SheetRunStatusViewModel : ViewModelBase
    {
        private string _status;

        public string SheetNumber { get; set; }
        public string SheetName { get; set; }

        public string Status
        {
            get { return _status; }
            set { Set(ref _status, value, "Status"); Raise("StatusBrushKey"); }
        }

        public string StatusBrushKey
        {
            get
            {
                switch (_status)
                {
                    case "Done": return "SuccessBrush";
                    case "Working": return "WarningBrush";
                    case "Failed": return "ErrorBrush";
                    default: return "MutedBrush";
                }
            }
        }

        public SheetRunStatusViewModel()
        {
            _status = "Waiting";
            SheetNumber = string.Empty;
            SheetName = string.Empty;
        }
    }

    public class DisciplineFilterOption
    {
        public string Key { get; set; }
        public string Label { get; set; }
        public DisciplineFilterOption(string key, string label) { Key = key; Label = label; }
    }

    public class PreviewTile
    {
        public string Number { get; set; }
        public double X { get; set; }
        public double Y { get; set; }
        public double Width { get; set; }
        public double Height { get; set; }
        public PreviewTile() { Number = string.Empty; }
    }

    /// <summary>''value.ToString() == ConverterParameter'' both ways (for segmented radio groups).</summary>
    public class EnumBoolConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            if (value == null || parameter == null) return false;
            return string.Equals(value.ToString(), parameter.ToString(), StringComparison.Ordinal);
        }

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        {
            bool isChecked = value is bool && (bool)value;
            if (!isChecked) return Binding.DoNothing;
            Type enumType = targetType.IsEnum ? targetType : null;
            if (enumType != null && parameter != null)
            {
                try { return Enum.Parse(enumType, parameter.ToString(), false); } catch { }
            }
            return Binding.DoNothing;
        }
    }

    public class BoolToVisibilityConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            bool visible = value is bool && (bool)value;
            return visible ? System.Windows.Visibility.Visible : System.Windows.Visibility.Collapsed;
        }

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        {
            return Binding.DoNothing;
        }
    }

    /// <summary>Zero items -> Visible, otherwise Collapsed (for the "no warnings" placeholder text).</summary>
    public class ZeroCountVisibleConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            int count = value is int ? (int)value : 1;
            return count == 0 ? System.Windows.Visibility.Visible : System.Windows.Visibility.Collapsed;
        }

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        {
            return Binding.DoNothing;
        }
    }

    public class DwgVersionDisplayConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            if (value is DwgFileVersion) return DwgVersionInfo.DisplayName((DwgFileVersion)value);
            return value == null ? string.Empty : value.ToString();
        }

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        {
            return Binding.DoNothing;
        }
    }

    public class MainViewModel : ViewModelBase
    {
        public const string NoExportSetupLabel = "(Revit defaults)";

        private string _searchText;
        private DisciplineFilterOption _disciplineFilter;
        private OutputMode _outputMode;
        private ArrangementMode _arrangement;
        private ScaleMode _scaleMode;
        private DwgFileVersion _dwgVersion;
        private string _gapText;
        private bool _gapIsAuto;
        private string _itemsPerRowText;
        private string _exportSetupDisplay;
        private string _folder;
        private string _fileName;
        private string _folderError;
        private bool _autoCadFound;
        private string _autoCadLabel;
        private double _zoomFactor;
        private string _state;
        private double _overallPercent;
        private string _progressText;
        private string _elapsedText;
        private string _step1State;
        private string _step2State;
        private string _step3State;
        private bool _applyingPreset;
        private ExportPreset _selectedPreset;
        private string _resultTitle;
        private string _resultSummary;
        private bool _showOpenDwg;
        private bool _showRetry;
        private bool _running;

        public string ProjectFileName { get; set; }
        public string RevitVersionLabel { get; set; }
        public int PlaceholderSheetCount { get; set; }

        public ObservableCollection<SheetRowViewModel> AllSheets { get; private set; }
        public ICollectionView FilteredSheets { get; private set; }
        public ObservableCollection<ExportPreset> Presets { get; private set; }
        public ObservableCollection<string> ExportSetups { get; private set; }
        public List<DwgFileVersion> DwgVersions { get; private set; }
        public List<DisciplineFilterOption> DisciplineFilters { get; private set; }
        public ObservableCollection<SheetRunStatusViewModel> RunStatuses { get; private set; }
        public ObservableCollection<string> ResultWarnings { get; private set; }

        public List<PreviewTile> PreviewTiles { get; private set; }
        public event Action PreviewChanged;

        public MainViewModel()
        {
            AllSheets = new ObservableCollection<SheetRowViewModel>();
            Presets = new ObservableCollection<ExportPreset>();
            ExportSetups = new ObservableCollection<string>();
            RunStatuses = new ObservableCollection<SheetRunStatusViewModel>();
            ResultWarnings = new ObservableCollection<string>();
            PreviewTiles = new List<PreviewTile>();
            DwgVersions = new List<DwgFileVersion>
            {
                DwgFileVersion.DWG2007, DwgFileVersion.DWG2010, DwgFileVersion.DWG2013, DwgFileVersion.DWG2018
            };
            DisciplineFilters = new List<DisciplineFilterOption>
            {
                new DisciplineFilterOption("All", "All disciplines"),
                new DisciplineFilterOption("Architecture", "Architecture (A)"),
                new DisciplineFilterOption("Structure", "Structure (S)"),
                new DisciplineFilterOption("MEP", "MEP (M / E / P)"),
                new DisciplineFilterOption("Civil", "Civil (C)"),
                new DisciplineFilterOption("Landscape", "Landscape (L)"),
                new DisciplineFilterOption("Other", "Other")
            };
            _disciplineFilter = DisciplineFilters[0];
            _outputMode = OutputMode.Both;
            _arrangement = ArrangementMode.Row;
            _scaleMode = ScaleMode.RealSize;
            _dwgVersion = DwgFileVersion.DWG2007;
            _gapText = "250";
            _gapIsAuto = false;
            _itemsPerRowText = "4";
            _exportSetupDisplay = NoExportSetupLabel;
            _folder = string.Empty;
            _fileName = string.Empty;
            _folderError = string.Empty;
            _autoCadLabel = string.Empty;
            _zoomFactor = 1.0;
            _state = "Main";
            _progressText = string.Empty;
            _elapsedText = "0.0 s";
            _step1State = "Waiting";
            _step2State = "Waiting";
            _step3State = "Waiting";
            _resultTitle = string.Empty;
            _resultSummary = string.Empty;

            FilteredSheets = CollectionViewSource.GetDefaultView(AllSheets);
            FilteredSheets.Filter = delegate (object item)
            {
                SheetRowViewModel row = item as SheetRowViewModel;
                if (row == null) return true;
                if (_disciplineFilter != null && !string.Equals(_disciplineFilter.Key, "All", StringComparison.Ordinal)
                    && !string.Equals(row.DisciplineKey, _disciplineFilter.Key, StringComparison.Ordinal))
                {
                    return false;
                }
                if (!string.IsNullOrWhiteSpace(_searchText))
                {
                    string q = _searchText.Trim();
                    string hay = row.SheetNumber + " " + row.SheetName;
                    if (hay.IndexOf(q, StringComparison.OrdinalIgnoreCase) < 0) return false;
                }
                return true;
            };
        }

        // ---- Sheets ----
        public string SearchText
        {
            get { return _searchText; }
            set { if (Set(ref _searchText, value, "SearchText")) FilteredSheets.Refresh(); }
        }

        public DisciplineFilterOption DisciplineFilter
        {
            get { return _disciplineFilter; }
            set { if (Set(ref _disciplineFilter, value, "DisciplineFilter")) FilteredSheets.Refresh(); }
        }

        public int TotalCount { get { return AllSheets.Count; } }

        public int SelectedCount
        {
            get
            {
                int n = 0;
                for (int i = 0; i < AllSheets.Count; i++) if (AllSheets[i].IsChecked) n++;
                return n;
            }
        }

        public string SelectedBadgeText
        {
            get { return SelectedCount + " of " + TotalCount + " selected"; }
        }

        public string SheetsFooterText
        {
            get
            {
                string text = SelectedBadgeText;
                if (PlaceholderSheetCount > 0) text += " · " + PlaceholderSheetCount + " placeholder sheet" + (PlaceholderSheetCount == 1 ? "" : "s") + " ignored";
                return text;
            }
        }

        public bool CanExport
        {
            get { return SelectedCount > 0 && !_running; }
        }

        public string ExportButtonText
        {
            get
            {
                if (SelectedCount == 0) return "Select at least one sheet";
                return "Export " + SelectedCount + (SelectedCount == 1 ? " sheet" : " sheets");
            }
        }

        public void NotifySelectionChanged()
        {
            Raise("SelectedCount");
            Raise("SelectedBadgeText");
            Raise("SheetsFooterText");
            Raise("CanExport");
            Raise("ExportButtonText");
            RefreshPreview();
        }

        public List<SheetRowViewModel> SelectedSheetsInOrder()
        {
            List<SheetRowViewModel> list = new List<SheetRowViewModel>();
            for (int i = 0; i < AllSheets.Count; i++) if (AllSheets[i].IsChecked) list.Add(AllSheets[i]);
            return list;
        }

        public void SelectAllVisible(bool select)
        {
            foreach (object item in FilteredSheets)
            {
                SheetRowViewModel row = item as SheetRowViewModel;
                if (row != null) row.IsChecked = select;
            }
            NotifySelectionChanged();
        }

        public void SelectRange(int fromIndex, int toIndex, bool value)
        {
            int lo = Math.Min(fromIndex, toIndex);
            int hi = Math.Max(fromIndex, toIndex);
            lo = Math.Max(lo, 0);
            hi = Math.Min(hi, AllSheets.Count - 1);
            for (int i = lo; i <= hi; i++) AllSheets[i].IsChecked = value;
            NotifySelectionChanged();
        }

        public void RefreshSheetFilter()
        {
            FilteredSheets.Refresh();
        }

        // ---- Output settings ----
        public OutputMode OutputMode
        {
            get { return _outputMode; }
            set { if (Set(ref _outputMode, value, "OutputMode")) RefreshPreview(); }
        }

        public ArrangementMode Arrangement
        {
            get { return _arrangement; }
            set { if (Set(ref _arrangement, value, "Arrangement")) { Raise("ItemsPerRowEnabled"); RefreshPreview(); } }
        }

        public bool ItemsPerRowEnabled { get { return _arrangement == ArrangementMode.Grid; } }

        public ScaleMode ScaleMode
        {
            get { return _scaleMode; }
            set { if (Set(ref _scaleMode, value, "ScaleMode")) RefreshPreview(); }
        }

        public DwgFileVersion DwgVersion
        {
            get { return _dwgVersion; }
            set { if (Set(ref _dwgVersion, value, "DwgVersion")) Raise("DwgVersionBadgeText"); }
        }

        public string DwgVersionBadgeText { get { return DwgVersionInfo.ShortName(_dwgVersion); } }

        public string GapText
        {
            get { return _gapText; }
            set { if (Set(ref _gapText, value, "GapText")) RefreshPreview(); }
        }

        public bool GapIsAuto
        {
            get { return _gapIsAuto; }
            set { if (Set(ref _gapIsAuto, value, "GapIsAuto")) { Raise("GapEnabled"); RefreshPreview(); } }
        }

        public bool GapEnabled { get { return !_gapIsAuto; } }

        public string ItemsPerRowText
        {
            get { return _itemsPerRowText; }
            set { if (Set(ref _itemsPerRowText, value, "ItemsPerRowText")) RefreshPreview(); }
        }

        public string ExportSetupDisplay
        {
            get { return _exportSetupDisplay; }
            set { Set(ref _exportSetupDisplay, value, "ExportSetupDisplay"); }
        }

        public string SelectedExportSetupName
        {
            get
            {
                if (string.IsNullOrEmpty(_exportSetupDisplay) || string.Equals(_exportSetupDisplay, NoExportSetupLabel, StringComparison.Ordinal))
                {
                    return string.Empty;
                }
                return _exportSetupDisplay;
            }
        }

        public string Folder
        {
            get { return _folder; }
            set { if (Set(ref _folder, value, "Folder")) ValidateFolderInline(); }
        }

        public string FolderError
        {
            get { return _folderError; }
            set { Set(ref _folderError, value, "FolderError"); Raise("FolderErrorVisible"); }
        }

        public bool FolderErrorVisible { get { return !string.IsNullOrEmpty(_folderError); } }

        public void ValidateFolderInline()
        {
            string folder = (_folder ?? string.Empty).Trim();
            if (folder.Length == 0) { FolderError = string.Empty; return; }
            if (!System.IO.Directory.Exists(folder)) { FolderError = "This folder does not exist yet; it will be created on export."; return; }
            FolderError = PreflightChecker.IsFolderWritable(folder) ? string.Empty : "This folder is not writable. Browse to a folder you can write to.";
        }

        public string FileName
        {
            get { return _fileName; }
            set { Set(ref _fileName, value, "FileName"); }
        }

        public bool LayoutsUseSheetNumberPrefix { get; set; }

        public double ParsedGapMm()
        {
            double value;
            if (double.TryParse(_gapText, NumberStyles.Float, CultureInfo.InvariantCulture, out value) && value >= 0) return value;
            return 250;
        }

        public int ParsedItemsPerRow()
        {
            int value;
            if (int.TryParse(_itemsPerRowText, out value) && value >= 1) return value;
            return 4;
        }

        // ---- AutoCAD status ----
        public bool AutoCadFound
        {
            get { return _autoCadFound; }
            set { if (Set(ref _autoCadFound, value, "AutoCadFound")) Raise("AutoCadMissingVisible"); }
        }

        public string AutoCadLabel
        {
            get { return _autoCadLabel; }
            set { Set(ref _autoCadLabel, value, "AutoCadLabel"); }
        }

        public bool AutoCadMissingVisible { get { return !_autoCadFound; } }

        // ---- Presets ----
        public ExportPreset SelectedPreset
        {
            get { return _selectedPreset; }
            set
            {
                if (Set(ref _selectedPreset, value, "SelectedPreset") && value != null && !_applyingPreset)
                {
                    ApplyPreset(value);
                }
            }
        }

        public void ApplyPreset(ExportPreset preset)
        {
            if (preset == null) return;
            _applyingPreset = true;
            try
            {
                OutputMode = preset.OutputMode;
                Arrangement = preset.Arrangement;
                ScaleMode = preset.ScaleMode;
                DwgVersion = preset.DwgVersion;
                GapIsAuto = preset.GapIsAuto;
                GapText = preset.GapMm.ToString("0.###", CultureInfo.InvariantCulture);
                ItemsPerRowText = preset.ItemsPerRow.ToString(CultureInfo.InvariantCulture);
                LayoutsUseSheetNumberPrefix = preset.LayoutsUseSheetNumberPrefix;
                if (!string.IsNullOrWhiteSpace(preset.FileNameTemplate)) FileName = preset.FileNameTemplate;
                string setup = preset.ExportSetupName ?? string.Empty;
                ExportSetupDisplay = string.IsNullOrEmpty(setup) ? NoExportSetupLabel : setup;

                if (preset.SheetNumbers != null && preset.SheetNumbers.Count > 0)
                {
                    HashSet<string> wanted = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    for (int i = 0; i < preset.SheetNumbers.Count; i++) wanted.Add(preset.SheetNumbers[i]);
                    for (int i = 0; i < AllSheets.Count; i++)
                    {
                        AllSheets[i].IsChecked = wanted.Contains(AllSheets[i].SheetNumber);
                    }
                    NotifySelectionChanged();
                }
                RefreshPreview();
            }
            finally
            {
                _applyingPreset = false;
            }
        }

        public ExportPreset CapturePreset(string name)
        {
            ExportPreset preset = new ExportPreset();
            preset.Name = name;
            preset.OutputMode = OutputMode;
            preset.Arrangement = Arrangement;
            preset.ScaleMode = ScaleMode;
            preset.DwgVersion = DwgVersion;
            preset.GapMm = ParsedGapMm();
            preset.GapIsAuto = GapIsAuto;
            preset.ItemsPerRow = ParsedItemsPerRow();
            preset.ExportSetupName = SelectedExportSetupName;
            preset.LayoutsUseSheetNumberPrefix = LayoutsUseSheetNumberPrefix;
            preset.FileNameTemplate = string.IsNullOrWhiteSpace(FileName) ? "{project}_{preset}_{date}" : FileName;
            for (int i = 0; i < AllSheets.Count; i++)
            {
                if (AllSheets[i].IsChecked) preset.SheetNumbers.Add(AllSheets[i].SheetNumber);
            }
            return preset;
        }

        public void SetSelectedPresetQuietly(ExportPreset preset)
        {
            _applyingPreset = true;
            try { SelectedPreset = preset; }
            finally { _applyingPreset = false; }
            Raise("SelectedPreset");
            if (preset != null) ApplyPreset(preset);
        }

        // ---- Preview ----
        public double ZoomFactor
        {
            get { return _zoomFactor; }
            set { if (Set(ref _zoomFactor, value, "ZoomFactor")) { Raise("ZoomPercentText"); RaisePreviewChanged(); } }
        }

        public string ZoomPercentText
        {
            get { return Math.Round(_zoomFactor * 100).ToString(CultureInfo.InvariantCulture) + "%"; }
        }

        public void ZoomIn() { ZoomFactor = Math.Min(ZoomFactor + 0.25, 8.0); }
        public void ZoomOut() { ZoomFactor = Math.Max(ZoomFactor - 0.25, 0.25); }
        public void ZoomFit() { ZoomFactor = 1.0; }

        public string PreviewHeaderText
        {
            get { return ExportOrchestrator.DescribeOutputMode(_outputMode) + " · " + ArrangementEngine.Describe(_arrangement, ParsedItemsPerRow(), SelectedCount); }
        }

        public string PreviewTileCountText
        {
            get { return SelectedCount + (SelectedCount == 1 ? " tile" : " tiles"); }
        }

        public string PreviewGapText
        {
            get
            {
                if (_gapIsAuto)
                {
                    List<TileSize> sizes = EstimateTileSizes(SelectedSheetsInOrder());
                    double gap = ArrangementEngine.ResolveGap(sizes, ParsedGapMm(), true);
                    return "Gap: auto (10% = " + gap.ToString("0", CultureInfo.InvariantCulture) + " mm)";
                }
                return "Gap: " + ParsedGapMm().ToString("0.###", CultureInfo.InvariantCulture) + " mm";
            }
        }

        public void RefreshPreview()
        {
            List<SheetRowViewModel> selected = SelectedSheetsInOrder();
            List<TileSize> sizes = EstimateTileSizes(selected);
            List<TilePlacement> placements = ArrangementEngine.Arrange(sizes, _arrangement, ParsedGapMm(), _gapIsAuto, ParsedItemsPerRow());
            PreviewTiles.Clear();
            for (int i = 0; i < placements.Count; i++)
            {
                PreviewTile tile = new PreviewTile();
                tile.Number = selected[i].SheetNumber;
                tile.X = placements[i].X;
                tile.Y = placements[i].Y;
                tile.Width = placements[i].Width;
                tile.Height = placements[i].Height;
                PreviewTiles.Add(tile);
            }
            Raise("PreviewHeaderText");
            Raise("PreviewTileCountText");
            Raise("PreviewGapText");
            RaisePreviewChanged();
        }

        private List<TileSize> EstimateTileSizes(List<SheetRowViewModel> selected)
        {
            // Preview-only estimates from title-block paper size. The merger measures the
            // real DWG extents, so these numbers never affect the output file.
            Dictionary<long, SheetSelectionInfo> byId = new Dictionary<long, SheetSelectionInfo>();
            for (int i = 0; i < SheetInfos.Count; i++) byId[SheetInfos[i].ElementId] = SheetInfos[i];

            List<TileSize> sizes = new List<TileSize>();
            for (int i = 0; i < selected.Count; i++)
            {
                double w = 841, h = 594;
                double factor = 1.0;
                SheetSelectionInfo info;
                if (byId.TryGetValue(selected[i].ElementId, out info) && info != null)
                {
                    if (info.PaperWidthMm > 10) w = info.PaperWidthMm;
                    if (info.PaperHeightMm > 10) h = info.PaperHeightMm;
                    if (_scaleMode == ScaleMode.RealSize && info.MainViewportScale > 0) factor = info.MainViewportScale;
                }
                sizes.Add(new TileSize(w * factor, h * factor));
            }
            return sizes;
        }

        public List<SheetSelectionInfo> SheetInfos { get; set; }

        private void RaisePreviewChanged()
        {
            Action handler = PreviewChanged;
            if (handler != null) handler();
        }

        // ---- Run state ----
        public string State
        {
            get { return _state; }
            set
            {
                if (Set(ref _state, value, "State"))
                {
                    Raise("IsMainState");
                    Raise("IsProgressState");
                    Raise("IsResultState");
                }
            }
        }

        public bool IsMainState { get { return string.Equals(_state, "Main", StringComparison.Ordinal); } }
        public bool IsProgressState { get { return string.Equals(_state, "Progress", StringComparison.Ordinal); } }
        public bool IsResultState { get { return string.Equals(_state, "Result", StringComparison.Ordinal); } }

        public bool Running
        {
            get { return _running; }
            set { _running = value; Raise("CanExport"); Raise("Running"); }
        }

        public double OverallPercent
        {
            get { return _overallPercent; }
            set { if (Set(ref _overallPercent, value, "OverallPercent")) Raise("OverallPercentText"); }
        }

        public string OverallPercentText
        {
            get { return Math.Round(_overallPercent).ToString(CultureInfo.InvariantCulture) + "%"; }
        }

        public string ProgressText
        {
            get { return _progressText; }
            set { Set(ref _progressText, value, "ProgressText"); }
        }

        public string ElapsedText
        {
            get { return _elapsedText; }
            set { Set(ref _elapsedText, value, "ElapsedText"); }
        }

        public string Step1State
        {
            get { return _step1State; }
            set { Set(ref _step1State, value, "Step1State"); }
        }

        public string Step2State
        {
            get { return _step2State; }
            set { Set(ref _step2State, value, "Step2State"); }
        }

        public string Step3State
        {
            get { return _step3State; }
            set { Set(ref _step3State, value, "Step3State"); }
        }

        public string ResultTitle
        {
            get { return _resultTitle; }
            set { Set(ref _resultTitle, value, "ResultTitle"); }
        }

        public string ResultSummary
        {
            get { return _resultSummary; }
            set { Set(ref _resultSummary, value, "ResultSummary"); }
        }

        public bool ShowOpenDwg
        {
            get { return _showOpenDwg; }
            set { Set(ref _showOpenDwg, value, "ShowOpenDwg"); }
        }

        public bool ShowRetry
        {
            get { return _showRetry; }
            set { Set(ref _showRetry, value, "ShowRetry"); }
        }

        public void BeginRun(List<SheetRowViewModel> sheets)
        {
            RunStatuses.Clear();
            ResultWarnings.Clear();
            for (int i = 0; i < sheets.Count; i++)
            {
                SheetRunStatusViewModel status = new SheetRunStatusViewModel();
                status.SheetNumber = sheets[i].SheetNumber;
                status.SheetName = sheets[i].SheetName;
                status.Status = "Waiting";
                RunStatuses.Add(status);
            }
            OverallPercent = 0;
            Step1State = "Working";
            Step2State = "Waiting";
            Step3State = "Waiting";
            ElapsedText = "0.0 s";
            Running = true;
        }

        public void SetRunStatus(string sheetNumber, string status)
        {
            for (int i = 0; i < RunStatuses.Count; i++)
            {
                if (string.Equals(RunStatuses[i].SheetNumber, sheetNumber, StringComparison.OrdinalIgnoreCase))
                {
                    RunStatuses[i].Status = status;
                    return;
                }
            }
        }

        public void EndRun()
        {
            Running = false;
        }
    }

}
