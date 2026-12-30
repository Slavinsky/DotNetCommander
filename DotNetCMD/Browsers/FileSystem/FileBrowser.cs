using System;
using System.Collections;
using System.Collections.Generic;
using System.ComponentModel;
using System.Drawing;
using System.Data;
using System.Linq;
using System.Text;
using System.Windows.Forms;
using System.IO;
using System.IO.Enumeration;
using System.Collections.Specialized;
using System.Diagnostics;
using System.Security;
using System.Threading.Tasks;
using Timer = System.Windows.Forms.Timer;


namespace DotNetCommander
{
  public partial class FileBrowser : BrowserPanelBase {
    private const string InternalDragSourceFormat = "DotNetCommander.FileBrowser.SourcePath";
    public String[] selectedFiles;
    public List<String> oldPath = new List<String>();
    public List<SelectionPath> selectionPaths = new List<SelectionPath>();
    public int[] oldSelectedItems;
    private TextBox editBox = new TextBox();
    private int sortColumn = 1;
    private bool sortAscending = true;
    private int browseGeneration = 0;
    private readonly Timer directoryRefreshTimer;
    private readonly DirectoryRefreshCoalescer directoryRefreshCoalescer;
    private FileSystemWatcher directoryWatcher;
    private bool isCurrentView = true;
    private bool suppressSelectionChanged;
    private List<ListViewItem> selectionBeforeMouseDown = new List<ListViewItem>();
    private ListViewItem focusedItemBeforeMouseDown;
    private bool dragInProgress;

    internal event EventHandler NavigateBackRequested;
    internal event EventHandler HistoryRequested;
    internal event EventHandler<BrowserLocationChangedEventArgs> DirectoryNavigationStarting;
    internal Func<string, bool, Task<bool>> OpenItemRequested { get; set; }

    public string CurrentPath { get; private set; }
    internal bool IsPhysicalFileListFocused => browserView.Focused;
    internal System.Windows.Forms.View ItemView => browserView.View;
    internal ImageList SmallFileImages => fileImages;
    internal ImageList LargeFileImages => fileImagesLarge;

    FormCopy CopyWindow = null;

    public FileBrowser() {
      InitializeComponent();

      directoryRefreshTimer = new Timer();
      directoryRefreshTimer.Interval = 150;
      directoryRefreshTimer.Tick += DirectoryRefreshTimer_Tick;
      directoryRefreshCoalescer = new DirectoryRefreshCoalescer(
        quietMilliseconds: 350,
        maxLatencyMilliseconds: 1500);

      editBox.Size = new System.Drawing.Size(0, 0);
      editBox.Location = new System.Drawing.Point(0, 0);
      this.Controls.AddRange(new System.Windows.Forms.Control[] { this.editBox });
      editBox.KeyPress += new System.Windows.Forms.KeyPressEventHandler(this.EditOver);
      editBox.LostFocus += new System.EventHandler(this.FocusOver);
      //editBox.Font = new System.Drawing.Font("Microsoft Sans Serif", 10F, System.Drawing.FontStyle.Regular, System.Drawing.GraphicsUnit.Point, ((System.Byte)(0)));
      editBox.Font = browserView.Font;
      //editBox.BackColor = Color.LightYellow;
      //editBox.BorderStyle = BorderStyle.Fixed3D;
      editBox.Hide();
      editBox.Text = "";

      /*browserView.Columns[0].Width = 25;
      browserView.Columns[1].Width = 130;
      browserView.Columns[2].Width = 70;
      browserView.Columns[3].Width = 110;
      browserView.Columns[4].Width = 80;*/

      ColumnHeader Header = new ColumnHeader();
      Header.Text = "";
      Header.Width = 20;
      browserView.Columns.Add(Header);

      Header = new ColumnHeader();
      Header.Text = Language.getString("columnName");
      Header.AutoResize(ColumnHeaderAutoResizeStyle.HeaderSize);
      Header.Width = 150;
      browserView.Columns.Add(Header);

      Header = new ColumnHeader();
      Header.Text = Language.getString("columnType");
      Header.Width = 60;
      browserView.Columns.Add(Header);

      Header = new ColumnHeader();
      Header.Text = Language.getString("columnSize");
      Header.Width = 90;
      Header.TextAlign = HorizontalAlignment.Right;
      browserView.Columns.Add(Header);

      Header = new ColumnHeader();
      Header.Text = Language.getString("columnDate");
      Header.Width = 100;
      browserView.Columns.Add(Header);



      browserView.ContextMenuStrip = contextMenu;
      //ListViewGroup group = new ListViewGroup();
      browserView.Groups.Add(new ListViewGroup("", HorizontalAlignment.Left));
      browserView.Groups.Add(new ListViewGroup("", HorizontalAlignment.Left));

      browserView.ShowGroups = false;

      // Mindestens 1 Item muss im ContextMenü vorhanden sein
      ToolStripMenuItem toolItem = new ToolStripMenuItem(Language.getString("paste"));
      toolItem.Tag = "paste";
      contextMenu.Items.Add(toolItem);


      // Addressbar
      addressBarCurrentPath.ButtonClick += new EventHandler(addressBar_ButtonClick);
      addressBarCurrentPath.BackClick += (_, __) => NavigateBackRequested?.Invoke(this, EventArgs.Empty);
      addressBarCurrentPath.HistoryClick += (sender, e) => HistoryRequested?.Invoke(sender, e);
      addressBarCurrentPath.FavoritesClick += (_, __) => ShowFavorites();
      addressBarCurrentPath.ParentClick += (_, __) => NavigateParent();
      addressBarCurrentPath.RefreshClick += (_, __) => RefreshCurrentDirectory();
      browserView.ColumnClick += browserView_ColumnClick;
      browserView.MouseDown += browserView_MouseDown;
      browserView.MouseUp += browserView_MouseUp;
      browserView.ItemDrag += browserView_ItemDrag;
      browserView.DragEnter += browserView_DragEnter;
      browserView.DragOver += browserView_DragOver;
      browserView.DragDrop += browserView_DragDrop;
      ApplyUserSettings();
    }

    public override void FocusItems() => browserView.Focus();
    public override string DisplayLocation => CurrentPath;
    public override IReadOnlyList<BrowserItemInfo> Items => browserView.Items.Cast<ListViewItem>()
      .Where(item => !IsParentNavigationItem(item))
      .Select(CreateBrowserItemInfo)
      .ToArray();
    public override IReadOnlyList<BrowserItemInfo> SelectedItems => browserView.SelectedItems.Cast<ListViewItem>()
      .Where(item => !IsParentNavigationItem(item))
      .Select(CreateBrowserItemInfo)
      .ToArray();
    public override BrowserPanelCapabilities Capabilities => BrowserPanelCapabilities.FullFileSystem;

    public override bool Navigate(string location) => browseTo(location) != null;

    public override bool NavigateParent()
    {
      if (string.IsNullOrWhiteSpace(CurrentPath))
      {
        return false;
      }

      string childPath = Path.GetFullPath(CurrentPath).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
      DirectoryInfo parent = Directory.GetParent(childPath);
      if (parent == null || browseTo(parent.FullName) == null)
      {
        return false;
      }

      selectFile(Path.GetFileName(childPath));
      return true;
    }

