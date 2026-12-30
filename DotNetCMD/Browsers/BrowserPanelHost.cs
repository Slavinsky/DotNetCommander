using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace DotNetCommander
{
    /// <summary>Owns the browser, navigation history and focus for one side of the main window.</summary>
    public sealed class BrowserPanelHost : UserControl
    {
        private readonly List<BrowserHistoryEntry> navigationHistory = new();
        private readonly List<BrowserHistoryEntry> recentLocations = new();
        private int navigationHistoryIndex = -1;
        private bool navigatingHistory;
        private bool activating;
        private bool closing;
        private BrowserPanelBase pendingBrowser;

        public BrowserPanelHost()
        {
            FileSystem = new FileBrowser { Dock = DockStyle.Fill };
            ActiveBrowser = FileSystem;
            WireBrowser(FileSystem);
            FileSystem.DirectoryNavigationStarting += (_, _) => CancelPendingOpen();
            FileSystem.OpenItemRequested = OpenFileItemAsync;
            FileSystem.NavigateBackRequested += async (_, _) => await NavigateBackAsync();
            FileSystem.HistoryRequested += ShowNavigationHistory;
            Controls.Add(FileSystem);
        }

        public BrowserPanelBase ActiveBrowser { get; private set; }
        internal FileBrowser FileSystem { get; }
        internal string PhysicalPath => FileSystem.CurrentPath;
        internal bool IsVirtualMode => ActiveBrowser != FileSystem;
        internal bool IsPhysicalFileListFocused => !IsVirtualMode && FileSystem.IsPhysicalFileListFocused;
        internal string DisplayLocation => ActiveBrowser.DisplayLocation;

        internal event EventHandler Activated;
        internal event EventHandler AdjacentPanelRequested;
        internal event EventHandler ActiveBrowserChanged;
        internal event EventHandler<BrowserLocationChangedEventArgs> BrowserLocationChanged;
        internal event EventHandler SelectionChanged;
        internal event EventHandler<ArchiveDeviceChangedEventArgs> ArchiveDeviceChanged;
        internal event EventHandler<SearchFeedEventArgs> FeedToPanelRequested;
        internal event EventHandler ChatConversationActivated;
        internal event EventHandler CompoundPayloadExportRequested;

        public void ActivatePanel()
        {
            if (closing)
                return;

            activating = true;
            try
            {
                // The form may need to reattach this side before WinForms can focus it.
                Activated?.Invoke(this, EventArgs.Empty);
                Select();
                ActiveBrowser.FocusItems();
            }
            finally
            {
                activating = false;
            }
        }

        protected override void OnEnter(EventArgs e)
        {
            base.OnEnter(e);
            if (!activating && !closing)
                Activated?.Invoke(this, EventArgs.Empty);
        }

        protected override bool ProcessDialogKey(Keys keyData)
        {
            if (keyData == Keys.Tab || keyData == (Keys.Shift | Keys.Tab))
            {
                AdjacentPanelRequested?.Invoke(this, EventArgs.Empty);
                return true;
            }
            return base.ProcessDialogKey(keyData);
        }

        internal bool BrowsePhysical(string path)
        {
            bool hadFocus = ContainsFocus;
            if (!FileSystem.Navigate(path))
                return false;

            SetActiveBrowser(FileSystem, hadFocus);
            return true;
        }

        internal bool NavigateParent()
        {
            CancelPendingOpen();
            if (ActiveBrowser is ChatBrowser chat && !chat.NavigateParent())
            {
                ReturnToFileSystem(chat);
                return true;
            }
            return ActiveBrowser.NavigateParent();
        }

        internal void ShowFavorites()
        {
            if (IsVirtualMode)
                ReturnToFileSystem(ActiveBrowser);
            FileSystem.ShowFavorites();
        }

        internal Task<bool> OpenSelectedContainerAsync(bool includeCompound)
        {
            string path = !IsVirtualMode && ActiveBrowser.SelectedItems.Count == 1
                ? ActiveBrowser.SelectedItems[0].NativePath : null;
            return OpenFileItemAsync(path, false, includeCompound);
        }

        private Task<bool> OpenFileItemAsync(string path, bool activate)
            => OpenFileItemAsync(path, activate, false);

        private async Task<bool> OpenFileItemAsync(string path, bool activate, bool includeCompound)
        {
            if (!File.Exists(path))
                return false;

            if (activate)
            {
                if (FileTypeClassifier.IsDataSetFile(path))
                    await OpenDocumentAsync(new DataSetBrowser(), browser => browser.OpenDataSetAsync(path));
                else if (FileTypeClassifier.IsSupportedArchive(path))
                    await OpenDocumentAsync(new ArchiveBrowser(), browser => browser.OpenArchiveAsync(path));
                else
                    return false;
                return true;
            }

            if (string.Equals(Path.GetExtension(path), ".ged", StringComparison.OrdinalIgnoreCase))
                return await OpenDocumentAsync(new GedcomBrowser(), browser => browser.OpenGedcomAsync(path));
            if (FileTypeClassifier.IsDataSetFile(path))
                return await OpenDocumentAsync(new DataSetBrowser(), browser => browser.OpenDataSetAsync(path));
            if (FileTypeClassifier.TryDetectArchiveFormat(path, out _))
                return await OpenDocumentAsync(new ArchiveBrowser(), browser => browser.OpenArchiveAsync(path));
            if (includeCompound && FileTypeClassifier.IsCompoundFile(path))
                return await OpenDocumentAsync(new CompoundBrowser(), browser => browser.OpenCompoundAsync(path));
            return await OpenDocumentAsync(new DataSetBrowser(), browser => browser.OpenDataSetAsync(path, false));
        }

        /// <summary>Loads a separate candidate so a failed open cannot mutate the current browser.</summary>
        internal async Task<bool> OpenDocumentAsync<T>(T candidate, Func<T, Task<bool>> load) where T : BrowserPanelBase
        {
            if (closing)
            {
                candidate.Dispose();
                return false;
            }

            CancelPendingOpen();
            pendingBrowser = candidate;
            AttachBrowser(candidate);
            try
            {
                if (!await load(candidate) || pendingBrowser != candidate || closing)
                    return false;

                pendingBrowser = null;
                SetActiveBrowser(candidate, ContainsFocus);
                return true;
            }
            finally
            {
                if (pendingBrowser == candidate)
                    CancelPendingOpen();
            }
        }

        private void CancelPendingOpen()
        {
            BrowserPanelBase browser = pendingBrowser;
            pendingBrowser = null;
            browser?.Dispose();
        }

        internal Task EnterSearchAsync(SearchQuery query)
        {
            ArgumentNullException.ThrowIfNull(query);
            CancelPendingOpen();
            var search = new SearchBrowser();
            AttachBrowser(search);
            SetActiveBrowser(search, true);
            return search.StartSearchAsync(query);
        }

        internal void EnterResultsSnapshot(IReadOnlyList<BrowserItemInfo> items, string description)
        {
            CancelPendingOpen();
            var search = new SearchBrowser();
            AttachBrowser(search);
            search.ShowFrozenResults(items, description);
            SetActiveBrowser(search, true);
        }

        internal void ExitSearch(bool focusItems = true)
        {
            if (ActiveBrowser is SearchBrowser search)
                ReturnToFileSystem(search, focusItems);
        }

        internal bool EnterChats(ChatStore store = null)
        {
            CancelPendingOpen();
            if (ActiveBrowser is ChatBrowser current)
            {
                current.RefreshPanel();
                current.FocusItems();
                return true;
            }

            var chat = new ChatBrowser(store);
            AttachBrowser(chat);
            if (!chat.Navigate(string.Empty))
            {
                chat.Dispose();
                return false;
            }
            SetActiveBrowser(chat, true);
            return true;
        }

        private void AttachBrowser(BrowserPanelBase browser)
        {
            browser.Visible = false;
            browser.Dock = DockStyle.Fill;
            ApplyBrowserSettings(browser);
            WireBrowser(browser);
            Controls.Add(browser);
        }

        private void SetActiveBrowser(BrowserPanelBase next, bool focusItems)
        {
            BrowserPanelBase previous = ActiveBrowser;
            if (previous == next)
                return;

            UpdateCurrentHistorySelection();
            ActiveBrowser = next;
            FileSystem.SetCurrentView(next == FileSystem);
            // Show the new focus target before hiding the old one.
            next.BringToFront();
            next.Visible = true;
            if (focusItems)
                next.FocusItems();
            previous.Visible = false;
            if (previous is SearchBrowser search)
                search.CancelSearch();

            ActiveBrowserChanged?.Invoke(this, EventArgs.Empty);
            if (next is ArchiveBrowser archive)
                ArchiveDeviceChanged?.Invoke(this, new ArchiveDeviceChangedEventArgs(true, archive.ArchivePath));
            else if (previous is ArchiveBrowser)
                ArchiveDeviceChanged?.Invoke(this, new ArchiveDeviceChangedEventArgs(false, null));
            PublishLocation();
            SelectionChanged?.Invoke(this, EventArgs.Empty);

            if (previous != FileSystem)
                DisposeRetiredBrowser(previous);
        }

        private void DisposeRetiredBrowser(BrowserPanelBase browser)
        {
            if (browser.IsDisposed)
                return;

            if (!IsHandleCreated)
            {
                browser.Dispose();
                return;
            }

            // A ListView can still use its handle after ItemActivate returns.
            // Keep the hidden browser owned by the host until the input message unwinds.
            BeginInvoke(() =>
            {
                if (!browser.IsDisposed)
                    browser.Dispose();
            });
        }

        private void ReturnToFileSystem(BrowserPanelBase source, bool focusItems = true)
        {
            if (!IsCurrent(source))
                return;

            CancelPendingOpen();
            FileSystem.RefreshAfterReactivation();
            string container = source switch
            {
                ArchiveBrowser archive => archive.ArchivePath,
                CompoundBrowser compound => compound.CompoundPath,
                GedcomBrowser gedcom => gedcom.GedcomPath,
                DataSetBrowser dataSet => dataSet.DataSetPath,
                _ => null
            };
            if (container != null && string.Equals(Path.GetDirectoryName(container), PhysicalPath, StringComparison.OrdinalIgnoreCase))
                FileSystem.selectFile(Path.GetFileName(container));
            SetActiveBrowser(FileSystem, focusItems);
        }

        private bool IsCurrent(object source) => !closing && ReferenceEquals(ActiveBrowser, source);

        private void WireBrowser(BrowserPanelBase browser)
        {
            browser.BrowserLocationChanged += (_, _) =>
            {
                if (IsCurrent(browser))
                {
                    if (pendingBrowser != null && browser != FileSystem &&
                        navigationHistoryIndex >= 0 &&
                        !navigationHistory[navigationHistoryIndex].IsSameLocation(CaptureLocation()))
                        CancelPendingOpen();
                    PublishLocation();
                }
            };
            browser.SelectionChanged += (_, _) =>
            {
                if (IsCurrent(browser))
                {
                    UpdateCurrentHistorySelection();
                    SelectionChanged?.Invoke(this, EventArgs.Empty);
                }
            };

            switch (browser)
            {
                case ArchiveBrowser archive:
                    archive.LeaveArchiveRequested += (_, _) => ReturnToFileSystem(archive);
                    archive.NavigateBackRequested += (_, _) => GoBackFrom(archive);
                    break;
                case GedcomBrowser gedcom:
                    gedcom.LeaveGedcomRequested += (_, _) => ReturnToFileSystem(gedcom);
                    gedcom.NavigateBackRequested += (_, _) => GoBackFrom(gedcom);
                    break;
                case DataSetBrowser dataSet:
                    dataSet.LeaveDataSetRequested += (_, _) => ReturnToFileSystem(dataSet);
                    dataSet.NavigateBackRequested += (_, _) => GoBackFrom(dataSet);
                    break;
                case CompoundBrowser compound:
                    compound.LeaveCompoundRequested += (_, _) => ReturnToFileSystem(compound);
                    compound.NavigateBackRequested += (_, _) => GoBackFrom(compound);
                    compound.EmbeddedPayloadExportRequested += (_, _) =>
                    {
                        if (IsCurrent(compound))
                            CompoundPayloadExportRequested?.Invoke(this, EventArgs.Empty);
                    };
                    break;
                case ChatBrowser chat:
                    chat.LeaveChatsRequested += (_, _) => ReturnToFileSystem(chat);
                    chat.NavigateBackRequested += (_, _) => GoBackFrom(chat);
                    chat.ConversationActivated += (_, _) =>
                    {
                        if (IsCurrent(chat))
                            ChatConversationActivated?.Invoke(this, EventArgs.Empty);
                    };
                    break;
                case SearchBrowser search:
                    search.LeaveRequested += (_, _) => ReturnToFileSystem(search);
                    search.FeedToPanelRequested += (_, e) =>
                    {
                        if (IsCurrent(search))
                            FeedToPanelRequested?.Invoke(this, e);
                    };
                    search.ResultActivated += SearchResultActivated;
                    search.GoToLocationRequested += SearchGoToLocation;
                    break;
            }
        }

        private async void GoBackFrom(BrowserPanelBase browser)
        {
            if (IsCurrent(browser))
                await NavigateBackAsync();
        }

        private void SearchResultActivated(object sender, SearchResultActivatedEventArgs e)
        {
            if (!IsCurrent(sender))
                return;

            if (e.IsDirectory)
                BrowsePhysical(e.Path);
            else if (File.Exists(e.Path))
                WinContextMenu.Open(e.Path);
        }

        private void SearchGoToLocation(object sender, SearchResultActivatedEventArgs e)
        {
            if (!IsCurrent(sender))
                return;

            string directory = Path.GetDirectoryName(e.Path);
            if (Directory.Exists(directory))
            {
                if (BrowsePhysical(directory))
                    FileSystem.selectFile(Path.GetFileName(e.Path));
                return;
            }

            MessageBox.Show(FindForm(),
                string.Format(System.Globalization.CultureInfo.CurrentCulture, Language.getString("searchGoToLocationMissing"), e.Path),
                Language.getString("error"), MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }

        private void PublishLocation()
        {
            RecordHistory(CaptureLocation());
            BrowserLocationChanged?.Invoke(this, new BrowserLocationChangedEventArgs(DisplayLocation));
        }

        internal void ApplyUserSettings()
        {
            FileSystem.ApplyUserSettings();
            if (IsVirtualMode)
                ApplyBrowserSettings(ActiveBrowser);
            if (pendingBrowser != null)
                ApplyBrowserSettings(pendingBrowser);
        }

        private void ApplyBrowserSettings(BrowserPanelBase browser)
        {
            Font font = FileSystem.Font;
            BrowserColumnWidths widths = FileSystem.GetColumnWidths();
            System.Windows.Forms.View view = FileSystem.ItemView;
            switch (browser)
            {
                case ArchiveBrowser archive:
                    archive.SetImageLists(FileSystem.SmallFileImages, FileSystem.LargeFileImages);
                    archive.ApplyUserSettings(font, widths, view);
                    break;
                case GedcomBrowser gedcom: gedcom.ApplyUserSettings(font, widths, view); break;
                case DataSetBrowser dataSet: dataSet.ApplyUserSettings(font); break;
                case SearchBrowser search:
                    search.SetImageLists(FileSystem.SmallFileImages, FileSystem.LargeFileImages);
                    search.ApplyUserSettings(font, widths, view);
                    break;
                case CompoundBrowser compound: compound.ApplyUserSettings(font, widths, view); break;
                case ChatBrowser chat: chat.ApplyUserSettings(font); break;
            }
        }

        public Task<bool> NavigateBackAsync()
        {
            CancelPendingOpen();
            if (ActiveBrowser is SearchBrowser search)
            {
                ReturnToFileSystem(search, false);
                return Task.FromResult(true);
            }
            return navigationHistoryIndex > 0
                ? NavigateHistoryEntryAsync(navigationHistory[navigationHistoryIndex - 1], navigationHistoryIndex - 1)
                : Task.FromResult(false);
        }

        private Task<bool> NavigateRecentAsync(BrowserHistoryEntry entry) => NavigateHistoryEntryAsync(entry, null);

        private async Task<bool> NavigateHistoryEntryAsync(BrowserHistoryEntry entry, int? index)
        {
            CancelPendingOpen();
            UpdateCurrentHistorySelection();

            bool Restore(BrowserPanelBase browser)
            {
                if (!browser.Navigate(entry.IsVirtual ? entry.InternalPath : entry.Location))
                    return false;
                switch (browser)
                {
                    case ArchiveBrowser archive: archive.SelectEntry(entry.SelectedLocation); break;
                    case GedcomBrowser gedcom: gedcom.SelectLocation(entry.SelectedLocation); break;
                    case DataSetBrowser dataSet: dataSet.SelectLocation(entry.SelectedLocation); break;
                    case CompoundBrowser compound: compound.SelectLocation(entry.SelectedLocation); break;
                    case ChatBrowser chat: chat.SelectLocation(entry.SelectedLocation); break;
                    case FileBrowser file when !string.IsNullOrEmpty(entry.SelectedLocation):
                        file.selectFile(Path.GetFileName(entry.SelectedLocation));
                        break;
                }
                return true;
            }

            void Accept()
            {
                if (index.HasValue)
                {
                    navigationHistoryIndex = index.Value;
                    RememberRecent(entry);
                }
                else
                    RecordHistory(entry.Copy());
            }

            // Prepare asynchronous destinations off-screen. Update the history cursor only
            // when the candidate is still current and is about to become visible.
            async Task<bool> Open<T>(T candidate, Func<T, Task<bool>> load) where T : BrowserPanelBase
                => await OpenDocumentAsync(candidate, async browser =>
                {
                    if (!await load(browser) || pendingBrowser != browser || closing || !Restore(browser))
                        return false;
                    Accept();
                    return true;
                });

            BrowserHistoryEntry current = CaptureLocation();
            if (entry.IsVirtual && !entry.IsSameSource(current))
            {
                if (entry.IsChats) return await Open(new ChatBrowser(), _ => Task.FromResult(true));
                if (entry.IsArchive) return await Open(new ArchiveBrowser(), b => b.OpenArchiveAsync(entry.Location));
                if (entry.IsGedcom) return await Open(new GedcomBrowser(), b => b.OpenGedcomAsync(entry.Location));
                if (entry.IsDataSet) return await Open(new DataSetBrowser(), b => b.OpenDataSetAsync(entry.Location, false));
                return await Open(new CompoundBrowser(), b => b.OpenCompoundAsync(entry.Location, false));
            }

            navigatingHistory = true;
            try
            {
                BrowserPanelBase browser = entry.IsVirtual ? ActiveBrowser : FileSystem;
                if (!Restore(browser))
                    return false;
                if (browser != ActiveBrowser)
                    SetActiveBrowser(browser, ContainsFocus);
            }
            finally
            {
                navigatingHistory = false;
            }
            Accept();
            return true;
        }

        private BrowserHistoryEntry CaptureLocation()
        {
            BrowserHistoryEntry entry = ActiveBrowser switch
            {
                ArchiveBrowser browser => new() { IsArchive = true, Location = browser.ArchivePath, InternalPath = browser.InternalPath },
                GedcomBrowser browser => new() { IsGedcom = true, Location = browser.GedcomPath, InternalPath = browser.InternalPath },
                DataSetBrowser browser => new() { IsDataSet = true, Location = browser.DataSetPath, InternalPath = browser.InternalPath },
                CompoundBrowser browser => new() { IsCompound = true, Location = browser.CompoundPath, InternalPath = browser.InternalPath },
                ChatBrowser browser => new() { IsChats = true, Location = "ai-chats:", InternalPath = browser.CurrentFolder },
                FileBrowser browser => new() { Location = browser.CurrentPath },
                _ => null
            };
            if (entry != null)
            {
                entry.SelectedLocation = ActiveBrowser switch
                {
                    CompoundBrowser compound => compound.SelectedLocation,
                    DataSetBrowser dataSet => dataSet.SelectedLocation,
                    _ => GetSingleSelectedLocation(ActiveBrowser.SelectedItems)
                };
            }
            return entry;
        }

        private static string GetSingleSelectedLocation(IReadOnlyList<BrowserItemInfo> items)
            => items.Count == 1 ? items[0].Location : null;

        private void UpdateCurrentHistorySelection()
        {
            if (navigatingHistory || navigationHistoryIndex < 0)
                return;
            var entry = navigationHistory[navigationHistoryIndex];
            var current = CaptureLocation();
            if (entry.IsSameLocation(current))
            {
                entry.SelectedLocation = current.SelectedLocation;
                BrowserHistoryEntry recent = recentLocations.FirstOrDefault(item => item.IsSameLocation(entry));
                if (recent != null)
                    recent.SelectedLocation = current.SelectedLocation;
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing && !closing)
            {
                closing = true;
                CancelPendingOpen();
            }
            base.Dispose(disposing);
        }

        private void ShowNavigationHistory(object sender, EventArgs e)
        {
            if (sender is not Control anchor)
                return;

            var menu = new ContextMenuStrip();
            BrowserHistoryEntry current = navigationHistoryIndex >= 0 && navigationHistoryIndex < navigationHistory.Count
                ? navigationHistory[navigationHistoryIndex] : null;
            foreach (BrowserHistoryEntry entry in recentLocations)
            {
                if (entry.IsSameLocation(current))
                    continue;
                string label = entry.Location;
                if (!string.IsNullOrEmpty(entry.InternalPath))
                    label += "  ›  " + entry.InternalPath;
                var item = new ToolStripMenuItem(label.Replace("&", "&&")) { ToolTipText = label };
                item.Click += async (_, __) => await NavigateRecentAsync(entry);
                menu.Items.Add(item);
            }

            if (menu.Items.Count == 0)
                menu.Items.Add(new ToolStripMenuItem(Language.getString("addressBarHistoryEmpty")) { Enabled = false });
            // ToolStrip may still use the menu after Closed returns while processing a click.
            menu.Closed += (_, __) => menu.BeginInvoke((Action)menu.Dispose);
            menu.Show(anchor, new Point(0, anchor.Height));
        }

        private void RecordHistory(BrowserHistoryEntry entry)
        {
            if (navigatingHistory || entry == null || string.IsNullOrWhiteSpace(entry.Location))
            {
                return;
            }

            if (navigationHistoryIndex >= 0 && navigationHistoryIndex < navigationHistory.Count)
            {
                BrowserHistoryEntry current = navigationHistory[navigationHistoryIndex];
                if (current.IsSameLocation(entry))
                {
                    current.SelectedLocation = entry.SelectedLocation;
                    return;
                }
            }

            if (navigationHistoryIndex < navigationHistory.Count - 1)
            {
                navigationHistory.RemoveRange(navigationHistoryIndex + 1, navigationHistory.Count - navigationHistoryIndex - 1);
            }

            navigationHistory.Add(entry);
            navigationHistoryIndex = navigationHistory.Count - 1;
            RememberRecent(entry);
        }

        private void RememberRecent(BrowserHistoryEntry entry)
        {
            recentLocations.RemoveAll(previous => previous.IsSameLocation(entry));
            recentLocations.Insert(0, entry.Copy());
            if (recentLocations.Count > 20)
                recentLocations.RemoveAt(recentLocations.Count - 1);
        }

        internal string SaveRecentLocations()
        {
            UpdateCurrentHistorySelection();
            if (navigationHistoryIndex >= 0 && navigationHistoryIndex < navigationHistory.Count)
                RememberRecent(navigationHistory[navigationHistoryIndex]);
            return JsonSerializer.Serialize(recentLocations);
        }

        internal void RestoreRecentLocations(string saved)
        {
            if (string.IsNullOrWhiteSpace(saved) || saved.Length > 262144)
                return;
            try
            {
                var entries = JsonSerializer.Deserialize<List<BrowserHistoryEntry>>(saved);
                if (entries == null)
                    return;
                foreach (BrowserHistoryEntry entry in entries.Take(20).Reverse())
                {
                    if (entry != null && !string.IsNullOrWhiteSpace(entry.Location))
                        RememberRecent(entry);
                }
            }
            catch (JsonException ex)
            {
                LogService.LogException("BrowserPanelHost.RestoreRecentLocations", ex);
            }
        }
    }

    internal sealed class ArchiveDeviceChangedEventArgs : EventArgs
    {
        public ArchiveDeviceChangedEventArgs(bool isMounted, string archivePath)
        {
            IsMounted = isMounted;
            ArchivePath = archivePath;
        }

        public bool IsMounted { get; }
        public string ArchivePath { get; }
    }

    internal sealed class BrowserHistoryEntry
    {
        public bool IsArchive { get; set; }
        public bool IsChats { get; set; }
        public bool IsGedcom { get; set; }
        public bool IsDataSet { get; set; }
        public bool IsCompound { get; set; }
        public string Location { get; set; }
        public string InternalPath { get; set; }
        public string SelectedLocation { get; set; }

        [System.Text.Json.Serialization.JsonIgnore]
        public bool IsVirtual => IsArchive || IsChats || IsGedcom || IsDataSet || IsCompound;

        public BrowserHistoryEntry Copy() => (BrowserHistoryEntry)MemberwiseClone();

        public bool IsSameSource(BrowserHistoryEntry other)
        {
            return other != null &&
                IsArchive == other.IsArchive &&
                IsChats == other.IsChats &&
                IsGedcom == other.IsGedcom &&
                IsDataSet == other.IsDataSet &&
                IsCompound == other.IsCompound &&
                string.Equals(Location, other.Location, StringComparison.OrdinalIgnoreCase);
        }

        public bool IsSameLocation(BrowserHistoryEntry other)
        {
            return IsSameSource(other) && (!IsVirtual ||
                string.Equals(InternalPath ?? string.Empty, other.InternalPath ?? string.Empty,
                    IsCompound ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase));
        }
    }
}
