using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Markup;
using System.Windows.Threading;

namespace BackgroundNwcExport
{
    /// <summary>Behavior of the window that MainWindow.xaml describes.</summary>
    public class MainWindow
    {
        public Window Window { get; }

        private UserSettings _settings = UserSettings.Load();
        private readonly ObservableCollection<ModelItem> _models = new ObservableCollection<ModelItem>();
        private readonly ListBox _modelList, _viewList;
        private readonly TextBox _search, _keywords, _output, _pattern, _faceting, _log;
        private readonly RadioButton _scopeAll;
        private readonly CheckBox _tickedOnly, _links, _shared, _properties, _rooms, _levels;
        private readonly TextBlock _unreadNote, _viewHint, _viewCount, _namePreview, _status, _clock;
        private readonly ProgressBar _progress;
        private readonly Button _export, _stop, _showRevit, _openFolder, _remove, _read;
        private readonly UIElement _logPanel, _noModels;
        private readonly UIElement[] _lockWhileRunning;
        private readonly Stopwatch _elapsed = new Stopwatch();
        private readonly DispatcherTimer _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        private List<ViewItem> _shownViews = new List<ViewItem>();
        private bool _running;
        private bool _stopRequested;
        private RevitHost _host;

        public MainWindow()
        {
            using (Stream xaml = typeof(MainWindow).Assembly.GetManifestResourceStream("MainWindow.xaml"))
                Window = (Window)XamlReader.Load(xaml);

            _modelList = Find<ListBox>("ModelList");
            _viewList = Find<ListBox>("ViewList");
            _search = Find<TextBox>("ViewSearch");
            _keywords = Find<TextBox>("Keywords");
            _output = Find<TextBox>("Output");
            _pattern = Find<TextBox>("Pattern");
            _faceting = Find<TextBox>("Faceting");
            _log = Find<TextBox>("LogBox");
            _scopeAll = Find<RadioButton>("ScopeAll");
            _tickedOnly = Find<CheckBox>("TickedOnly");
            _unreadNote = Find<TextBlock>("UnreadNote");
            _links = Find<CheckBox>("Links");
            _shared = Find<CheckBox>("SharedCoords");
            _properties = Find<CheckBox>("Properties");
            _rooms = Find<CheckBox>("Rooms");
            _levels = Find<CheckBox>("Levels");
            _viewHint = Find<TextBlock>("ViewHint");
            _viewCount = Find<TextBlock>("ViewCount");
            _namePreview = Find<TextBlock>("NamePreview");
            _status = Find<TextBlock>("StatusText");
            _clock = Find<TextBlock>("Clock");
            _progress = Find<ProgressBar>("Progress");
            _export = Find<Button>("ExportButton");
            _stop = Find<Button>("StopButton");
            _showRevit = Find<Button>("ShowRevitButton");
            _openFolder = Find<Button>("OpenFolderButton");
            _remove = Find<Button>("RemoveButton");
            _read = Find<Button>("ReadButton");
            _logPanel = Find<UIElement>("LogPanel");
            _noModels = Find<UIElement>("NoModels");
            _lockWhileRunning = new[]
            {
                Find<UIElement>("ModelTools"), Find<UIElement>("ModelButtons"),
                Find<UIElement>("ViewPanel"), Find<UIElement>("SettingsPanel")
            };

            OnClick("AddButton", AddModels);
            OnClick("AddFolderButton", AddFolder);
            OnClick("RemoveButton", RemoveModels);
            OnClick("SaveListButton", SaveList);
            OnClick("LoadListButton", LoadList);
            OnClick("AllButton", () => TickViews(view => true));
            OnClick("NoneButton", () => TickViews(view => false));
            OnClick("MatchButton", () => TickViews(view => Naming.MatchesKeywords(view.Name, _keywords.Text)));
            OnClick("BrowseButton", BrowseOutput);
            OnClick("OpenFolderButton", OpenOutput);
            OnClick("StopButton", Stop);
            OnClick("ShowRevitButton", () => _host?.ShowRevit());
            OnClick("LogButton", ToggleLog);
            OnClick("CopyLogButton", () => { if (_log.Text.Length > 0) Clipboard.SetDataObject(_log.Text); });
            OnClick("MinButton", () => Window.WindowState = WindowState.Minimized);
            OnClick("MaxButton", () => Window.WindowState =
                Window.WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized);
            OnClick("CloseButton", Window.Close);
            _read.Click += async (s, e) => await RunAsync(export: false);
            _export.Click += async (s, e) => await RunAsync(export: true);

            _modelList.ItemsSource = _models;
            _modelList.SelectionChanged += (s, e) => OnModelHighlighted();
            _scopeAll.Checked += (s, e) => ShowViews();
            _scopeAll.Unchecked += (s, e) => ShowViews();
            _tickedOnly.Click += (s, e) => ShowViews();
            _viewList.AddHandler(System.Windows.Controls.Primitives.ButtonBase.ClickEvent, new RoutedEventHandler(OnViewListClick));
            _search.TextChanged += (s, e) => ShowViews();
            _pattern.TextChanged += (s, e) => UpdateSummary();
            _models.CollectionChanged += (s, e) => ShowViews();
            _timer.Tick += (s, e) => ShowClock();
            Window.StateChanged += (s, e) => FitMaximized();
            Window.DragOver += OnDragOver;
            Window.Drop += OnDrop;
            Window.Closing += OnClosing;

            List<int> years = RevitHost.InstalledYears().ToList();
            Find<TextBlock>("RevitText").Text = years.Count > 0
                ? "Revit " + string.Join(", ", years) + " found" : "No Revit from 2022 to 2027 was found on this PC";

            _clock.Text = "";
            SetRunning(false);
            LoadSettings();
            _status.Text = "Ready";
        }

