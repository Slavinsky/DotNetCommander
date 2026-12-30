using Xunit;

namespace DotNetCommander.Tests
{
    public sealed class DirectoryComparisonServiceTests
    {
        [Fact]
        public async Task SameDirectoryIsRejectedBeforeScanning()
        {
            using var root = new TemporaryDirectory();
            File.WriteAllText(root.GetPath("file.txt"), "data");
            int progressCalls = 0;
            var progress = new InlineProgress(_ => Interlocked.Increment(ref progressCalls));
            var options = new DirectoryComparisonOptions(root.Root, root.Root + Path.DirectorySeparatorChar,
                true, DirectoryComparisonMethod.Metadata, TimeSpan.FromSeconds(2));
            await Assert.ThrowsAsync<ArgumentException>(() => DirectoryComparisonService.CompareAsync(options, progress, CancellationToken.None));
            Assert.Equal(0, progressCalls);
        }

        [Fact]
        public void SameDirectoryShowsUkrainianExplanationWithoutStarting()
        {
            Exception failure = null;
            var thread = new Thread(() =>
            {
                var oldCulture = Language.culture;
                try
                {
                    Language.culture = System.Globalization.CultureInfo.GetCultureInfo("uk");
                    using var root = new TemporaryDirectory();
                    using var window = new FormDirectoryComparison(root.Root, root.Root);
                    window.Show();
                    var flags = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
                    var compare = (System.Windows.Forms.Button)typeof(FormDirectoryComparison).GetField("compare", flags).GetValue(window);
                    var status = (System.Windows.Forms.Label)typeof(FormDirectoryComparison).GetField("status", flags).GetValue(window);
                    var operation = typeof(FormDirectoryComparison).GetField("operation", flags);
                    Assert.Equal("Порівняти", compare.Text);
                    Assert.Contains("той самий каталог", status.Text);
                    string previewPath = Environment.GetEnvironmentVariable("TASK007_UK_PREVIEW");
                    if (!string.IsNullOrEmpty(previewPath))
                    {
                        using var bitmap = new System.Drawing.Bitmap(window.Width, window.Height);
                        window.DrawToBitmap(bitmap, new System.Drawing.Rectangle(0, 0, bitmap.Width, bitmap.Height));
                        bitmap.Save(previewPath);
                    }
                    compare.PerformClick();
                    Assert.Null(operation.GetValue(window));
                    Assert.Contains("той самий каталог", status.Text);
                    window.Close();
                }
                catch (Exception ex) { failure = ex; }
                finally { Language.culture = oldCulture; }
            });
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            Assert.True(thread.Join(TimeSpan.FromSeconds(10)), "UI test timed out.");
            Assert.Null(failure);
        }

        [Theory]
        [InlineData("uk")]
        [InlineData("de-DE")]
        public void DirectoryComparisonResourcesHaveLocalizedResultAndPlan(string cultureName)
        {
            var culture = System.Globalization.CultureInfo.GetCultureInfo(cultureName);
            foreach (string key in new[] { "dcTitle", "dcSameRoots", "dcMetaMatch", "dcPlanFormat", "dcTargetChanged" })
            {
                string localized = Language.rm.GetString(key, culture);
                string english = Language.rm.GetString(key, System.Globalization.CultureInfo.InvariantCulture);
                Assert.False(string.IsNullOrWhiteSpace(localized));
                Assert.NotEqual(english, localized);
            }
        }

        private sealed class InlineProgress : IProgress<string>
        {
            private readonly Action<string> action;
            public InlineProgress(Action<string> action) => this.action = action;
            public void Report(string value) => action(value);
        }

        [Fact]
        public async Task SameMetadataDoesNotClaimEqualContent()
        {
            using var left = new TemporaryDirectory();
            using var right = new TemporaryDirectory();
            string a = left.GetPath("a.txt"), b = right.GetPath("a.txt");
            File.WriteAllText(a, "abc");
            File.WriteAllText(b, "xyz");
            var time = DateTime.UtcNow.AddMinutes(-1);
            File.SetLastWriteTimeUtc(a, time);
            File.SetLastWriteTimeUtc(b, time);
            var fast = await Compare(left.Root, right.Root, DirectoryComparisonMethod.Metadata);
            var content = await Compare(left.Root, right.Root, DirectoryComparisonMethod.Content);
            Assert.Equal(DirectoryComparisonState.MetadataMatch, Assert.Single(fast.Rows).State);
            Assert.Equal(DirectoryComparisonState.Different, Assert.Single(content.Rows).State);
        }

