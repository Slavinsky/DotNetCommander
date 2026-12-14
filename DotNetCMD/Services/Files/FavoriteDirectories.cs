using System.Collections;
using System.Runtime.InteropServices;
using System.Text.Json;

namespace DotNetCommander
{
    /// <summary>Shared directory bookmarks and their menu for both browser panels.</summary>
    internal static class FavoriteDirectories
    {
        private sealed class Entry
        {
            public Entry() { }
            public string Name { get; set; } = "";
            public string Path { get; set; } = "";
        }

        private static string T(string key) => Language.getString(key);

        private static bool TryLoad(IWin32Window owner, out List<Entry> entries)
        {
            entries = new List<Entry>();
            string saved = Properties.Settings.Default.FavoriteDirectories;
            if (string.IsNullOrWhiteSpace(saved)) return true;
            try
            {
                entries = JsonSerializer.Deserialize<List<Entry>>(saved) ?? throw new JsonException();
                if (entries.Any(e => e == null || string.IsNullOrWhiteSpace(e.Name) || string.IsNullOrWhiteSpace(e.Path)))
                    throw new JsonException();
                return true;
            }
            catch (Exception ex) when (ex is JsonException || ex is NotSupportedException)
            {
                LogService.LogException("FavoriteDirectories.TryLoad", ex);
                MessageBox.Show(owner, T("favoritesInvalidData"), T("favoritesTitle"), MessageBoxButtons.OK, MessageBoxIcon.Error);
                entries = new List<Entry>();
                return false;
            }
        }

        private static bool Save(IWin32Window owner, List<Entry> entries)
        {
            string previous = Properties.Settings.Default.FavoriteDirectories;
            try
            {
                Properties.Settings.Default.FavoriteDirectories = JsonSerializer.Serialize(entries);
                Properties.Settings.Default.Save();
                return true;
            }
            catch (Exception ex) when (ex is System.Configuration.ConfigurationErrorsException || ex is IOException || ex is UnauthorizedAccessException)
            {
                Properties.Settings.Default.FavoriteDirectories = previous;
                LogService.LogException("FavoriteDirectories.Save", ex);
                MessageBox.Show(owner, T("favoritesSaveError"), T("favoritesTitle"), MessageBoxButtons.OK, MessageBoxIcon.Error);
                return false;
            }
        }

        internal static void ShowMenu(FileBrowser browser, Control anchor)
        {
            if (!TryLoad(browser.FindForm(), out List<Entry> entries)) return;
            var menu = new ContextMenuStrip { ShowItemToolTips = true };
            if (entries.Count == 0)
                menu.Items.Add(new ToolStripMenuItem(T("favoritesEmpty")) { Enabled = false });
            foreach (Entry entry in entries)
                AddPath(menu.Items, entry.Name, entry.Path, browser);

            menu.Items.Add(new ToolStripSeparator());
            var special = new ToolStripMenuItem(T("favoritesSpecial"));
            var app = new ToolStripMenuItem(T("favoritesAppFolders"));
            AddExisting(app.DropDownItems, T("favoritesProgramFolder"), Application.StartupPath, browser);
            AddExisting(app.DropDownItems, T("favoritesConfigFolder"), Path.GetDirectoryName(SettingsStorage.GetUserConfigPath()), browser);
            AddGroup(special.DropDownItems, app);

            var windows = new ToolStripMenuItem(T("favoritesWindowsFolders"));
            var myFolders = new ToolStripMenuItem(T("favoritesWindowsMy"));
            var commonFolders = new ToolStripMenuItem(T("favoritesWindowsCommon"));
            AddExisting(windows.DropDownItems, T("favoritesDownloads"), GetDownloadsPath(), browser);
            int priorityCount = windows.DropDownItems.Count;
            foreach (Environment.SpecialFolder folder in Enum.GetValues<Environment.SpecialFolder>().Distinct())
            {
                string path = Environment.GetFolderPath(folder, Environment.SpecialFolderOption.DoNotVerify);
                string name = folder.ToString();
                ToolStripItemCollection destination = name.StartsWith("My", StringComparison.Ordinal)
                    ? myFolders.DropDownItems
                    : name.StartsWith("Common", StringComparison.Ordinal)
                        ? commonFolders.DropDownItems
                        : windows.DropDownItems;
                AddExisting(destination, name, path, browser);
            }
            if (myFolders.DropDownItems.Count > 0) windows.DropDownItems.Insert(priorityCount++, myFolders);
            if (commonFolders.DropDownItems.Count > 0) windows.DropDownItems.Insert(priorityCount, commonFolders);
            AddGroup(special.DropDownItems, windows);

            var environment = new ToolStripMenuItem(T("favoritesEnvironment"));
            foreach (DictionaryEntry variable in Environment.GetEnvironmentVariables().Cast<DictionaryEntry>().OrderBy(x => x.Key.ToString(), StringComparer.CurrentCultureIgnoreCase))
            {
                string name = variable.Key.ToString();
                string value = Environment.ExpandEnvironmentVariables(variable.Value?.ToString() ?? "");
                if (Path.IsPathFullyQualified(value)) AddExisting(environment.DropDownItems, "%" + name + "%", value, browser);
            }
            AddGroup(special.DropDownItems, environment);
            menu.Items.Add(special);
            menu.Items.Add(new ToolStripSeparator());
            var add = new ToolStripMenuItem(T("favoritesAddCurrent")) { Enabled = !browser.IsVirtualMode && Directory.Exists(browser.CurrentPath) };
            add.Click += (_, __) => AddCurrent(browser);
            menu.Items.Add(add);
            var configure = new ToolStripMenuItem(T("favoritesConfigure")) { ShortcutKeyDisplayString = "Ctrl+Shift+D" };
            configure.Click += (_, __) => Configure(browser.FindForm());
            menu.Items.Add(configure);
            menu.Closed += (_, __) => menu.BeginInvoke((Action)menu.Dispose);
            menu.Show(anchor, new Point(0, anchor.Height));
        }

