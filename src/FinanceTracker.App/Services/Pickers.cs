using System.Diagnostics;
using Windows.Storage.Pickers;

namespace FinanceTracker.App.Services;

internal static class Pickers
{
    public static async Task<IReadOnlyList<string>> OpenFilesAsync(params string[] extensions)
    {
        var picker = new FileOpenPicker { SuggestedStartLocation = PickerLocationId.Downloads };
        foreach (var extension in extensions)
            picker.FileTypeFilter.Add(extension);
        Attach(picker);
        return (await picker.PickMultipleFilesAsync()).Select(f => f.Path).ToList();
    }

    public static async Task<string?> FolderAsync()
    {
        var picker = new FolderPicker();
        picker.FileTypeFilter.Add("*");
        Attach(picker);
        return (await picker.PickSingleFolderAsync())?.Path;
    }

    public static async Task<string?> SaveAsync(string suggestedName, string label, string extension)
    {
        var picker = new FileSavePicker { SuggestedStartLocation = PickerLocationId.DocumentsLibrary, SuggestedFileName = suggestedName };
        picker.FileTypeChoices.Add(label, [extension]);
        Attach(picker);
        return (await picker.PickSaveFileAsync())?.Path;
    }

    public static void Open(string path) => Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });

    public static void ShowInFolder(string path) => Process.Start("explorer.exe", $"/select,\"{path}\"");

    // An unpackaged desktop app has no CoreWindow, so a picker must be told which window owns it.
    private static void Attach(object picker) => WinRT.Interop.InitializeWithWindow.Initialize(picker, App.MainWindow.Handle);
}
