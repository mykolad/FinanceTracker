#if DEBUG
using System.Runtime.InteropServices.WindowsRuntime;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;

namespace FinanceTracker.App.Services;

/// <summary>
/// Lets a developer check screens without clicking through the app. FINANCETRACKER_CAPTURE is a
/// list of steps separated by ';', such as "go review;wait 500;png C:\tmp\review.png;quit". Debug builds only.
/// </summary>
internal static class DebugCapture
{
    public static void Start(MainWindow window, FrameworkElement root)
    {
        if (Environment.GetEnvironmentVariable("FINANCETRACKER_CAPTURE") is not { Length: > 0 } script)
            return;
        root.Loaded += async (_, _) =>
        {
            try
            {
                foreach (var step in script.Split(';', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
                    await RunAsync(window, root, step.Split(' ', 2));
            }
            catch (Exception ex)
            {
                File.WriteAllText(Path.Combine(AppServices.DataFolder, "capture-error.txt"), ex.ToString());
                window.Close();
            }
        };
    }

    /// <summary>The same before the app is open, with FINANCETRACKER_CAPTURE_UNLOCK: wait, png, forgotten, and "try" with a test passphrase.</summary>
    public static void StartUnlock(Window window, FrameworkElement root, Func<string, Task> open, Func<Task> forgotten, Func<Task> hello)
    {
        if (Environment.GetEnvironmentVariable("FINANCETRACKER_CAPTURE_UNLOCK") is not { Length: > 0 } script)
            return;
        root.Loaded += async (_, _) =>
        {
            foreach (var step in script.Split(';', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).Select(s => s.Split(' ', 2)))
                await (step[0] switch
                {
                    "wait" => Task.Delay(int.Parse(step[1])),
                    "png" => SaveAsync(root, step[1]),
                    "try" => open(step[1]),
                    "hello" => hello(),
                    "theme" => Task.Run(() => window.DispatcherQueue.TryEnqueue(() => root.RequestedTheme = step[1] == "dark" ? ElementTheme.Dark : ElementTheme.Light)),
                    "size" => ResizeAsync(step[1]),
                    "forgotten" => Task.WhenAny(forgotten(), Task.Delay(800)),
                    _ => Task.Run(() => window.DispatcherQueue.TryEnqueue(window.Close)),
                });
        };

        async Task ResizeAsync(string size)
        {
            var (sides, scale) = (size.Split('x').Select(int.Parse).ToArray(), root.XamlRoot.RasterizationScale);
            window.AppWindow.Resize(new((int)(sides[0] * scale), (int)(sides[1] * scale)));
            await Task.Delay(500);
        }
    }

    private static async Task RunAsync(MainWindow window, FrameworkElement root, string[] step)
    {
        switch (step[0])
        {
            case "go":
                window.Go(step[1]);
                await Task.Delay(700);
                break;
            case "month":
                AppServices.Month = Ledger.YearMonth.Parse(step[1]);
                break;
            case "theme":
                AppServices.Workspace.SetLocal("theme", step[1]);
                window.ApplyTheme();
                break;
            case "size":
                var size = step[1].Split('x').Select(int.Parse).ToArray();
                var scale = root.XamlRoot.RasterizationScale;
                window.AppWindow.Resize(new((int)(size[0] * scale), (int)(size[1] * scale)));
                await Task.Delay(500);
                break;
            case "wait":
                await Task.Delay(int.Parse(step[1]));
                break;
            case "do":
                if (window.CurrentPage is IDebugSteps page)
                    await page.DebugStepAsync(step[1]);
                await Task.Delay(600);
                break;
            case "type":
                // In the page's search box, and on with the next step at once.
                if (Search(root) is { } search)
                    search.Text = step[1];
                break;
            case "clear":
                // The X in the page's search box, without a click into the box first, and after the box hid it, as it does when the mouse comes over it.
                if (Search(root) is { } hiding)
                    VisualStateManager.GoToState(Inside<Microsoft.UI.Xaml.Controls.TextBox>(hiding).First(), "ButtonCollapsed", false);
                if (Search(root) is { } filled && Inside<Microsoft.UI.Xaml.Controls.Button>(filled).First(b => b.Name == "DeleteButton") is { Visibility: Visibility.Visible } x)
                    ((Microsoft.UI.Xaml.Automation.Provider.IInvokeProvider)new Microsoft.UI.Xaml.Automation.Peers.ButtonAutomationPeer(x)).Invoke();
                break;
            case "png":
                await SaveAsync(root, step[1]);
                break;
            case "hover":
                // The first button called so, as it looks with the mouse over it.
                if (Called(root, step[1]) is { } hovered)
                    VisualStateManager.GoToState(hovered, "PointerOver", false);
                break;
            case "press":
                // The first button called so, also one in a dialog.
                if (VisualTreeHelper.GetOpenPopupsForXamlRoot(root.XamlRoot).SelectMany(p => Inside<Microsoft.UI.Xaml.Controls.RadioButton>(p.Child)).FirstOrDefault(r => (r.Content as string ?? (r.Content as Controls.TagLabel)?.Text) == step[1]) is { } choice)
                    choice.IsChecked = true;
                else if (Called(root, step[1]) is { } pressed)
                    new Microsoft.UI.Xaml.Automation.Peers.ButtonAutomationPeer(pressed).Invoke();
                else if (VisualTreeHelper.GetOpenPopupsForXamlRoot(root.XamlRoot).SelectMany(p => Inside<Microsoft.UI.Xaml.Controls.HyperlinkButton>(p.Child)).FirstOrDefault(l => l.Content as string == step[1]) is { } link)
                    new Microsoft.UI.Xaml.Automation.Peers.HyperlinkButtonAutomationPeer(link).Invoke();
                await Task.Delay(300);
                break;
            case "file":
                // In the details that are open.
                Views.DetailsDialog.TryFile?.Invoke(Ledger.CategoryTree.SeedId([.. step[1].Split('/')]));
                await Task.Delay(400);
                break;
            case "pick":
                // In "Add a transaction".
                Views.ByHandDialogs.TryPick?.Invoke(Ledger.CategoryTree.SeedId([.. step[1].Split('/')]));
                await Task.Delay(400);
                break;
            case "fill":
                // "fill Eggs|6.00": the boxes of the open dialog, from the top.
                foreach (var (box, text) in VisualTreeHelper.GetOpenPopupsForXamlRoot(root.XamlRoot).SelectMany(p => Inside<Microsoft.UI.Xaml.Controls.TextBox>(p.Child)).Zip(step[1].Split('|')))
                    box.Text = text;
                await Task.Delay(300);
                break;
            case "choose":
                // In the first list to choose from of a dialog.
                if (VisualTreeHelper.GetOpenPopupsForXamlRoot(root.XamlRoot).SelectMany(p => Inside<Microsoft.UI.Xaml.Controls.ComboBox>(p.Child)).FirstOrDefault() is { } list)
                    list.SelectedIndex = int.Parse(step[1], System.Globalization.CultureInfo.InvariantCulture);
                await Task.Delay(400);
                break;
            case "cut":
                // The tooltip of the first text that starts so, if it has one.
                if (VisualTreeHelper.GetOpenPopupsForXamlRoot(root.XamlRoot).Select(p => (DependencyObject)p.Child).Append(root).SelectMany(Inside<Microsoft.UI.Xaml.Controls.TextBlock>).FirstOrDefault(t => t.Text.StartsWith(step[1], StringComparison.Ordinal) && t.ActualWidth > 0) is { } cut)
                    await File.AppendAllTextAsync(Path.Combine(AppServices.DataFolder, "errors.txt"), $"{step[1]}: {Controls.WholeText.Debug(cut)}{Environment.NewLine}");
                await Task.Delay(300);
                break;
            case "secret":
                // In every passphrase box of the open dialog.
                foreach (var box in VisualTreeHelper.GetOpenPopupsForXamlRoot(root.XamlRoot).SelectMany(p => Inside<Microsoft.UI.Xaml.Controls.PasswordBox>(p.Child)))
                    box.Password = step[1];
                break;
            case "lockafter":
                AppLock.After = int.Parse(step[1]);
                break;
            case "lock" when step.Length > 1:
                // What Windows says when the user locks it.
                PostMessage(window.Handle, 0x02B1, 7, 0);
                break;
            case "lock":
                AppLock.Lock();
                await Task.Delay(700);
                break;
            case "undo":
                window.Undo();
                await Task.Delay(700);
                break;
            case "back":
                window.GoBack();
                await Task.Delay(700);
                break;
            case "forward":
                window.GoForward();
                await Task.Delay(700);
                break;
            case "finish":
                window.FinishFirstRun();
                break;
            case "click":
                // The seed, for how many seconds, and the folder with statements to import.
                var click = step[1].Split(' ', 3);
                await new ClickTest(window, int.Parse(click[0]), click[2]).RunAsync(TimeSpan.FromSeconds(int.Parse(click[1])));
                break;
            case "throw":
                // As a click that fails: outside this method, which would catch it.
                window.DispatcherQueue.TryEnqueue(async () =>
                {
                    await Task.Yield();
                    throw new InvalidOperationException("QUIBBLE 12.34");
                });
                await Task.Delay(700);
                break;
            case "throwevent":
                // In an event of WinUI's own.
                var probe = new Microsoft.UI.Xaml.Controls.Grid();
                probe.Loaded += (_, _) => throw new InvalidOperationException("QUIBBLE 12.34");
                ((Microsoft.UI.Xaml.Controls.Grid)root).Children.Add(probe);
                await Task.Delay(700);
                break;
            case "throwqueue":
                window.DispatcherQueue.Later(() => throw new InvalidOperationException("QUIBBLE 12.34"));
                await Task.Delay(700);
                break;
            case "crash":
                // In native code, where nothing can catch it: the same memory is freed twice.
                unsafe
                {
                    var memory = System.Runtime.InteropServices.NativeMemory.Alloc(64);
                    System.Runtime.InteropServices.NativeMemory.Free(memory);
                    System.Runtime.InteropServices.NativeMemory.Free(memory);
                }
                break;
            case "report":
                _ = Views.ProblemDialogs.ReportAsync();
                await Task.Delay(1500);
                break;
            case "quit":
                // As the user closes it: Close alone doesn't say that the window is closing.
                SendMessage(window.Handle, 0x0010, 0, 0);
                break;
        }
    }

    private static Microsoft.UI.Xaml.Controls.AutoSuggestBox? Search(DependencyObject at) => at as Microsoft.UI.Xaml.Controls.AutoSuggestBox
        ?? Enumerable.Range(0, VisualTreeHelper.GetChildrenCount(at)).Select(i => Search(VisualTreeHelper.GetChild(at, i))).FirstOrDefault(b => b is not null);

    private static Microsoft.UI.Xaml.Controls.Button? Called(FrameworkElement root, string name) =>
        VisualTreeHelper.GetOpenPopupsForXamlRoot(root.XamlRoot).Select(p => (DependencyObject)p.Child).Append(root).SelectMany(Buttons)
            .FirstOrDefault(b => $"{Microsoft.UI.Xaml.Automation.AutomationProperties.GetName(b)}|{b.Content}".Contains(name, StringComparison.Ordinal));

    [System.Runtime.InteropServices.DllImport("user32.dll", EntryPoint = "PostMessageW")]
    private static extern bool PostMessage(nint window, uint message, nint wParam, nint lParam);

    private static IEnumerable<T> Inside<T>(DependencyObject at) => Enumerable.Range(0, VisualTreeHelper.GetChildrenCount(at)).Select(i => VisualTreeHelper.GetChild(at, i))
        .SelectMany(c => c is T found ? [found] : Inside<T>(c));

    private static IEnumerable<Microsoft.UI.Xaml.Controls.Button> Buttons(DependencyObject at) => Enumerable.Range(0, VisualTreeHelper.GetChildrenCount(at)).Select(i => VisualTreeHelper.GetChild(at, i))
        .SelectMany(c => c is Microsoft.UI.Xaml.Controls.Button button ? [button] : Buttons(c));

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern nint SendMessage(IntPtr window, uint message, nint wParam, nint lParam);

    private static async Task SaveAsync(FrameworkElement root, string path)
    {
        // Open flyouts and dialogs are drawn apart from the page, so each is laid over it.
        var layers = new List<(FrameworkElement Element, double X, double Y)> { (root, 0, 0) };
        // The smoke behind a dialog comes after the dialog here, so layers go by size: widest first.
        foreach (var popup in VisualTreeHelper.GetOpenPopupsForXamlRoot(root.XamlRoot))
        {
            if (popup.Child is FrameworkElement { ActualWidth: > 0 } child)
            {
                var at = child.TransformToVisual(null).TransformPoint(default);
                layers.Add((child, at.X, at.Y));
            }
        }
        // A bitmap is cropped to what is drawn, so the window's empty edges need something to draw.
        ((Microsoft.UI.Xaml.Controls.Panel)root).Background ??= new SolidColorBrush(Microsoft.UI.Colors.Transparent) { Opacity = 1, Color = Windows.UI.Color.FromArgb(1, 128, 128, 128) };
        root.UpdateLayout();
        layers = [layers[0], .. layers.Skip(1).OrderByDescending(l => l.Element.ActualWidth * l.Element.ActualHeight)];
        byte[]? canvas = null;
        var (width, height) = (0, 0);
        foreach (var (element, x, y) in layers)
        {
            var bitmap = new RenderTargetBitmap();
            await bitmap.RenderAsync(element);
            // Nothing comes of a flyout itself, but what is in it can be drawn.
            if (bitmap.PixelWidth == 0 && VisualTreeHelper.GetChildrenCount(element) > 0)
                await bitmap.RenderAsync((UIElement)VisualTreeHelper.GetChild(element, 0));
            var pixels = (await bitmap.GetPixelsAsync()).ToArray();
            if (canvas is null)
            {
                (width, height) = (bitmap.PixelWidth, bitmap.PixelHeight);
                // Mica isn't drawn into a bitmap: a plain window color stands in for it.
                var back = root.ActualTheme == ElementTheme.Dark ? (byte)0x20 : (byte)0xF3;
                canvas = new byte[width * height * 4];
                Array.Fill(canvas, back);
                for (var i = 3; i < canvas.Length; i += 4)
                    canvas[i] = 255;
            }
            var scale = root.XamlRoot.RasterizationScale;
            Blend(canvas, width, height, pixels, bitmap.PixelWidth, bitmap.PixelHeight, (int)(x * scale), (int)(y * scale));
        }
        using var stream = new InMemoryRandomAccessStream();
        var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId, stream);
        encoder.SetPixelData(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Ignore, (uint)width, (uint)height, 96, 96, canvas!);
        await encoder.FlushAsync();
        using var file = File.Create(path);
        await stream.AsStreamForRead().CopyToAsync(file);
    }

    // Premultiplied BGRA over an opaque canvas.
    private static void Blend(byte[] canvas, int width, int height, byte[] layer, int layerWidth, int layerHeight, int left, int top)
    {
        for (var y = Math.Max(0, -top); y < layerHeight && y + top < height; y++)
        {
            for (var x = Math.Max(0, -left); x < layerWidth && x + left < width; x++)
            {
                var from = (y * layerWidth + x) * 4;
                var to = ((y + top) * width + x + left) * 4;
                var rest = 255 - layer[from + 3];
                for (var c = 0; c < 3; c++)
                    canvas[to + c] = (byte)Math.Min(255, layer[from + c] + canvas[to + c] * rest / 255);
            }
        }
    }
}

/// <summary>A page with states worth a screenshot.</summary>
internal interface IDebugSteps
{
    Task DebugStepAsync(string step);
}
#endif
