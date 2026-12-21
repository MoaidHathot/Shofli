using System.Globalization;
using System.Text;
using Microsoft.Copilot;

namespace Shofli.Watching;

internal sealed record ModelInfo(string Id, string Name, IReadOnlyList<string> Efforts, string? DefaultEffort, bool Vision);

// One Copilot runtime per process, shared by the model picker and the analyst.
internal sealed partial class CopilotHost : IAsyncDisposable, ICopilotAccount
{
    private static readonly string[] EffortOrder = ["none", "low", "medium", "high", "xhigh", "max"];
    private readonly SemaphoreSlim gate = new(1, 1);
    private CopilotClient? client;
    private IReadOnlyList<ModelInfo>? models;

    public async Task<CopilotClient> ClientAsync(CancellationToken cancellationToken)
    {
        await gate.WaitAsync(cancellationToken);
        try
        {
            if (client is not null)
                return client;
            // A spawned runtime keeps its console output away from the full-screen UI, and Empty
            // mode means the model gets no ambient coding-agent tools: it only reads and writes.
            // Empty mode needs an explicit home; the user's own Copilot home carries their sign-in.
            var created = new CopilotClient(new CopilotClientOptions
            {
                Mode = CopilotClientMode.Empty,
                Runtime = RuntimeConnection.ForSpawnedStdio(baseDirectory: Home()),
                Observability = new ClientObservabilityOptions { LogLevel = CopilotLogLevel.None }
            });
            try
            {
                await created.StartAsync(cancellationToken);
            }
            catch
            {
                // A runtime that failed (or was too slow) to start must not outlive us.
                try { await created.DisposeAsync(); }
                catch (Exception ex) when (ex is not OutOfMemoryException) { }
                throw;
            }
            client = created;
            return client;
        }
        finally
        {
            gate.Release();
        }
    }

