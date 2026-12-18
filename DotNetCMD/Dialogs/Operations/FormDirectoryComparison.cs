using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Windows.Forms;

namespace DotNetCommander
{
    /// <summary>Modeless comparison window; filters never modify the synchronization plan.</summary>
    internal sealed class FormDirectoryComparison : Form
    {
        private readonly TextBox left = new() { Width = 320 };
        private readonly TextBox right = new() { Width = 320 };
        private readonly CheckBox recursive = new() { Text = Language.getString("dcRecursive"), Checked = true, AutoSize = true };
        private readonly CheckBox selectedOnly = new() { Text = Language.getString("dcSelectedOnly"), AutoSize = true };
        private readonly TextBox include = new() { Text = "*", Width = 110 };
        private readonly TextBox exclude = new() { Width = 110 };
        private readonly ComboBox method = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 180 };
        private readonly TextBox search = new() { Width = 180, PlaceholderText = Language.getString("dcFilterHint") };
        private readonly ComboBox filter = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 140 };
        private readonly ListView list = new() { Dock = DockStyle.Fill, View = System.Windows.Forms.View.Details, FullRowSelect = true, MultiSelect = true, VirtualMode = true, ShowItemToolTips = true };
        private readonly Label status = new() { AutoSize = true, MaximumSize = new System.Drawing.Size(1100, 0) };
        private readonly Label summary = new() { AutoSize = true, MaximumSize = new System.Drawing.Size(1100, 0) };
        private readonly Label counts = new() { AutoSize = true, MaximumSize = new System.Drawing.Size(1100, 0) };
        private readonly Label reason = new() { AutoSize = true, MaximumSize = new System.Drawing.Size(1100, 0) };
        private readonly ToolTip pathTip = new();
        private readonly Button compare = new() { Text = Language.getString("dcCompare"), AutoSize = true };
        private readonly Button cancel = new() { Text = Language.getString("dcStop"), AutoSize = true, Enabled = false };
        private readonly Button preview = new() { Text = Language.getString("dcReview"), AutoSize = true, Enabled = false };
        private readonly Button confirm = new() { Text = Language.getString("dcConfirm"), AutoSize = true, Visible = false };
        private readonly Button details = new() { Text = Language.getString("dcResults"), AutoSize = true, Enabled = false };
        private readonly Dictionary<string, DirectorySyncDirection> actions = new(StringComparer.OrdinalIgnoreCase);
        private List<DirectoryComparisonRow> rows = new();
        private List<DirectoryComparisonRow> visible = new();
        private CancellationTokenSource operation;
        private bool stale = true;
        private IReadOnlyList<string> lastMessages = Array.Empty<string>();
        private readonly HashSet<string> selectedNames;
        private readonly string originalLeft;
        private readonly string originalRight;
        private readonly Action<bool, DirectoryEntrySnapshot> navigate;
        private int sortColumn;
        private bool sortAscending = true;

        public FormDirectoryComparison(string leftRoot, string rightRoot, IEnumerable<string> selection = null,
            Action<bool, DirectoryEntrySnapshot> navigate = null)
        {
            this.navigate = navigate;
            selectedNames = new HashSet<string>(selection ?? Array.Empty<string>(), StringComparer.OrdinalIgnoreCase);
            originalLeft = leftRoot; originalRight = rightRoot;
            selectedOnly.Enabled = selectedNames.Count != 0;
            Text = Language.getString("dcTitle");
            Width = 1200; Height = 720; MinimumSize = new System.Drawing.Size(800, 500);
            StartPosition = FormStartPosition.CenterParent;
            left.Text = leftRoot; right.Text = rightRoot;
            pathTip.SetToolTip(left, left.Text); pathTip.SetToolTip(right, right.Text);
            method.Items.AddRange(new object[] { Language.getString("dcMethodMeta"), Language.getString("dcMethodSize"), Language.getString("dcMethodContent") }); method.SelectedIndex = 0;
            filter.Items.AddRange(new object[] { Language.getString("dcAll"), Language.getString("dcDifferences"), Language.getString("dcMatches"), Language.getString("dcErrors"), Language.getString("dcPlanned"), Language.getString("dcOnlyLeft"), Language.getString("dcOnlyRight") }); filter.SelectedIndex = 0;
            var top = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, WrapContents = true, Padding = new Padding(8) };
            top.Controls.AddRange(new Control[] { Group(Language.getString("dcLeft"), left), Group(Language.getString("dcRight"), right), recursive, selectedOnly,
                Group(Language.getString("dcInclude"), include), Group(Language.getString("dcExclude"), exclude), method, compare, cancel, filter, search });
            var bottom = new FlowLayoutPanel { Dock = DockStyle.Bottom, AutoSize = true, WrapContents = true, Padding = new Padding(8) };
            Button ltr = new() { Text = Language.getString("dcSelectedLtr"), AutoSize = true };
            Button rtl = new() { Text = Language.getString("dcSelectedRtl"), AutoSize = true };
            Button clear = new() { Text = Language.getString("dcSelectedNone"), AutoSize = true };
            Button open = new() { Text = Language.getString("dcCompareFiles"), AutoSize = true };
            Button suggest = new() { Text = Language.getString("dcSuggest"), AutoSize = true };
            Button goLeft = new() { Text = Language.getString("dcGoLeft"), AutoSize = true };
            Button goRight = new() { Text = Language.getString("dcGoRight"), AutoSize = true };
            bottom.Controls.AddRange(new Control[] { suggest, ltr, rtl, clear, open, goLeft, goRight, preview, confirm, details,
                new Label { Text = Language.getString("dcLegend"), AutoSize = true, MaximumSize = new System.Drawing.Size(1100, 0) }, counts, summary, reason, status });
            list.Columns.Add(Language.getString("dcName") + " (" + Language.getString("dcLeft") + ")", 200);
            list.Columns.Add(Language.getString("dcSize"), 85, HorizontalAlignment.Right);
            list.Columns.Add(Language.getString("dcDate"), 150);
            list.Columns.Add(Language.getString("dcStatus"), 95, HorizontalAlignment.Center);
            list.Columns.Add(Language.getString("dcAction"), 55, HorizontalAlignment.Center);
            list.Columns.Add(Language.getString("dcDate"), 150);
            list.Columns.Add(Language.getString("dcSize"), 85, HorizontalAlignment.Right);
            list.Columns.Add(Language.getString("dcName") + " (" + Language.getString("dcRight") + ")", 200);
            list.SizeChanged += (_, _) => FitColumns();
            var menu = new ContextMenuStrip();
            void AddMenu(string text, string shortcut, EventHandler handler)
            {
                var item = new ToolStripMenuItem(text) { ShortcutKeyDisplayString = shortcut };
                item.Click += handler;
                menu.Items.Add(item);
            }
            AddMenu(Language.getString("dcSelectedLtr"), "Ctrl+L", (_, _) => SetSelected(DirectorySyncDirection.LeftToRight));
            AddMenu(Language.getString("dcSelectedRtl"), "Ctrl+R", (_, _) => SetSelected(DirectorySyncDirection.RightToLeft));
            AddMenu(Language.getString("dcSelectedNone"), "Ctrl+M", (_, _) => SetSelected(DirectorySyncDirection.None));
            AddMenu(Language.getString("dcReverse"), "Ctrl+W", (_, _) => ReverseSelected());
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add(Language.getString("dcCompareFiles"), null, (_, _) => OpenSelected());
            list.ContextMenuStrip = menu;
            Controls.Add(list); Controls.Add(bottom); Controls.Add(top);
            list.RetrieveVirtualItem += RetrieveItem;
            list.SelectedIndexChanged += (_, _) => UpdateReason();
            list.ColumnClick += (_, e) => { sortAscending = sortColumn != e.Column || !sortAscending; sortColumn = e.Column; ApplyFilter(); };
            list.DoubleClick += (_, _) => OpenSelected();
            compare.Click += async (_, _) => await RunComparison();
            cancel.Click += (_, _) => operation?.Cancel();
            ltr.Click += (_, _) => SetSelected(DirectorySyncDirection.LeftToRight);
            rtl.Click += (_, _) => SetSelected(DirectorySyncDirection.RightToLeft);
            clear.Click += (_, _) => SetSelected(DirectorySyncDirection.None);
            suggest.Click += (_, _) => SuggestCopies();
            open.Click += (_, _) => OpenSelected();
            goLeft.Click += (_, _) => NavigateSelected(true);
            goRight.Click += (_, _) => NavigateSelected(false);
            preview.Click += (_, _) => ReviewPlan();
            confirm.Click += async (_, _) => await RunPlan();
            details.Click += (_, _) => ShowCopyResults();
            left.TextChanged += (_, _) => { pathTip.SetToolTip(left, left.Text); selectedOnly.Checked = false; selectedOnly.Enabled = false; MarkStale(); };
            right.TextChanged += (_, _) => { pathTip.SetToolTip(right, right.Text); selectedOnly.Checked = false; selectedOnly.Enabled = false; MarkStale(); };
            recursive.CheckedChanged += (_, _) => MarkStale(); method.SelectedIndexChanged += (_, _) => MarkStale();
            selectedOnly.CheckedChanged += (_, _) => MarkStale(); include.TextChanged += (_, _) => MarkStale(); exclude.TextChanged += (_, _) => MarkStale();
            search.TextChanged += (_, _) => { confirm.Visible = false; ApplyFilter(); };
            filter.SelectedIndexChanged += (_, _) => { confirm.Visible = false; ApplyFilter(); };
            FormClosing += (_, e) => { if (operation != null) { operation.Cancel(); e.Cancel = true; status.Text = Language.getString("dcStopping"); } };
            Shown += (_, _) => { ShowPathEnd(left); ShowPathEnd(right); };
            left.Leave += (_, _) => ShowPathEnd(left);
            right.Leave += (_, _) => ShowPathEnd(right);
            try
            {
                if (DirectoryComparisonService.SameRoot(left.Text, right.Text))
                    status.Text = Language.getString("dcSameRoots");
            }
            catch (Exception ex) when (ex is ArgumentException || ex is System.IO.IOException || ex is NotSupportedException) { }
        }

        private void FitColumns()
        {
            if (list.Columns.Count != 8 || list.ClientSize.Width <= 0) return;
            int sizeWidth = 60;
            int dateWidth = 120;
            int centerWidth = 95;
            int actionWidth = 55;
            int available = list.ClientSize.Width - SystemInformation.VerticalScrollBarWidth - 4;
            int nameWidth = Math.Max(80, (available - 2 * sizeWidth - 2 * dateWidth - centerWidth - actionWidth) / 2);
            int[] widths = { nameWidth, sizeWidth, dateWidth, centerWidth, actionWidth, dateWidth, sizeWidth, nameWidth };
            for (int i = 0; i < widths.Length; i++) list.Columns[i].Width = widths[i];
        }

        private static void ShowPathEnd(TextBox box)
        {
            box.SelectionStart = box.TextLength;
            box.SelectionLength = 0;
            box.ScrollToCaret();
        }

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            if (list.Focused && operation == null && !stale)
            {
                switch (keyData)
                {
                    case Keys.Control | Keys.L: SetSelected(DirectorySyncDirection.LeftToRight); return true;
                    case Keys.Control | Keys.R: SetSelected(DirectorySyncDirection.RightToLeft); return true;
                    case Keys.Control | Keys.M: SetSelected(DirectorySyncDirection.None); return true;
                    case Keys.Control | Keys.W: ReverseSelected(); return true;
                }
            }
            return base.ProcessCmdKey(ref msg, keyData);
        }

        private void UpdateReason()
        {
            reason.Text = list.SelectedIndices.Count == 1 && list.SelectedIndices[0] < visible.Count
                ? Language.getString("dcReason") + " — " + visible[list.SelectedIndices[0]].RelativePath + ": " + visible[list.SelectedIndices[0]].Reason : string.Empty;
        }

        private void ReverseSelected()
        {
            if (stale || operation != null) return;
            foreach (int index in list.SelectedIndices)
            {
                var row = visible[index];
                if (!actions.TryGetValue(row.RelativePath, out var old)) continue;
                var direction = old == DirectorySyncDirection.LeftToRight ? DirectorySyncDirection.RightToLeft : DirectorySyncDirection.LeftToRight;
                var source = direction == DirectorySyncDirection.LeftToRight ? row.Left : row.Right;
                var target = direction == DirectorySyncDirection.LeftToRight ? row.Right : row.Left;
                if (source != null && row.State != DirectoryComparisonState.Unknown && row.State != DirectoryComparisonState.Conflict
                    && !(source.IsDirectory && target != null)) actions[row.RelativePath] = direction;
            }
            confirm.Visible = false; preview.Enabled = actions.Count > 0; ApplyFilter();
        }

        private static Control Group(string label, Control field)
        {
            var group = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = Padding.Empty };
            group.Controls.Add(new Label { Text = label, AutoSize = true, Margin = new Padding(3, 6, 3, 3) });
            group.Controls.Add(field);
            return group;
        }

        private async System.Threading.Tasks.Task RunComparison()
        {
            if (operation != null) return;
            try
            {
                if (DirectoryComparisonService.SameRoot(left.Text, right.Text))
                {
                    MarkStale();
                    status.Text = Language.getString("dcSameRoots");
                    return;
                }
            }
            catch (Exception ex) when (ex is ArgumentException || ex is System.IO.IOException || ex is NotSupportedException)
            {
                MarkStale();
                status.Text = Language.getString("dcInvalidPath") + " " + ex.Message;
                return;
            }
            stale = true; actions.Clear(); rows.Clear(); ApplyFilter();
            operation = new CancellationTokenSource(); SetBusy(true);
            var options = new DirectoryComparisonOptions(left.Text, right.Text, recursive.Checked, (DirectoryComparisonMethod)method.SelectedIndex,
                TimeSpan.FromSeconds(2), include.Text, exclude.Text, selectedOnly.Checked ? selectedNames : null);
            try
            {
                var result = await DirectoryComparisonService.CompareAsync(options, new ThrottledProgress(this, Language.getString("dcScanning")), operation.Token);
                rows = result.Rows.ToList(); stale = !result.Complete;
                status.Text = result.Complete ? string.Format(Language.getString("dcComparedFormat"), rows.Count, rows.Count(r => r.State == DirectoryComparisonState.Unknown)) : Language.getString("dcCancelledScan");
                ApplyFilter();
            }
            catch (Exception ex) { status.Text = Language.getString("dcCompareFailed") + ex.Message; }
            finally { operation.Dispose(); operation = null; SetBusy(false); }
        }

        private void MarkStale()
        {
            stale = true; confirm.Visible = false; preview.Enabled = false;
            status.Text = rows.Count != 0 ? Language.getString("dcStale") : string.Empty;
        }

        private void SetBusy(bool busy)
        {
            compare.Enabled = !busy; cancel.Enabled = busy;
            left.Enabled = right.Enabled = recursive.Enabled = method.Enabled = include.Enabled = exclude.Enabled = !busy;
            selectedOnly.Enabled = !busy && selectedNames.Count != 0 && string.Equals(left.Text, originalLeft, StringComparison.OrdinalIgnoreCase)
                && string.Equals(right.Text, originalRight, StringComparison.OrdinalIgnoreCase);
            list.Enabled = !busy; preview.Enabled = !busy && !stale && actions.Count > 0; confirm.Visible = false;
        }

        private void SetSelected(DirectorySyncDirection direction)
        {
            if (stale || operation != null) return;
            foreach (int index in list.SelectedIndices)
            {
                var row = visible[index];
                var source = direction == DirectorySyncDirection.LeftToRight ? row.Left : row.Right;
                var target = direction == DirectorySyncDirection.LeftToRight ? row.Right : row.Left;
                if (direction == DirectorySyncDirection.None) actions.Remove(row.RelativePath);
                else if (source != null && row.State != DirectoryComparisonState.Unknown && row.State != DirectoryComparisonState.Conflict
                    && !(source.IsDirectory && target != null)) actions[row.RelativePath] = direction;
            }
            confirm.Visible = false; preview.Enabled = actions.Count > 0; ApplyFilter();
        }

        private void ApplyFilter()
        {
            string query = search.Text;
            var filtered = rows.Where(r => (string.IsNullOrEmpty(query) || r.RelativePath.Contains(query, StringComparison.OrdinalIgnoreCase)) && filter.SelectedIndex switch
            {
                1 => r.State == DirectoryComparisonState.Different || r.State == DirectoryComparisonState.OnlyLeft || r.State == DirectoryComparisonState.OnlyRight,
                2 => r.State == DirectoryComparisonState.MetadataMatch || r.State == DirectoryComparisonState.SizeMatch || r.State == DirectoryComparisonState.ContentMatch,
                3 => r.State == DirectoryComparisonState.Unknown || r.State == DirectoryComparisonState.Conflict,
                4 => actions.ContainsKey(r.RelativePath),
                5 => r.State == DirectoryComparisonState.OnlyLeft,
                6 => r.State == DirectoryComparisonState.OnlyRight,
                _ => true
            });
            string SortKey(DirectoryComparisonRow row) => sortColumn switch
            {
                1 => row.Left?.Length.ToString("D20") ?? "",
                2 => row.Left?.LastWriteUtc.Ticks.ToString("D20") ?? "",
                3 => row.State.ToString(),
                4 => actions.TryGetValue(row.RelativePath, out var action) ? action.ToString() : "",
                5 => row.Right?.LastWriteUtc.Ticks.ToString("D20") ?? "",
                6 => row.Right?.Length.ToString("D20") ?? "",
                _ => row.RelativePath
            };
            visible = (sortAscending ? filtered.OrderBy(SortKey, StringComparer.OrdinalIgnoreCase) : filtered.OrderByDescending(SortKey, StringComparer.OrdinalIgnoreCase)).ToList();
            list.VirtualListSize = visible.Count; list.Invalidate();
            var visiblePaths = new HashSet<string>(visible.Select(r => r.RelativePath), StringComparer.OrdinalIgnoreCase);
            int hidden = actions.Keys.Count(k => !visiblePaths.Contains(k));
            summary.Text = string.Format(Language.getString("dcShownFormat"), visible.Count, rows.Count, actions.Count, hidden);
            counts.Text = string.Format(Language.getString("dcCountsFormat"),
                rows.Count(r => r.State == DirectoryComparisonState.MetadataMatch || r.State == DirectoryComparisonState.SizeMatch || r.State == DirectoryComparisonState.ContentMatch),
                rows.Count(r => r.State == DirectoryComparisonState.Different), rows.Count(r => r.State == DirectoryComparisonState.OnlyLeft),
                rows.Count(r => r.State == DirectoryComparisonState.OnlyRight), rows.Count(r => r.State == DirectoryComparisonState.Unknown || r.State == DirectoryComparisonState.Conflict),
                rows.Count(r => r.State == DirectoryComparisonState.Directory));
            UpdateReason();
        }

        private void SuggestCopies()
        {
            if (stale || operation != null) return;
            actions.Clear();
            foreach (var row in rows)
            {
                if (row.State == DirectoryComparisonState.OnlyLeft) actions[row.RelativePath] = DirectorySyncDirection.LeftToRight;
                else if (row.State == DirectoryComparisonState.OnlyRight) actions[row.RelativePath] = DirectorySyncDirection.RightToLeft;
                else if (row.State == DirectoryComparisonState.Different && row.Left != null && row.Right != null && !row.Left.IsDirectory && !row.Right.IsDirectory)
                {
                    var difference = row.Left.LastWriteUtc - row.Right.LastWriteUtc;
                    if (difference > TimeSpan.FromSeconds(2)) actions[row.RelativePath] = DirectorySyncDirection.LeftToRight;
                    else if (difference < TimeSpan.FromSeconds(-2)) actions[row.RelativePath] = DirectorySyncDirection.RightToLeft;
                }
            }
            confirm.Visible = false; preview.Enabled = actions.Count > 0; ApplyFilter();
        }

        private void RetrieveItem(object sender, RetrieveVirtualItemEventArgs e)
        {
            var row = visible[e.ItemIndex];
            string Name(DirectoryEntrySnapshot item) => item == null ? "" : row.RelativePath;
            string Size(DirectoryEntrySnapshot item) => item == null ? "" : item.IsDirectory ? Language.getString("dcFolderShort") : item.Length.ToString("N0");
            string Date(DirectoryEntrySnapshot item) => item == null ? "" : item.LastWriteUtc.ToLocalTime().ToString("g");
            actions.TryGetValue(row.RelativePath, out var direction);
            string state = row.State switch
            {
                DirectoryComparisonState.OnlyLeft => Language.getString("dcOnlyLeft"),
                DirectoryComparisonState.OnlyRight => Language.getString("dcOnlyRight"),
                DirectoryComparisonState.MetadataMatch or DirectoryComparisonState.SizeMatch => "≈",
                DirectoryComparisonState.ContentMatch => "=",
                DirectoryComparisonState.Different => "≠",
                DirectoryComparisonState.Directory => Language.getString("dcFolder"),
                _ => "?"
            };
            string action = direction switch
            {
                DirectorySyncDirection.LeftToRight => "→",
                DirectorySyncDirection.RightToLeft => "←",
                _ => "–"
            };
            e.Item = new ListViewItem(new[] { Name(row.Left), Size(row.Left), Date(row.Left), state, action, Date(row.Right), Size(row.Right), Name(row.Right) });
            e.Item.ToolTipText = row.RelativePath + Environment.NewLine + row.Reason;
            if (!SystemInformation.HighContrast)
                e.Item.ForeColor = row.State == DirectoryComparisonState.OnlyLeft ? System.Drawing.Color.DarkGreen
                    : row.State == DirectoryComparisonState.OnlyRight ? System.Drawing.Color.DarkBlue
                    : row.State == DirectoryComparisonState.Different ? System.Drawing.Color.DarkRed : System.Drawing.SystemColors.WindowText;
        }

        private void ReviewPlan()
        {
            if (stale || actions.Count == 0) return;
            var plan = CurrentPlan();
            int overwrites = plan.Count(i => i.Direction == DirectorySyncDirection.LeftToRight ? i.Row.Right != null : i.Row.Left != null);
            int directories = plan.Count(i => (i.Direction == DirectorySyncDirection.LeftToRight ? i.Row.Left : i.Row.Right)?.IsDirectory == true);
            long bytes = plan.Sum(i => (i.Direction == DirectorySyncDirection.LeftToRight ? i.Row.Left : i.Row.Right)?.Length ?? 0);
            var visiblePaths = new HashSet<string>(visible.Select(r => r.RelativePath), StringComparer.OrdinalIgnoreCase);
            int hidden = plan.Count(i => !visiblePaths.Contains(i.Row.RelativePath));
            int unresolved = rows.Count(r => r.State == DirectoryComparisonState.Unknown || r.State == DirectoryComparisonState.Conflict);
            summary.Text = string.Format(Language.getString("dcPlanFormat"), left.Text, right.Text, plan.Count - directories, directories, bytes, overwrites, hidden, unresolved);
            confirm.Visible = true;
        }

        private List<DirectorySyncItem> CurrentPlan() => rows.Where(r => actions.ContainsKey(r.RelativePath)).Select(r => new DirectorySyncItem(r, actions[r.RelativePath])).ToList();

        private async System.Threading.Tasks.Task RunPlan()
        {
            if (operation != null || stale || !confirm.Visible) return;
            var plan = CurrentPlan();
            operation = new CancellationTokenSource(); SetBusy(true);
            try
            {
                var result = await DirectorySynchronizationService.ExecuteAsync(left.Text, right.Text, plan, new ThrottledProgress(this, Language.getString("dcCopying")), operation.Token);
                lastMessages = result.Messages;
                details.Enabled = lastMessages.Count != 0;
                status.Text = string.Format(Language.getString("dcResultFormat"), result.Cancelled ? Language.getString("dcCancelled") : Language.getString("dcFinished"), result.Completed, result.Failed, plan.Count - result.Completed - result.Failed);
            }
            catch (Exception ex) { status.Text = Language.getString("dcSyncFailed") + ex.Message; }
            finally { stale = true; actions.Clear(); operation.Dispose(); operation = null; SetBusy(false); ApplyFilter(); }
        }

        private void ShowCopyResults()
        {
            var viewer = new Form { Text = Language.getString("dcResults"), Width = 800, Height = 500, StartPosition = FormStartPosition.CenterParent };
            viewer.Controls.Add(new TextBox { Dock = DockStyle.Fill, Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Both,
                WordWrap = false, Text = string.Join(Environment.NewLine, lastMessages) });
            viewer.Show(this);
        }

        private void OpenSelected()
        {
            if (list.SelectedIndices.Count != 1) return;
            var row = visible[list.SelectedIndices[0]];
            if (row.Left == null || row.Right == null || row.Left.IsDirectory || row.Right.IsDirectory) return;
            try { var form = new View.FileCompareForm(); form.LoadFiles(row.Left.FullPath, row.Right.FullPath); form.Show(this); }
            catch (Exception ex) { status.Text = ex.Message; }
        }

        private void NavigateSelected(bool isLeft)
        {
            if (navigate == null || list.SelectedIndices.Count != 1) return;
            var row = visible[list.SelectedIndices[0]];
            var entry = isLeft ? row.Left : row.Right;
            if (entry == null) { status.Text = Language.getString("dcNoItem"); return; }
            try { navigate(isLeft, entry); }
            catch (Exception ex) { status.Text = Language.getString("dcNavigationFailed") + ex.Message; }
        }

        private sealed class ThrottledProgress : IProgress<string>
        {
            private readonly FormDirectoryComparison owner;
            private readonly string prefix;
            private long last;
            public ThrottledProgress(FormDirectoryComparison owner, string prefix) { this.owner = owner; this.prefix = prefix; }
            public void Report(string value)
            {
                long now = Environment.TickCount64;
                long previous = Interlocked.Read(ref last);
                if (now - previous < 100 || Interlocked.CompareExchange(ref last, now, previous) != previous) return;
                try
                {
                    if (!owner.IsDisposed && owner.IsHandleCreated)
                        owner.BeginInvoke((Action)(() => { if (!owner.IsDisposed && owner.operation != null) owner.status.Text = prefix + value; }));
                }
                catch (InvalidOperationException) { }
            }
        }
    }
}
