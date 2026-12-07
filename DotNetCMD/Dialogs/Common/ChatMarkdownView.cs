using System;
using System.Drawing;
using System.Security.Cryptography.Xml;
using System.Threading.Tasks;
using System.Windows.Forms;
using View;

namespace DotNetCommander
{
    /// <summary>Coalesces transcript renders and discards obsolete background results.</summary>
    internal sealed class ChatMarkdownView : RichTextBox
    {
    // 'Timer' is an ambiguous reference between 'System.Windows.Forms.Timer' and 'System.Threading.Timer'
    private readonly System.Windows.Forms.Timer renderTimer;
        private string markdown = string.Empty;
        private int revision;
        private bool rendering;

        public ChatMarkdownView()
        {
            ReadOnly = true;
            DetectUrls = false;
            BackColor = SystemColors.Window;
            BorderStyle = BorderStyle.FixedSingle;
            Dock = DockStyle.Fill;
            renderTimer = new System.Windows.Forms.Timer { Interval = 350 };
            renderTimer.Tick += async (_, __) => await RenderAsync();
            SizeChanged += (_, __) => ScheduleRender();
        }

        public void SetMarkdown(string value)
        {
            markdown = value ?? string.Empty;
            revision++;
            ScheduleRender();
        }

        private void ScheduleRender()
        {
            if (!IsDisposed) renderTimer.Start();
        }

        private async Task RenderAsync()
        {
            renderTimer.Stop();
            if (rendering || IsDisposed) return;
            rendering = true;
            int currentRevision = revision;
            string source = markdown;
            int start = SelectionStart;
            int length = SelectionLength;
            bool follow = start + length >= Math.Max(0, TextLength - 2);
            int dpi = DeviceDpi > 0 ? DeviceDpi : 96;
            int tableWidth = Math.Max(200, ClientSize.Width - 24) * 1440 / dpi;
            var options = RtfEdit.CaptureMarkdownRenderOptions();
            try
            {
                // Very long histories remain readable without unbounded RTF conversion work.
                string result = source.Length > 1024 * 1024 ? null :
                    await Task.Run(() => RtfEdit.ConvertMarkdownToRtf(source, tableWidth, options));
                if (IsDisposed || currentRevision != revision) return;
                if (result == null) Text = source;
                else Rtf = result;
                Select(follow ? TextLength : Math.Min(start, TextLength), follow ? 0 : Math.Min(length, Math.Max(0, TextLength - start)));
                if (follow) ScrollToCaret();
            }
            catch (Exception ex)
            {
                LogService.LogException("ChatMarkdownView.Render", ex);
                if (!IsDisposed && currentRevision == revision) Text = source;
            }
            finally
            {
                rendering = false;
                if (!IsDisposed && currentRevision != revision) ScheduleRender();
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) { revision++; renderTimer.Dispose(); }
            base.Dispose(disposing);
        }
    }
}
