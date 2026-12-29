using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using AiSpeedTest;
using Microsoft.AI.Foundry.Local;
using Microsoft.Extensions.Logging.Abstractions;

Console.OutputEncoding = Encoding.UTF8;
return args is ["--way", var chosen] ? await WayAsync(chosen) : await AllAsync();

// Each way in a process of its own, as a crash in native code can't be caught and may not end the others.
static async Task<int> AllAsync()
{
    if (!OperatingSystem.IsWindows())
    {
        Console.WriteLine("This test is for Windows.");
        return 1;
    }
    Console.WriteLine("Close Offworld Budget first, and leave the PC alone while this runs: both change the times.");
    Console.WriteLine($"Everything is downloaded to {Measure.Folder}");
    var results = new List<string>();
    var folder = Path.GetDirectoryName(ProjectFile())!;
    var system = RuntimeInformation.ProcessArchitecture == Architecture.Arm64 ? "win-arm64" : "win-x64";
    await StartAsync("1. As the app does it today", "dotnet", ["run", "-c", "Release", "-r", system, "--project", Path.Combine(folder, "Today")]);
    await StartAsync("2. Version 2, whole prompt each time", Environment.ProcessPath!, ["--way", "whole"]);
    await StartAsync("3. Version 2, fixed part read once", Environment.ProcessPath!, ["--way", "kept"]);
    await StartAsync("4. NPU, whole prompt each time", Environment.ProcessPath!, ["--way", "npu"]);
    await StartAsync("5. NPU, fixed part read once", Environment.ProcessPath!, ["--way", "npu-kept"]);

    Console.WriteLine();
    Console.WriteLine($"{"",-38} {"Per payment",-12} {"First word",-11} {"Right",-8} Same answer again");
    foreach (var cells in results.Select(r => r[Measure.Result.Length..].Split('|')))
        Console.WriteLine(cells.Length < 5 ? $"{cells[0],-38} {cells[1]}" : $"{cells[0],-38} {cells[1],-12} {cells[2],-11} {cells[3],-8} {cells[4]}");
    Console.WriteLine();
    Console.WriteLine($"To free the space afterwards, delete {Measure.Folder}");
    return 0;

    async Task StartAsync(string way, string program, string[] arguments)
    {
        Console.WriteLine();
        Console.WriteLine(way);
        var start = new ProcessStartInfo(program) { RedirectStandardOutput = true, StandardOutputEncoding = Encoding.UTF8 };
        foreach (var argument in arguments)
            start.ArgumentList.Add(argument);
        using var process = Process.Start(start)!;
        string? result = null;
        // By character, so that a download's progress is shown while it goes on.
        var line = new StringBuilder();
        var buffer = new char[256];
        while (await process.StandardOutput.ReadAsync(buffer) is > 0 and var count)
        {
            foreach (var c in buffer.AsSpan(0, count))
            {
                line.Append(c);
                if (c is not ('\n' or '\r'))
                    continue;
                Flush();
            }
        }
        Flush();
        await process.WaitForExitAsync();
        results.Add(result ?? $"{Measure.Result}{way}|failed: it stopped with code 0x{process.ExitCode:X8}");

        void Flush()
        {
            var text = line.ToString();
            line.Clear();
            if (text.StartsWith(Measure.Result, StringComparison.Ordinal))
                result = text.TrimEnd();
            else
                Console.Write(text);
        }
    }
}