        private T Find<T>(string name) => (T)Window.FindName(name);

        private void OnClick(string name, Action action) => Find<Button>(name).Click += (s, e) => action();

        private void OnClosing(object sender, CancelEventArgs e)
        {
            if (_running)
            {
                e.Cancel = true;
                Stop();
                return;
            }
            SaveSettings();
        }

        /// <summary>A maximized window with its own title bar extends past the screen by the resize border.</summary>
        private void FitMaximized()
        {
            bool maximized = Window.WindowState == WindowState.Maximized;
            Thickness border = SystemParameters.WindowResizeBorderThickness;
            Find<Grid>("Root").Margin = maximized
                ? new Thickness(border.Left + 4, border.Top + 4, border.Right + 4, border.Bottom + 4) : new Thickness(0);
        }

        // ---------- settings ----------

        private void LoadSettings()
        {
            foreach (ModelItem model in _settings.Models) AddModel(model);
            _keywords.Text = _settings.Keywords;
            _output.Text = _settings.OutputFolder;
            _pattern.Text = _settings.NamePattern;
            _links.IsChecked = _settings.Nwc.ExportLinks;
            _shared.IsChecked = _settings.Nwc.SharedCoordinates;
            _properties.IsChecked = _settings.Nwc.ElementProperties;
            _rooms.IsChecked = _settings.Nwc.RoomGeometry;
            _levels.IsChecked = _settings.Nwc.DivideIntoLevels;
            _faceting.Text = _settings.Nwc.FacetingFactor.ToString(CultureInfo.InvariantCulture);
            _modelList.SelectedItem = _models.FirstOrDefault();
            ShowViews();
        }

        private void SaveSettings()
        {
            _settings.Models = _models.ToList();
            _settings.Keywords = _keywords.Text;
            _settings.OutputFolder = _output.Text.Trim();
            _settings.NamePattern = _pattern.Text.Trim();
            _settings.Nwc.ExportLinks = _links.IsChecked == true;
            _settings.Nwc.SharedCoordinates = _shared.IsChecked == true;
            _settings.Nwc.ElementProperties = _properties.IsChecked == true;
            _settings.Nwc.RoomGeometry = _rooms.IsChecked == true;
            _settings.Nwc.DivideIntoLevels = _levels.IsChecked == true;
            if (double.TryParse(_faceting.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out double f) && f > 0)
                _settings.Nwc.FacetingFactor = f;
            try { _settings.Save(); }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                Log("Settings were not saved: " + ex.Message);
            }
        }

