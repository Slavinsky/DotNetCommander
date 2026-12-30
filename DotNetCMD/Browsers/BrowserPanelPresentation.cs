namespace DotNetCommander
{
    public readonly struct BrowserColumnWidths
    {
      public BrowserColumnWidths(int nameWidth, int typeWidth, int sizeWidth, int dateWidth)
      {
        NameWidth = nameWidth;
        TypeWidth = typeWidth;
        SizeWidth = sizeWidth;
        DateWidth = dateWidth;
      }

      public int NameWidth { get; }
      public int TypeWidth { get; }
      public int SizeWidth { get; }
      public int DateWidth { get; }
    }

    public sealed class BrowserStatusInfo
    {
      public int DirectoryCount { get; set; }
      public int FileCount { get; set; }
      public int SelectedCount { get; set; }
      public int SelectedDirectoryCount { get; set; }
      public int SelectedFileCount { get; set; }
      public string CurrentItemName { get; set; }
      public string CurrentItemPath { get; set; }
      public string CurrentItemModifiedText { get; set; }
      public bool CurrentItemIsDirectory { get; set; }
      public long? CurrentItemSizeBytes { get; set; }
    }
}