        [Fact]
        public async Task EqualContentReportsDifferentTime()
        {
            using var left = new TemporaryDirectory();
            using var right = new TemporaryDirectory();
            string a = left.GetPath("a.txt"), b = right.GetPath("a.txt");
            File.WriteAllText(a, "abc");
            File.WriteAllText(b, "abc");
            File.SetLastWriteTimeUtc(a, DateTime.UtcNow.AddHours(-1));
            var result = await Compare(left.Root, right.Root, DirectoryComparisonMethod.Content);
            var row = Assert.Single(result.Rows);
            Assert.Equal(DirectoryComparisonState.ContentMatch, row.State);
            Assert.Equal(Language.getString("dcContentMatchTime"), row.Reason);
        }

        [Fact]
        public async Task CancelledComparisonIsNotComplete()
        {
            using var left = new TemporaryDirectory();
            using var right = new TemporaryDirectory();
            using var source = new CancellationTokenSource();
            source.Cancel();
            var result = await DirectoryComparisonService.CompareAsync(new(left.Root, right.Root, true, DirectoryComparisonMethod.Content, TimeSpan.FromSeconds(2)), null, source.Token);
            Assert.False(result.Complete);
        }

        [Fact]
        public async Task TypeConflictNeverLooksLikeMissingFile()
        {
            using var left = new TemporaryDirectory();
            using var right = new TemporaryDirectory();
            File.WriteAllText(left.GetPath("item"), "x");
            Directory.CreateDirectory(right.GetPath("item"));
            var result = await Compare(left.Root, right.Root, DirectoryComparisonMethod.Metadata);
            Assert.Equal(DirectoryComparisonState.Conflict, Assert.Single(result.Rows).State);
        }

        [Fact]
        public async Task SelectionAndMasksLimitFilesWithoutChangingTheOtherSide()
        {
            using var left = new TemporaryDirectory();
            using var right = new TemporaryDirectory();
            Directory.CreateDirectory(left.GetPath("chosen"));
            Directory.CreateDirectory(right.GetPath("chosen"));
            File.WriteAllText(left.GetPath("chosen/a.txt"), "a");
            File.WriteAllText(left.GetPath("chosen/b.tmp"), "b");
            File.WriteAllText(left.GetPath("other.txt"), "c");
            var options = new DirectoryComparisonOptions(left.Root, right.Root, true, DirectoryComparisonMethod.Metadata,
                TimeSpan.FromSeconds(2), "*.txt;*.tmp", "*.tmp", new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "chosen" });
            var result = await DirectoryComparisonService.CompareAsync(options, null, CancellationToken.None);
            Assert.Contains(result.Rows, row => row.RelativePath.EndsWith("a.txt") && row.State == DirectoryComparisonState.OnlyLeft);
            Assert.DoesNotContain(result.Rows, row => row.RelativePath.EndsWith("b.tmp") || row.RelativePath == "other.txt");
        }

        [Fact]
        public async Task SynchronizationDoesNotOverwriteDestinationChangedAfterComparison()
        {
            using var left = new TemporaryDirectory();
            using var right = new TemporaryDirectory();
            File.WriteAllText(left.GetPath("a.txt"), "source");
            File.WriteAllText(right.GetPath("a.txt"), "old");
            var comparison = await Compare(left.Root, right.Root, DirectoryComparisonMethod.Content);
            File.WriteAllText(right.GetPath("a.txt"), "changed since scan");
            var plan = new[] { new DirectorySyncItem(Assert.Single(comparison.Rows), DirectorySyncDirection.LeftToRight) };
            var result = await DirectorySynchronizationService.ExecuteAsync(left.Root, right.Root, plan, null, CancellationToken.None);
            Assert.Equal(1, result.Failed);
            Assert.Equal("changed since scan", File.ReadAllText(right.GetPath("a.txt")));
        }

