using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Windows.Forms;

namespace DotNetCommander
{
    /// <summary>Virtual topic and conversation list. All storage mutations go through ChatStore.</summary>
    internal sealed class ChatBrowser : BrowserPanelBase
    {
        private const string LocationPrefix = "chats:\\";
        private readonly AddressBar addressBar;
        private readonly ListView browserView;
        private readonly Label status;
        private readonly ContextMenuStrip menu;
        private readonly ToolStripMenuItem openItem;
        private readonly ToolStripMenuItem renameItem;
        private readonly ToolStripMenuItem moveItem;
        private readonly List<BrowserItemInfo> visibleItems = new List<BrowserItemInfo>();
        private string currentFolder = string.Empty;
        private string previewText = string.Empty;
        private bool refreshing;

        public ChatBrowser(ChatStore store = null)
        {
            Store = store ?? new ChatStore();
            BackColor = SystemColors.Window;
            addressBar = new AddressBar { Dock = DockStyle.Top, Height = 32 };
            addressBar.BackClick += (_, __) => NavigateBackRequested?.Invoke(this, EventArgs.Empty);
            addressBar.ParentClick += (_, __) => NavigateParent();
            addressBar.RefreshClick += (_, __) => RefreshPanel();
            addressBar.PathChange += (_, path) => Navigate(path);
            addressBar.ButtonClick += (sender, __) =>
            {
                if (sender is Control button && button.Tag is string location) Navigate(location);
            };

            browserView = new ListView
            {
                Dock = DockStyle.Fill,
                View = System.Windows.Forms.View.Details,
                FullRowSelect = true,
                HideSelection = false,
                MultiSelect = false,
                BorderStyle = BorderStyle.None,
                AccessibleName = T("ChatBrowserName")
            };
            browserView.Columns.Add(T("ChatBrowserName"), 260);
            browserView.Columns.Add(T("ChatBrowserModel"), 150);
            browserView.Columns.Add(T("ChatBrowserUpdated"), 160);
            browserView.ItemActivate += (_, __) => ActivateSelection();
            browserView.SelectedIndexChanged += (_, __) => UpdateSelection();
            browserView.MouseDown += (_, e) =>
            {
                if (e.Button != MouseButtons.Right) return;
                ListViewItem item = browserView.GetItemAt(e.X, e.Y);
                if (item != null) item.Selected = true;
            };

            menu = new ContextMenuStrip();
            openItem = AddCommand("ChatOpen", ActivateSelection);
            menu.Items.Add(new ToolStripSeparator());
            AddCommand("ChatNewFolder", CreateFolder, "F7");
            AddCommand("ChatNewConversation", CreateConversation, "Shift+F4");
            renameItem = AddCommand("ChatRename", RenameSelection, "Shift+F6");
            moveItem = AddCommand("ChatMove", MoveSelection, "F6");
            menu.Items.Add(new ToolStripSeparator());
            AddCommand("ChatRefresh", RefreshPanel, "Ctrl+R");
            menu.Opening += (_, __) =>
            {
                ChatStoreEntry entry = SelectedEntry;
                openItem.Enabled = browserView.SelectedItems.Count > 0;
                renameItem.Enabled = entry != null;
                moveItem.Enabled = entry != null && !entry.IsFolder;
            };
            browserView.ContextMenuStrip = menu;
            status = new Label
            {
                Dock = DockStyle.Bottom,
                AutoEllipsis = true,
                Height = 24,
                Padding = new Padding(5, 2, 5, 2),
                TextAlign = ContentAlignment.MiddleLeft
            };
            Controls.Add(browserView);
            Controls.Add(status);
            Controls.Add(addressBar);
            RefreshPanel();
        }

