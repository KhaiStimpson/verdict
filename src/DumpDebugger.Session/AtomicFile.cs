namespace DumpDebugger.Session;

internal static class AtomicFile
{
    /// <summary>Replaces the file in one step, so a crash mid-write can't leave half of it.</summary>
    public static void WriteAllText(string path, string text)
    {
        string temp = path + ".tmp";
        File.WriteAllText(temp, text);
        File.Move(temp, path, overwrite: true);
    }
}