        [Fact]
        public async Task SynchronizationRejectsNestedRoots()
        {
            using var left = new TemporaryDirectory();
            Directory.CreateDirectory(left.GetPath("nested"));
            await Assert.ThrowsAsync<IOException>(() => DirectorySynchronizationService.ExecuteAsync(left.Root,
                left.GetPath("nested"), Array.Empty<DirectorySyncItem>(), null, CancellationToken.None));
        }

        [Fact]
        public async Task CopyPreservesFileTimeAndCreatesExplicitEmptyDirectory()
        {
            using var left = new TemporaryDirectory();
            using var right = new TemporaryDirectory();
            var source = left.GetPath("file.txt");
            File.WriteAllText(source, "content");
            File.SetLastWriteTimeUtc(source, new DateTime(2020, 1, 2, 3, 4, 6, DateTimeKind.Utc));
            Directory.CreateDirectory(left.GetPath("empty"));
            var comparison = await Compare(left.Root, right.Root, DirectoryComparisonMethod.Metadata);
            var plan = comparison.Rows.Select(row => new DirectorySyncItem(row, DirectorySyncDirection.LeftToRight)).ToArray();
            var result = await DirectorySynchronizationService.ExecuteAsync(left.Root, right.Root, plan, null, CancellationToken.None);
            Assert.Equal(2, result.Completed);
            Assert.Equal(0, result.Failed);
            Assert.Equal("content", File.ReadAllText(right.GetPath("file.txt")));
            Assert.Equal(File.GetLastWriteTimeUtc(source), File.GetLastWriteTimeUtc(right.GetPath("file.txt")));
            Assert.True(Directory.Exists(right.GetPath("empty")));
        }

        [Fact]
        public async Task NewDestinationAfterScanIsNotOverwritten()
        {
            using var left = new TemporaryDirectory();
            using var right = new TemporaryDirectory();
            File.WriteAllText(left.GetPath("a.txt"), "source");
            var comparison = await Compare(left.Root, right.Root, DirectoryComparisonMethod.Metadata);
            File.WriteAllText(right.GetPath("a.txt"), "new destination");
            var plan = new[] { new DirectorySyncItem(Assert.Single(comparison.Rows), DirectorySyncDirection.LeftToRight) };
            var result = await DirectorySynchronizationService.ExecuteAsync(left.Root, right.Root, plan, null, CancellationToken.None);
            Assert.Equal(1, result.Failed);
            Assert.Equal("new destination", File.ReadAllText(right.GetPath("a.txt")));
        }

        [Fact]
        public async Task GuardFailureBeforeCommitKeepsOriginalDestination()
        {
            using var left = new TemporaryDirectory();
            using var right = new TemporaryDirectory();
            var source = left.GetPath("source.txt");
            var destination = right.GetPath("destination.txt");
            File.WriteAllText(source, "source");
            File.WriteAllText(destination, "original");
            int calls = 0;
            var result = await FileOperationService.ExecuteGuardedCopyAsync(source, destination, true,
                () => { if (++calls == 2) throw new IOException("Destination changed"); }, null, CancellationToken.None);
            Assert.Equal(FileOperationRunResult.CompletedWithErrors, result.RunResult);
            Assert.Equal("original", File.ReadAllText(destination));
            Assert.Single(Directory.GetFiles(right.Root));
        }