    internal void ShowFavorites() => FavoriteDirectories.ShowMenu(this, addressBarCurrentPath);

    public override void RefreshPanel()
    {
      RefreshCurrentDirectory();
    }

    public void ApplyUserSettings()
    {
      float fontSize = Properties.Settings.Default.BrowserFontSize;
      if (fontSize < 6f)
      {
        fontSize = 11.25f;
      }

      string fontName = Properties.Settings.Default.BrowserFontName;
      if (string.IsNullOrWhiteSpace(fontName))
      {
        fontName = "Microsoft Sans Serif";
      }

      Font browserFont;
      try
      {
        browserFont = new Font(fontName, fontSize, FontStyle.Regular, GraphicsUnit.Point);
      }
      catch
      {
        browserFont = new Font("Microsoft Sans Serif", 11.25f, FontStyle.Regular, GraphicsUnit.Point);
      }

      Font = browserFont;
      browserView.Font = browserFont;
      editBox.Font = browserFont;
      addressBarCurrentPath.ApplyDisplayFont(browserFont);

      browserView.Columns[0].Width = 20;
      browserView.Columns[1].Text = Language.getString("columnName");
      browserView.Columns[2].Text = Language.getString("columnType");
      browserView.Columns[3].Text = Language.getString("columnSize");
      browserView.Columns[4].Text = Language.getString("columnDate");
      browserView.Columns[1].Width = Math.Max(80, Properties.Settings.Default.FileBrowserNameColumnWidth);
      browserView.Columns[2].Width = Math.Max(50, Properties.Settings.Default.FileBrowserTypeColumnWidth);
      browserView.Columns[3].Width = Math.Max(60, Properties.Settings.Default.FileBrowserSizeColumnWidth);
      browserView.Columns[4].Width = Math.Max(80, Properties.Settings.Default.FileBrowserDateColumnWidth);

      if (!Properties.Settings.Default.FileBrowserLoadIcons)
      {
        foreach (ListViewItem item in browserView.Items)
        {
          item.ImageIndex = -1;
        }
      }
      else
      {
        QueueIconLoadingForCurrentItems();
      }

      ConfigureDirectoryWatcher();
      browserView.ShowGroups = browserView.View == System.Windows.Forms.View.Details &&
        Properties.Settings.Default.FileBrowserDirectoriesFirst;
      ApplySorting();
      BrowserRowColoring.Apply(browserView, Properties.Settings.Default.BrowserRowColorMode);

    }

    /**
     * Browse to a path and return the full path string.
     **/
    public string browseTo(string path) => BrowseDirectory(path, isNavigation: true);

    private string BrowseDirectory(string path, bool isNavigation)
    {
      DirectoryInfo curDir;
      FileInfo[] fileArray;
      DirectoryInfo[] dirArray;
      ListViewItem Item;
      List<ListViewItem> pendingItems = new List<ListViewItem>();
      List<IconLoadRequest> iconRequests = new List<IconLoadRequest>();
      HashSet<string> metadataFailurePaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
      int currentBrowseGeneration = ++browseGeneration;

      path = NormalizeEnteredPath(path);
      if (string.IsNullOrWhiteSpace(path))
        return null;

      if (isNavigation)
        DirectoryNavigationStarting?.Invoke(this, new BrowserLocationChangedEventArgs(path));

      try
      {
        curDir = new DirectoryInfo(path);
        if (!curDir.Exists)
        {
          ShowBrowseError(Language.getString("browsePathNotFound"), path);
          return null;
        }

        addressBarCurrentPath.Path = curDir.FullName;
        fileArray = curDir.GetFiles();
        dirArray = curDir.GetDirectories();

        updateSelectionPath();

        browserView.BeginUpdate();
        try
        {
          browserView.Items.Clear();

          if (Path.GetFullPath(curDir.FullName) != Path.GetPathRoot(curDir.FullName)) {
            Item = new ListViewItem("", 0);
            Item.ImageIndex = -1;
            Item.SubItems.Add("..");
            Item.Group = browserView.Groups[0];
            if (curDir.Parent != null)
              Item.Tag = curDir.Parent.FullName;
            pendingItems.Add(Item);
            iconRequests.Add(new IconLoadRequest(Item, curDir.FullName, true));
          }

          foreach (DirectoryInfo dir in dirArray) {
            if (!TryReadEntryMetadata(dir.FullName, "attributes", () => dir.Attributes, metadataFailurePaths, out FileAttributes attributes))
            {
              continue;
            }
            if ((attributes & FileAttributes.ReparsePoint) > 0) {
              continue;
            }
            DateTime? lastWriteTime = TryReadEntryMetadata(dir.FullName, "last-write time", () => dir.LastWriteTime, metadataFailurePaths, out DateTime value)
              ? value
              : null;
            Item = new ListViewItem("", 0);
            Item.ImageIndex = -1;
            Item.SubItems.Add(dir.Name);
            Item.SubItems.Add("");
            Item.SubItems.Add("");
            Item.SubItems.Add(lastWriteTime.HasValue
              ? lastWriteTime.Value.ToShortDateString() + " " + lastWriteTime.Value.ToShortTimeString()
              : "");
            Item.Tag = dir.FullName;

            Item.Group = browserView.Groups[0];
            pendingItems.Add(Item);
            iconRequests.Add(new IconLoadRequest(Item, dir.FullName, true));
          }

          foreach (FileInfo file in fileArray) {
            if (!TryReadEntryMetadata(file.FullName, "attributes", () => file.Attributes, metadataFailurePaths, out FileAttributes attributes))
            {
              continue;
            }
            DateTime? lastWriteTime = TryReadEntryMetadata(file.FullName, "last-write time", () => file.LastWriteTime, metadataFailurePaths, out DateTime value)
              ? value
              : null;
            long? length = TryReadEntryMetadata(file.FullName, "length", () => file.Length, metadataFailurePaths, out long fileLength)
              ? fileLength
              : null;
            Item = new ListViewItem("", 0);
            Item.ImageIndex = -1;
            Item.SubItems.Add(file.Name);
            Item.SubItems.Add(file.Extension.Replace(".", ""));
            Item.SubItems.Add(length.HasValue ? String.Format("{0:0,0}", length.Value) : "");
            Item.SubItems.Add(lastWriteTime.HasValue
              ? lastWriteTime.Value.ToShortDateString() + " " + lastWriteTime.Value.ToShortTimeString()
              : "");
            Item.Group = browserView.Groups[1];
            Item.Tag = file.FullName;
            if ((attributes & FileAttributes.ReparsePoint) > 0) {
              String targetPath = null;
              if ((targetPath = OS.ShortcutGetTargetPath(file.FullName)) != null)
                Item.Tag = targetPath;
            }
            pendingItems.Add(Item);
            iconRequests.Add(new IconLoadRequest(Item, file.FullName, false));
          }
          if (pendingItems.Count > 0)
          {
            browserView.Items.AddRange(pendingItems.ToArray());
          }
          BrowserRowColoring.Apply(browserView, Properties.Settings.Default.BrowserRowColorMode);

        }
        finally
        {
          browserView.EndUpdate();
        }

        ApplySorting();
        UpdateItemTextForView(browserView.View);
        QueueIconLoading(currentBrowseGeneration, iconRequests);

        CurrentPath = curDir.FullName;
        ConfigureDirectoryWatcher();
        preSelection();
        RaiseLocationChanged(curDir.FullName);
        if (metadataFailurePaths.Count > 0)
        {
          LogService.LogInfo("FileBrowser.browseTo", $"Displayed a partial listing for '{curDir.FullName}'; metadata failed for {metadataFailurePaths.Count} item(s).");
          MessageBox.Show(
            FindForm(),
            string.Format(Language.getString("browseMetadataPartialFormat"), metadataFailurePaths.Count),
            Language.getString("browseMetadataPartialTitle"),
            MessageBoxButtons.OK,
            MessageBoxIcon.Warning);
        }
        return curDir.FullName;
      }
      catch (UnauthorizedAccessException ex)
      {
        LogService.LogException("FileBrowser.browseTo", ex);
        ShowBrowseError(Language.getString("browseAccessDenied"), path);
      }
      catch (DirectoryNotFoundException ex)
      {
        LogService.LogException("FileBrowser.browseTo", ex);
        ShowBrowseError(Language.getString("browsePathNotFound"), path);
      }
      catch (IOException ex)
      {
        LogService.LogException("FileBrowser.browseTo", ex);
        ShowBrowseError(Language.getString("browseOpenPathFailed"), path);
      }
      catch (Exception ex)
      {
        LogService.LogException("FileBrowser.browseTo", ex);
        ShowBrowseError(Language.getString("browseOpenPathFailed"), path);
      }

      return null;
    }