        // ---------- model list ----------

        private void AddModels()
        {
            var dialog = new Microsoft.Win32.OpenFileDialog { Filter = "Revit models (*.rvt)|*.rvt", Multiselect = true };
            if (dialog.ShowDialog(Window) == true)
                foreach (string path in dialog.FileNames) AddModel(new ModelItem { Path = path });
        }

        private void AddFolder()
        {
            string folder = PickFolder("Add every Revit model in this folder");
            if (folder == null) return;
            foreach (string path in Directory.GetFiles(folder, "*.rvt").Where(p => !IsBackup(p)))
                AddModel(new ModelItem { Path = path });
        }

        /// <summary>Revit backups are named like "model.0001.rvt".</summary>
        private static bool IsBackup(string path)
        {
            string end = System.IO.Path.GetExtension(System.IO.Path.GetFileNameWithoutExtension(path));
            return end.Length == 5 && end.Skip(1).All(char.IsDigit);
        }

        private void AddModel(ModelItem model)
        {
            if (_models.Any(m => string.Equals(m.Path, model.Path, StringComparison.OrdinalIgnoreCase))) return;
            try
            {
                model.Year = RvtFile.ReadYear(model.Path);
                model.Info = model.Year.ToString();
            }
            catch (Exception ex)
            {
                model.Info = "?";
                model.SetStatus(ex.Message, "Failed");
            }
            model.PropertyChanged += (s, e) => { if (e.PropertyName == nameof(ModelItem.Selected)) ShowViews(); };
            Watch(model);
            _models.Add(model);
        }

        private void RemoveModels()
        {
            foreach (ModelItem model in _modelList.SelectedItems.Cast<ModelItem>().ToList()) _models.Remove(model);
        }

        private void OnDragOver(object sender, DragEventArgs e)
        {
            e.Effects = !_running && e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
            e.Handled = true;
        }

        private void OnDrop(object sender, DragEventArgs e)
        {
            if (_running || !(e.Data.GetData(DataFormats.FileDrop) is string[] paths)) return;
            foreach (string path in paths.Where(p => p.EndsWith(".rvt", StringComparison.OrdinalIgnoreCase) && File.Exists(p)))
                AddModel(new ModelItem { Path = path });
        }

        // ---------- views ----------

        /// <summary>Keeps the counters right when views are ticked.</summary>
        private void Watch(ModelItem model)
        {
            foreach (ViewItem view in model.Views)
            {
                view.Model = model;
                view.PropertyChanged += (s, e) => { model.RefreshViewCount(); UpdateSummary(); };
            }
            model.RefreshViewCount();
        }

        private bool ShowsAllModels => _scopeAll.IsChecked == true;

        private List<ModelItem> ModelsInScope() => ShowsAllModels
            ? _models.Where(m => m.Selected).ToList()
            : _models.Where(m => m == _modelList.SelectedItem).ToList();

        /// <summary>Rebuilds the list from the scope, the name filter and "Ticked only".</summary>
        private void ShowViews()
        {
            string filter = _search.Text.Trim();
            List<ModelItem> scope = ModelsInScope();
            List<ViewItem> shown = scope.SelectMany(m => m.Views)
                .Where(v => v.Name.IndexOf(filter, StringComparison.CurrentCultureIgnoreCase) >= 0)
                .Where(v => _tickedOnly.IsChecked != true || v.Selected).ToList();
            _shownViews = shown;

            var grouped = new ListCollectionView(shown);
            grouped.GroupDescriptions.Add(new PropertyGroupDescription(nameof(ViewItem.Model)));
            _viewList.ItemsSource = grouped;

            int unread = scope.Count(m => !m.ViewsRead);
            if (scope.Count == 0)
                _viewHint.Text = ShowsAllModels ? "Tick a model to see its views." : "Click a model to see its views.";
            else if (unread == scope.Count)
                _viewHint.Text = "Click Read 3D views to get the list. It is remembered for next time.";
            else
                _viewHint.Text = shown.Count == 0 ? "No view matches the filter." : "";
            _unreadNote.Text = unread > 0 && unread < scope.Count
                ? unread + (unread == 1 ? " model is" : " models are") + " not in this list yet. Click Read 3D views." : "";
            _unreadNote.Visibility = _unreadNote.Text == "" ? Visibility.Collapsed : Visibility.Visible;
            UpdateSummary();
        }