        [Fact]
        public void MainWindowRemainsNavigableWhileDirectoryComparisonRuns()
        {
            Exception failure = null;
            var thread = new Thread(() =>
            {
                var settings = Properties.Settings.Default;
                string oldLeft = settings.LeftBrowserLastPath;
                string oldRight = settings.RightBrowserLastPath;
                AppForm main = null;
                try
                {
                    using var left = new TemporaryDirectory();
                    using var right = new TemporaryDirectory();
                    using var chatDirectory = new TemporaryDirectory();
                    Directory.CreateDirectory(left.GetPath("navigate"));
                    using (var file = File.Create(left.GetPath("large.bin"))) file.SetLength(64L * 1024 * 1024);
                    using (var file = File.Create(right.GetPath("large.bin"))) file.SetLength(64L * 1024 * 1024);
                    settings.LeftBrowserLastPath = left.Root;
                    settings.RightBrowserLastPath = right.Root;
                    main = new AppForm();
                    main.Show();
                    System.Windows.Forms.Application.DoEvents();
                    var flags = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
                    typeof(AppForm).GetMethod("OpenDirectoryComparison", flags).Invoke(main, new object[] { null, EventArgs.Empty });
                    var comparison = Assert.Single(main.OwnedForms.OfType<FormDirectoryComparison>());
                    var method = (System.Windows.Forms.ComboBox)typeof(FormDirectoryComparison).GetField("method", flags).GetValue(comparison);
                    var compare = (System.Windows.Forms.Button)typeof(FormDirectoryComparison).GetField("compare", flags).GetValue(comparison);
                    var stop = (System.Windows.Forms.Button)typeof(FormDirectoryComparison).GetField("cancel", flags).GetValue(comparison);
                    var operation = typeof(FormDirectoryComparison).GetField("operation", flags);
                    var leftHost = (BrowserPanelHost)typeof(AppForm).GetField("leftPanelHost", flags).GetValue(main);
                    method.SelectedIndex = 2;
                    compare.PerformClick();
                    Assert.NotNull(operation.GetValue(comparison));
                    Assert.True(main.Enabled);
                    leftHost.BrowsePhysical(left.GetPath("navigate"));
                    Assert.Equal(left.GetPath("navigate"), leftHost.PhysicalPath, ignoreCase: true);
                    Assert.True(leftHost.EnterChats(new ChatStore(chatDirectory.Root)));
                    var chatBrowser = Assert.IsType<ChatBrowser>(leftHost.ActiveBrowser);
                    Assert.Equal(chatDirectory.Root, chatBrowser.Store.RootPath, ignoreCase: true);
                    stop.PerformClick();
                    var deadline = DateTime.UtcNow.AddSeconds(5);
                    while (operation.GetValue(comparison) != null && DateTime.UtcNow < deadline)
                    {
                        System.Windows.Forms.Application.DoEvents();
                        Thread.Sleep(10);
                    }
                    Assert.Null(operation.GetValue(comparison));
                    comparison.Close();
                }
                catch (Exception ex) { failure = ex; }
                finally
                {
                    if (main != null)
                    {
                        var flags = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
                        var filter = (System.Windows.Forms.IMessageFilter)typeof(AppForm).GetField("modifierKeyMessageFilter", flags).GetValue(main);
                        System.Windows.Forms.Application.RemoveMessageFilter(filter);
                        main.Dispose(); // Avoid FormClosing, which persists panel locations.
                    }
                    settings.LeftBrowserLastPath = oldLeft;
                    settings.RightBrowserLastPath = oldRight;
                }
            });
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            Assert.True(thread.Join(TimeSpan.FromSeconds(15)), "Integration UI test timed out.");
            Assert.Null(failure);
        }