    private static bool TryReadEntryMetadata<T>(
      string path,
      string fieldName,
      Func<T> readValue,
      HashSet<string> failedPaths,
      out T value)
    {
      try
      {
        value = readValue();
        return true;
      }
      catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is SecurityException)
      {
        failedPaths.Add(path);
        LogService.LogException("FileBrowser.browseTo.metadata " + fieldName + " " + path, ex);
        value = default!;
        return false;
      }
    }

    /**
     * Selektiert ein Item nach ein Ordner wechsel
     **/
    private void preSelection() {
      if (selectionPaths.Count > 0) {

        foreach (SelectionPath selectPath in selectionPaths) {
          if (selectPath.path == CurrentPath) {
            foreach (ListViewItem item in browserView.Items) {
              if ((String)item.Tag == selectPath.selectedPath) {
                item.Selected = true;
                return;
              }
            }
            return;
          }
        }
      }
      if (browserView.Items.Count > 0)
      {
        browserView.Items[0].Selected = true;
      }

      /*String str = Path.GetDirectoryName(oldPath.Last());
      if (CurrentPath == Path.GetDirectoryName(oldPath.Last()))
      {
          foreach (ListViewItem item in browserView.Groups[0].Items)
          {
              if (item.Tag == oldPath.Last())
              {
                  item.Selected = true;
              }
          }
      }
      else
      {
          browserView.Items[0].Selected = true;
      }*/
    }

    private void updateSelectionPath() {
      if (browserView.SelectedItems.Count == 0)
        return;

      // Search current path in the list and update selection
      foreach (SelectionPath selectPath in selectionPaths) {
        if (selectPath.path == CurrentPath) {
          selectPath.selectedPath = browserView.SelectedItems[0].Tag as String;
          return;
        }
      }

      // add new item in the list
      SelectionPath newSelectPath = new SelectionPath();
      newSelectPath.path = CurrentPath;
      newSelectPath.selectedPath = browserView.SelectedItems[0].Tag as String;
      selectionPaths.Add(newSelectPath);
    }

    private async void browserView_ItemActivate(object sender, EventArgs e) {
      ListView listView = (ListView)sender;
      ListView.SelectedListViewItemCollection SelectedItem = listView.SelectedItems;
      if (SelectedItem == null || SelectedItem.Count == 0) { return; }
      if (listView.SelectedItems.Count > 0) {
        String newPath = SelectedItem[0].Tag as String;
        if ((ModifierKeys & Keys.Shift) == Keys.Shift && WinContextMenu.RunInPersistentConsole(newPath))
        {
          return;
        }
        /*if (newPath.IndexOf(".lnk") > 0)
        {
            newPath = OS.ShortcutGetTargetPath(newPath);
        }*/
        if (System.IO.Directory.Exists(newPath)) {
          browseTo(newPath);
        }
        else if (OpenItemRequested == null || !await OpenItemRequested(newPath, true))
        {
          WinContextMenu.Open(newPath);
        }
      }
    }


    private void browserView_SelectedIndexChanged(object sender, EventArgs e) {
      if (suppressSelectionChanged)
        return;

      selectedFiles = new String[browserView.SelectedItems.Count];
      int i = 0;
      foreach (ListViewItem selectedItem in browserView.SelectedItems) {
        selectedFiles[i++] = selectedItem.Tag as String;
        selectedItem.Focused = true;
      }

      RaiseSelectionChanged();
    }

    internal bool InvertPhysicalSelection()
    {

      browserView.BeginUpdate();
      suppressSelectionChanged = true;
      try
      {
        foreach (ListViewItem item in browserView.Items)
        {
          if (IsParentNavigationItem(item))
          {
            item.Selected = false;
            continue;
          }

          item.Selected = !item.Selected;
        }
      }
      finally
      {
        suppressSelectionChanged = false;
        browserView.EndUpdate();
      }

      browserView_SelectedIndexChanged(browserView, EventArgs.Empty);
      return true;
    }

    internal int ApplyPhysicalSelectionMask(string mask, bool selectMatches)
    {
      if (string.IsNullOrWhiteSpace(mask) || mask.Length > 256)
        return 0;

      if (string.Equals(mask, "*.*", StringComparison.Ordinal))
        mask = "*";

      int changedItems = 0;
      browserView.BeginUpdate();
      suppressSelectionChanged = true;
      try
      {
        foreach (ListViewItem item in browserView.Items)
        {
          if (IsParentNavigationItem(item))
          {
            if (item.Selected)
            {
              item.Selected = false;
              changedItems++;
            }
            continue;
          }

          if (!FileSystemName.MatchesSimpleExpression(mask, item.SubItems[1].Text.AsSpan(), ignoreCase: true)
              || item.Selected == selectMatches)
            continue;

          item.Selected = selectMatches;
          changedItems++;
        }
      }
      finally
      {
        suppressSelectionChanged = false;
        browserView.EndUpdate();
      }

      if (changedItems > 0)
        browserView_SelectedIndexChanged(browserView, EventArgs.Empty);
      return changedItems;
    }

    private void browserView_BeforeLabelEdit(object sender, LabelEditEventArgs e) {
      e.CancelEdit = true;

      /*editBox.Size = new Size(browserView.Columns[1].Width + browserView.Columns[2].Width, browserView.SelectedItems[0].Bounds.Height);
      editBox.Location = new Point(browserView.Columns[0].Width + 5, browserView.SelectedItems[0].Bounds.Bottom + 7);
      editBox.Show() ;
      editBox.Text = browserView.SelectedItems[0].SubItems[1].Text;
editBox.SelectAll() ;
      editBox.BringToFront();
editBox.Focus();*/
      startSelectedItemEdit();
    }