        public event EventHandler ConversationActivated;
        public event EventHandler NavigateBackRequested;
        public event EventHandler LeaveChatsRequested;
        public ChatStore Store { get; }
        public string CurrentFolder => currentFolder;
        public override string CurrentItemName => SelectedEntry?.Name;
        public string SelectedConversationPath => SelectedEntry is ChatStoreEntry entry && !entry.IsFolder
            ? entry.RelativePath : null;
        public string SelectedPreviewText => previewText;
        public override string DisplayLocation => LocationPrefix + currentFolder.Replace('/', '\\');
        public override IReadOnlyList<BrowserItemInfo> Items => visibleItems;
        public override IReadOnlyList<BrowserItemInfo> SelectedItems => browserView.SelectedItems
            .Cast<ListViewItem>().Where(item => item.Tag is ChatStoreEntry)
            .Select(item => ToItemInfo((ChatStoreEntry)item.Tag)).ToArray();
        public override BrowserPanelCapabilities Capabilities => BrowserPanelCapabilities.Navigate
            | BrowserPanelCapabilities.Preview | BrowserPanelCapabilities.Create | BrowserPanelCapabilities.Rename;
        private ChatStoreEntry SelectedEntry => browserView.SelectedItems.Count == 1
            ? browserView.SelectedItems[0].Tag as ChatStoreEntry : null;

        /// <summary>Accepts a store-relative topic path or the chats:\ virtual location.</summary>
        public override bool Navigate(string location)
        {
            string target = location ?? string.Empty;
            if (target.StartsWith(LocationPrefix, StringComparison.OrdinalIgnoreCase))
                target = target.Substring(LocationPrefix.Length);
            target = target.Replace('\\', '/').TrimEnd('/');
            try
            {
                // Validate the target before changing the visible location.
                IReadOnlyList<ChatStoreEntry> entries = Store.List(target);
                currentFolder = target;
                DisplayEntries(entries, null);
                RaiseLocationChanged(DisplayLocation);
                return true;
            }
            catch (Exception ex)
            {
                ShowError(ex);
                return false;
            }
        }

        public override bool NavigateParent()
        {
            if (currentFolder.Length == 0)
            {
                LeaveChatsRequested?.Invoke(this, EventArgs.Empty);
                return false;
            }
            string previous = currentFolder;
            int separator = currentFolder.LastIndexOf('/');
            bool result = Navigate(separator < 0 ? string.Empty : currentFolder.Substring(0, separator));
            if (result) SelectLocation(previous);
            return result;
        }

        public override void RefreshPanel()
        {
            try { DisplayEntries(Store.List(currentFolder), SelectedEntry?.RelativePath); }
            catch (Exception ex) { ShowError(ex); }
        }

        internal override BrowserStatusInfo GetStatusInfo()
        {
            BrowserStatusInfo info = base.GetStatusInfo();
            if (info.SelectedCount == 1)
            {
                info.CurrentItemPath = SelectedItems[0].Location;
            }
            return info;
        }

        public override void FocusItems() => browserView.Focus();

        public void ApplyUserSettings(Font browserFont)
        {
            if (browserFont == null) return;
            browserView.Font = browserFont;
            status.Font = browserFont;
            status.Height = Math.Max(24, browserFont.Height + 8);
            addressBar.ApplyDisplayFont(browserFont);
            addressBar.Height = Math.Max(30, browserFont.Height + 8);
        }

        public bool SelectLocation(string relativePath)
        {
            if (relativePath != null && relativePath.StartsWith(LocationPrefix, StringComparison.OrdinalIgnoreCase))
                relativePath = relativePath.Substring(LocationPrefix.Length).Replace('\\', '/');
            foreach (ListViewItem item in browserView.Items)
            {
                if (!(item.Tag is ChatStoreEntry entry) ||
                    !string.Equals(entry.RelativePath, relativePath, StringComparison.OrdinalIgnoreCase)) continue;
                item.Selected = true;
                item.Focused = true;
                item.EnsureVisible();
                return true;
            }
            return false;
        }

        public void CreateFolder()
        {
            string name = Prompt("ChatNewFolder", "ChatNamePrompt", string.Empty);
            if (name == null) return;
            RunMutation(() => Store.CreateFolder(currentFolder, name));
        }