        private void OnModelHighlighted()
        {
            if (!ShowsAllModels) { ShowViews(); return; }
            UpdateSummary();
            ViewItem first = _shownViews.FirstOrDefault(v => v.Model == _modelList.SelectedItem);
            if (first != null) _viewList.ScrollIntoView(first);
        }

        /// <summary>The check box in a model's heading: unticks its shown views when all are ticked, otherwise ticks them.</summary>
        private void OnViewListClick(object sender, RoutedEventArgs e)
        {
            if (!(e.OriginalSource is CheckBox box) || !"group".Equals(box.Tag)) return;
            List<ViewItem> views = ((CollectionViewGroup)box.DataContext).Items.Cast<ViewItem>().ToList();
            bool tick = views.Any(v => !v.Selected);
            foreach (ViewItem view in views) view.Selected = tick;
            // A click changes the box by itself; show the real state again.
            views[0].Model.RefreshViewCount();
            box.GetBindingExpression(System.Windows.Controls.Primitives.ToggleButton.IsCheckedProperty)?.UpdateTarget();
        }

        /// <summary>Works on the views that the filter shows now, so it can be used across models.</summary>
        private void TickViews(Func<ViewItem, bool> rule)
        {
            foreach (ViewItem view in _shownViews) view.Selected = rule(view);
        }

        /// <summary>Refreshes every count and label that depends on the ticks.</summary>
        private void UpdateSummary()
        {
            var current = _modelList.SelectedItem as ModelItem;
            List<ModelItem> scope = ModelsInScope();
            int total = scope.Sum(m => m.Views.Count);
            _viewCount.Text = total > 0 ? scope.Sum(m => m.SelectedViews) + " of " + total + " ticked" : "";
            _noModels.Visibility = _models.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            _remove.IsEnabled = current != null;
            _read.IsEnabled = _models.Any(m => m.Selected);

            int views = _models.Where(m => m.Selected).Sum(m => m.SelectedViews);
            _export.Content = _running ? "Working..." : views == 0 ? "Export NWC" : "Export " + views + (views == 1 ? " view" : " views");
            _export.IsEnabled = !_running && views > 0;

            string sampleModel = current?.Name ?? "Model";
            string sampleView = current?.Views.FirstOrDefault(v => v.Selected)?.Name ?? "View";
            _namePreview.Text = Naming.FileName(_pattern.Text, sampleModel, sampleView, new HashSet<string>()) + ".nwc";
        }

        // ---------- lists shared with the team ----------

        private const string ListFilter = "NWC export list (*.nwclist)|*.nwclist";

