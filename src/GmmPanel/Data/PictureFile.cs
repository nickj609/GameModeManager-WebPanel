namespace GmmPanel.Data;

// A picture or video in the data folder, new or in place of one there: written beside it, then given its name. A full disk or
// a power cut on the way leaves the old one, never half a file. What's left of one goes at the next start (Backup's sweep)
public static class PictureFile
{
    public const string Unfinished = ".uploading";

    public static async Task WriteAsync(string path, byte[] bytes)
    {
        string temp = path + Unfinished;
        try
        {
            await using (FileStream write = File.Create(temp))
            {
                await write.WriteAsync(bytes);
                write.Flush(flushToDisk: true);
            }
            File.Move(temp, path, overwrite: true);
        }
        catch
        {
            File.Delete(temp);
            throw;
        }
    }

    public static void Write(string path, byte[] bytes) => WriteAsync(path, bytes).GetAwaiter().GetResult();
}