        public void CreateConversation()
        {
            string title = Prompt("ChatNewConversation", "ChatNamePrompt", string.Empty);
            if (title == null) return;
            if (RunMutation(() => Store.GetConversationPath(Store.CreateConversation(currentFolder, title)))
                && SelectedConversationPath != null) ConversationActivated?.Invoke(this, EventArgs.Empty);
        }

        public void RenameSelection()
        {
            ChatStoreEntry entry = SelectedEntry;
            if (entry == null) return;
            string name = Prompt("ChatRename", "ChatNamePrompt", entry.Name);
            if (name == null) return;
            RunMutation(() =>
            {
                if (entry.IsFolder) return Store.RenameFolder(entry.RelativePath, name);
                Store.RenameConversation(entry.RelativePath, name);
                return entry.RelativePath;
            });
        }

        public void MoveSelection()
        {
            ChatStoreEntry entry = SelectedEntry;
            if (entry == null || entry.IsFolder) return;
            string folder = Prompt("ChatMove", "ChatMovePrompt", currentFolder);
            if (folder == null) return;
            RunMutation(() => Store.MoveConversation(entry.RelativePath, folder));
        }

        // Global function keys are routed by the host to the public command methods.
        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            if (keyData == Keys.Enter) { ActivateSelection(); return true; }
            if (keyData == Keys.Back) { NavigateBackRequested?.Invoke(this, EventArgs.Empty); return true; }
            if (keyData == (Keys.Control | Keys.PageUp)) { NavigateParent(); return true; }
            return base.ProcessCmdKey(ref msg, keyData);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) menu.Dispose();
            base.Dispose(disposing);
        }

        private void ActivateSelection()
        {
            if (browserView.SelectedItems.Count == 0) return;
            ChatStoreEntry entry = SelectedEntry;
            if (entry == null) NavigateParent();
            else if (entry.IsFolder) Navigate(entry.RelativePath);
            else ConversationActivated?.Invoke(this, EventArgs.Empty);
        }

        private void DisplayEntries(IReadOnlyList<ChatStoreEntry> entries, string selectedPath)
        {
            refreshing = true;
            browserView.BeginUpdate();
            try
            {
                visibleItems.Clear();
                browserView.Items.Clear();
                if (currentFolder.Length > 0) browserView.Items.Add(new ListViewItem(".."));
                foreach (ChatStoreEntry entry in entries.OrderByDescending(e => e.IsFolder)
                    .ThenBy(e => e.Name, StringComparer.CurrentCultureIgnoreCase))
                {
                    visibleItems.Add(ToItemInfo(entry));
                    var item = new ListViewItem(entry.Name) { Tag = entry };
                    item.SubItems.Add(entry.IsFolder ? T("ChatFolderLabel") : entry.Model ?? string.Empty);
                    item.SubItems.Add(entry.UpdatedUtc.ToLocalTime().ToString("g", CultureInfo.CurrentCulture));
                    browserView.Items.Add(item);
                }
                addressBar.Path = DisplayLocation;
                status.Text = entries.Count == 0 ? T("ChatEmptyPreview") : string.Empty;
                if (!SelectLocation(selectedPath) && browserView.Items.Count > 0)
                {
                    browserView.Items[0].Selected = true;
                    browserView.Items[0].Focused = true;
                }
            }
            finally
            {
                browserView.EndUpdate();
                refreshing = false;
            }
            UpdateSelection();
        }

        private void UpdateSelection()
        {
            if (refreshing) return;
            previewText = string.Empty;
            string path = SelectedConversationPath;
            if (path != null)
            {
                try
                {
                    ChatConversation conversation = Store.Load(path);
                    var builder = new StringBuilder(conversation.Title).AppendLine().AppendLine();
                    foreach (ChatMessage message in conversation.Messages
                        .Where(m => m.Role == "user" || m.Role == "assistant").TakeLast(6))
                    {
                        builder.Append(T(message.Role == "user" ? "ChatRoleUser" : "ChatRoleAssistant"));
                        if (!string.IsNullOrWhiteSpace(message.Model)) builder.Append(" (").Append(message.Model).Append(')');
                        builder.AppendLine(":");
                        string content = message.Content ?? string.Empty;
                        builder.AppendLine(content.Length > 3000 ? content.Substring(0, 3000) + "…" : content);
                        builder.AppendLine();
                    }
                    previewText = builder.ToString();
                }
                catch (Exception ex)
                {
                    LogService.LogException("ChatBrowser.Preview", ex);
                    previewText = T("ChatStorageError") + Environment.NewLine + ex.Message;
                }
            }
            RaiseSelectionChanged();
        }

        private bool RunMutation(Func<string> operation)
        {
            try
            {
                string path = operation();
                DisplayEntries(Store.List(currentFolder), path);
                bool selected = SelectLocation(path);
                FocusItems();
                return selected;
            }
            catch (Exception ex) { ShowError(ex); return false; }
        }

        private static BrowserItemInfo ToItemInfo(ChatStoreEntry entry) => new BrowserItemInfo
        {
            Name = entry.Name,
            Location = LocationPrefix + entry.RelativePath.Replace('/', '\\'),
            IsDirectory = entry.IsFolder,
            Modified = entry.UpdatedUtc.LocalDateTime
        };

        private ToolStripMenuItem AddCommand(string key, Action action, string shortcut = null)
        {
            var item = new ToolStripMenuItem(T(key)) { ShortcutKeyDisplayString = shortcut ?? string.Empty };
            item.Click += (_, __) => action();
            menu.Items.Add(item);
            return item;
        }

        private string Prompt(string titleKey, string labelKey, string initialValue)
        {
            using var dialog = new Form
            {
                Text = T(titleKey),
                StartPosition = FormStartPosition.CenterParent,
                FormBorderStyle = FormBorderStyle.FixedDialog,
                MinimizeBox = false,
                MaximizeBox = false,
                ShowInTaskbar = false,
                AutoScaleMode = AutoScaleMode.Font,
                ClientSize = new Size(470, 150)
            };
            var layout = new TableLayoutPanel
            {
                Dock = DockStyle.Fill, Padding = new Padding(12), ColumnCount = 1, RowCount = 3
            };
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            var label = new Label { Text = T(labelKey), AutoSize = true, MaximumSize = new Size(440, 0) };
            var input = new TextBox { Text = initialValue, Dock = DockStyle.Top, AccessibleName = T(labelKey) };
            var buttons = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Fill, FlowDirection = FlowDirection.RightToLeft };
            var ok = new Button { Text = T("ChatOk"), AutoSize = true, DialogResult = DialogResult.OK };
            var cancel = new Button { Text = T("ChatCancel"), AutoSize = true, DialogResult = DialogResult.Cancel };
            buttons.Controls.Add(cancel);
            buttons.Controls.Add(ok);
            layout.Controls.Add(label);
            layout.Controls.Add(input);
            layout.Controls.Add(buttons);
            dialog.Controls.Add(layout);
            dialog.AcceptButton = ok;
            dialog.CancelButton = cancel;
            DialogStyleService.ApplyDialogFont(dialog);
            dialog.Shown += (_, __) => { input.Focus(); input.SelectAll(); };
            return dialog.ShowDialog(FindForm()) == DialogResult.OK ? input.Text.Trim() : null;
        }

        private void ShowError(Exception exception)
        {
            LogService.LogException("ChatBrowser", exception);
            status.Text = T("ChatStorageError");
            MessageBox.Show(FindForm(), T("ChatStorageError") + Environment.NewLine + exception.Message,
                T("ChatBrowserName"), MessageBoxButtons.OK, MessageBoxIcon.Error);
        }

        private static string T(string key) => Language.getString(key);
    }
}
