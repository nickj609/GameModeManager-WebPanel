using GmmPanel.Data;

namespace GmmPanel.Tests;

// A test's data folder goes when it's done: pooled SQLite connections let go of panel.db first, as Windows won't delete an
// open file
public static class TestFolder
{
    public static void Delete(string path)
    {
        PanelDb.Release();
        if (Directory.Exists(path))
            Directory.Delete(path, recursive: true);
    }
}