static async Task<int> WayAsync(string chosen)
{
    var isNpu = chosen.StartsWith("npu", StringComparison.Ordinal);
    var isKept = chosen.EndsWith("kept", StringComparison.Ordinal);
    var way = (isNpu ? isKept ? "5. NPU" : "4. NPU" : isKept ? "3. Version 2" : "2. Version 2") + (isKept ? ", fixed part read once" : ", whole prompt each time");
    try
    {
        var questions = new Questions();
        await FoundryLocalManager.CreateAsync(new Configuration
        {
            AppName = "OffworldBudgetSpeedTest",
            AppDataDir = Path.Combine(Measure.Folder, "v2"),
            ModelCacheDir = Path.Combine(Measure.Folder, "models"),
            LogsDir = Path.Combine(Measure.Folder, "v2", "logs"),
            LogLevel = Microsoft.AI.Foundry.Local.LogLevel.Warning,
            DisableNonessentialTelemetry = true,
        }, NullLogger.Instance);
        var manager = FoundryLocalManager.Instance;
        var provider = isNpu ? "QNNExecutionProvider" : "WebGpuExecutionProvider";
        var offered = manager.DiscoverEps().Select(e => e.Name).ToList();
        // Not the end yet when it isn't offered: it can also be built in. Without it, loading the model fails and says so.
        if (!offered.Contains(provider))
            Console.WriteLine($"  {provider} isn't offered on this PC, only: {string.Join(", ", offered)}");
        else if (await manager.DownloadAndRegisterEpsAsync([provider]) is { Success: false } support)
            throw new InvalidOperationException($"{provider} didn't start: {support.Status}");
        var model = await (await manager.GetCatalogAsync()).GetModelAsync("phi-3.5-mini") ?? throw new InvalidOperationException("the model isn't in the catalog");
        var variant = model.Variants.FirstOrDefault(v => isNpu ? v.Info.Runtime?.DeviceType == DeviceType.NPU : v.Id.Contains("generic-gpu", StringComparison.OrdinalIgnoreCase))
            ?? throw new InvalidOperationException($"no version for {provider}, only {string.Join(", ", model.Variants.Select(v => v.Id))}");
        Console.WriteLine($"  {variant.Id}, {variant.Info.FileSizeMb} MB, context {variant.Info.ContextLength}");
        var progress = Measure.Progress("Download");
        await variant.DownloadAsync(p => progress(p));
        await variant.LoadAsync();

        if (isKept)
        {
            // The first question and its answer stay, as undoing every turn throws away what was read.
            using var session = NewSession(variant);
            await Measure.RunAsync(way, questions, () => AskAsync(session, questions.System, questions.WarmUp), async prompt =>
            {
                var answer = await AskAsync(session, null, prompt);
                session.UndoTurns(1);
                return answer;
            });
        }
        else
        {
            async Task<Answer> Ask(string prompt)
            {
                using var session = NewSession(variant);
                return await AskAsync(session, questions.System, prompt);
            }
            await Measure.RunAsync(way, questions, () => Ask(questions.WarmUp), Ask);
        }
        return 0;
    }
    catch (Exception ex)
    {
        Measure.Failed(way, ex.Message);
        return 1;
    }
}

static ChatSession NewSession(IModel model)
{
    var session = new ChatSession(model);
    session.SetOptions(new RequestOptions { Search = new SearchOptions { Temperature = 0, DoSample = false, MaxOutputTokens = 80 } });
    return session;
}

static async Task<Answer> AskAsync(ChatSession session, string? system, string prompt)
{
    using var request = new Request();
    if (system is not null)
        request.AddItem(MessageItem.System(system));
    request.AddItem(MessageItem.User(prompt));
    var clock = Stopwatch.StartNew();
    TimeSpan? first = null;
    var text = new StringBuilder();
    await using var stream = session.ProcessStreamingRequestAsync(request);
    await foreach (var item in stream)
    {
        if (item is not TextItem { Text.Length: > 0 } word)
            continue;
        first ??= clock.Elapsed;
        text.Append(word.Text);
    }
    using var response = await stream.FinalResponse;
    var usage = response.GetUsage();
    return new Answer(text.ToString(), first ?? clock.Elapsed, $"  [{usage.PromptTokens} + {usage.CompletionTokens} tokens]");
}

static string ProjectFile([System.Runtime.CompilerServices.CallerFilePath] string path = "") => path;