        [Fact]
        public void ComparisonWindowDoesNotDisableItsOwner()
        {
            Exception failure = null;
            var thread = new Thread(() =>
            {
                try
                {
                    using var left = new TemporaryDirectory();
                    using var right = new TemporaryDirectory();
                    using (var file = File.Create(left.GetPath("large.bin"))) file.SetLength(64L * 1024 * 1024);
                    using (var file = File.Create(right.GetPath("large.bin"))) file.SetLength(64L * 1024 * 1024);
                    using var owner = new System.Windows.Forms.Form();
                    using var comparison = new FormDirectoryComparison(left.Root, right.Root);
                    owner.Show();
                    comparison.Show(owner);
                    System.Windows.Forms.Application.DoEvents();
                    Assert.True(owner.Enabled);
                    bool invoked = false;
                    bool busyWhenInvoked = false;
                    var flags = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
                    var method = (System.Windows.Forms.ComboBox)typeof(FormDirectoryComparison).GetField("method", flags).GetValue(comparison);
                    var compare = (System.Windows.Forms.Button)typeof(FormDirectoryComparison).GetField("compare", flags).GetValue(comparison);
                    var stop = (System.Windows.Forms.Button)typeof(FormDirectoryComparison).GetField("cancel", flags).GetValue(comparison);
                    var operation = typeof(FormDirectoryComparison).GetField("operation", flags);
                    method.SelectedIndex = 2;
                    compare.PerformClick();
                    owner.BeginInvoke((Action)(() => { invoked = true; busyWhenInvoked = operation.GetValue(comparison) != null; }));
                    System.Windows.Forms.Application.DoEvents();
                    Assert.True(invoked);
                    Assert.True(busyWhenInvoked);
                    stop.PerformClick();
                    var deadline = DateTime.UtcNow.AddSeconds(5);
                    while (operation.GetValue(comparison) != null && DateTime.UtcNow < deadline)
                    {
                        System.Windows.Forms.Application.DoEvents();
                        Thread.Sleep(10);
                    }
                    Assert.Null(operation.GetValue(comparison));
                    comparison.Close();
                    owner.Close();
                }
                catch (Exception ex) { failure = ex; }
            });
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            Assert.True(thread.Join(TimeSpan.FromSeconds(10)), "UI test timed out.");
            Assert.Null(failure);
        }

        [Fact]
        public void FilteringKeepsPlannedActionsAndChangingMasksMakesPlanStale()
        {
            Exception failure = null;
            var thread = new Thread(() =>
            {
                try
                {
                    using var left = new TemporaryDirectory();
                    using var right = new TemporaryDirectory();
                    File.WriteAllText(left.GetPath("one.txt"), "one");
                    File.WriteAllText(left.GetPath("two.txt"), "two");
                    using var window = new FormDirectoryComparison(left.Root, right.Root);
                    window.Show();
                    var flags = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
                    object Field(string name) => typeof(FormDirectoryComparison).GetField(name, flags).GetValue(window);
                    ((System.Windows.Forms.Button)Field("compare")).PerformClick();
                    var deadline = DateTime.UtcNow.AddSeconds(5);
                    while (Field("operation") != null && DateTime.UtcNow < deadline)
                    {
                        System.Windows.Forms.Application.DoEvents();
                        Thread.Sleep(10);
                    }
                    Assert.Null(Field("operation"));
                    typeof(FormDirectoryComparison).GetMethod("SuggestCopies", flags).Invoke(window, null);
                    ((System.Windows.Forms.TextBox)Field("search")).Text = "one";
                    var summary = (System.Windows.Forms.Label)Field("summary");
                    Assert.Equal(string.Format(Language.getString("dcShownFormat"), 1, 2, 2, 1), summary.Text);
                    string previewPath = Environment.GetEnvironmentVariable("TASK007_PREVIEW");
                    if (!string.IsNullOrEmpty(previewPath))
                    {
                        if (Environment.GetEnvironmentVariable("TASK007_NARROW") == "1")
                        {
                            window.Width = 800;
                            System.Windows.Forms.Application.DoEvents();
                            var list = (System.Windows.Forms.ListView)Field("list");
                            Assert.Equal(list.Columns[0].Width, list.Columns[7].Width);
                            Assert.True(list.Columns.Cast<System.Windows.Forms.ColumnHeader>().Sum(column => column.Width) <= list.ClientSize.Width);
                        }
                        using var bitmap = new System.Drawing.Bitmap(window.Width, window.Height);
                        window.DrawToBitmap(bitmap, new System.Drawing.Rectangle(0, 0, bitmap.Width, bitmap.Height));
                        bitmap.Save(previewPath);
                    }
                    ((System.Windows.Forms.TextBox)Field("include")).Text = "*.txt";
                    Assert.False(((System.Windows.Forms.Button)Field("preview")).Enabled);
                    window.Close();
                }
                catch (Exception ex) { failure = ex; }
            });
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            Assert.True(thread.Join(TimeSpan.FromSeconds(10)), "UI test timed out.");
            Assert.Null(failure);
        }

