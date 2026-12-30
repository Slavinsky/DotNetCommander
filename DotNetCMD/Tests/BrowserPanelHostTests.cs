using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using Xunit;

namespace DotNetCommander.Tests
{
    public sealed class BrowserPanelHostTests
    {
        [Fact]
        public void SupersededOpenCannotSwitchViewsOrForwardEvents()
        {
            Exception failure = null;
            var thread = new Thread(() =>
            {
                try
                {
                    using var host = new BrowserPanelHost();
                    var stale = new TestBrowser();
                    var current = new TestBrowser();
                    var delayed = new TaskCompletionSource<bool>();
                    int changes = 0;
                    int selections = 0;
                    host.ActiveBrowserChanged += (_, _) => changes++;
                    host.SelectionChanged += (_, _) => selections++;

                    Task<bool> pending = host.OpenDocumentAsync(stale, _ => delayed.Task);
                    Assert.Same(host.FileSystem, host.ActiveBrowser);
                    stale.NotifySelection();
                    Assert.Equal(0, selections);

                    Assert.True(host.OpenDocumentAsync(current, _ => Task.FromResult(true)).GetAwaiter().GetResult());
                    delayed.SetResult(true);
                    var deadline = DateTime.UtcNow.AddSeconds(3);
                    while (!pending.IsCompleted && DateTime.UtcNow < deadline)
                    {
                        Application.DoEvents();
                        Thread.Sleep(1);
                    }
                    Assert.True(pending.IsCompleted);
                    Assert.False(pending.GetAwaiter().GetResult());
                    Assert.Same(current, host.ActiveBrowser);
                    Assert.True(stale.IsDisposed);
                    stale.NotifySelection();
                    Assert.Equal(1, changes);
                    Assert.Equal(1, selections);

                    current.NotifySelection();
                    Assert.Equal(2, selections);

                    var failed = new TestBrowser();
                    Assert.False(host.OpenDocumentAsync(failed, _ => Task.FromResult(false)).GetAwaiter().GetResult());
                    Assert.True(failed.IsDisposed);
                    Assert.Same(current, host.ActiveBrowser);
                    Assert.Equal(1, changes);
                }
                catch (Exception error)
                {
                    failure = error;
                }
            }) { IsBackground = true };
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            Assert.True(thread.Join(TimeSpan.FromSeconds(10)));
            Assert.Null(failure);
        }

        [Fact]
        public void ReplacedBrowserIsDisposedAfterTheCurrentUiMessage()
        {
            Exception failure = null;
            var thread = new Thread(() =>
            {
                try
                {
                    using var host = new BrowserPanelHost();
                    _ = host.Handle;
                    var previous = new TestBrowser();
                    var next = new TestBrowser();

                    Assert.True(host.OpenDocumentAsync(previous, _ => Task.FromResult(true)).GetAwaiter().GetResult());
                    Assert.True(host.OpenDocumentAsync(next, _ => Task.FromResult(true)).GetAwaiter().GetResult());

                    Assert.Same(next, host.ActiveBrowser);
                    Assert.False(previous.IsDisposed);
                    Assert.False(previous.Visible);
                    Assert.Same(host, previous.Parent);
                    Application.DoEvents();
                    Assert.True(previous.IsDisposed);
                    Assert.Null(previous.Parent);
                }
                catch (Exception error)
                {
                    failure = error;
                }
            }) { IsBackground = true };
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            Assert.True(thread.Join(TimeSpan.FromSeconds(10)));
            Assert.Null(failure);
        }

        private sealed class TestBrowser : BrowserPanelBase
        {
            public override string DisplayLocation => "Test";
            public override IReadOnlyList<BrowserItemInfo> Items => Array.Empty<BrowserItemInfo>();
            public override IReadOnlyList<BrowserItemInfo> SelectedItems => Items;
            public override BrowserPanelCapabilities Capabilities => BrowserPanelCapabilities.None;
            public override bool Navigate(string location) => false;
            public override bool NavigateParent() => false;
            public override void RefreshPanel() { }
            public override void FocusItems() { }
            internal void NotifySelection() => RaiseSelectionChanged();
        }
    }
}
