using System.Reflection;
using System.Windows.Forms;
using View;
using Xunit;

namespace DotNetCommander.Tests
{
    public sealed class FileCompareLayoutTests
    {
        [Fact]
        public void TextComparisonReservesMostWidthForTextOnBothSides()
        {
            Exception failure = null;
            var thread = new Thread(() =>
            {
                try
                {
                    using var directory = new TemporaryDirectory();
                    string left = directory.GetPath("left.md"), right = directory.GetPath("right.md");
                    File.WriteAllText(left, new string('a', 200) + "\nleft");
                    File.WriteAllText(right, new string('a', 200) + "\nright");
                    using var form = new FileCompareForm();
                    form.Show();
                    form.LoadFiles(left, right);
                    var flags = BindingFlags.Instance | BindingFlags.NonPublic;
                    var host = (Panel)typeof(FileCompareForm).GetField("contentHost", flags).GetValue(form);
                    var deadline = DateTime.UtcNow.AddSeconds(5);
                    while (!host.Controls.OfType<DataGridView>().Any() && DateTime.UtcNow < deadline)
                    {
                        Application.DoEvents();
                        Thread.Sleep(10);
                    }
                    var grid = Assert.Single(host.Controls.OfType<DataGridView>());
                    Application.DoEvents();
                    Assert.True(grid.Columns[1].Width >= 3 * grid.Columns[0].Width);
                    Assert.True(grid.Columns[3].Width >= 3 * grid.Columns[2].Width, string.Join(",", grid.Columns.Cast<DataGridViewColumn>().Select(column => column.Width)));
                    Assert.InRange(Math.Abs(grid.Columns[1].Width - grid.Columns[3].Width), 0, 2);
                    Assert.Equal(DataGridViewTriState.True, grid.DefaultCellStyle.WrapMode);
                    form.Width = form.MinimumSize.Width;
                    Application.DoEvents();
                    Assert.True(grid.Columns[0].Width >= TextRenderer.MeasureText(grid.Columns[0].HeaderText, grid.ColumnHeadersDefaultCellStyle.Font).Width);
                    Assert.True(grid.Columns[2].Width >= TextRenderer.MeasureText(grid.Columns[2].HeaderText, grid.ColumnHeadersDefaultCellStyle.Font).Width);
                    Assert.True(grid.Columns[1].Width >= 3 * grid.Columns[0].Width);
                    Assert.True(grid.Columns[3].Width >= 3 * grid.Columns[2].Width);
                    form.Close();
                }
                catch (Exception ex) { failure = ex; }
            });
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            Assert.True(thread.Join(TimeSpan.FromSeconds(10)), "UI test timed out.");
            Assert.Null(failure);
        }
    }
}
