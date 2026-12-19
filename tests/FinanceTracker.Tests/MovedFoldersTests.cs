using FinanceTracker.Storage;

namespace FinanceTracker.Tests;

public sealed class MovedFoldersTests : IDisposable
{
    private readonly string _parent = Directory.CreateTempSubdirectory("ft-").FullName;

    private string Old => Path.Combine(_parent, "FinanceTracker");
    private string New => Path.Combine(_parent, "Offworld Budget");

    public void Dispose() => Directory.Delete(_parent, recursive: true);

    private static void Fill(string folder, string text)
    {
        Directory.CreateDirectory(Path.Combine(folder, "model"));
        File.WriteAllText(Path.Combine(folder, "data.db"), text);
        File.WriteAllText(Path.Combine(folder, "model", "a.bin"), text);
    }

    [Fact]
    public void What_is_under_the_old_name_moves_along_with_everything_in_it()
    {
        Fill(Old, "old");
        // An empty one is no reason to start with nothing.
        Directory.CreateDirectory(New);
        Assert.Equal(New, MovedFolders.Local(_parent));
        Assert.Equal(("old", "old", false), (File.ReadAllText(Path.Combine(New, "data.db")), File.ReadAllText(Path.Combine(New, "model", "a.bin")), Directory.Exists(Old)));
        Assert.Equal(New, MovedFolders.Local(_parent));
    }

    [Fact]
    public void What_is_there_already_is_never_replaced()
    {
        Assert.Equal(New, MovedFolders.Local(_parent));
        Fill(Old, "old");
        Fill(New, "new");
        Assert.Equal(New, MovedFolders.Local(_parent));
        Assert.Equal(("new", "old"), (File.ReadAllText(Path.Combine(New, "data.db")), File.ReadAllText(Path.Combine(Old, "data.db"))));
    }

    [Fact]
    public void Where_it_cannot_move_it_is_used_where_it_is()
    {
        Fill(Old, "old");
        // Something else is in the way, as the old version still running would be.
        Directory.CreateDirectory(New);
        File.WriteAllText(Path.Combine(New, "notes.txt"), "");
        Assert.Equal(Old, MovedFolders.Local(_parent));
        Assert.True(File.Exists(Path.Combine(Old, "data.db")));
    }

    [Fact]
    public void Of_many_starts_at_once_all_find_the_data()
    {
        Fill(Old, "old");
        Directory.CreateDirectory(New);
        var found = new string[16];
        Parallel.For(0, found.Length, i => found[i] = MovedFolders.Local(_parent));
        Assert.All(found, f => Assert.Equal(New, f));
        Assert.Equal(("old", false), (File.ReadAllText(Path.Combine(New, "data.db")), Directory.Exists(Old)));
    }

    [Fact]
    public void Only_the_folder_the_app_itself_suggested_changes()
    {
        string[] oneDrives = [Path.Combine(_parent, "OneDrive"), Path.Combine(_parent, "OneDrive - Work")];
        Assert.Equal(Path.Combine(oneDrives[1], "Apps", "Offworld Budget"), MovedFolders.NewSyncFolder(Path.Combine(oneDrives[1], "FinanceTracker") + Path.DirectorySeparatorChar, oneDrives));
        Assert.Null(MovedFolders.NewSyncFolder(Path.Combine(oneDrives[0], "Apps", "FinanceTracker"), oneDrives));
        Assert.Null(MovedFolders.NewSyncFolder(Path.Combine(oneDrives[0], "Apps", "Offworld Budget"), oneDrives));
        Assert.Null(MovedFolders.NewSyncFolder(Path.Combine(_parent, "FinanceTracker"), oneDrives));
    }

    [Fact]
    public void What_comes_late_to_the_old_folder_still_reaches_every_PC()
    {
        static void Sync(Workspace w)
        {
            var job = w.Sync.Prepare()!;
            job.Run();
            w.FinishSync(job);
        }
        using var a = new Workspace(new StateStore(":memory:"));
        using var old = new Workspace(new StateStore(":memory:"));
        using var later = new Workspace(new StateStore(":memory:"));
        a.Sync.Connect(Old);
        old.Sync.Connect(Old);
        Sync(a);
        a.Sync.Connect(New);
        Sync(a);
        // From a PC that keeps the old version, and after this one changed over.
        old.SetPartner("Anna");
        Sync(old);
        var files = Directory.GetFiles(Old, "*", SearchOption.AllDirectories).Length;
        var job = a.Sync.PrepareReading(Old);
        job.Run();
        a.FinishReading(job);
        Assert.Equal(("Anna", files), (a.StoredPartner, Directory.GetFiles(Old, "*", SearchOption.AllDirectories).Length));
        // A new PC knows the new folder only.
        Sync(a);
        later.Sync.Connect(New);
        Sync(later);
        Assert.Equal("Anna", later.StoredPartner);
    }

    [Fact]
    public void Reading_the_old_folder_again_and_again_writes_nothing()
    {
        using var a = new Workspace(new StateStore(":memory:"));
        using var old = new Workspace(new StateStore(":memory:"));
        old.Sync.Connect(Old);
        old.SetPartner("Anna");
        old.Sync.Sync();
        a.Sync.Connect(New);
        int Files() => Directory.GetFiles(New, "*.jsonl", SearchOption.AllDirectories).Length;
        var counts = new List<int>();
        for (var i = 0; i < 4; i++)
        {
            a.Sync.Sync();
            var job = a.Sync.PrepareReading(Old);
            job.Run();
            // Passed on along with being taken in, so there is no moment at which only this PC has it.
            a.FinishReading(job);
            counts.Add(Files());
        }
        Assert.Equal("Anna", a.StoredPartner);
        // Everything once, then what was in the old folder, and nothing after that.
        Assert.Equal([1, 2, 2, 2], counts);
    }

    [Fact]
    public void A_file_in_the_old_folder_that_is_cut_short_is_waited_for()
    {
        using var a = new Workspace(new StateStore(":memory:"));
        a.Sync.Connect(New);
        Directory.CreateDirectory(Path.Combine(Old, "device-x"));
        File.WriteAllText(Path.Combine(Old, "device-x", "000001-a.jsonl"), "{");
        var job = a.Sync.PrepareReading(Old);
        job.Run();
        Assert.NotNull(a.FinishReading(job).Waiting);
    }

    [Fact]
    public void A_PC_that_changes_over_later_loses_nothing()
    {
        static void Sync(Workspace w)
        {
            var job = w.Sync.Prepare()!;
            job.Run();
            w.FinishSync(job);
        }
        using var a = new Workspace(new StateStore(":memory:"));
        using var b = new Workspace(new StateStore(":memory:"));
        a.Sync.Connect(Old);
        b.Sync.Connect(Old);
        a.OwnName = "YOUR NAME";
        Sync(a);
        Sync(b);
        a.Sync.Connect(New);
        Sync(a);
        // Still with the old version, and the old folder.
        b.SetPartner("Anna");
        Sync(b);
        b.Sync.Connect(New);
        Sync(b);
        Sync(a);
        Assert.Equal(("Anna", "YOUR NAME"), (a.StoredPartner, b.OwnName));
    }
}
