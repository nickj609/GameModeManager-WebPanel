using GmmPanel.Data;

namespace GmmPanel.Tests;

// A test's data folder goes when it's done: pooled SQLite connections let go of each panel.db in it first, as Windows won't
// delete an open file. Only that folder's: letting go of every pool would close the databases of tests running beside it
// (and with them their -wal files, which RestoreTests checks). A panel that was just stopped may still be writing its last
// line (a game server's link that ended with it), so it's tried again for a moment
public static class TestFolder
{
    public static void Delete(string path)
    {
        for (int left = 20; !Gone(path, last: left == 0); left--)
            Thread.Sleep(50);
    }

    // The same after a whole panel (PanelApp): it lets go of its panel.lock once its own program has ended, which needs the
    // thread this would sleep on
    public static async Task DeleteAsync(string path)
    {
        for (int left = 100; !Gone(path, last: left == 0); left--)
            await Task.Delay(50);
    }

    private static bool Gone(string path, bool last)
    {
        if (!Directory.Exists(path))
            return true;
        foreach (string file in Directory.EnumerateFiles(path, PanelDb.FileName, SearchOption.AllDirectories))
            PanelDb.Release(Path.GetDirectoryName(file)!);
        try
        {
            Directory.Delete(path, recursive: true);
            return true;
        }
        catch (IOException) when (!last)
        {
            return false;
        }
    }
}
