namespace FinanceTracker.Storage;

/// <summary>The app was called FinanceTracker before, and kept its data in folders of that name.</summary>
public static class MovedFolders
{
    private const string OldName = "FinanceTracker";
    public const string Name = "Offworld Budget";

    private const string Database = "data.db";

    /// <summary>
    /// This PC's folder with the data. What is still under the old name is moved, and where that isn't possible now, such as
    /// with the old version running, it is used where it is: starting with nothing would look as if everything was lost.
    /// </summary>
    /// <param name="parent">The folder for the data of apps.</param>
    public static string Local(string parent)
    {
        var (folder, old) = (Path.Combine(parent, Name), Path.Combine(parent, OldName));
        for (var attempt = 1; ; attempt++)
        {
            if (File.Exists(Path.Combine(folder, Database)) || !File.Exists(Path.Combine(old, Database)))
                return folder;
            try
            {
                // Only an empty one makes way.
                if (Directory.Exists(folder))
                    Directory.Delete(folder);
                Directory.Move(old, folder);
                return folder;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Another start of the app can be moving it at this very moment, so it is looked at again.
                if (attempt == 5)
                    return old;
                Thread.Sleep(50);
            }
        }
    }

    /// <summary>The folder to sync with in a OneDrive.</summary>
    public static string InOneDrive(string oneDrive) => Path.Combine(oneDrive, "Apps", Name);

    /// <summary>
    /// The new folder for one the app suggested under its old name, or null for any other, which is where the user wants it.
    /// The old one isn't moved: another PC can still be using it with the old version, and everything it has comes along when
    /// that PC changes over too.
    /// </summary>
    public static string? NewSyncFolder(string folder, IEnumerable<string> oneDrives)
    {
        static string Full(string path) => Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        return oneDrives.Where(o => Full(folder).Equals(Full(Path.Combine(o, OldName)), StringComparison.OrdinalIgnoreCase)).Select(InOneDrive).FirstOrDefault();
    }
}