    private void EditOver(object sender, System.Windows.Forms.KeyPressEventArgs e) {
      if (e.KeyChar == 13) {
        renameItem(browserView.SelectedItems[0], editBox.Text);
        editBox.Hide();
      }

      if (e.KeyChar == 27)
        editBox.Hide();
    }

    private void FocusOver(object sender, System.EventArgs e) {
      renameItem(browserView.SelectedItems[0], editBox.Text);
      editBox.Hide();
    }

    private void startSelectedItemEdit() {
      if (browserView.SelectedItems[0].SubItems[1].Text == "..")
        return;

      editBox.Size = new Size(browserView.Columns[1].Width + browserView.Columns[2].Width, browserView.SelectedItems[0].Bounds.Height);
      editBox.Location = new Point(browserView.Columns[0].Width + 5, browserView.SelectedItems[0].Bounds.Bottom + 7);
      editBox.Show();
      editBox.Text = browserView.SelectedItems[0].SubItems[1].Text;
      editBox.SelectAll();
      editBox.BringToFront();
      editBox.Focus();
    }

    public void renameItem(ListViewItem item, String newName) {
      String newPath = System.IO.Path.GetDirectoryName(item.Tag as String) + "\\" + newName;
      newPath = newPath.Replace("\\\\", "\\");
      renameDirFile(item.Tag as String, newPath);
      item.Tag = newPath;
      item.SubItems[1].Text = newName;
    }

    public void renameDirFile(String oldPath, String newPath) {
      if (newPath == oldPath)
        return;

      if (System.IO.Directory.Exists(oldPath)) {
        System.IO.Directory.Move(oldPath, newPath);
      }
      else {
        System.IO.File.Move(oldPath, newPath);
      }
    }

    public void RenameSelectedItem()
    {
      if (browserView.SelectedItems.Count > 0)
      {
        startSelectedItemEdit();
      }
    }

    private void contextMenu_ItemClicked(object sender, ToolStripItemClickedEventArgs e) {
      if (!(e.ClickedItem.Tag is string tag))
        return;

      if (WinContextMenu.Execute(tag, selectedFiles, CurrentPath, FindForm()))
        return;

      if (tag == "rename")
        startSelectedItemEdit();
      else if (tag == "copy") {
        StringCollection paths = new StringCollection();
        foreach (ListViewItem selectedItem in browserView.SelectedItems) {
          paths.Add(selectedItem.Tag as String);
        }
        Clipboard.SetFileDropList(paths);
      }
      else if (tag == "paste") {
        StringCollection paths = Clipboard.GetFileDropList();
        CopyWindow = new FormCopy(paths, CurrentPath);
        CopyWindow.ActionComplete += new FormCopy.ActionCompleteHandler(this.CopyComplete);
        CopyWindow.ShowDialog(FindForm());
      }
      else if (tag == "cut") {
        StringCollection paths = new StringCollection();
        foreach (ListViewItem selectedItem in browserView.SelectedItems) {
          paths.Add(selectedItem.Tag as String);
        }
        Clipboard.SetFileDropList(paths);

        /*StringCollection paths = Clipboard.GetFileDropList();
        CopyWindow = new FormCopy(paths, CurrentPath, FormCopy.Type.Move);
        CopyWindow.ActionComplete += new FormCopy.ActionCompleteHandler(this.CopyComplete);
        CopyWindow.Show();*/
      }
    }

    private void contextMenu_Opening(object sender, CancelEventArgs e) {
      // Rightclick Menu
      ToolStripMenuItem toolItem;
      contextMenu.Items.Clear();

      if (browserView.SelectedItems.Count > 0) {
        toolItem = new ToolStripMenuItem(Language.getString("copy"));
        toolItem.Tag = "copy";
        contextMenu.Items.Add(toolItem);

        toolItem = new ToolStripMenuItem(Language.getString("cut"));
        toolItem.Tag = "cut";
        contextMenu.Items.Add(toolItem);
      }

      toolItem = new ToolStripMenuItem(Language.getString("paste"));
      toolItem.Tag = "paste";
      contextMenu.Items.Add(toolItem);

      if (browserView.SelectedItems.Count > 0) {
        toolItem = new ToolStripMenuItem(Language.getString("rename"));
        toolItem.Tag = "rename";
        contextMenu.Items.Add(toolItem);
      }

      if (contextMenu.Items.Count > 0)
      {
        contextMenu.Items.Add(new ToolStripSeparator());
      }

      WinContextMenu.AppendShellItems(contextMenu, selectedFiles, CurrentPath);

      if (contextMenu.Items.Count > 0)
      {
        contextMenu.Items.Add(new ToolStripSeparator());
      }

      var viewMenu = new ToolStripMenuItem(Language.getString("viewMode"));
      AddViewMenuItem(viewMenu, System.Windows.Forms.View.Details, Language.getString("viewDetails"));
      AddViewMenuItem(viewMenu, System.Windows.Forms.View.List, Language.getString("viewList"));
      AddViewMenuItem(viewMenu, System.Windows.Forms.View.SmallIcon, Language.getString("viewSmallIcons"));
      AddViewMenuItem(viewMenu, System.Windows.Forms.View.LargeIcon, Language.getString("viewLargeIcons"));
      AddViewMenuItem(viewMenu, System.Windows.Forms.View.Tile, Language.getString("viewTiles"));
      contextMenu.Items.Add(viewMenu);
    }

    private void AddViewMenuItem(ToolStripMenuItem parent, System.Windows.Forms.View view, string text)
    {
      ToolStripMenuItem item = new ToolStripMenuItem(text);
      item.Tag = view;
      item.Checked = browserView.View == view;
      item.Click += ViewMenuItem_Click;
      parent.DropDownItems.Add(item);
    }

    private void ViewMenuItem_Click(object sender, EventArgs e)
    {
      if (sender is ToolStripMenuItem menuItem && menuItem.Tag is System.Windows.Forms.View view)
      {
        if (menuItem.OwnerItem is ToolStripMenuItem parent)
        {
          foreach (ToolStripItem item in parent.DropDownItems)
          {
            if (item is ToolStripMenuItem child)
              child.Checked = child == menuItem;
          }
        }
        SetView(view);
      }
    }

    private void SetView(System.Windows.Forms.View view)
    {
      browserView.LargeImageList = fileImagesLarge;
      browserView.SmallImageList = fileImages;
      browserView.View = view;
      browserView.ShowGroups = view == System.Windows.Forms.View.Details &&
        Properties.Settings.Default.FileBrowserDirectoriesFirst;
      if (view == System.Windows.Forms.View.Tile)
      {
        browserView.TileSize = new Size(400, 48);
      }
      UpdateItemTextForView(view);
      QueueIconLoadingForCurrentItems();
    }

    private void UpdateItemTextForView(System.Windows.Forms.View view)
    {
      foreach (ListViewItem item in browserView.Items)
      {
        if (item.SubItems.Count < 2)
          continue;

        if (view == System.Windows.Forms.View.Details)
        {
          item.Text = string.Empty;
        }
        else
        {
          if (string.IsNullOrEmpty(item.Text))
          {
            item.Text = item.SubItems[1].Text;
          }
        }
      }
    }

    private void ApplySorting()
    {
      browserView.ListViewItemSorter = new ListViewItemComparer(
        sortColumn,
        sortAscending,
        Properties.Settings.Default.FileBrowserDirectoriesFirst,
        browserView.Groups.Count > 0 ? browserView.Groups[0] : null);
      browserView.Sort();
    }

