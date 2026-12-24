using System.Diagnostics;
using Windows.Storage.Pickers;

namespace FinanceTracker.App.Services;

internal static class Pickers
{
    private static int _open;

    /// <summary>Whether a file dialog is waiting for an answer.</summary>
    public static bool IsOpen => _open > 0;

    private static async Task<T> WhileOpenAsync<T>(Windows.Foundation.IAsyncOperation<T> picking)
    {
        _open++;
        try
        {
            return await picking;
        }
        finally
        {
            _open--;
        }
    }

    public static async Task<IReadOnlyList<string>> OpenFilesAsync(params string[] extensions)
    {
#if DEBUG
        if (ClickTest.IsRunning)
            return ClickTest.Files(extensions);
#endif
        var picker = new FileOpenPicker { SuggestedStartLocation = PickerLocationId.Downloads };
        foreach (var extension in extensions)
            picker.FileTypeFilter.Add(extension);
        Attach(picker);
        return (await WhileOpenAsync(picker.PickMultipleFilesAsync())).Select(f => f.Path).ToList();
    }

    public static async Task<string?> FolderAsync()
    {
#if DEBUG
        if (ClickTest.IsRunning)
            return ClickTest.Folder();
#endif
        var picker = new FolderPicker();
        picker.FileTypeFilter.Add("*");
        Attach(picker);
        return (await WhileOpenAsync(picker.PickSingleFolderAsync()))?.Path;
    }

    public static async Task<string?> SaveAsync(string suggestedName, string label, string extension)
    {
#if DEBUG
        if (ClickTest.IsRunning)
            return ClickTest.NewFile(suggestedName, extension);
#endif
        var picker = new FileSavePicker { SuggestedStartLocation = PickerLocationId.DocumentsLibrary, SuggestedFileName = suggestedName };
        picker.FileTypeChoices.Add(label, [extension]);
        Attach(picker);
        return (await WhileOpenAsync(picker.PickSaveFileAsync()))?.Path;
    }

    public static void Open(string path) => Start(new ProcessStartInfo(path) { UseShellExecute = true });

    public static void ShowInFolder(string path) => Start(new ProcessStartInfo("explorer.exe", $"/select,\"{path}\""));

    private static void Start(ProcessStartInfo program)
    {
#if DEBUG
        if (ClickTest.IsRunning)
            return;
#endif
        Process.Start(program);
    }

    // An unpackaged desktop app has no CoreWindow, so a picker must be told which window owns it.
    private static void Attach(object picker) => WinRT.Interop.InitializeWithWindow.Initialize(picker, App.MainWindow.Handle);
}
