using System.Diagnostics;
using System.Text;
using Microsoft.AI.Foundry.Local;

namespace AiSpeedTest;

/// <summary>Asks the model with version 2 of Foundry Local.</summary>
internal static class Conversation
{
    public static ChatSession Start(IModel model)
    {
        var session = new ChatSession(model);
        session.SetOptions(new RequestOptions { Search = new SearchOptions { Temperature = 0, DoSample = false, MaxOutputTokens = 80 } });
        session.SetStreaming(true);
        return session;
    }

    /// <summary>In a conversation of its own, so the whole prompt is read.</summary>
    public static async Task<Answer> AskAnewAsync(IModel model, string system, string prompt)
    {
        using var session = Start(model);
        return await AskAsync(session, system, prompt);
    }

    /// <summary>Goes on after what the session has read, and takes the question back again. One turn has to be there: undoing all of them throws away what was read.</summary>
    public static async Task<Answer> AskAndUndoAsync(ChatSession session, string prompt)
    {
        var answer = await AskAsync(session, null, prompt);
        session.UndoTurns(1);
        return answer;
    }

    public static async Task<Answer> AskAsync(ChatSession session, string? system, string prompt)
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
}