    private void browserView_ColumnClick(object sender, ColumnClickEventArgs e)
    {
      int column = e.Column == 0 ? 1 : e.Column;
      if (column == sortColumn)
      {
        sortAscending = !sortAscending;
      }
      else
      {
        sortColumn = column;
        sortAscending = true;
      }

      ApplySorting();
    }

    public void RefreshCurrentDirectory()
    {
      if (!string.IsNullOrWhiteSpace(CurrentPath))
        BrowseDirectory(CurrentPath, isNavigation: false);
    }

    internal void RefreshAfterReactivation()
    {
      if (!Properties.Settings.Default.FileBrowserWatchDirectoryChanges || !Directory.Exists(CurrentPath))
        return;

      var selectedPaths = browserView.SelectedItems.Cast<ListViewItem>()
        .Select(item => item.Tag as string)
        .ToHashSet(StringComparer.OrdinalIgnoreCase);
      string focusedPath = browserView.FocusedItem?.Tag as string;
      if (BrowseDirectory(CurrentPath, isNavigation: false) == null)
        return;

      foreach (ListViewItem item in browserView.Items)
      {
        string path = item.Tag as string;
        item.Selected = selectedPaths.Contains(path);
        if (focusedPath != null && string.Equals(path, focusedPath, StringComparison.OrdinalIgnoreCase))
          item.Focused = true;
      }
    }

    internal void SetCurrentView(bool value)
    {
      isCurrentView = value;
      ConfigureDirectoryWatcher();
    }

    public BrowserColumnWidths GetColumnWidths()
    {
      return new BrowserColumnWidths(
        browserView.Columns[1].Width,
        browserView.Columns[2].Width,
        browserView.Columns[3].Width,
        browserView.Columns[4].Width);
    }

    internal override BrowserStatusInfo GetStatusInfo()
    {
      BrowserStatusInfo info = new BrowserStatusInfo();

      foreach (ListViewItem item in browserView.Items)
      {
        if (item == null || IsParentNavigationItem(item))
          continue;

        if (IsDirectoryItem(item))
          info.DirectoryCount++;
        else
          info.FileCount++;
      }

      info.SelectedCount = browserView.SelectedItems.Count;
      foreach (ListViewItem item in browserView.SelectedItems)
      {
        if (item == null || IsParentNavigationItem(item))
          continue;

        if (IsDirectoryItem(item))
          info.SelectedDirectoryCount++;
        else
          info.SelectedFileCount++;
      }

      if (browserView.SelectedItems.Count == 1)
      {
        ListViewItem selectedItem = browserView.SelectedItems[0];
        info.CurrentItemName = selectedItem.SubItems.Count > 1 ? selectedItem.SubItems[1].Text : null;
        info.CurrentItemPath = selectedItem.Tag as string;
        info.CurrentItemModifiedText = selectedItem.SubItems.Count > 4 ? selectedItem.SubItems[4].Text : null;
        info.CurrentItemIsDirectory = IsDirectoryItem(selectedItem);

        if (!info.CurrentItemIsDirectory &&
            !string.IsNullOrWhiteSpace(info.CurrentItemPath) &&
            File.Exists(info.CurrentItemPath))
        {
          try
          {
            info.CurrentItemSizeBytes = new FileInfo(info.CurrentItemPath).Length;
          }
          catch
          {
            info.CurrentItemSizeBytes = null;
          }
        }
      }

      return info;
    }

    private void CopyComplete(int result) {
      RefreshCurrentDirectory();
    }

    private void QueueIconLoadingForCurrentItems()
    {
      List<IconLoadRequest> iconRequests = new List<IconLoadRequest>();
      foreach (ListViewItem item in browserView.Items)
      {
        if (item?.Tag is string iconPath && !string.IsNullOrWhiteSpace(iconPath))
        {
          bool isDirectory = IsDirectoryItem(item);
          iconRequests.Add(new IconLoadRequest(item, iconPath, isDirectory));
        }
      }

      QueueIconLoading(browseGeneration, iconRequests);
    }

    private void QueueIconLoading(int generation, List<IconLoadRequest> iconRequests)
    {
      if (!Properties.Settings.Default.FileBrowserLoadIcons)
        return;

      if (iconRequests == null || iconRequests.Count == 0)
        return;

      bool loadLargeIcons = ShouldLoadLargeIcons();
      List<IconLoadBatch> iconBatches = BuildIconBatches(iconRequests);
      Task.Run(() => LoadIconsAsync(generation, iconBatches, loadLargeIcons));
    }

    private List<IconLoadBatch> BuildIconBatches(List<IconLoadRequest> iconRequests)
    {
      Dictionary<string, IconLoadBatch> batches = new Dictionary<string, IconLoadBatch>(StringComparer.OrdinalIgnoreCase);
      foreach (IconLoadRequest request in iconRequests)
      {
        if (!batches.TryGetValue(request.LookupCacheKey, out IconLoadBatch batch))
        {
          batch = new IconLoadBatch(request.IconPath, request.IsDirectory, request.LookupCacheKey);
          batches.Add(request.LookupCacheKey, batch);
        }

        batch.Items.Add(request.Item);
      }

      return batches.Values.ToList();
    }

    private void LoadIconsAsync(int generation, List<IconLoadBatch> iconBatches, bool loadLargeIcons)
    {
      foreach (IconLoadBatch batch in iconBatches)
      {
        FileIconData smallIcon = FileIconCache.GetIconData(batch.IconPath, batch.IsDirectory, false);
        FileIconData largeIcon = loadLargeIcons
          ? FileIconCache.GetIconData(batch.IconPath, batch.IsDirectory, true)
          : null;

        if (smallIcon == null && largeIcon == null)
          continue;

        if (!IsHandleCreated)
        {
          smallIcon?.Dispose();
          largeIcon?.Dispose();
          return;
        }

        try
        {
          BeginInvoke(new Action(() => ApplyIconResult(generation, batch.Items, smallIcon, largeIcon)));
        }
        catch (InvalidOperationException)
        {
          smallIcon?.Dispose();
          largeIcon?.Dispose();
          return;
        }
      }
    }

    private void ApplyIconResult(int generation, List<ListViewItem> items, FileIconData smallIcon, FileIconData largeIcon)
    {
      using (smallIcon)
      using (largeIcon)
      {
        string key = smallIcon?.Key ?? largeIcon?.Key;
        if (generation != browseGeneration || items == null || items.Count == 0 || string.IsNullOrEmpty(key))
          return;

        int imageIndex = fileImages.Images.IndexOfKey(key);
        if (imageIndex == -1)
        {
          Icon smallToStore = smallIcon != null ? (Icon)smallIcon.Icon.Clone() : (Icon)largeIcon.Icon.Clone();
          Icon largeToStore = largeIcon != null ? (Icon)largeIcon.Icon.Clone() : (Icon)smallIcon.Icon.Clone();
          fileImages.Images.Add(key, smallToStore);
          fileImagesLarge.Images.Add(key, largeToStore);
          imageIndex = fileImages.Images.Count - 1;
        }
        else if (largeIcon != null)
        {
          using Bitmap replacement = largeIcon.Icon.ToBitmap();
          fileImagesLarge.Images[imageIndex] = replacement;
        }

        foreach (ListViewItem item in items)
        {
          if (item != null && item.ListView == browserView)
          {
            item.ImageIndex = imageIndex;
          }
        }
      }
    }