        private static void AddGroup(ToolStripItemCollection parent, ToolStripMenuItem group)
        {
            if (group.DropDownItems.Count == 0)
                group.DropDownItems.Add(new ToolStripMenuItem(T("favoritesEmpty")) { Enabled = false });
            parent.Add(group);
        }

        private static void AddExisting(ToolStripItemCollection items, string name, string path, FileBrowser browser)
        {
            if (!string.IsNullOrWhiteSpace(path) && Directory.Exists(path)) AddPath(items, name, path, browser);
        }

        private static void AddPath(ToolStripItemCollection items, string name, string path, FileBrowser browser)
        {
            var item = new ToolStripMenuItem(name.Replace("&", "&&")) { ToolTipText = path };
            item.Click += (_, __) =>
            {
                if (!Directory.Exists(path))
                {
                    MessageBox.Show(browser.FindForm(), string.Format(T("favoritesUnavailable"), path), T("favoritesTitle"), MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    return;
                }
                browser.browseTo(path);
            };
            items.Add(item);
        }

        private static void AddCurrent(FileBrowser browser)
        {
            if (browser.IsVirtualMode || !Directory.Exists(browser.CurrentPath) || !TryLoad(browser.FindForm(), out List<Entry> entries)) return;
            string path = Path.GetFullPath(browser.CurrentPath).TrimEnd(Path.DirectorySeparatorChar);
            if (path.EndsWith(':')) path += Path.DirectorySeparatorChar;
            if (entries.Any(e => SamePath(e.Path, path)))
            {
                MessageBox.Show(browser.FindForm(), T("favoritesDuplicate"), T("favoritesTitle"), MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            string name = Path.GetFileName(path.TrimEnd(Path.DirectorySeparatorChar));
            entries.Add(new Entry { Name = string.IsNullOrEmpty(name) ? path : name, Path = path });
            Save(browser.FindForm(), entries);
        }

        private static bool SamePath(string left, string right)
        {
            try { return string.Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(left)), Path.TrimEndingDirectorySeparator(Path.GetFullPath(right)), StringComparison.OrdinalIgnoreCase); }
            catch (Exception ex) when (ex is ArgumentException || ex is NotSupportedException || ex is PathTooLongException) { return false; }
        }

        internal static void Configure(IWin32Window owner)
        {
            if (!TryLoad(owner, out List<Entry> entries)) return;
            using var dialog = new Form { Text = T("favoritesConfigure"), StartPosition = FormStartPosition.CenterParent, MinimizeBox = false, MaximizeBox = false, MinimumSize = new Size(520, 350), Size = new Size(720, 460) };
            DialogStyleService.ApplyDialogFont(dialog);
            var grid = new DataGridView { Dock = DockStyle.Fill, AllowUserToAddRows = true, AllowUserToDeleteRows = true, AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill, SelectionMode = DataGridViewSelectionMode.FullRowSelect, MultiSelect = false, RowHeadersVisible = false };
            grid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = T("favoritesName"), FillWeight = 35 });
            grid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = T("favoritesPath"), FillWeight = 65 });
            foreach (Entry entry in entries) grid.Rows.Add(entry.Name, entry.Path);
            var actions = new FlowLayoutPanel { Dock = DockStyle.Bottom, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, WrapContents = true, FlowDirection = FlowDirection.LeftToRight, Padding = new Padding(4) };
            var up = new Button { Text = T("favoritesUp"), AutoSize = true };
            var down = new Button { Text = T("favoritesDown"), AutoSize = true };
            var remove = new Button { Text = T("favoritesRemove"), AutoSize = true };
            var ok = new Button { Text = T("favoritesOK"), AutoSize = true };
            var cancel = new Button { Text = T("favoritesCancel"), AutoSize = true, DialogResult = DialogResult.Cancel };
            up.Click += (_, __) => MoveRow(grid, -1);
            down.Click += (_, __) => MoveRow(grid, 1);
            remove.Click += (_, __) => { if (grid.CurrentRow != null && !grid.CurrentRow.IsNewRow) grid.Rows.Remove(grid.CurrentRow); };
            ok.Click += (_, __) =>
            {
                grid.EndEdit();
                var result = new List<Entry>();
                foreach (DataGridViewRow row in grid.Rows)
                {
                    if (row.IsNewRow) continue;
                    string name = Convert.ToString(row.Cells[0].Value)?.Trim() ?? "";
                    string path = Convert.ToString(row.Cells[1].Value)?.Trim() ?? "";
                    if (name.Length == 0 && path.Length == 0) continue;
                    if (name.Length == 0 || !IsValidAbsolutePath(path) || result.Any(e => SamePath(e.Path, path)))
                    {
                        MessageBox.Show(dialog, T("favoritesInvalidEntry"), T("favoritesTitle"), MessageBoxButtons.OK, MessageBoxIcon.Warning);
                        return;
                    }
                    result.Add(new Entry { Name = name, Path = path });
                }
                if (Save(dialog, result)) { dialog.DialogResult = DialogResult.OK; dialog.Close(); }
            };
            actions.Controls.AddRange(new Control[] { up, down, remove, ok, cancel });
            dialog.Controls.Add(grid);
            dialog.Controls.Add(actions);
            dialog.AcceptButton = ok;
            dialog.CancelButton = cancel;
            dialog.ShowDialog(owner);
        }

        private static void MoveRow(DataGridView grid, int direction)
        {
            grid.EndEdit();
            int index = grid.CurrentRow?.Index ?? -1;
            int target = index + direction;
            if (index < 0 || grid.Rows[index].IsNewRow || target < 0 || target >= grid.Rows.Count || grid.Rows[target].IsNewRow) return;
            DataGridViewRow row = grid.Rows[index];
            grid.Rows.RemoveAt(index);
            grid.Rows.Insert(target, row);
            grid.CurrentCell = row.Cells[0];
        }

        private static bool IsValidAbsolutePath(string path)
        {
            try { return Path.IsPathFullyQualified(path) && Path.GetFullPath(path).Length > 0; }
            catch (Exception ex) when (ex is ArgumentException || ex is NotSupportedException || ex is PathTooLongException) { return false; }
        }

        private static string GetDownloadsPath()
        {
            Guid id = new Guid("374DE290-123F-4565-9164-39C4925E467B");
            if (SHGetKnownFolderPath(ref id, 0x4000, IntPtr.Zero, out IntPtr pointer) != 0) return "";
            try { return Marshal.PtrToStringUni(pointer) ?? ""; }
            finally { Marshal.FreeCoTaskMem(pointer); }
        }

        [DllImport("shell32.dll")]
        private static extern int SHGetKnownFolderPath(ref Guid id, uint flags, IntPtr token, out IntPtr path);
    }
}
