using Shofli.Rendering;
using Shofli.Ui;
using Shofli.Watching;

namespace Shofli;

internal static partial class ShofliApp
{
    private static async Task<int> LibraryCommandAsync(AppOptions options, IWatchService service, CancellationToken token)
    {
        if (options.Job == Job.Resume)
        {
            var resumed = await WatchLibrary.ResumeAsync(options.Url!, token);
            return await PrintPlainResultAsync(resumed, options with { FollowUp = options.FollowUp ?? options.Question }, service, token);
        }
        var entries = await WatchLibrary.FindAsync(options.Other, token);
        if (options.Json) Console.WriteLine(System.Text.Json.JsonSerializer.Serialize(entries));
        else if (entries.Count == 0) Console.WriteLine("No saved watches matched.");
        else foreach (var entry in entries)
            Console.WriteLine(DisplayText.Sanitize($"{entry.Id}  {entry.Title}  {(entry.Seconds is { } t ? Time.Stamp(t) : "")}  {DisplayText.Truncate(entry.Excerpt, 120)}"));
        return 0;
    }

    private static async Task<int> PrintPlainResultAsync(WatchResult result, AppOptions options, IWatchService service, CancellationToken token)
    {
        static Task<bool> Confirm(ReviewProposal plan, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            Console.Error.WriteLine(DisplayText.Sanitize($"Another look? {plan.Title} · {plan.Action} at {plan.Times}: {plan.Reason}"));
            if (Console.IsInputRedirected) return Task.FromResult(false);
            Console.Error.Write("Allow this once? [y/N] ");
            return Task.FromResult(Console.ReadLine()?.Trim().Equals("y", StringComparison.OrdinalIgnoreCase) == true);
        }
        if (options.FollowUp is { Length: > 0 } question)
        {
            if (options.Job == Job.Resume && service.Account is { } account) await CopilotHost.RequireSignInAsync(account, token);
            result = await AskAsync(service, result, question, options, Confirm, a => Console.Error.WriteLine(DisplayText.Sanitize(a.Text)), token);
        }
        else if (options.Job == Job.Resume && options.Output is not null)
            result = result with { ReportPath = await ReportWriter.SaveAsync(result, options.Output, token) };
        Console.WriteLine(options.Json ? ReportWriter.Json(result) : ReportWriter.Markdown(result));
        if (result.HistoryId is not null) Console.Error.WriteLine($"resume with shofli resume {result.HistoryId}");
        if (result.ReportPath is { } path) Console.Error.WriteLine($"report saved to {DisplayText.Sanitize(path)}");
        return 0;
    }

    internal static async Task<WatchResult> AskAsync(IWatchService service, WatchResult result, string question, AppOptions options,
        ConfirmReview confirm, Action<AnalystActivity> activity, CancellationToken token)
    {
        if (service.IsDemo)
        {
            var reply = new ConversationTurn(question, "Demo answer: steam pressure breaks the hull at about 180 °C (5:11).", "demo", []);
            return result with { Conversation = [.. result.Conversation, reply] };
        }
        var settings = result.Settings with { Revisit = options.Settings.Revisit, SaveHistory = result.Settings.SaveHistory && options.Settings.SaveHistory,
            Language = options.Settings.Language == "auto" ? result.Settings.Language : options.Settings.Language,
            Style = options.Settings.Style == "classic" ? result.Settings.Style : options.Settings.Style };
        var replay = service.Replay(Request(options with { Settings = settings }, result.Source, question).Replay);
        await using var analyst = service.Analyst(options.Model, options.Effort);
        var answered = await FollowUp.AskAsync(result, question, replay, analyst, confirm, activity, token);
        token.ThrowIfCancellationRequested();
        return await WatchLibrary.FinishAsync(answered with { Settings = settings }, options.Output, token);
    }

    internal static IWatchPipeline Pipeline(IWatchService service, WatchRequest request, string model, string effort) =>
        request.Job is Job.Compare or Job.Playlist or Job.Channel ? new CollectionPipeline(request, service, model, effort) : service.Create(request, model, effort);
}