        [Fact]
        public void SummaryCountsSharedDirectoriesSeparately()
        {
            Exception failure = null;
            var thread = new Thread(() =>
            {
                try
                {
                    using var left = new TemporaryDirectory();
                    using var right = new TemporaryDirectory();
                    Directory.CreateDirectory(left.GetPath("shared"));
                    Directory.CreateDirectory(right.GetPath("shared"));
                    File.WriteAllText(left.GetPath("same.txt"), "same");
                    File.WriteAllText(right.GetPath("same.txt"), "same");
                    File.SetLastWriteTimeUtc(right.GetPath("same.txt"), File.GetLastWriteTimeUtc(left.GetPath("same.txt")));
                    using var window = new FormDirectoryComparison(left.Root, right.Root);
                    window.Show();
                    var flags = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
                    object Field(string name) => typeof(FormDirectoryComparison).GetField(name, flags).GetValue(window);
                    ((System.Windows.Forms.Button)Field("compare")).PerformClick();
                    var deadline = DateTime.UtcNow.AddSeconds(5);
                    while (Field("operation") != null && DateTime.UtcNow < deadline)
                    {
                        System.Windows.Forms.Application.DoEvents();
                        Thread.Sleep(10);
                    }
                    Assert.Null(Field("operation"));
                    Assert.Equal(string.Format(Language.getString("dcCountsFormat"), 1, 0, 0, 0, 0, 1), ((System.Windows.Forms.Label)Field("counts")).Text);
                    var list = (System.Windows.Forms.ListView)Field("list");
                    var folder = Enumerable.Range(0, list.VirtualListSize).Select(index => list.Items[index]).Single(item => item.Text == "shared");
                    Assert.Equal(Language.getString("dcFolderShort"), folder.SubItems[1].Text);
                    Assert.Contains("shared", folder.ToolTipText);
                    window.Close();
                }
                catch (Exception ex) { failure = ex; }
            });
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            Assert.True(thread.Join(TimeSpan.FromSeconds(10)), "UI test timed out.");
            Assert.Null(failure);
        }

        [Fact]
        public void PlanReviewIncludesHiddenOverwrite()
        {
            Exception failure = null;
            var thread = new Thread(() =>
            {
                try
                {
                    using var left = new TemporaryDirectory();
                    using var right = new TemporaryDirectory();
                    File.WriteAllText(left.GetPath("changed.txt"), "newer");
                    File.WriteAllText(right.GetPath("changed.txt"), "old");
                    File.SetLastWriteTimeUtc(right.GetPath("changed.txt"), DateTime.UtcNow.AddHours(-1));
                    File.WriteAllText(left.GetPath("visible.txt"), "visible");
                    using var window = new FormDirectoryComparison(left.Root, right.Root);
                    window.Show();
                    var flags = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
                    object Field(string name) => typeof(FormDirectoryComparison).GetField(name, flags).GetValue(window);
                    ((System.Windows.Forms.Button)Field("compare")).PerformClick();
                    var deadline = DateTime.UtcNow.AddSeconds(5);
                    while (Field("operation") != null && DateTime.UtcNow < deadline)
                    {
                        System.Windows.Forms.Application.DoEvents();
                        Thread.Sleep(10);
                    }
                    Assert.Null(Field("operation"));
                    typeof(FormDirectoryComparison).GetMethod("SuggestCopies", flags).Invoke(window, null);
                    ((System.Windows.Forms.TextBox)Field("search")).Text = "visible";
                    ((System.Windows.Forms.Button)Field("preview")).PerformClick();
                    var summary = ((System.Windows.Forms.Label)Field("summary")).Text;
                    Assert.Equal(string.Format(Language.getString("dcPlanFormat"), left.Root, right.Root, 2, 0, 12L, 1, 1, 0), summary);
                    Assert.True(((System.Windows.Forms.Button)Field("confirm")).Visible);
                    Assert.Equal("old", File.ReadAllText(right.GetPath("changed.txt")));
                    window.Close();
                }
                catch (Exception ex) { failure = ex; }
            });
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            Assert.True(thread.Join(TimeSpan.FromSeconds(10)), "UI test timed out.");
            Assert.Null(failure);
        }