    private bool ShouldLoadLargeIcons()
    {
      if (!Properties.Settings.Default.FileBrowserLoadLargeIcons)
        return false;

      return browserView.View == System.Windows.Forms.View.LargeIcon || browserView.View == System.Windows.Forms.View.Tile;
    }

    private bool IsDirectoryItem(ListViewItem item)
    {
      if (item == null || item.SubItems.Count < 2)
        return false;

      if (IsParentNavigationItem(item))
        return true;

      return item.Group == browserView.Groups[0];
    }

    private static bool IsParentNavigationItem(ListViewItem item)
    {
      return item != null && item.SubItems.Count > 1 && item.SubItems[1].Text == "..";
    }

    private void refrechSize(ListViewItem item) {
      String selectedPath = item.Tag as String;
      long length = -1;
      if (Directory.Exists(selectedPath)) {
        length = getDirectorySize(new DirectoryInfo(selectedPath));
      }
      else {
        length = (new FileInfo(selectedPath)).Length;
      }
      item.SubItems[3].Text = String.Format("{0:0,0}", length);
      item.Selected = true;
    }

    private long getDirectorySize(DirectoryInfo dir) {
      long length = 0;

      // Get Size from all Files
      foreach (FileInfo file in dir.GetFiles()) {
        length += file.Length;
      }

      // Get Size from subdirectory using recursion.
      foreach (DirectoryInfo searchDir in dir.GetDirectories()) {
        length += getDirectorySize(searchDir);
      }
      return length;
    }

    private async void browserView_KeyDown(object sender, KeyEventArgs e) {
      if (e.Control && e.KeyCode == Keys.PageDown && browserView.SelectedItems.Count == 1)
      {
        if (OpenItemRequested != null)
          await OpenItemRequested(SelectedItems.SingleOrDefault()?.NativePath, false);

        e.Handled = true;
        e.SuppressKeyPress = true;
        return;
      }

      if (e.KeyCode == Keys.Back)
      {
        NavigateBackRequested?.Invoke(this, EventArgs.Empty);
        e.Handled = true;
        e.SuppressKeyPress = true;
        return;
      }

      if (e.KeyCode == Keys.PageUp && e.Control)
      {
        NavigateParent();
        e.Handled = true;
        e.SuppressKeyPress = true;
        return;
      }

      if (e.KeyCode == System.Windows.Forms.Keys.Enter && e.Shift && browserView.SelectedItems.Count > 0) {
        string selectedPath = browserView.SelectedItems[0].Tag as string;
        if (WinContextMenu.RunInPersistentConsole(selectedPath))
        {
          e.Handled = true;
          e.SuppressKeyPress = true;
          return;
        }
      }

      if (e.KeyCode == System.Windows.Forms.Keys.Space && browserView.SelectedItems.Count > 0) {
        // Get Size from Selected Item
        refrechSize(browserView.SelectedItems[0]);
      }
    }

    private void browserView_ItemDrag(object sender, ItemDragEventArgs e)
    {
      ListViewItem draggedItem = e.Item as ListViewItem;
      string[] dragPaths = GetPathsForDragStart(draggedItem);
      if (dragPaths.Length == 0)
        return;

      dragInProgress = true;
      RestoreSelectionBeforeDrag();

      DataObject dataObject = new DataObject();
      dataObject.SetData(DataFormats.FileDrop, true, dragPaths);
      dataObject.SetData(InternalDragSourceFormat, CurrentPath ?? string.Empty);

      DragDropEffects allowedEffects = DragDropEffects.Copy | DragDropEffects.Move;
      try
      {
        browserView.DoDragDrop(dataObject, allowedEffects);
      }
      finally
      {
        dragInProgress = false;
        ClearMouseSelectionSnapshot();
      }
    }

    private void browserView_MouseDown(object sender, MouseEventArgs e)
    {
      if (e.Button != MouseButtons.Left)
      {
        ClearMouseSelectionSnapshot();
        return;
      }

      selectionBeforeMouseDown = browserView.SelectedItems
        .Cast<ListViewItem>()
        .ToList();
      focusedItemBeforeMouseDown = browserView.FocusedItem;
    }

    private void browserView_MouseUp(object sender, MouseEventArgs e)
    {
      if (!dragInProgress)
      {
        ClearMouseSelectionSnapshot();
      }
    }

    private string[] GetPathsForDragStart(ListViewItem draggedItem)
    {
      IEnumerable<ListViewItem> dragItems;
      if (draggedItem != null && selectionBeforeMouseDown.Contains(draggedItem))
      {
        dragItems = selectionBeforeMouseDown;
      }
      else if (draggedItem != null)
      {
        // Dragging an unselected item must not add it to the panel selection.
        dragItems = new[] { draggedItem };
      }
      else
      {
        dragItems = selectionBeforeMouseDown;
      }

      return GetPathsForDragDrop(dragItems);
    }

    private void RestoreSelectionBeforeDrag()
    {
      HashSet<ListViewItem> itemsToRestore = new HashSet<ListViewItem>(selectionBeforeMouseDown);
      browserView.BeginUpdate();
      try
      {
        foreach (ListViewItem item in browserView.Items)
        {
          item.Selected = itemsToRestore.Contains(item);
        }

        if (focusedItemBeforeMouseDown?.ListView == browserView)
        {
          focusedItemBeforeMouseDown.Focused = true;
        }
      }
      finally
      {
        browserView.EndUpdate();
      }
    }

    private void ClearMouseSelectionSnapshot()
    {
      selectionBeforeMouseDown.Clear();
      focusedItemBeforeMouseDown = null;
    }

    private void browserView_DragEnter(object sender, DragEventArgs e)
    {
      e.Effect = GetDragDropEffect(e);
    }

    private void browserView_DragOver(object sender, DragEventArgs e)
    {
      e.Effect = GetDragDropEffect(e);

      Point clientPoint = browserView.PointToClient(new Point(e.X, e.Y));
      ListViewItem hoveredItem = browserView.GetItemAt(clientPoint.X, clientPoint.Y);
      if (hoveredItem != null)
      {
        // A drop target may receive keyboard focus, but drag hover must never
        // mutate the file selection.
        hoveredItem.Focused = true;
      }
      else if (browserView.Items.Count > 0)
      {
        browserView.Focus();
      }
    }

    private void browserView_DragDrop(object sender, DragEventArgs e)
    {
      string[] sourcePaths = ExtractDroppedPaths(e.Data);
      if (sourcePaths.Length == 0)
        return;

      string destinationPath = ResolveDropDestination(e);
      if (string.IsNullOrWhiteSpace(destinationPath) || !Directory.Exists(destinationPath))
        return;

      FormCopy.Type operationType = ResolveDropOperationType(e, sourcePaths, destinationPath);
      CopyWindow = new FormCopy(sourcePaths, destinationPath, operationType);
      CopyWindow.ActionComplete += new FormCopy.ActionCompleteHandler(this.CopyComplete);
      CopyWindow.ShowDialog(FindForm());
    }