    public static string Home() =>
        NonEmpty(Environment.GetEnvironmentVariable("SHOFLI_COPILOT_HOME"))
        ?? NonEmpty(Environment.GetEnvironmentVariable("COPILOT_HOME"))
        ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".copilot");

    private static string? NonEmpty(string? value) => string.IsNullOrWhiteSpace(value) ? null : value;

    public async Task<IReadOnlyList<ModelInfo>> ModelsAsync(CancellationToken cancellationToken)
    {
        if (models is not null)
            return models;
        var connected = await ClientAsync(cancellationToken);
        var list = await connected.ListModelsAsync(cancellationToken);
        models = [.. list.Select(model => new ModelInfo(model.Id, string.IsNullOrWhiteSpace(model.Name) ? model.Id : model.Name,
            [.. model.SupportedReasoningEfforts ?? []], model.DefaultReasoningEffort,
            model.Capabilities?.Supports?.Vision == true))];
        return models;
    }

    // "gpt-6.3-astra", "GPT-6.3 Astra" and "gpt 6.3 astra" all mean the same model.
    public static ModelInfo? ResolveModel(string requested, IReadOnlyList<ModelInfo> available, out string? warning)
    {
        warning = null;
        var normalized = Normalize(requested);
        var match = available.FirstOrDefault(m => m.Id.Equals(requested, StringComparison.OrdinalIgnoreCase))
            ?? available.FirstOrDefault(m => Normalize(m.Id) == normalized || Normalize(m.Name) == normalized);
        if (match is not null)
            return match;
        var fallback = available.Where(m => m.Id.Contains("astra", StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(m => m.Id, StringComparer.OrdinalIgnoreCase).FirstOrDefault()
            ?? available.FirstOrDefault(m => m.Vision)
            ?? available.FirstOrDefault();
        if (fallback is not null)
            warning = $"Model '{requested}' isn't available to you; using {fallback.Name} ({fallback.Id}).";
        return fallback;
    }

    // The requested effort if supported; otherwise the closest lower one the model offers.
    public static string? ResolveEffort(string requested, ModelInfo? model, out string? warning)
    {
        warning = null;
        if (model is null || model.Efforts.Count == 0)
            return null;
        if (model.Efforts.Contains(requested, StringComparer.OrdinalIgnoreCase))
            return requested.ToLowerInvariant();
        var wanted = Array.IndexOf(EffortOrder, requested.ToLowerInvariant());
        var best = model.Efforts.Select(effort => (effort, rank: Array.IndexOf(EffortOrder, effort.ToLowerInvariant())))
            .Where(item => item.rank >= 0 && (wanted < 0 || item.rank <= wanted))
            .OrderByDescending(item => item.rank).Select(item => item.effort).FirstOrDefault()
            ?? model.DefaultEffort ?? model.Efforts[0];
        warning = $"{model.Name} doesn't do '{requested}' reasoning; using '{best}'.";
        return best;
    }

    public static IReadOnlyList<string> Efforts => EffortOrder;

    private static string Normalize(string value) =>
        new([.. value.ToLowerInvariant().Replace(' ', '-').Replace('_', '-').Where(ch => char.IsLetterOrDigit(ch) || ch is '-' or '.')]);

    public async ValueTask DisposeAsync()
    {
        if (client is not null)
        {
            try { await client.DisposeAsync(); }
            catch (Exception ex) when (ex is IOException or InvalidOperationException or ObjectDisposedException) { }
        }
        gate.Dispose();
    }
}

internal sealed class CopilotAnalyst(CopilotHost host, string model, string effort) : IAnalyst
{
    private readonly string requestedModel = model;
    private readonly string requestedEffort = effort;
    private readonly StringBuilder reasoning = new();
    private CopilotSession? session;
    private IDisposable? subscription;
    private Action<AnalystActivity>? activity;
    private DateTime lastThought = DateTime.MinValue;
    private int drafted;
    private string? lastError;

    public string Model { get; private set; } = model;
    public string ReasoningEffort { get; private set; } = effort;
    public bool SupportsVision { get; private set; } = true;
    public IAnalyst Fork() => new CopilotAnalyst(host, requestedModel, requestedEffort);

    public async Task<IReadOnlyList<string>> StartAsync(CancellationToken cancellationToken)
    {
        var warnings = new List<string>();
        var client = await host.ClientAsync(cancellationToken);
        var models = await host.ModelsAsync(cancellationToken);
        var model = CopilotHost.ResolveModel(requestedModel, models, out var modelWarning);
        if (modelWarning is not null) warnings.Add(modelWarning);
        Model = model?.Id ?? requestedModel;
        var effort = CopilotHost.ResolveEffort(requestedEffort, model, out var effortWarning);
        if (effortWarning is not null) warnings.Add(effortWarning);
        ReasoningEffort = effort ?? "default";
        SupportsVision = model?.Vision != false;
        if (!SupportsVision)
            warnings.Add($"{model?.Name ?? Model} can't see images, so it will judge from the transcript only.");

        var options = new CreateSessionOptions
        {
            Model = Model,
            SystemMessage = new SystemMessageConfig { Mode = SystemMessageMode.Append, Content = AnalystPrompts.Persona },
            Tools = { AvailableTools = [] },
            Events = { Streaming = true },
            Permissions = { OnRequest = PermissionHandler.ApproveAll }
        };
        if (effort is not null)
        {
            options.Inference.ReasoningEffort = effort;
            options.Inference.ReasoningSummary = ReasoningSummary.Concise;
        }
        session = await client.CreateSessionAsync(options, cancellationToken);
        subscription = session.On<SessionEvent>(OnEvent);
        return warnings;
    }

    public async Task<string> AskAsync(string prompt, IReadOnlyList<string> images, Action<AnalystActivity> onActivity,
        CancellationToken cancellationToken)
    {
        if (session is null)
            throw new InvalidOperationException("The analyst session was not started.");
        activity = onActivity;
        drafted = 0;
        lastError = null;
        var message = new MessageOptions { Prompt = prompt };
        var attachments = images.Where(File.Exists)
            .Select(path => (Attachment)new AttachmentFile { Path = path, DisplayName = Path.GetFileName(path) }).ToList();
        if (SupportsVision && attachments.Count > 0)
            message.Attachments = attachments;
        try
        {
            var reply = await session.SendAndWaitAsync(message, TimeSpan.FromMinutes(20), cancellationToken);
            var content = reply?.Data.Content;
            if (string.IsNullOrWhiteSpace(content))
                throw new WatchException("The model went quiet on me.", lastError);
            return content;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // Cancelling only stops waiting; aborting stops the model's turn.
            try { await session.AbortAsync(CancellationToken.None); }
            catch (Exception ex) when (ex is not OutOfMemoryException) { }
            throw;
        }
        catch (TimeoutException)
        {
            try { await session.AbortAsync(CancellationToken.None); }
            catch (Exception ex) when (ex is not OutOfMemoryException) { }
            throw new WatchException("The model took longer than 20 minutes and I gave up.", "Try a lower --reasoning effort.");
        }
    }

    private void OnEvent(SessionEvent sessionEvent)
    {
        switch (sessionEvent)
        {
            case AssistantReasoningDeltaEvent delta when delta.Data.DeltaContent is { } text:
                lock (reasoning)
                {
                    reasoning.Append(text);
                    if (DateTime.UtcNow - lastThought > TimeSpan.FromMilliseconds(700) && LastThought() is { } thought)
                    {
                        lastThought = DateTime.UtcNow;
                        activity?.Invoke(new AnalystActivity(thought, Thinking: true));
                    }
                }
                break;
            case AssistantMessageDeltaEvent message when message.Data.DeltaContent is { } text:
                var before = drafted / 600;
                drafted += text.Length;
                if (drafted / 600 > before)
                    activity?.Invoke(new AnalystActivity($"drafting... {drafted:N0} characters so far"));
                break;
            case AssistantUsageEvent usage:
                activity?.Invoke(new AnalystActivity(string.Create(CultureInfo.InvariantCulture,
                    $"{usage.Data.Model}: {usage.Data.InputTokens:N0} tokens in, {usage.Data.OutputTokens:N0} out ({usage.Data.ReasoningTokens:N0} reasoning)")));
                break;
            case SessionErrorEvent error:
                lastError = error.Data.Message;
                activity?.Invoke(new AnalystActivity($"hiccup: {error.Data.Message}"));
                break;
        }
    }

    // The newest complete sentence of the reasoning summary, for the "thinking" ticker.
    private string? LastThought()
    {
        var text = reasoning.ToString();
        var lines = text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        for (var i = lines.Length - 1; i >= 0; i--)
        {
            var line = lines[i].Trim('*', '#', ' ', '-');
            if (line.Length >= 12)
                return line.Length > 160 ? line[..157] + "..." : line;
        }
        return null;
    }

    public async ValueTask DisposeAsync()
    {
        subscription?.Dispose();
        if (session is null)
            return;
        var id = session.SessionId;
        try
        {
            await session.DisposeAsync();
            // Shofli's sessions are throwaway; don't leave them in the user's Copilot history.
            var client = await host.ClientAsync(CancellationToken.None);
            await client.DeleteSessionAsync(id);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException) { }
    }
}