        [Fact]
        public void ContextActionsChangeOnlyPlanAndShowSeparateSideColumns()
        {
            Exception failure = null;
            var thread = new Thread(() =>
            {
                try
                {
                    using var left = new TemporaryDirectory();
                    using var right = new TemporaryDirectory();
                    File.WriteAllText(left.GetPath("one.txt"), "left");
                    File.WriteAllText(right.GetPath("one.txt"), "right");
                    using var window = new FormDirectoryComparison(left.Root, right.Root);
                    window.Show();
                    var flags = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
                    object Field(string name) => typeof(FormDirectoryComparison).GetField(name, flags).GetValue(window);
                    ((System.Windows.Forms.Button)Field("compare")).PerformClick();
                    var deadline = DateTime.UtcNow.AddSeconds(5);
                    while (Field("operation") != null && DateTime.UtcNow < deadline)
                    {
                        System.Windows.Forms.Application.DoEvents();
                        Thread.Sleep(10);
                    }
                    Assert.Null(Field("operation"));
                    var list = (System.Windows.Forms.ListView)Field("list");
                    Assert.Equal(8, list.Columns.Count);
                    list.Items[0].Selected = true;
                    var actions = (Dictionary<string, DirectorySyncDirection>)Field("actions");
                    ((System.Windows.Forms.ToolStripMenuItem)list.ContextMenuStrip.Items[0]).PerformClick();
                    Assert.Equal(DirectorySyncDirection.LeftToRight, actions["one.txt"]);
                    ((System.Windows.Forms.ToolStripMenuItem)list.ContextMenuStrip.Items[3]).PerformClick();
                    Assert.Equal(DirectorySyncDirection.RightToLeft, actions["one.txt"]);
                    ((System.Windows.Forms.ToolStripMenuItem)list.ContextMenuStrip.Items[2]).PerformClick();
                    Assert.Empty(actions);
                    list.Focus();
                    System.Windows.Forms.Application.DoEvents();
                    Assert.True(list.Focused);
                    var process = typeof(FormDirectoryComparison).GetMethod("ProcessCmdKey", flags);
                    object[] arguments = { new System.Windows.Forms.Message(), System.Windows.Forms.Keys.Control | System.Windows.Forms.Keys.L };
                    Assert.True((bool)process.Invoke(window, arguments));
                    Assert.Equal(DirectorySyncDirection.LeftToRight, actions["one.txt"]);
                    arguments = new object[] { new System.Windows.Forms.Message(), System.Windows.Forms.Keys.Control | System.Windows.Forms.Keys.W };
                    Assert.True((bool)process.Invoke(window, arguments));
                    Assert.Equal(DirectorySyncDirection.RightToLeft, actions["one.txt"]);
                    arguments = new object[] { new System.Windows.Forms.Message(), System.Windows.Forms.Keys.Control | System.Windows.Forms.Keys.R };
                    Assert.True((bool)process.Invoke(window, arguments));
                    Assert.Equal(DirectorySyncDirection.RightToLeft, actions["one.txt"]);
                    arguments = new object[] { new System.Windows.Forms.Message(), System.Windows.Forms.Keys.Control | System.Windows.Forms.Keys.M };
                    Assert.True((bool)process.Invoke(window, arguments));
                    Assert.Empty(actions);
                    Assert.Equal("left", File.ReadAllText(left.GetPath("one.txt")));
                    Assert.Equal("right", File.ReadAllText(right.GetPath("one.txt")));
                    window.Close();
                }
                catch (Exception ex) { failure = ex; }
            });
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            Assert.True(thread.Join(TimeSpan.FromSeconds(10)), "UI test timed out.");
            Assert.Null(failure);
        }

        private static Task<DirectoryComparisonResult> Compare(string left, string right, DirectoryComparisonMethod method)
            => DirectoryComparisonService.CompareAsync(new(left, right, true, method, TimeSpan.FromSeconds(2)), null, CancellationToken.None);
    }
}
