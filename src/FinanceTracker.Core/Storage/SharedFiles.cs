using System.Runtime.ExceptionServices;

namespace FinanceTracker.Storage;

/// <summary>
/// Changes to files in the sync folder. On an iPad and a Mac the system wants to hear of each, or whoever looks after the folder, such as OneDrive,
/// may not send it. Windows needs nothing of the kind.
/// </summary>
public static class SharedFiles
{
    /// <summary>Does the work once the system agrees: the file, whether it goes, and the work. It says whether the work was done.</summary>
    public static Func<string, bool, Action, bool>? Coordinate { private get; set; }

    /// <summary>The folder that the app itself keeps in step with a cloud, if any.</summary>
    public static CloudMirror? Mirror { private get; set; }

    internal static void Write(string path, Action work) => Change(path, false, work);

    internal static void Delete(string path) => Change(path, true, () =>
    {
        // One that only the cloud has is removed there.
        if (File.Exists(path))
            File.Delete(path);
    });

    /// <summary>Whether the folder has it, also when it is only in the cloud and was never brought here.</summary>
    internal static bool Exists(string path) => File.Exists(path) || Mirror?.IsInCloud(path) == true;

    /// <summary>The snapshots in a sync folder, also those that are only in the cloud.</summary>
    internal static IReadOnlyList<string> Snapshots(string folder) => [.. SnapshotsHere(folder).Union(Mirror?.SnapshotsInCloud(folder) ?? [])];

    internal static IEnumerable<string> SnapshotsHere(string folder) =>
        Path.Combine(folder, SnapshotFile.FolderName) is var own && Directory.Exists(own) ? Directory.EnumerateFiles(own, "*" + SnapshotFile.Extension) : [];

    internal static void CreateDirectory(string path)
    {
        if (!Directory.Exists(path))
            Change(path, false, () => Directory.CreateDirectory(path));
    }

    private static void Change(string path, bool isDelete, Action work)
    {
        Mirror?.Changing(path, isDelete);
        if (Coordinate is not { } coordinate)
        {
            work();
            return;
        }
        // What goes wrong in the work can't pass through the system's code.
        ExceptionDispatchInfo? problem = null;
        var isDone = coordinate(path, isDelete, () =>
        {
            try
            {
                work();
            }
            catch (Exception ex)
            {
                problem = ExceptionDispatchInfo.Capture(ex);
            }
        });
        problem?.Throw();
        if (!isDone)
            throw new IOException("The system didn't let the app change a file in the sync folder.");
    }
}
