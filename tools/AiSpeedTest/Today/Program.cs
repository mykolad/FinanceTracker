using System.Diagnostics;
using System.Text;
using AiSpeedTest;
using Betalgo.Ranul.OpenAI.ObjectModels.RequestModels;
using Microsoft.AI.Foundry.Local;
using Microsoft.Extensions.Logging.Abstractions;

var way = "1. As the app does it today";
Console.OutputEncoding = Encoding.UTF8;
try
{
    var questions = new Questions();
    await FoundryLocalManager.CreateAsync(new Configuration
    {
        AppName = "OffworldBudgetSpeedTest",
        AppDataDir = Path.Combine(Measure.Folder, "v1"),
        ModelCacheDir = Path.Combine(Measure.Folder, "models"),
        LogsDir = Path.Combine(Measure.Folder, "v1", "logs"),
        LogLevel = Microsoft.AI.Foundry.Local.LogLevel.Warning,
    }, NullLogger.Instance);
    var manager = FoundryLocalManager.Instance;
    var support = await manager.DownloadAndRegisterEpsAsync(["WebGpuExecutionProvider"]);
    if (!support.Success)
        throw new InvalidOperationException($"no support for the graphics chip: {support.Status}");
    var model = await (await manager.GetCatalogAsync()).GetModelAsync("phi-3.5-mini") ?? throw new InvalidOperationException("the model isn't in the catalog");
    var chat = await LoadAsync("generic-gpu");
    try
    {
        await AskAsync("Answer in one word.", "Say yes.");
    }
    catch (Exception ex)
    {
        // The app itself doesn't do this yet: it stops with the error.
        Console.WriteLine($"  The graphics card can't run it, so this goes on with the processor: {Measure.Short(ex.Message)}");
        await model.UnloadAsync();
        way += Measure.OnProcessor;
        chat = await LoadAsync("generic-cpu");
    }

    async Task<OpenAIChatClient> LoadAsync(string version)
    {
        model.SelectVariant(model.Variants.First(v => v.Id.Contains(version, StringComparison.OrdinalIgnoreCase)));
        Console.WriteLine($"  {model.Id}");
        var progress = Measure.Progress("Download");
        await model.DownloadAsync(p => progress(p));
        await model.LoadAsync();
        var client = await model.GetChatClientAsync();
        client.Settings.Temperature = 0;
        client.Settings.MaxTokens = 80;
        return client;
    }

    async Task<Answer> AskAsync(string system, string prompt)
    {
        var clock = Stopwatch.StartNew();
        TimeSpan? first = null;
        var text = new StringBuilder();
        await foreach (var part in chat.CompleteChatStreamingAsync([new ChatMessage { Role = "system", Content = system }, new ChatMessage { Role = "user", Content = prompt }], CancellationToken.None))
        {
            if (part.Choices?.FirstOrDefault()?.Message?.Content is not { Length: > 0 } word)
                continue;
            first ??= clock.Elapsed;
            text.Append(word);
        }
        return new Answer(text.ToString(), first ?? clock.Elapsed);
    }

    await Measure.RunAsync(way, questions, () => AskAsync(questions.System, questions.WarmUp), prompt => AskAsync(questions.System, prompt));
}
catch (Exception ex)
{
    Measure.Failed(way, ex.Message);
}
