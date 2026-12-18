using DotNetCommander;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace View
{
    public sealed partial class FileCompareForm
    {
        private const int MaxComparisonSeconds = 30;
        private ToolStrip textActionStrip;
        private ToolStripButton rescanButton, cancelTextButton, wrapButton;
        private DataGridView textGrid;
        private HScrollBar leftTextScroll, rightTextScroll;
        private CancellationTokenSource textComparisonCancellation;
        private string[] leftTextLines = Array.Empty<string>(), rightTextLines = Array.Empty<string>();
        private List<TextComparisonRow> textRows = new List<TextComparisonRow>();
        private readonly Dictionary<(int Row, int LeftWidth, int RightWidth), WrappedRow> textRowHeights = new Dictionary<(int, int, int), WrappedRow>();
        private readonly List<ManualAnchor> manualAnchors = new List<ManualAnchor>();
        private int? pendingAnchorIndex;
        private bool pendingAnchorLeft;
        private int nextAnchorNumber = 1;
        private byte[] previousLeftHash, previousRightHash;
        private bool invalidDefaultAlgorithm;
        private bool userCancelledComparison;
        private Action<TextComparisonMetric> statisticsWriter = TextComparisonStatistics.Append;
        private bool rowHeightRefreshPending;
        private int visibleHeightFirst;
        private int visibleHeightLast = 40;

        private sealed record ManualAnchor(int Left, int Right, int Number);
        private readonly record struct TextSlice(int Start, int Length);
        private sealed class WrappedRow
        {
            public List<TextSlice> Left, Right;
            public int Height, LineHeight;
        }
        private sealed class TextComparisonSnapshot
        {
            public string[] Left, Right;
            public byte[] LeftHash, RightHash;
            public List<TextComparisonRow> Rows;
            public bool Fallback, AnchorsRemoved;
            public string FallbackResourceKey, FallbackReason;
            public TextComparisonMetric Metric;
        }

        private void SetupTextComparisonControls()
        {
            textActionStrip = new ToolStrip { Dock = DockStyle.Top, GripStyle = ToolStripGripStyle.Hidden, Visible = false };
            toolStrip.Items.Remove(textAlgorithmLabel);
            toolStrip.Items.Remove(textAlgorithmSelector);
            textActionStrip.Items.Add(textAlgorithmLabel);
            textActionStrip.Items.Add(textAlgorithmSelector);
            rescanButton = new ToolStripButton(Language.getString("compareRescan"));
            rescanButton.Click += async (_, __) => await LoadComparisonAsync();
            cancelTextButton = new ToolStripButton(Language.getString("compareCancel")) { Enabled = false };
            cancelTextButton.Click += (_, __) => { userCancelledComparison = true; textComparisonCancellation?.Cancel(); };
            wrapButton = new ToolStripButton(Language.getString("compareWrap")) { CheckOnClick = true, Checked = true,
                ToolTipText = Language.getString("compareWrap") + " (Ctrl+W)" };
            wrapButton.CheckedChanged += (_, __) => ApplyWrapMode();
            textActionStrip.Items.Add(rescanButton);
            textActionStrip.Items.Add(cancelTextButton);
            textActionStrip.Items.Add(wrapButton);
            Controls.Add(textActionStrip);
            contentHost.BringToFront();
        }

        private async Task CompareTextAsync()
        {
            textComparisonCancellation?.Cancel();
            var cancellation = new CancellationTokenSource();
            cancellation.CancelAfter(TimeSpan.FromSeconds(MaxComparisonSeconds));
            userCancelledComparison = false;
            textComparisonCancellation = cancellation;
            rescanButton.Enabled = false;
            cancelTextButton.Enabled = true;
            bool collect = DotNetCommander.Properties.Settings.Default.TextCompareStatisticsEnabled;
            TextDiffAlgorithmDescriptor descriptor = textAlgorithmSelector.SelectedItem as TextDiffAlgorithmDescriptor ?? TextDiffAlgorithmRegistry.Default;
            string algorithmId = descriptor.Id;
            var anchorSnapshot = manualAnchors.OrderBy(a => a.Left).ToArray();
            bool pendingAnchorSnapshot = pendingAnchorIndex.HasValue;
            byte[] oldLeftHash = previousLeftHash, oldRightHash = previousRightHash;
            var metric = new TextComparisonMetric
            {
                AppVersion = typeof(FileCompareForm).Assembly.GetName().Version?.ToString() ?? "unknown",
                Algorithm = algorithmId, AlgorithmVersion = descriptor.Version, Outcome = "error", Reason = "comparison"
            };
            var phaseWatch = Stopwatch.StartNew();
            bool comparisonStarted = false, comparisonFinished = false;
            try
            {
                TextComparisonSnapshot snapshot = await Task.Run(() =>
                {
                    metric.LeftBytes = new FileInfo(leftPath).Length;
                    metric.RightBytes = new FileInfo(rightPath).Length;
                    if (metric.LeftBytes > TextComparisonLimits.MaxBytesPerFile || metric.RightBytes > TextComparisonLimits.MaxBytesPerFile)
                        throw new TextComparisonLimitException();
                    byte[] leftHash = HashFile(leftPath, cancellation.Token);
                    byte[] rightHash = HashFile(rightPath, cancellation.Token);
                    string leftText = ReadBoundedTextFile(leftPath, cancellation.Token);
                    string rightText = ReadBoundedTextFile(rightPath, cancellation.Token);
                    metric.LeftLines = TextComparisonLimits.CountLines(leftText, TextComparisonLimits.MaxCombinedLines, cancellation.Token);
                    metric.RightLines = TextComparisonLimits.CountLines(rightText, TextComparisonLimits.MaxCombinedLines - metric.LeftLines, cancellation.Token);
                    string[] left = leftText.Split(new[] { '\n' }, StringSplitOptions.None);
                    string[] right = rightText.Split(new[] { '\n' }, StringSplitOptions.None);
                    cancellation.Token.ThrowIfCancellationRequested();
                    if (!leftHash.SequenceEqual(HashFile(leftPath, cancellation.Token)) ||
                        !rightHash.SequenceEqual(HashFile(rightPath, cancellation.Token)))
                        throw new IOException(Language.getString("compareFilesChanged"));
                    bool changed = oldLeftHash != null && (!leftHash.SequenceEqual(oldLeftHash) || !rightHash.SequenceEqual(oldRightHash));
                    TextDiffAnchor[] anchors = changed ? Array.Empty<TextDiffAnchor>() :
                        anchorSnapshot.Select(a => new TextDiffAnchor(a.Left, a.Right)).ToArray();
                    metric.PreparationMs = phaseWatch.ElapsedMilliseconds;
                    phaseWatch.Restart();
                    comparisonStarted = true;
                    ITextDiffAlgorithm algorithm = descriptor.Create();
                    IReadOnlyList<DotNetCommander.TextEdit> edits = TextDiffCoordinator.Compare(algorithm, left, right, anchors, cancellation.Token);
                    List<TextComparisonRow> rows = TextComparisonPresentation.CreateRows(edits, left, right);
                    metric.ComparisonMs = phaseWatch.ElapsedMilliseconds;
                    comparisonFinished = true;
                    cancellation.Token.ThrowIfCancellationRequested();
                    return new TextComparisonSnapshot
                    {
                        Left = left, Right = right, LeftHash = leftHash, RightHash = rightHash, Rows = rows,
                        Fallback = algorithm is ITextDiffFallbackInfo fallback && fallback.UsedFallback,
                        FallbackResourceKey = (algorithm as ITextDiffFallbackInfo)?.FallbackResourceKey,
                        FallbackReason = (algorithm as ITextDiffFallbackInfo)?.FallbackReason,
                        AnchorsRemoved = changed && (anchorSnapshot.Length > 0 || pendingAnchorSnapshot), Metric = metric
                    };
                }, cancellation.Token);
                cancellation.Token.ThrowIfCancellationRequested();
                if (IsDisposed) return;
                if (snapshot.AnchorsRemoved)
                {
                    manualAnchors.Clear();
                    pendingAnchorIndex = null;
                }
                leftTextLines = snapshot.Left;
                rightTextLines = snapshot.Right;
                previousLeftHash = snapshot.LeftHash;
                previousRightHash = snapshot.RightHash;
                textRows = snapshot.Rows;
                textRowHeights.Clear();
                var display = Stopwatch.StartNew();
                ShowVirtualTextGrid();
                snapshot.Metric.DisplayMs = display.ElapsedMilliseconds;
                snapshot.Metric.Modified = textRows.Count(r => r.Kind == TextEditKind.Modified);
                snapshot.Metric.LeftOnly = textRows.Count(r => r.Kind == TextEditKind.Delete);
                snapshot.Metric.RightOnly = textRows.Count(r => r.Kind == TextEditKind.Insert);
                snapshot.Metric.Outcome = "success";
                snapshot.Metric.Reason = snapshot.Fallback ? snapshot.FallbackReason : "none";
                modeLabel.Text = Language.getString("compareModeText") + " · " + descriptor.DisplayName;
                summaryStatusLabel.Text = snapshot.Metric.Modified + snapshot.Metric.LeftOnly + snapshot.Metric.RightOnly == 0
                    ? Language.getString("compareSummaryIdentical")
                    : string.Format(CultureInfo.CurrentCulture, Language.getString("compareSummaryTextFormat"),
                        snapshot.Metric.Modified, snapshot.Metric.LeftOnly, snapshot.Metric.RightOnly);
                detailStatusLabel.Text = snapshot.AnchorsRemoved ? Language.getString("compareFilesChanged") +
                    (snapshot.Fallback ? " " + Language.getString(snapshot.FallbackResourceKey) : string.Empty) :
                    snapshot.Fallback ? Language.getString(snapshot.FallbackResourceKey) :
                    invalidDefaultAlgorithm ? Language.getString("compareUnknownAlgorithm") :
                    string.Format(CultureInfo.CurrentCulture, Language.getString("compareLinesFormat"), textRows.Count);
                detailStatusLabel.ToolTipText = detailStatusLabel.Text;
                invalidDefaultAlgorithm = false;
            }
            catch (OperationCanceledException)
            {
                metric.Outcome = "cancelled";
                metric.Reason = userCancelledComparison ? "user" : "timeout";
                string message = Language.getString(userCancelledComparison ? "compareCancelled" : "compareTimeout");
                if (!IsDisposed) { ShowPlaceholder(message); summaryStatusLabel.Text = message; detailStatusLabel.Text = string.Empty; }
            }
            catch (TextComparisonLimitException)
            {
                metric.Reason = "limit";
                if (!IsDisposed) { ShowPlaceholder(Language.getString("compareLimit")); summaryStatusLabel.Text = Language.getString("compareLimit"); detailStatusLabel.Text = string.Empty; }
            }
            catch (TextDiffLimitException)
            {
                metric.Reason = "limit";
                if (!IsDisposed) { ShowPlaceholder(Language.getString("compareLimit")); summaryStatusLabel.Text = Language.getString("compareLimit"); detailStatusLabel.Text = string.Empty; }
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                metric.Reason = "read_error";
                if (!IsDisposed) { ShowPlaceholder(ex.Message); summaryStatusLabel.Text = Language.getString("compareLoadFailed"); detailStatusLabel.Text = string.Empty; }
            }
            finally
            {
                if (!comparisonFinished)
                {
                    if (comparisonStarted) metric.ComparisonMs = phaseWatch.ElapsedMilliseconds;
                    else metric.PreparationMs = phaseWatch.ElapsedMilliseconds;
                }
                if (collect && DotNetCommander.Properties.Settings.Default.TextCompareStatisticsEnabled)
                {
                    try { statisticsWriter(metric); }
                    catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) { /* Statistics must not block comparison. */ }
                }
                if (ReferenceEquals(textComparisonCancellation, cancellation)) textComparisonCancellation = null;
                cancellation.Dispose();
                if (!IsDisposed) { rescanButton.Enabled = true; cancelTextButton.Enabled = false; }
            }
        }

        private static byte[] HashFile(string path, CancellationToken token)
        {
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            byte[] buffer = new byte[64 * 1024];
            int read;
            long total = 0;
            while ((read = stream.Read(buffer, 0, buffer.Length)) != 0)
            {
                token.ThrowIfCancellationRequested();
                total += read;
                if (total > TextComparisonLimits.MaxBytesPerFile) throw new TextComparisonLimitException();
                hash.AppendData(buffer, 0, read);
            }
            return hash.GetHashAndReset();
        }

        private static string ReadBoundedTextFile(string path, CancellationToken token)
        {
            using StreamReader reader = TextFileEncodingService.OpenReader(path, out _);
            var buffer = new char[32 * 1024];
            var text = new StringBuilder();
            int read;
            while ((read = reader.Read(buffer, 0, buffer.Length)) != 0)
            {
                token.ThrowIfCancellationRequested();
                if ((long)text.Length + read > TextComparisonLimits.MaxBytesPerFile || reader.BaseStream.Length > TextComparisonLimits.MaxBytesPerFile)
                    throw new TextComparisonLimitException();
                text.Append(buffer, 0, read);
            }
            return text.ToString().Replace("\r\n", "\n").Replace("\r", "\n");
        }

        private void ShowVirtualTextGrid()
        {
            visibleHeightFirst = 0;
            visibleHeightLast = 40;
            rowHeightRefreshPending = false;
            textGrid = CreateTextGrid();
            textGrid.Columns[0].MinimumWidth = 100;
            textGrid.Columns[2].MinimumWidth = 100;
            textGrid.AutoSizeRowsMode = DataGridViewAutoSizeRowsMode.None;
            textGrid.SelectionMode = DataGridViewSelectionMode.CellSelect;
            textGrid.VirtualMode = true;
            textGrid.CellValueNeeded += TextGridCellValueNeeded;
            textGrid.CellFormatting += TextGridCellFormatting;
            textGrid.CellPainting += TextGridCellPainting;
            textGrid.RowHeightInfoNeeded += TextGridRowHeightInfoNeeded;
            textGrid.ColumnWidthChanged += (_, __) => ScheduleRowHeightRefresh();
            textGrid.Scroll += (_, e) => { if (e.ScrollOrientation == ScrollOrientation.VerticalScroll) ScheduleRowHeightRefresh(); };
            textGrid.CellMouseDown += (_, e) =>
            {
                if (e.Button == MouseButtons.Right && e.RowIndex >= 0 && e.ColumnIndex >= 0)
                    textGrid.CurrentCell = textGrid[e.ColumnIndex, e.RowIndex];
            };
            ContextMenuStrip anchorMenu = CreateAnchorMenu();
            textGrid.ContextMenuStrip = anchorMenu;
            textGrid.Disposed += (_, __) => anchorMenu.Dispose();
            textGrid.RowCount = textRows.Count;
            leftTextScroll = CreateTextScroll(Language.getString("compareLeftScroll"), leftTextLines);
            rightTextScroll = CreateTextScroll(Language.getString("compareRightScroll"), rightTextLines);
            var scrolls = new TableLayoutPanel { Dock = DockStyle.Bottom, Height = 20, ColumnCount = 2, RowCount = 1 };
            scrolls.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
            scrolls.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
            scrolls.Controls.Add(leftTextScroll, 0, 0);
            scrolls.Controls.Add(rightTextScroll, 1, 0);
            var host = new Panel { Dock = DockStyle.Fill };
            host.Controls.Add(textGrid);
            host.Controls.Add(scrolls);
            contentHost.Controls.Clear();
            contentHost.Controls.Add(host);
            ApplyWrapMode();
        }

        private HScrollBar CreateTextScroll(string accessibleName, string[] lines)
        {
            int maxLength = lines.Length == 0 ? 0 : lines.Max(s => s.Length);
            var scroll = new HScrollBar { Dock = DockStyle.Fill, Minimum = 0, Maximum = Math.Max(0, maxLength - 1),
                SmallChange = 1, LargeChange = 1, AccessibleName = accessibleName };
            scroll.ValueChanged += (_, __) => textGrid?.Invalidate();
            return scroll;
        }

        private void ApplyWrapMode()
        {
            if (textGrid == null || textGrid.IsDisposed) return;
            bool wrap = wrapButton.Checked;
            int row = textGrid.CurrentCell?.RowIndex ?? -1;
            int column = textGrid.CurrentCell?.ColumnIndex ?? -1;
            int firstRow = textGrid.FirstDisplayedScrollingRowIndex;
            DataGridViewCellStyle style = textGrid.DefaultCellStyle.Clone();
            style.WrapMode = wrap ? DataGridViewTriState.True : DataGridViewTriState.False;
            textGrid.DefaultCellStyle = style;
            textGrid.AutoSizeRowsMode = DataGridViewAutoSizeRowsMode.None;
            if (!wrap)
            {
                textGrid.RowTemplate.Height = Math.Max(22, textGrid.Font.Height + 8);
                textGrid.RowCount = 0;
                textGrid.RowCount = textRows.Count;
                if (row >= 0 && row < textRows.Count && column >= 0) textGrid.CurrentCell = textGrid[column, row];
                if (firstRow >= 0 && firstRow < textRows.Count) textGrid.FirstDisplayedScrollingRowIndex = firstRow;
            }
            if (leftTextScroll?.Parent != null) leftTextScroll.Parent.Visible = !wrap;
            RefreshVisibleRowHeights();
            textGrid.Invalidate();
        }

        private void TextGridRowHeightInfoNeeded(object sender, DataGridViewRowHeightInfoNeededEventArgs e)
        {
            if (e.RowIndex < 0 || e.RowIndex >= textRows.Count || textGrid == null) return;
            int height = Math.Max(22, textGrid.DefaultCellStyle.Font.Height + 8);
            if (wrapButton.Checked && e.RowIndex >= visibleHeightFirst && e.RowIndex <= visibleHeightLast)
            {
                height = GetWrappedRow(e.RowIndex).Height;
            }
            e.Height = height;
            e.MinimumHeight = 2;
        }

        private WrappedRow GetWrappedRow(int rowIndex)
        {
            var key = (rowIndex, textGrid.Columns[1].Width, textGrid.Columns[3].Width);
            if (textRowHeights.TryGetValue(key, out WrappedRow cached)) return cached;
            TextComparisonRow row = textRows[rowIndex];
            Font font = textGrid.DefaultCellStyle.Font;
            int lineHeight = Math.Max(1, TextRenderer.MeasureText("Mg", font, Size.Empty,
                TextFormatFlags.SingleLine | TextFormatFlags.NoPadding).Height);
            List<TextSlice> left = WrapSlices(row.LeftIndex.HasValue ? leftTextLines[row.LeftIndex.Value] : string.Empty,
                font, Math.Max(1, key.Item2 - 8));
            List<TextSlice> right = WrapSlices(row.RightIndex.HasValue ? rightTextLines[row.RightIndex.Value] : string.Empty,
                font, Math.Max(1, key.Item3 - 8));
            var layout = new WrappedRow { Left = left, Right = right, LineHeight = lineHeight,
                Height = Math.Max(22, Math.Min(65536, Math.Max(left.Count, right.Count) * lineHeight + 8)) };
            if (textRowHeights.Count >= 4000) textRowHeights.Clear();
            textRowHeights[key] = layout;
            return layout;
        }

        private static List<TextSlice> WrapSlices(string text, Font font, int width)
        {
            var result = new List<TextSlice>();
            if (text.Length == 0) { result.Add(new TextSlice(0, 0)); return result; }
            int unit = Math.Max(1, TextRenderer.MeasureText("M", font, Size.Empty,
                TextFormatFlags.SingleLine | TextFormatFlags.NoPadding).Width);
            int window = Math.Max(2, width / unit * 2 + 8);
            int start = 0;
            while (start < text.Length)
            {
                int low = 1, high = Math.Min(text.Length - start, window), fit = 1;
                while (low <= high)
                {
                    int length = low + (high - low) / 2;
                    int measured = TextRenderer.MeasureText(text.Substring(start, length), font, Size.Empty,
                        TextFormatFlags.SingleLine | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.ExpandTabs).Width;
                    if (measured <= width) { fit = length; low = length + 1; }
                    else high = length - 1;
                }
                if (start + fit < text.Length && char.IsHighSurrogate(text[start + fit - 1]) && char.IsLowSurrogate(text[start + fit]))
                    fit = fit > 1 ? fit - 1 : 2;
                result.Add(new TextSlice(start, fit));
                start += fit;
            }
            return result;
        }

        private void RefreshVisibleRowHeights()
        {
            if (textGrid == null || textGrid.IsDisposed || !textGrid.IsHandleCreated || textGrid.RowCount == 0) return;
            int first = textGrid.FirstDisplayedScrollingRowIndex;
            if (first < 0) return;
            int count = Math.Max(1, textGrid.DisplayedRowCount(true));
            visibleHeightFirst = first;
            visibleHeightLast = Math.Min(textGrid.RowCount - 1, first + Math.Max(40, count + 2));
            textGrid.UpdateRowHeightInfo(first, true);
        }

        private void ScheduleRowHeightRefresh()
        {
            if (rowHeightRefreshPending || textGrid == null || !textGrid.IsHandleCreated || textGrid.IsDisposed) return;
            rowHeightRefreshPending = true;
            textGrid.BeginInvoke(new Action(() =>
            {
                rowHeightRefreshPending = false;
                RefreshVisibleRowHeights();
            }));
        }

        private void TextGridCellValueNeeded(object sender, DataGridViewCellValueEventArgs e)
        {
            if (e.RowIndex < 0 || e.RowIndex >= textRows.Count) return;
            TextComparisonRow row = textRows[e.RowIndex];
            bool left = e.ColumnIndex < 2;
            int? index = left ? row.LeftIndex : row.RightIndex;
            if (!index.HasValue) { e.Value = string.Empty; return; }
            if (e.ColumnIndex % 2 == 0)
            {
                int? number = GetAnchorNumber(left, index.Value);
                e.Value = (index.Value + 1).ToString(CultureInfo.InvariantCulture) + (number.HasValue ? " [" + number + "]" :
                    pendingAnchorIndex == index && pendingAnchorLeft == left ? " [?]" : string.Empty);
                return;
            }
            e.Value = (left ? leftTextLines : rightTextLines)[index.Value];
        }

        private void TextGridCellFormatting(object sender, DataGridViewCellFormattingEventArgs e)
        {
            if (e.RowIndex < 0 || e.RowIndex >= textRows.Count) return;
            TextEditKind kind = textRows[e.RowIndex].Kind;
            e.CellStyle.BackColor = kind == TextEditKind.Modified ? Color.FromArgb(255, 245, 204) :
                kind == TextEditKind.Delete && e.ColumnIndex < 2 ? Color.FromArgb(255, 231, 231) :
                kind == TextEditKind.Insert && e.ColumnIndex >= 2 ? Color.FromArgb(230, 247, 230) : Color.White;
        }

        private void TextGridCellPainting(object sender, DataGridViewCellPaintingEventArgs e)
        {
            if (e.RowIndex < 0 || e.RowIndex >= textRows.Count) return;
            if (e.ColumnIndex == 1 || e.ColumnIndex == 3)
            {
                e.Paint(e.CellBounds, DataGridViewPaintParts.All & ~DataGridViewPaintParts.ContentForeground);
                Color foreground = (e.State & DataGridViewElementStates.Selected) != 0
                    ? e.CellStyle.SelectionForeColor : e.CellStyle.ForeColor;
                string text = Convert.ToString(e.FormattedValue, CultureInfo.CurrentCulture) ?? string.Empty;
                var graphicsState = e.Graphics.Save();
                e.Graphics.SetClip(e.CellBounds, System.Drawing.Drawing2D.CombineMode.Intersect);
                if (wrapButton.Checked)
                {
                    WrappedRow layout = GetWrappedRow(e.RowIndex);
                    List<TextSlice> slices = e.ColumnIndex == 1 ? layout.Left : layout.Right;
                    int first = Math.Max(0, (e.ClipBounds.Top - e.CellBounds.Top - 2) / layout.LineHeight);
                    int last = Math.Min(slices.Count, (e.ClipBounds.Bottom - e.CellBounds.Top + layout.LineHeight - 1) / layout.LineHeight);
                    for (int i = first; i < last; i++)
                    {
                        TextSlice slice = slices[i];
                        TextRenderer.DrawText(e.Graphics, text.Substring(slice.Start, slice.Length), e.CellStyle.Font,
                            new Point(e.CellBounds.Left + 4, e.CellBounds.Top + 2 + i * layout.LineHeight), foreground,
                            TextFormatFlags.SingleLine | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix |
                            TextFormatFlags.ExpandTabs | TextFormatFlags.PreserveGraphicsClipping);
                    }
                }
                else
                {
                    int offset = Math.Min(text.Length, (e.ColumnIndex == 1 ? leftTextScroll : rightTextScroll)?.Value ?? 0);
                    if (offset > 0 && offset < text.Length && char.IsLowSurrogate(text[offset]) && char.IsHighSurrogate(text[offset - 1])) offset--;
                    int length = Math.Min(4096, text.Length - offset);
                    if (length > 0 && offset + length < text.Length && char.IsHighSurrogate(text[offset + length - 1]) && char.IsLowSurrogate(text[offset + length])) length++;
                    TextRenderer.DrawText(e.Graphics, text.Substring(offset, length), e.CellStyle.Font,
                        new Point(e.CellBounds.Left + 4, e.CellBounds.Top + 2), foreground,
                        TextFormatFlags.SingleLine | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix |
                        TextFormatFlags.ExpandTabs | TextFormatFlags.PreserveGraphicsClipping);
                }
                e.Graphics.Restore(graphicsState);
                e.Handled = true;
                return;
            }
            if (e.ColumnIndex != 0 && e.ColumnIndex != 2) return;
            bool left = e.ColumnIndex == 0;
            int? index = left ? textRows[e.RowIndex].LeftIndex : textRows[e.RowIndex].RightIndex;
            if (!index.HasValue) return;
            bool paired = GetAnchorNumber(left, index.Value).HasValue;
            bool pending = pendingAnchorIndex == index && pendingAnchorLeft == left;
            if (!paired && !pending) return;
            e.Paint(e.CellBounds, DataGridViewPaintParts.All);
            Rectangle bounds = e.CellBounds; bounds.Inflate(-2, -2);
            using var pen = new Pen(paired ? Color.Red : Color.DodgerBlue, 2);
            e.Graphics.DrawRectangle(pen, bounds);
            e.Handled = true;
        }

        private int? GetAnchorNumber(bool left, int index)
        {
            ManualAnchor anchor = manualAnchors.FirstOrDefault(a => (left ? a.Left : a.Right) == index);
            return anchor?.Number;
        }

        private ContextMenuStrip CreateAnchorMenu()
        {
            var menu = new ContextMenuStrip();
            var root = new ToolStripMenuItem(Language.getString("compareAnchorMenu"));
            AddAnchorCommand(root, "compareAnchorSet", SetManualAnchor);
            AddAnchorCommand(root, "compareAnchorDelete", DeleteManualAnchor);
            AddAnchorCommand(root, "compareAnchorShow", ShowManualMatch);
            AddAnchorCommand(root, "compareAnchorNext", () => NavigateAnchor(1));
            AddAnchorCommand(root, "compareAnchorPrevious", () => NavigateAnchor(-1));
            AddAnchorCommand(root, "compareAnchorClear", () => { manualAnchors.Clear(); pendingAnchorIndex = null; AnchorChanged(); });
            menu.Items.Add(root);
            return menu;
        }

        private static void AddAnchorCommand(ToolStripMenuItem parent, string key, Action action)
        {
            var item = new ToolStripMenuItem(Language.getString(key));
            item.Click += (_, __) => action();
            parent.DropDownItems.Add(item);
        }

        private bool SelectedTextLine(out bool left, out int index)
        {
            left = true; index = -1;
            if (textGrid?.CurrentCell == null) return false;
            int row = textGrid.CurrentCell.RowIndex;
            if (row < 0 || row >= textRows.Count) return false;
            left = textGrid.CurrentCell.ColumnIndex < 2;
            int? value = left ? textRows[row].LeftIndex : textRows[row].RightIndex;
            if (!value.HasValue) return false;
            index = value.Value;
            return true;
        }

        private void SetManualAnchor()
        {
            if (!SelectedTextLine(out bool left, out int index)) return;
            if (GetAnchorNumber(left, index).HasValue) { MessageBox.Show(this, Language.getString("compareAnchorInvalid")); return; }
            if (!pendingAnchorIndex.HasValue || pendingAnchorLeft == left)
            {
                pendingAnchorLeft = left; pendingAnchorIndex = index;
                detailStatusLabel.Text = Language.getString("compareAnchorPending");
                textGrid.Invalidate(); return;
            }
            int leftIndex = left ? index : pendingAnchorIndex.Value;
            int rightIndex = left ? pendingAnchorIndex.Value : index;
            if (manualAnchors.Any(a => a.Left == leftIndex || a.Right == rightIndex ||
                (a.Left < leftIndex && a.Right > rightIndex) || (a.Left > leftIndex && a.Right < rightIndex)))
            {
                MessageBox.Show(this, Language.getString("compareAnchorInvalid")); return;
            }
            manualAnchors.Add(new ManualAnchor(leftIndex, rightIndex, nextAnchorNumber++));
            pendingAnchorIndex = null;
            AnchorChanged();
        }

        private void DeleteManualAnchor()
        {
            if (!SelectedTextLine(out bool left, out int index)) return;
            manualAnchors.RemoveAll(a => (left ? a.Left : a.Right) == index);
            if (pendingAnchorLeft == left && pendingAnchorIndex == index) pendingAnchorIndex = null;
            AnchorChanged();
        }

        private void AnchorChanged()
        {
            detailStatusLabel.Text = Language.getString("compareAnchorDirty");
            textGrid?.Invalidate();
        }

        private void ShowManualMatch()
        {
            if (!SelectedTextLine(out bool left, out int index)) return;
            ManualAnchor anchor = manualAnchors.FirstOrDefault(a => (left ? a.Left : a.Right) == index);
            if (anchor != null) SelectTextLine(!left, left ? anchor.Right : anchor.Left);
        }

        private void NavigateAnchor(int direction)
        {
            if (!SelectedTextLine(out bool left, out int index)) return;
            int[] positions = manualAnchors.Select(a => left ? a.Left : a.Right).OrderBy(i => i).ToArray();
            if (positions.Length == 0) return;
            int target = direction > 0 ? positions.FirstOrDefault(i => i > index, positions[0]) :
                Enumerable.Reverse(positions).FirstOrDefault(i => i < index, positions[positions.Length - 1]);
            SelectTextLine(left, target);
        }

        private void SelectTextLine(bool left, int index)
        {
            int row = textRows.FindIndex(r => (left ? r.LeftIndex : r.RightIndex) == index);
            if (row < 0 || textGrid == null) return;
            textGrid.CurrentCell = textGrid[left ? 1 : 3, row];
            textGrid.FirstDisplayedScrollingRowIndex = row;
            textGrid.Focus();
        }
    }
}
