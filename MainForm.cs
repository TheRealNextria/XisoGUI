//
// MainForm.cs — XisoGUI main window (built-in XISO extractor, no extract-xiso.exe needed)
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace XisoGUI
{
    public partial class MainForm : Form
    {
        private readonly List<WorkItem> _queue = new List<WorkItem>();
        private readonly HashSet<string> _seenPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private CancellationTokenSource? _cts;
        private bool _isRunning;
        private OverwriteChoice? _overwriteForRun; // set by "Overwrite all" / "Skip all" for the current run

        private const int ExitCodeUserCanceled = -999;
        private const int ExitCodeSkipped      = -2;
        private const int ExitCodeDoneWithWarnings = -3;

        public MainForm()
        {
            InitializeComponent();
            Text += "  v" + Application.ProductVersion.Split('+')[0];
            InitializeQueue();
            InitializeOptions();
            InitializeLog();
            ApplySettings(AppSettings.Load());
            UpdateUi();
        }

        // ---- 10. Remember settings between sessions ----
        private void ApplySettings(AppSettings s)
        {
            if (!string.IsNullOrWhiteSpace(s.OutputDir)) txtOutput.Text = s.OutputDir;
            chkContinueOnError.Checked = s.ContinueOnError;

            foreach (DataGridViewRow row in gridOptions.Rows)
            {
                var key = Convert.ToString(row.Cells[1].Value) ?? string.Empty;
                if (s.Options.TryGetValue(key, out var on)) row.Cells[0].Value = on;
            }

            if (s.WindowBounds is { Length: 4 } b)
            {
                var rect = new System.Drawing.Rectangle(b[0], b[1], Math.Max(b[2], MinimumSize.Width), Math.Max(b[3], MinimumSize.Height));
                // Only restore if the window would be visible on one of the current screens.
                if (Screen.AllScreens.Any(sc => sc.WorkingArea.IntersectsWith(rect)))
                {
                    StartPosition = FormStartPosition.Manual;
                    Bounds = rect;
                }
            }
        }

        private void SaveSettings()
        {
            var s = new AppSettings
            {
                OutputDir = txtOutput.Text.Trim(),
                ContinueOnError = chkContinueOnError.Checked,
            };
            foreach (DataGridViewRow row in gridOptions.Rows)
            {
                var key = Convert.ToString(row.Cells[1].Value) ?? string.Empty;
                if (key.Length > 0) s.Options[key] = row.Cells[0].Value as bool? ?? false;
            }
            var r = WindowState == FormWindowState.Normal ? Bounds : RestoreBounds;
            s.WindowBounds = new[] { r.X, r.Y, r.Width, r.Height };
            s.Save();
        }

        private void InitializeQueue()
        {
            lvQueue.FullRowSelect = true;
            lvQueue.AllowDrop = true;
            lvQueue.CheckBoxes = true;

            lvQueue.DragEnter += LvQueue_DragEnter;
            lvQueue.DragDrop += LvQueue_DragDrop;
            lvQueue.ItemChecked += LvQueue_ItemChecked;
            lvQueue.ItemCheck += (_, e) => { if (_isRunning) e.NewValue = e.CurrentValue; }; // 11. no changes mid-run

            txtOutput.Text = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
        }

        private void InitializeOptions()
        {
            gridOptions.Rows.Clear();
            gridOptions.Rows.Add(false, "-v", "Verbose output (log every file)");
            gridOptions.Rows.Add(true,  "-s", "Skip $SystemUpdate folder");
            gridOptions.Rows.Add(true,  "ui:group-discs", "Group multi-disc ISOs (Disc N subfolders)");
        }

        private void LvQueue_ItemChecked(object? sender, ItemCheckedEventArgs e)
        {
            if (e.Item.Tag is WorkItem wi) wi.Checked = e.Item.Checked;
            lblCount.Text = $"{lvQueue.Items.Count} ISO(s), {lvQueue.CheckedItems.Count} selected";
            UpdateUi();
        }

        private void LvQueue_DragEnter(object? sender, DragEventArgs e)
        {
            if (!_isRunning && e.Data != null && e.Data.GetDataPresent(DataFormats.FileDrop))
                e.Effect = DragDropEffects.Copy;
            else
                e.Effect = DragDropEffects.None;
        }

        private void LvQueue_DragDrop(object? sender, DragEventArgs e)
        {
            if (e.Data == null || _isRunning) return;
            var files = e.Data.GetData(DataFormats.FileDrop) as string[];
            if (files != null) AddPaths(files);
        }

        private static string NormalizePath(string p)
        {
            try { return Path.GetFullPath(p.Trim()); }
            catch { return p.Trim(); }
        }

        private static bool IsIsoFile(string p) =>
            p.EndsWith(".iso", StringComparison.OrdinalIgnoreCase) || p.EndsWith(".xiso", StringComparison.OrdinalIgnoreCase);

        /// <summary>Add ISO files; folders are searched (including subfolders) for .iso/.xiso files.</summary>
        private void AddPaths(IEnumerable<string> paths)
        {
            int added = 0, skipped = 0, invalid = 0;

            var files = new List<string>();
            foreach (var raw in paths)
            {
                var p = NormalizePath(raw);
                if (Directory.Exists(p))
                {
                    try { files.AddRange(Directory.EnumerateFiles(p, "*.*", SearchOption.AllDirectories).Where(IsIsoFile)); }
                    catch (Exception ex) { AppendLog($"Folder scan error ({p}): {ex.Message}"); }
                }
                else if (File.Exists(p) && IsIsoFile(p))
                {
                    files.Add(p);
                }
            }

            UseWaitCursor = true;
            try
            {
                foreach (var f in files.OrderBy(f => f, StringComparer.OrdinalIgnoreCase))
                {
                    var p = NormalizePath(f);
                    if (!_seenPaths.Add(p)) { skipped++; continue; }

                    var format = XisoExtractor.DetectImageType(p);
                    long size = 0;
                    try { size = new FileInfo(p).Length; } catch { }

                    var item = new WorkItem
                    {
                        Path = p,
                        Format = format ?? "Not an Xbox ISO",
                        Size = size,
                        Checked = format != null
                    };
                    if (format == null)
                    {
                        item.Status = "Invalid";
                        invalid++;
                    }
                    _queue.Add(item);
                    added++;
                }
            }
            finally
            {
                UseWaitCursor = false;
            }

            RefreshQueueView();
            if (added > 0) AppendLog($"> Added {added} ISO(s).");
            if (skipped > 0) AppendLog($"> Skipped {skipped} duplicate(s).");
            if (invalid > 0) AppendLog($"> {invalid} file(s) are not valid Xbox / Xbox 360 ISOs and were left unchecked.");
            if (files.Count == 0) AppendLog("> No .iso / .xiso files found.");
        }

        private void RefreshQueueView()
        {
            lvQueue.Items.Clear();
            foreach (var it in _queue)
            {
                var lvi = new ListViewItem(new[] { it.Path, it.Format, XisoExtractor.FormatBytes(it.Size), it.Status })
                {
                    Tag = it,
                    Checked = it.Checked
                };
                lvQueue.Items.Add(lvi);
            }
            lblCount.Text = $"{_queue.Count} ISO(s), {lvQueue.CheckedItems.Count} selected";
            UpdateUi();
        }

        private void btnBrowseInput_Click(object sender, EventArgs e)
        {
            using var ofd = new OpenFileDialog
            {
                Title = "Add Xbox/Xbox 360 ISO(s)",
                Filter = "ISO images (*.iso;*.xiso)|*.iso;*.xiso|All files|*.*",
                Multiselect = true
            };
            if (ofd.ShowDialog(this) == DialogResult.OK)
                AddPaths(ofd.FileNames);
        }

        private void btnAddFiles_Click(object sender, EventArgs e) => btnBrowseInput_Click(sender, e);

        private void btnRemove_Click(object sender, EventArgs e)
        {
            if (lvQueue.SelectedItems.Count == 0) return;
            foreach (ListViewItem sel in lvQueue.SelectedItems)
            {
                if (sel.Tag is WorkItem tag)
                {
                    _queue.Remove(tag);
                    _seenPaths.Remove(NormalizePath(tag.Path));
                }
            }
            RefreshQueueView();
        }

        
        private void btnCheckAll_Click(object? sender, EventArgs e)
        {
            foreach (ListViewItem lvi in lvQueue.Items)
                lvi.Checked = true;
            lblCount.Text = $"{lvQueue.Items.Count} ISO(s), {lvQueue.CheckedItems.Count} selected";
            UpdateUi();
        }

        private void btnUncheckAll_Click(object? sender, EventArgs e)
        {
            foreach (ListViewItem lvi in lvQueue.Items)
                lvi.Checked = false;
            lblCount.Text = $"{lvQueue.Items.Count} ISO(s), {lvQueue.CheckedItems.Count} selected";
            UpdateUi();
        }

        private void btnClear_Click(object sender, EventArgs e)
        {
            _queue.Clear();
            _seenPaths.Clear();
            RefreshQueueView();
        }

        private void btnBrowseOutput_Click(object sender, EventArgs e)
        {
            using var fbd = new FolderBrowserDialog { Description = string.Empty };
            if (fbd.ShowDialog(this) == DialogResult.OK)
                txtOutput.Text = fbd.SelectedPath;
        }

        private async void btnRun_Click(object sender, EventArgs e)
        {
            try
            {
                await RunQueueAsync();
            }
            catch (Exception ex)
            {
                AppendLog("ERROR: " + ex);
                MessageBox.Show(this, "An unexpected error occurred:\n\n" + ex.Message, "XisoGUI",
                    MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }

        // 3. Don't let the window close in the middle of writing a file.
        private bool _closeWhenStopped;

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (_isRunning)
            {
                e.Cancel = true;
                if (_closeWhenStopped) return; // already stopping

                var resp = MessageBox.Show(this,
                    "An extraction is still running.\n\nStop it and close XisoGUI?",
                    "Extraction in progress", MessageBoxButtons.YesNo, MessageBoxIcon.Warning,
                    MessageBoxDefaultButton.Button2);
                if (resp == DialogResult.Yes)
                {
                    _closeWhenStopped = true;
                    _cts?.Cancel(); // RunQueueAsync closes the form once the current file is cleaned up
                }
                return;
            }
            SaveSettings();
            base.OnFormClosing(e);
        }

        private void btnStop_Click(object sender, EventArgs e)
        {
            _cts?.Cancel();
        }

        private async Task RunQueueAsync()
        {
            if (_isRunning) return;

            var itemsToRun = new List<WorkItem>();
            foreach (ListViewItem lvi in lvQueue.CheckedItems)
                if (lvi.Tag is WorkItem wi) itemsToRun.Add(wi);

            if (itemsToRun.Count == 0)
            {
                MessageBox.Show(this, "No items are checked. Check the ISO(s) you want to extract, then click Run.",
                    "Nothing selected", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }

            _isRunning = true;
            _overwriteForRun = null;
            _cts = new CancellationTokenSource();
            UpdateUi();
            _logQueue.Clear();
            txtLog.Clear();

            try
            {
                foreach (var item in itemsToRun)
                {
                    item.Status = "Extracting...";
                    UpdateItem(item);

                    var exit = await ExtractOneAsync(item, _cts.Token);

                    if (exit == ExitCodeUserCanceled)
                    {
                        item.Status = "Canceled by user";
                        UpdateItem(item);
                        break;
                    }
                    if (exit == ExitCodeSkipped)
                    {
                        // Keep "Skipped (exists)" status set earlier and continue to next
                        UpdateItem(item);
                        continue;
                    }


                    if (exit == ExitCodeDoneWithWarnings)
                    {
                        item.Status = "Done (with warnings)";
                        UpdateItem(item);
                        if (chkDeleteIsoAfterSuccess.Checked)
                            AppendLog("> Source ISO kept because the extraction had warnings.");
                        continue;
                    }

                    if (exit == 0)
                    {
                        item.Status = "Done";
                        UpdateItem(item);

                        if (chkDeleteIsoAfterSuccess.Checked)
                        {
                            try
                            {
                                Microsoft.VisualBasic.FileIO.FileSystem.DeleteFile(item.Path,
                                    Microsoft.VisualBasic.FileIO.UIOption.OnlyErrorDialogs,
                                    Microsoft.VisualBasic.FileIO.RecycleOption.SendToRecycleBin);
                                AppendLog($"> Moved source ISO to the Recycle Bin: {item.Path}");
                                item.Status = "Done (ISO to Recycle Bin)";
                                UpdateItem(item);
                            }
                            catch (Exception ex)
                            {
                                AppendLog($"> WARNING: Extraction succeeded, but the source ISO could not be deleted: {item.Path}");
                                AppendLog($"> {ex.Message}");
                            }
                        }
                    }
                    else
                    {
                        item.Status = $"Failed ({exit})";
                        UpdateItem(item);
                    }

                    if (exit != 0 && !chkContinueOnError.Checked)
                        break;
                }
            }
            finally
            {
                _isRunning = false;
                _cts.Dispose();
                _cts = null;
                UpdateUi();
                if (_closeWhenStopped) BeginInvoke(new Action(Close));
            }
        }

        private async Task<int> ExtractOneAsync(WorkItem item, CancellationToken ct)
        {
            var target = ResolveTarget(item, out bool skipSystemUpdate, out bool verbose);

            // Destination exists: Overwrite / Overwrite all / Skip / Skip all / Stop
            if (Directory.Exists(target))
            {
                var choice = _overwriteForRun ?? OverwriteDialog.Ask(this, target);
                if (choice == OverwriteChoice.OverwriteAll) { _overwriteForRun = OverwriteChoice.Overwrite; choice = OverwriteChoice.Overwrite; }
                if (choice == OverwriteChoice.SkipAll)      { _overwriteForRun = OverwriteChoice.Skip;      choice = OverwriteChoice.Skip; }

                if (choice == OverwriteChoice.Stop)
                    return ExitCodeUserCanceled;

                if (choice == OverwriteChoice.Skip)
                {
                    AppendLog($"> Skipped (destination exists): {target}");
                    item.Status = "Skipped (exists)";
                    UpdateItem(item);
                    return ExitCodeSkipped;
                }

                // Yes → overwrite
                try
                {
                    Directory.Delete(target, true);
                }
                catch (Exception ex)
                {
                    AppendLog($"ERROR: Could not remove the existing folder {target}: {ex.Message}");
                    AppendLog("> Close any program that has files open in that folder and try again.");
                    return 4;
                }
            }

            AppendLog($"> Extracting {Path.GetFileName(item.Path)}");
            AppendLog($">   to {target}");

            var extractor = new XisoExtractor
            {
                SkipSystemUpdate = skipSystemUpdate,
                Verbose = verbose,
                Log = AppendLog,
                Progress = ReportProgress
            };

            ReportProgress(0, 0);
            try
            {
                var sw = System.Diagnostics.Stopwatch.StartNew();
                var result = await Task.Run(() => extractor.Extract(item.Path, target, ct), ct);
                sw.Stop();
                AppendLog($"> Done: {result.Files} file(s), {XisoExtractor.FormatBytes(result.Bytes)} in {sw.Elapsed:mm\\:ss}");
                if (result.Warnings > 0)
                {
                    AppendLog($"> {result.Warnings} warning(s) during extraction — check the log above.");
                    return ExitCodeDoneWithWarnings;
                }
                return 0;
            }
            catch (OperationCanceledException)
            {
                AppendLog("> Stopped by user.");
                return ExitCodeUserCanceled;
            }
            catch (XisoException ex)
            {
                AppendLog("ERROR: " + ex.Message);
                return 1;
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                AppendLog("ERROR: " + ex.Message);
                return 2;
            }
            catch (Exception ex)
            {
                AppendLog("ERROR (unexpected): " + ex);
                return 3;
            }
        }

        private long _lastProgressTick;

        // Called from the worker thread; throttled so the UI isn't flooded.
        private void ReportProgress(long done, long total)
        {
            long now = Environment.TickCount64;
            if (done != 0 && done < total && now - _lastProgressTick < 100) return;
            _lastProgressTick = now;

            if (InvokeRequired) { BeginInvoke(new Action<long, long>(SetProgress), done, total); return; }
            SetProgress(done, total);
        }

        private void SetProgress(long done, long total)
        {
            int pct = total > 0 ? (int)Math.Min(100, done * 100 / total) : 0;
            progressBar.Value = pct;
            lblProgress.Text = total > 0
                ? $"{pct}%  ({XisoExtractor.FormatBytes(done)} / {XisoExtractor.FormatBytes(total)})"
                : string.Empty;
        }

        private string ResolveTarget(WorkItem item, out bool skipSystemUpdate, out bool verbose)
        {
            skipSystemUpdate = false;
            verbose = false;
            bool groupDiscs = false;

            foreach (DataGridViewRow row in gridOptions.Rows)
            {
                if (row.IsNewRow) continue;
                var on = row.Cells[0].Value as bool? ?? false;
                var key = (Convert.ToString(row.Cells[1].Value) ?? string.Empty).Trim();

                if (key.Equals("ui:group-discs", StringComparison.OrdinalIgnoreCase)) groupDiscs = on;
                else if (key == "-s") skipSystemUpdate = on;
                else if (key == "-v") verbose = on;
            }

            var outDir = (txtOutput.Text ?? string.Empty).Trim();
            if (string.IsNullOrEmpty(outDir))
                outDir = Path.GetDirectoryName(item.Path) ?? Environment.CurrentDirectory; // next to the ISO

            var baseName = Path.GetFileNameWithoutExtension(item.Path);
            if (groupDiscs)
            {
                var parsed = ParseDiscInfo(baseName);
                if (parsed.IsDisc)
                    return Path.Combine(outDir, parsed.SeriesKey, $"Disc {parsed.DiscNumber}");
            }
            return Path.Combine(outDir, baseName);
        }

        private static readonly Regex DiscRegex = new Regex(
            @"(?ix)
            (?:^|[\s._\-\(\)\[\]])
            (?:disc|disk|dvd|cd)\s*[-_ ]?\s*
            (?<num>\d{1,2})
            (?:$|[\s._\-\)\]\(])
            "
        );

        private static readonly Regex BracketedDiscRegex = new Regex(
            @"(?ix)[\(\[\{]\s*(?:disc|disk|dvd|cd)\s*\d+\s*[\)\]\}]"
        );

        private static readonly Regex ReleaseTagRegex = new Regex(
            @"(?ix)\s*[\(\[\{](?:usa|eur|pal|ntsc|multi\d*|eng|en|fr|de|es|it|jp|usa\s*ntsc|proper|repack|rip|rf)\s*[\)\]\}]"
        );

        private static DiscInfo ParseDiscInfo(string baseName)
        {
            var m = DiscRegex.Match(baseName);
            if (!m.Success) return DiscInfo.NotDisc(baseName);

            int disc = 0;
            int.TryParse(m.Groups["num"].Value, out disc);
            disc = Math.Max(1, disc);

            // The game name is everything BEFORE the disc tag. Labels after it differ per disc
            // (e.g. "(Disc 1) (Install)" / "(Disc 2) (Play)") and must not split the group.
            var series = CleanSeriesName(baseName.Substring(0, m.Index));

            // Disc tag at the very start (e.g. "Disc 1 - Game"): fall back to removing it from the whole name.
            if (series.Length == 0)
                series = CleanSeriesName(DiscRegex.Replace(BracketedDiscRegex.Replace(baseName, ""), " "));
            if (series.Length == 0) series = baseName;

            return new DiscInfo(true, disc, series);
        }

        private static string CleanSeriesName(string s)
        {
            s = ReleaseTagRegex.Replace(s, "");
            s = s.Replace("__", "_").Replace("..", ".").Replace("--", "-");
            s = Regex.Replace(s, @"\s{2,}", " ");
            return s.Trim().Trim('_', '-', '.', ' ', '(', '[', '{');
        }

        private readonly struct DiscInfo
        {
            public bool IsDisc { get; }
            public int DiscNumber { get; }
            public string SeriesKey { get; }
            public DiscInfo(bool isDisc, int num, string series)
            {
                IsDisc = isDisc; DiscNumber = num; SeriesKey = series;
            }
            public static DiscInfo NotDisc(string baseName) => new DiscInfo(false, 0, baseName);
        }

        // ---- 12. Buffered log: worker threads only enqueue, the UI appends in batches ----
        private readonly ConcurrentQueue<string> _logQueue = new();
        private System.Windows.Forms.Timer? _logTimer;
        private const int MaxLogChars = 2_000_000;

        private void InitializeLog()
        {
            txtLog.MaxLength = 0; // no 32K limit on appended text
            _logTimer = new System.Windows.Forms.Timer { Interval = 100 };
            _logTimer.Tick += (_, __) => FlushLog();
            _logTimer.Start();
        }

        private void AppendLog(string line)
        {
            _logQueue.Enqueue(line);
            if (!InvokeRequired && IsHandleCreated) FlushLog();
        }

        private void FlushLog()
        {
            if (_logQueue.IsEmpty) return;
            var sb = new StringBuilder();
            while (_logQueue.TryDequeue(out var line))
                sb.Append(line).Append(Environment.NewLine);

            if (txtLog.TextLength + sb.Length > MaxLogChars)
            {
                // Keep the newest half of the log.
                var text = txtLog.Text;
                txtLog.Text = text.Substring(text.Length / 2);
            }
            txtLog.AppendText(sb.ToString());
        }

        private void UpdateItem(WorkItem item)
        {
            foreach (ListViewItem lvi in lvQueue.Items)
            {
                if (ReferenceEquals(lvi.Tag, item))
                {
                    lvi.SubItems[3].Text = item.Status;
                    break;
                }
            }
        }

        private void UpdateUi()
        {
            bool idle = !_isRunning;
            btnRun.Enabled         = idle && lvQueue.CheckedItems.Count > 0;
            btnStop.Enabled        = !idle;
            btnAddFiles.Enabled    = idle;
            btnBrowseInput.Enabled = idle;
            btnRemove.Enabled      = idle;
            btnClear.Enabled       = idle;
            btnCheckAll.Enabled    = idle;
            btnUncheckAll.Enabled  = idle;
            txtOutput.ReadOnly     = !idle;
            btnBrowseOutput.Enabled = idle;
            if (chkContinueOnError != null) chkContinueOnError.Enabled = idle;
            if (gridOptions != null) gridOptions.Enabled = idle;
            if (chkDeleteIsoAfterSuccess != null) chkDeleteIsoAfterSuccess.Enabled = idle;
        }
    }

    public class WorkItem
    {
        public string Path { get; set; } = string.Empty;
        public string Format { get; set; } = string.Empty;
        public long Size { get; set; }
        public string Status { get; set; } = "Queued";
        public bool Checked { get; set; } = true;
    }
}
