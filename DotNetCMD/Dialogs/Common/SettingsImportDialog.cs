using System.Configuration;
using System.Drawing;
using System.Windows.Forms;

namespace DotNetCommander
{
    internal sealed class SettingsImportDialog : Form
    {
        private readonly ListView list;

        private SettingsImportDialog()
        {
            Text = Language.getString("settingsImportTitle");
            StartPosition = FormStartPosition.CenterScreen;
            Size = new Size(960, 540);
            MinimumSize = new Size(650, 350);
            ShowIcon = false;
            var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 3, Padding = new Padding(12) };
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            layout.Controls.Add(new Label { AutoSize = true, MaximumSize = new Size(850, 0), Text = Language.getString("settingsImportDescription") }, 0, 0);
            list = new ListView { Dock = DockStyle.Fill, View = System.Windows.Forms.View.Details, FullRowSelect = true, MultiSelect = false, HideSelection = false };
            list.Columns.Add(Language.getString("settingsImportVersion"), 100);
            list.Columns.Add(Language.getString("settingsImportModified"), 150);
            list.Columns.Add(Language.getString("settingsImportPath"), 620);
            foreach (string path in FindCandidates())
            {
                var info = new FileInfo(path);
                var row = new ListViewItem(info.Directory?.Name ?? string.Empty) { Tag = path };
                row.SubItems.Add(info.LastWriteTime.ToString("g"));
                row.SubItems.Add(path);
                list.Items.Add(row);
            }
            layout.Controls.Add(list, 0, 1);
            var buttons = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Fill, FlowDirection = FlowDirection.RightToLeft };
            var close = new Button { Text = Language.getString("cancel"), AutoSize = true, DialogResult = DialogResult.Cancel };
            var import = new Button { Text = Language.getString("settingsImportButton"), AutoSize = true };
            import.Click += (_, __) => ImportSelected();
            buttons.Controls.Add(close);
            buttons.Controls.Add(import);
            layout.Controls.Add(buttons, 0, 2);
            Controls.Add(layout);
            CancelButton = close;
            DialogStyleService.ApplyDialogFont(this);
        }

        internal static void OfferOnFirstRun()
        {
            try
            {
                if (File.Exists(SettingsStorage.GetUserConfigPath()) || !FindCandidates().Any()) return;
                using var dialog = new SettingsImportDialog();
                dialog.ShowDialog();
            }
            catch (Exception ex)
            {
                LogService.LogException("SettingsImport.Startup", ex);
                MessageBox.Show(ex.Message, Language.getString("settingsImportTitle"), MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }

        internal static bool ShowImport(IWin32Window owner)
        {
            using var dialog = new SettingsImportDialog();
            return dialog.ShowDialog(owner) == DialogResult.OK;
        }

        internal static IReadOnlyList<string> FindCandidates()
        {
            string root = Path.GetDirectoryName(SettingsStorage.GetUserConfigPath());
            if (!Directory.Exists(root)) return Array.Empty<string>();
            var results = new List<string>();
            foreach (string identity in Directory.EnumerateDirectories(root, "DotNetCommander_Url_*", SearchOption.TopDirectoryOnly))
            {
                try
                {
                    foreach (string versionDirectory in Directory.EnumerateDirectories(identity))
                    {
                        string path = Path.Combine(versionDirectory, "user.config");
                        if (File.Exists(path)) results.Add(path);
                    }
                }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
                {
                    LogService.LogException("SettingsImport.FindCandidates", ex);
                }
            }
            return results.OrderByDescending(path => File.GetLastWriteTimeUtc(path)).ToArray();
        }

        private void ImportSelected()
        {
            if (list.SelectedItems.Count == 0)
            {
                MessageBox.Show(this, Language.getString("settingsImportSelect"), Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            if (MessageBox.Show(this, Language.getString("settingsImportConfirm"), Text, MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes) return;
            try
            {
                string source = (string)list.SelectedItems[0].Tag;
                var settings = Properties.Settings.Default;
                string destination = SettingsStorage.GetUserConfigPath();
                var result = SettingsStorage.ImportFile(source, destination, settings.Properties);
                settings.Reload();
                MessageBox.Show(this, string.Format(Language.getString("settingsImportComplete"), result.Imported, result.Skipped), Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
                DialogResult = DialogResult.OK;
                Close();
            }
            catch (Exception ex)
            {
                LogService.LogException("SettingsImport.Import", ex);
                MessageBox.Show(this, ex.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }
    }
}