    private static string[] GetPathsForDragDrop(IEnumerable<ListViewItem> items)
    {
      return (items ?? Enumerable.Empty<ListViewItem>())
        .Where(item => item?.Tag is string path
          && !string.IsNullOrWhiteSpace(path)
          && item.SubItems.Count > 1
          && item.SubItems[1].Text != "..")
        .Select(item => item.Tag as string)
        .Where(path => FileSystemService.FileExists(path) || FileSystemService.DirectoryExists(path))
        .Distinct(StringComparer.OrdinalIgnoreCase)
        .ToArray();
    }

    private static string[] ExtractDroppedPaths(IDataObject data)
    {
      if (data == null || !data.GetDataPresent(DataFormats.FileDrop))
        return Array.Empty<string>();

      return data.GetData(DataFormats.FileDrop) as string[] ?? Array.Empty<string>();
    }

    private DragDropEffects GetDragDropEffect(DragEventArgs e)
    {
      string[] sourcePaths = ExtractDroppedPaths(e.Data);
      if (sourcePaths.Length == 0)
        return DragDropEffects.None;

      string destinationPath = ResolveDropDestination(e);
      if (string.IsNullOrWhiteSpace(destinationPath) || !Directory.Exists(destinationPath))
        return DragDropEffects.None;

      FormCopy.Type operationType = ResolveDropOperationType(e, sourcePaths, destinationPath);
      return operationType == FormCopy.Type.Move ? DragDropEffects.Move : DragDropEffects.Copy;
    }

    private string ResolveDropDestination(DragEventArgs e)
    {
      if (string.IsNullOrWhiteSpace(CurrentPath))
        return null;

      Point clientPoint = browserView.PointToClient(new Point(e.X, e.Y));
      ListViewItem hoveredItem = browserView.GetItemAt(clientPoint.X, clientPoint.Y);
      if (hoveredItem?.Tag is string hoveredPath && Directory.Exists(hoveredPath))
      {
        return hoveredPath;
      }

      return CurrentPath;
    }

    private FormCopy.Type ResolveDropOperationType(DragEventArgs e, string[] sourcePaths, string destinationPath)
    {
      int keyState = e.KeyState;
      bool controlPressed = (keyState & 8) == 8;
      bool shiftPressed = (keyState & 4) == 4;

      if (controlPressed)
        return FormCopy.Type.Copy;

      if (shiftPressed)
        return FormCopy.Type.Move;

      if (e.Data != null && e.Data.GetDataPresent(InternalDragSourceFormat))
        return FormCopy.Type.Move;

      if (sourcePaths.Length > 0 && IsSameRoot(sourcePaths[0], destinationPath))
        return FormCopy.Type.Move;

      return FormCopy.Type.Copy;
    }

    private static bool IsSameRoot(string sourcePath, string destinationPath)
    {
      if (string.IsNullOrWhiteSpace(sourcePath) || string.IsNullOrWhiteSpace(destinationPath))
        return false;

      string sourceRoot = Path.GetPathRoot(sourcePath);
      string destinationRoot = Path.GetPathRoot(destinationPath);
      return !string.IsNullOrWhiteSpace(sourceRoot)
        && string.Equals(sourceRoot, destinationRoot, StringComparison.OrdinalIgnoreCase);
    }

    public void selectFile(String name) {
      foreach (ListViewItem item in browserView.Items) {
        if (string.Equals(item.SubItems[1].Text, name, StringComparison.OrdinalIgnoreCase)) {
          item.Selected = true;
          item.Focused = true;
          item.EnsureVisible();
        }
        else {
          item.Selected = false;
        }
      }
    }

    public override string CurrentItemName
    {
      get
      {
        if (browserView.SelectedItems.Count == 0)
          return null;

        ListViewItem currentItem = browserView.FocusedItem?.Selected == true
          ? browserView.FocusedItem
          : browserView.SelectedItems[0];
        string itemName = currentItem.SubItems.Count > 1
          ? currentItem.SubItems[1].Text
          : null;

        if (string.IsNullOrWhiteSpace(itemName) || itemName == "..")
          return null;

        return itemName;
      }
    }

    private BrowserItemInfo CreateBrowserItemInfo(ListViewItem item)
    {
      bool isDirectory = IsDirectoryItem(item);
      long? size = null;
      if (!isDirectory && item.SubItems.Count > 3)
      {
        string digits = new string(item.SubItems[3].Text.Where(char.IsDigit).ToArray());
        if (long.TryParse(digits, out long parsedSize))
        {
          size = parsedSize;
        }
      }

      DateTime? modified = null;
      if (item.SubItems.Count > 4 && DateTime.TryParse(item.SubItems[4].Text, out DateTime parsedDate))
      {
        modified = parsedDate;
      }

      return new BrowserItemInfo
      {
        Name = item.SubItems.Count > 1 ? item.SubItems[1].Text : item.Text,
        Location = item.Tag as string,
        NativePath = item.Tag as string,
        IsDirectory = isDirectory,
        Size = size,
        Modified = modified
      };
    }


    private void addressBar_ButtonClick(object sender, EventArgs e) {
      browseTo((sender as Control)?.Tag as String);
    }

    private void addressBarCurrentPath_PathChange(object sender, string newPath) {
      newPath = NormalizeEnteredPath(newPath);
      if (string.IsNullOrWhiteSpace(newPath))
        return;

      if (TryBrowseToFilePath(newPath))
        return;

      browseTo(newPath);
    }

    internal bool TryBrowseToFilePath(string path)
    {
      path = NormalizeEnteredPath(path);
      if (string.IsNullOrWhiteSpace(path))
        return false;

      string directoryPath = Path.GetDirectoryName(path);
      string fileName = Path.GetFileName(path);
      if (string.IsNullOrWhiteSpace(directoryPath) || string.IsNullOrWhiteSpace(fileName))
        return false;

      bool fileExists = FileSystemService.FileExists(path);
      bool parentDirectoryExists = FileSystemService.DirectoryExists(directoryPath);
      if (!fileExists && !parentDirectoryExists)
        return false;

      if (browseTo(directoryPath) == null)
        return true;

      selectFile(fileName);
      return true;
    }

    private static string NormalizeEnteredPath(string path)
    {
      return string.IsNullOrWhiteSpace(path)
        ? string.Empty
        : path.Trim().Trim('"');
    }

    private void ShowBrowseError(string messageTemplate, string path)
    {
      string message = string.Format(messageTemplate, path);
      MessageBox.Show(FindForm(), message, Language.getString("error"), MessageBoxButtons.OK, MessageBoxIcon.Error);
    }

    private void FileBrowser_SizeChanged(object sender, EventArgs e) {
      FileBrowser self =   sender as FileBrowser;
      if (self == null)
        return;

      browserView.Width = Math.Max(0,
        self.ClientSize.Width - browserView.Left - browserView.Margin.Right);
      browserView.Height = Math.Max(0,
        self.ClientSize.Height - browserView.Top - browserView.Margin.Bottom);
      addressBarCurrentPath.Width = Math.Max(0,
        self.ClientSize.Width - addressBarCurrentPath.Left - addressBarCurrentPath.Margin.Right);
    }