        private void SaveList()
        {
            var dialog = new Microsoft.Win32.SaveFileDialog { Filter = ListFilter };
            if (dialog.ShowDialog(Window) != true) return;
            SaveSettings();
            try { _settings.SaveTo(dialog.FileName); Say("List saved to " + dialog.FileName); }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) { Say("List was not saved: " + ex.Message); }
        }

        private void LoadList()
        {
            var dialog = new Microsoft.Win32.OpenFileDialog { Filter = ListFilter };
            if (dialog.ShowDialog(Window) != true) return;
            try
            {
                _modelList.SelectedItem = null;
                _settings = UserSettings.LoadFrom(dialog.FileName);
                _models.Clear();
                LoadSettings();
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is InvalidOperationException)
            {
                Say("List was not loaded: " + ex.Message);
            }
        }

        private void BrowseOutput()
        {
            string folder = PickFolder("NWC output folder");
            if (folder != null) _output.Text = folder;
        }

        private string PickFolder(string title)
        {
            using (var dialog = new System.Windows.Forms.FolderBrowserDialog { Description = title })
                return dialog.ShowDialog() == System.Windows.Forms.DialogResult.OK ? dialog.SelectedPath : null;
        }

        private void OpenOutput()
        {
            if (Directory.Exists(_output.Text.Trim()))
                Process.Start(new ProcessStartInfo(_output.Text.Trim()) { UseShellExecute = true });
        }

        // ---------- batch ----------

        private async Task RunAsync(bool export)
        {
            if (_running) return;
            List<ModelItem> models = _models.Where(m => m.Selected).ToList();
            if (models.Count == 0) { Say("Tick at least one model."); return; }
            if (export && !System.IO.Path.IsPathRooted(_output.Text.Trim())) { Say("Choose an output folder first."); _output.Focus(); return; }
            if (export)
            {
                foreach (ModelItem model in models.Where(m => !m.Views.Any(v => v.Selected)))
                    model.SetStatus(model.ViewsRead ? "No view ticked, skipped" : "Views not read, skipped", "Warning");
                models = models.Where(m => m.Views.Any(v => v.Selected)).ToList();
            }

            SaveSettings();
            SetRunning(true);
            _progress.Maximum = Math.Max(1, export ? models.Sum(m => m.SelectedViews) : models.Count);
            _progress.Value = 0;
            int done = 0, failed = 0;
            var usedNames = new HashSet<string>();
            try
            {
                foreach (IGrouping<int, ModelItem> group in models.GroupBy(ChooseRevit).OrderBy(g => g.Key).ToList())
                {
                    if (_stopRequested) break;
                    if (group.Key == 0 || !RevitHost.RunnerInstalled(group.Key))
                    {
                        string reason = group.Key == 0
                            ? "No installed Revit can open this version."
                            : "Run install.bat once more, Revit " + group.Key + " is not set up yet.";
                        foreach (ModelItem model in group) { Fail(model, reason); failed++; Advance(model, export); }
                        continue;
                    }

                    var open = new HashSet<ModelItem>(group);
                    Say("Starting Revit " + group.Key + " in the background...");
                    foreach (ModelItem model in open) model.SetStatus("Waiting");
                    _host = new RevitHost();
                    string error = await _host.RunAsync(group.Key, CreateJob(group, export, usedNames), e =>
                    {
                        ModelItem model = e.Index >= 0 ? _models[e.Index] : null;
                        switch (e.Kind)
                        {
                            case EventKind.Log: Log(e.Text); break;
                            case EventKind.Status:
                                model.SetStatus(e.Text, "Busy");
                                if (e.Text.StartsWith("Opening"))
                                {
                                    Say("Opening " + model.Name);
                                    model.NewViews.Clear();
                                    model.Saved = model.Failed = 0;
                                    model.Progress = 0;
                                }
                                else
                                {
                                    _status.Text = e.Text + " from " + model.Name;
                                }
                                break;
                            case EventKind.View: model.NewViews.Add(e.Text); break;
                            case EventKind.ViewsDone: UpdateViews(model, model.NewViews); break;
                            case EventKind.Saved: model.Saved++; done++; Log("Saved " + e.Text); ViewFinished(model); break;
                            case EventKind.ViewFailed: model.Failed++; failed++; Log("FAILED " + model.Name + " / " + e.Text); ViewFinished(model); break;
                            case EventKind.ModelFailed: Fail(model, e.Text); failed++; open.Remove(model); Advance(model, export); break;
                            case EventKind.ModelDone:
                                if (!export) done++;
                                model.SetStatus(!export ? model.Views.Count + " views read"
                                    : model.Saved + " exported" + (model.Failed > 0 ? ", " + model.Failed + " failed" : "")
                                        + (model.Saved + model.Failed < model.SelectedViews ? ", stopped" : ""),
                                    export && model.Saved < model.SelectedViews ? "Warning" : "Done");
                                open.Remove(model);
                                if (!export) _progress.Value++;
                                break;
                        }
                    }, Log);
                    _host = null;

                    foreach (ModelItem model in open)
                    {
                        if (error == null) { model.SetStatus("Stopped", "Warning"); continue; }
                        Fail(model, error);
                        failed++;
                    }
                }
            }
            catch (Exception ex)
            {
                failed++;
                Log("FAILED: " + ex.Message);
            }
            finally
            {
                _host = null;
                SetRunning(false);
                SaveSettings();
                if (_modelList.SelectedItem == null && models.Count > 0) _modelList.SelectedItem = models[0];
                ShowViews();
            }
            Say((_stopRequested ? "Stopped. " : "Finished. ") + done + (export ? " NWC exported, " : " models read, ")
                + failed + " failed.");
        }

        /// <summary>The Revit year the file was saved in, or the nearest newer one that is installed. 0 when there is none.</summary>
        private static int ChooseRevit(ModelItem model) =>
            model.Year == 0 ? 0 : RevitHost.InstalledYears().Where(year => year >= model.Year).DefaultIfEmpty(0).Min();

        private Job CreateJob(IEnumerable<ModelItem> models, bool export, ISet<string> usedNames)
        {
            return new Job
            {
                Export = export,
                OutputFolder = _settings.OutputFolder,
                Nwc = _settings.Nwc,
                Models = models.Select(model => new JobModel
                {
                    Index = _models.IndexOf(model),
                    Path = model.Path,
                    Views = !export ? new List<JobView>() : model.Views.Where(v => v.Selected).Select(v => new JobView
                    {
                        Name = v.Name,
                        FileName = Naming.FileName(_settings.NamePattern, model.Name, v.Name, usedNames)
                    }).ToList()
                }).ToList()
            };
        }

        private void Fail(ModelItem model, string reason)
        {
            model.SetStatus(reason, "Failed");
            Log("FAILED " + model.Name + ": " + reason);
        }

        private void Stop()
        {
            _stopRequested = true;
            _host?.RequestStop();
            Say("Stopping after the current step...");
        }

        /// <summary>Keeps earlier ticks; new views are ticked when they match the words.</summary>
        private void UpdateViews(ModelItem model, List<string> names)
        {
            Dictionary<string, bool> before = model.Views.ToDictionary(v => v.Name, v => v.Selected);
            model.Views = names.Select(n => new ViewItem
            {
                Name = n,
                Selected = before.TryGetValue(n, out bool ticked) ? ticked : Naming.MatchesKeywords(n, _settings.Keywords)
            }).ToList();
            model.ViewsRead = true;
            Watch(model);
        }

        private void ViewFinished(ModelItem model)
        {
            model.Progress = (double)(model.Saved + model.Failed) / model.SelectedViews;
            _progress.Value++;
        }

        /// <summary>Moves the total forward past a model that could not be processed.</summary>
        private void Advance(ModelItem model, bool export) =>
            _progress.Value += export ? model.SelectedViews : 1;

        private void SetRunning(bool running)
        {
            _running = running;
            if (running)
            {
                _stopRequested = false;
                _elapsed.Restart();
                _timer.Start();
                ShowClock();
            }
            else
            {
                _elapsed.Stop();
                _timer.Stop();
            }
            foreach (UIElement element in _lockWhileRunning) element.IsEnabled = !running;
            Visibility onlyRunning = running ? Visibility.Visible : Visibility.Collapsed;
            _stop.Visibility = onlyRunning;
            _showRevit.Visibility = onlyRunning;
            _openFolder.Visibility = running ? Visibility.Collapsed : Visibility.Visible;
            UpdateSummary();
        }

        private void ShowClock() => _clock.Text = _elapsed.Elapsed.ToString(@"hh\:mm\:ss");

        private void ToggleLog() => _logPanel.Visibility =
            _logPanel.Visibility == Visibility.Visible ? Visibility.Collapsed : Visibility.Visible;

        /// <summary>Shows the text next to the progress bar and keeps it in the log.</summary>
        private void Say(string text)
        {
            _status.Text = text;
            Log(text);
        }

        private void Log(string text)
        {
            _log.AppendText(DateTime.Now.ToString("HH:mm:ss") + "  " + text + Environment.NewLine);
            _log.ScrollToEnd();
        }
    }
}