    private void ConfigureDirectoryWatcher()
    {
      if (Disposing || IsDisposed)
        return;

      bool shouldWatch = Properties.Settings.Default.FileBrowserWatchDirectoryChanges
        && isCurrentView
        && !string.IsNullOrWhiteSpace(CurrentPath)
        && Directory.Exists(CurrentPath);

      if (!shouldWatch)
      {
        if (directoryWatcher != null)
        {
          directoryWatcher.EnableRaisingEvents = false;
        }

        directoryRefreshTimer.Stop();
        directoryRefreshCoalescer.Reset();
        return;
      }

      if (directoryWatcher == null)
      {
        directoryWatcher = new FileSystemWatcher();
        directoryWatcher.IncludeSubdirectories = false;
        directoryWatcher.NotifyFilter = NotifyFilters.DirectoryName | NotifyFilters.FileName | NotifyFilters.LastWrite | NotifyFilters.Size;
        directoryWatcher.Changed += DirectoryWatcher_Changed;
        directoryWatcher.Created += DirectoryWatcher_Changed;
        directoryWatcher.Deleted += DirectoryWatcher_Changed;
        directoryWatcher.Renamed += DirectoryWatcher_Renamed;
        directoryWatcher.Error += DirectoryWatcher_Error;
      }

      bool watcherWasEnabled = directoryWatcher.EnableRaisingEvents;
      if (watcherWasEnabled)
      {
        directoryWatcher.EnableRaisingEvents = false;
      }

      directoryWatcher.Path = CurrentPath;
      directoryWatcher.EnableRaisingEvents = true;
      directoryRefreshTimer.Start();
    }

    private void DirectoryWatcher_Changed(object sender, FileSystemEventArgs e)
    {
      directoryRefreshCoalescer.NotifyEvent(Environment.TickCount64);
    }

    private void DirectoryWatcher_Renamed(object sender, RenamedEventArgs e)
    {
      directoryRefreshCoalescer.NotifyEvent(Environment.TickCount64);
    }

    private void DirectoryWatcher_Error(object sender, ErrorEventArgs e)
    {
      directoryRefreshCoalescer.NotifyEvent(Environment.TickCount64);
      ReArmDirectoryWatcher();
    }

    private void ReArmDirectoryWatcher()
    {
      try
      {
        if (!IsHandleCreated)
          return;

        BeginInvoke(new Action(() => ConfigureDirectoryWatcher()));
      }
      catch (InvalidOperationException)
      {
      }
    }

    private void DirectoryRefreshTimer_Tick(object sender, EventArgs e)
    {
      if (!isCurrentView || !directoryRefreshCoalescer.TryFire(Environment.TickCount64))
        return;

      if (!Properties.Settings.Default.FileBrowserWatchDirectoryChanges)
        return;

      if (string.IsNullOrWhiteSpace(CurrentPath) || !Directory.Exists(CurrentPath))
        return;

      RefreshCurrentDirectory();
    }

    private class ListViewItemComparer : IComparer
    {
      private readonly int column;
      private readonly bool ascending;
      private readonly bool directoriesFirst;
      private readonly ListViewGroup directoryGroup;

      public ListViewItemComparer(
        int column,
        bool ascending,
        bool directoriesFirst,
        ListViewGroup directoryGroup)
      {
        this.column = column;
        this.ascending = ascending;
        this.directoriesFirst = directoriesFirst;
        this.directoryGroup = directoryGroup;
      }

      public int Compare(object x, object y)
      {
        var itemX = x as ListViewItem;
        var itemY = y as ListViewItem;
        if (itemX == null || itemY == null)
          return 0;

        bool xParent = IsParentItem(GetName(itemX));
        bool yParent = IsParentItem(GetName(itemY));
        if (xParent != yParent)
          return xParent ? -1 : 1;
        if (xParent)
          return 0;

        if (directoriesFirst)
        {
          bool xDirectory = IsDirectory(itemX);
          bool yDirectory = IsDirectory(itemY);
          if (xDirectory != yDirectory)
            return xDirectory ? -1 : 1;
        }

        int result = CompareItems(itemX, itemY);
        return ascending ? result : -result;
      }

      private int CompareItems(ListViewItem x, ListViewItem y)
      {
        if (column == 3)
        {
          long sizeX = ParseSize(GetColumnText(x, column));
          long sizeY = ParseSize(GetColumnText(y, column));
          int compare = sizeX.CompareTo(sizeY);
          return compare != 0 ? compare : StringComparer.CurrentCultureIgnoreCase.Compare(GetName(x), GetName(y));
        }
        else if (column == 4)
        {
          DateTime dateX = ParseDate(GetColumnText(x, column));
          DateTime dateY = ParseDate(GetColumnText(y, column));
          int compare = dateX.CompareTo(dateY);
          return compare != 0 ? compare : StringComparer.CurrentCultureIgnoreCase.Compare(GetName(x), GetName(y));
        }
        else
        {
          return StringComparer.CurrentCultureIgnoreCase.Compare(
            GetColumnText(x, column),
            GetColumnText(y, column));
        }
      }

      private static bool IsParentItem(string name) => name == "..";

      private static string GetName(ListViewItem item)
      {
        return item.SubItems.Count > 1 ? item.SubItems[1].Text : item.Text;
      }

      private static string GetColumnText(ListViewItem item, int col)
      {
        if (col == 0)
          col = 1;
        if (col < item.SubItems.Count)
          return item.SubItems[col].Text;
        return item.Text;
      }

      private bool IsDirectory(ListViewItem item)
      {
        return directoryGroup != null && ReferenceEquals(item.Group, directoryGroup);
      }

      private static long ParseSize(string text)
      {
        if (string.IsNullOrWhiteSpace(text))
          return 0;
        string normalized = new string(text.Where(char.IsDigit).ToArray());
        if (long.TryParse(normalized, out long value))
          return value;
        return 0;
      }

      private static DateTime ParseDate(string text)
      {
        if (DateTime.TryParse(text, out DateTime value))
          return value;
        return DateTime.MinValue;
      }
    }

    private sealed class IconLoadRequest
    {
      public IconLoadRequest(ListViewItem item, string iconPath, bool isDirectory)
      {
        Item = item;
        IconPath = iconPath;
        IsDirectory = isDirectory;
        LookupCacheKey = BuildLookupCacheKey(iconPath, isDirectory);
      }

      public ListViewItem Item { get; }
      public string IconPath { get; }
      public bool IsDirectory { get; }
      public string LookupCacheKey { get; }

      private static string BuildLookupCacheKey(string iconPath, bool isDirectory)
      {
        if (isDirectory)
          return "<dir>";

        string extension = Path.GetExtension(iconPath);
        if (!string.IsNullOrWhiteSpace(extension))
          return extension.ToLowerInvariant();

        return "<file>";
      }
    }

    private sealed class IconLoadBatch
    {
      public IconLoadBatch(string iconPath, bool isDirectory, string lookupCacheKey)
      {
        IconPath = iconPath;
        IsDirectory = isDirectory;
        LookupCacheKey = lookupCacheKey;
        Items = new List<ListViewItem>();
      }

      public string IconPath { get; }
      public bool IsDirectory { get; }
      public string LookupCacheKey { get; }
      public List<ListViewItem> Items { get; }
    }
  }

  public class SelectionPath
    {
        public String path;        /**< Path */
        public String selectedPath;   /**< Selected Item in the Path */
    }

}
