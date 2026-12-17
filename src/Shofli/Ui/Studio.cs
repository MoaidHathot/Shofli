using System.Collections.Concurrent;
using Shofli.Imaging;
using Shofli.Rendering;
using Shofli.Terminal;
using Shofli.Watching;

namespace Shofli.Ui;

internal enum Panel { Closed, Actions, Settings, Ask, Revisit, Transcript, Frames, Evidence, History, Export, Doctor }

internal sealed partial class ShofliUi
{
    private Panel panel;
    private int selected, sourceIndex, visibleRows = 8, chatScroll;
    private bool focusedOnly;
    private readonly TextField entry = new(4096);
    private readonly ConcurrentQueue<Action> updates = new();
    private CancellationTokenSource? worker;
    private Task? pending;
    private string? working, panelMessage, questionInFlight, startupQuestion;
    private IReadOnlyList<LibraryEntry> library = [];
    private IReadOnlyList<TranscriptSegment> cues = [];
    private IReadOnlyList<FrameRecord> frames = [];
    private IReadOnlyList<string> checks = [];
    private Task<RgbImage?>? loading;
    private RgbImage? still;
    private ReviewProposal? proposal;
    private TaskCompletionSource<bool>? permission;
    private WatchResult? ActiveVideo => Result?.Videos().ElementAtOrDefault(sourceIndex);
    private bool Typing => editing is not null || panel is Panel.Ask or Panel.History or Panel.Export or Panel.Transcript;
    private bool Busy => worker is not null;

    private void Work<T>(string label, Func<CancellationToken, Task<T>> task, Action<T> apply)
    {
        CancelWork();
        var owner = worker = new CancellationTokenSource();
        var token = owner.Token;
        working = label;
        panelMessage = null;
        pending = Task.Run(async () =>
        {
            try
            {
                var value = await task(token);
                updates.Enqueue(() => { if (worker == owner) { worker = null; working = null; apply(value); } });
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                updates.Enqueue(() =>
                {
                    if (worker != owner) return;
                    worker = null;
                    working = null;
                    panelMessage = DisplayText.Sanitize(ex.Message);
                    if (questionInFlight is not null) entry.Set(questionInFlight);
                    questionInFlight = null;
                });
            }
        });
    }

    private void CancelWork()
    {
        worker?.Cancel();
        worker = null;
        permission?.TrySetResult(false);
        permission = null;
        proposal = null;
        working = null;
        questionInFlight = null;
    }

    private void Open(Panel next, string? initial = null)
    {
        if (Busy) CancelWork();
        transition = null;
        state.Help = false;
        panel = next;
        panelMessage = null;
        editing = null;
        selected = chatScroll = evidenceScroll = 0;
        chatCache = null;
        entry.Set(initial, state.Time);
        if (next == Panel.Settings) settingsPage = 0;
        if (next == Panel.History) Find();
        if (next == Panel.Export) entry.Set(initial ?? "shofli.html");
        if (next == Panel.Transcript) FilterCues();
        if (next == Panel.Frames)
        {
            focusedOnly = ActiveVideo?.Evidence?.Frames.Any(f => f.Reason is not null) == true;
            FilterFrames();
        }
    }

    private void Find()
    {
        var query = entry.Text;
        Work("Checking my ticket stubs…", async token =>
        {
            if (query.Length > 0) await Task.Delay(180, token);
            return await WatchLibrary.FindAsync(query, token);
        }, rows => { library = rows; selected = 0; });
    }

    private void Resume(string id, LibraryEntry? match = null, string? export = null)
    {
        Work("Rewinding…", async token =>
        {
            var loaded = await WatchLibrary.ResumeAsync(id, token);
            if (export is not null) loaded = loaded with { ReportPath = await ReportWriter.SaveAsync(loaded, export, token) };
            return loaded;
        }, result =>
        {
            var o = state.Options;
            var job = result.Job;
            state.Options = o with { Job = job, Other = result.Sources.ElementAtOrDefault(1)?.Source.Original,
                Settings = result.Settings with { Revisit = o.Settings.Revisit, SaveHistory = o.Settings.SaveHistory,
                    Language = o.Settings.Language == "auto" ? result.Settings.Language : o.Settings.Language } };
            state.Url.Set(result.Source.Original);
            state.Question.Set(result.Question);
            state.Watch = new WatchView { Source = result.Source, Question = result.Question, StartedAt = state.Time };
            state.Watch.Apply(new VideoInfoEvent(result.Video), state.Time);
            state.Watch.Apply(new CompletedEvent(result), state.Time);
            state.Go(Screen.Results);
            state.SelectedMoment = 0;
            sourceIndex = match?.SourceIndex ?? 0;
            Open(Panel.Closed);
            if (match?.Seconds is { } seconds)
            {
                Open(Panel.Transcript);
                selected = NearestIndex(cues.Select(s => s.Start), seconds);
            }
            if (startupQuestion is not null) Ask(startupQuestion);
            else if (export is not null) state.Say("Saved · " + DisplayText.RedactHome(export));
        });
    }

    private void Ask(string question)
    {
        if (Result is not { } result || string.IsNullOrWhiteSpace(question)) return;
        startupQuestion = null;
        Open(Panel.Ask);
        var config = state.Options with { Model = state.Model, Effort = state.Effort };
        questionInFlight = question;
        Work("Checking my notes…", token => ShofliApp.AskAsync(service, result, question, config, ConfirmAsync,
            activity => updates.Enqueue(() => { if (!token.IsCancellationRequested && Busy) working = DisplayText.Sanitize(activity.Text); }), token), reply =>
        {
            state.Watch!.Apply(new CompletedEvent(reply), state.Time);
            sourceIndex = reply.Conversation.LastOrDefault()?.SourceIndex ?? 0;
            questionInFlight = null;
            chatScroll = 0;
        });
    }

    private Task<bool> ConfirmAsync(ReviewProposal plan, CancellationToken token)
    {
        var decision = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        updates.Enqueue(() =>
        {
            if (token.IsCancellationRequested) return;
            proposal = plan;
            permission = decision;
            panel = Panel.Revisit;
        });
        return decision.Task.WaitAsync(token);
    }

    private void Decide(bool yes)
    {
        permission?.TrySetResult(yes);
        permission = null;
        proposal = null;
        panel = Panel.Ask;
        working = yes ? "Back to the footage…" : "Sticking to my notes…";
    }

    private void Export()
    {
        if (Result is not { } result || entry.IsEmpty) return;
        var target = entry.Text.Trim();
        if (Path.GetExtension(target).ToLowerInvariant() is not (".md" or ".html" or ".htm" or ".json"))
        {
            panelMessage = "Use .html, .md or .json.";
            return;
        }
        Work("Wrapping this one to go…", token => ReportWriter.SaveAsync(result, target, token), path =>
        {
            Open(Panel.Closed);
            state.Say($"Saved · {DisplayText.RedactHome(path ?? target)}", 6);
        });
    }

    private void DoctorPanel()
    {
        Open(Panel.Doctor);
        var runner = new ReplayRunner(new ReplayOptions { Package = state.Options.Replay });
        Work("Checking the projector…", async token =>
        {
            var result = await runner.RunAsync(["doctor", "--output-format", "json"], null, token);
            using var doc = result.TryParseJson() ?? throw new InvalidOperationException("Couldn't run Replay doctor.");
            var lines = doc.RootElement.GetProperty("dependencies").EnumerateArray().Select(d =>
                $"{(d.TryGetProperty("isFound", out var ready) && ready.GetBoolean() ? "+" : "-")} {d.GetProperty("name").GetString()}  {(d.TryGetProperty("version", out var v) ? v.GetString() : "")}").ToList();
            lines.Insert(0, $"{runner.Options.Package} · Shofli {options.Version}");
            return lines;
        }, lines => checks = lines);
    }

    private void FilterCues()
    {
        var terms = entry.Text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        cues = ActiveVideo?.Evidence?.Transcript.Where(c => terms.All(term => c.Text.Contains(term, StringComparison.OrdinalIgnoreCase))).ToArray() ?? [];
        selected = 0;
    }

    private void FilterFrames()
    {
        frames = ActiveVideo?.Evidence?.Frames.Where(f => !focusedOnly || f.Reason is not null).ToArray() ?? [];
        selected = 0;
        LoadFrame();
    }

    private void LoadFrame()
    {
        still = null;
        loading = null;
        if (frames.ElementAtOrDefault(selected) is not { } frame) return;
        if (frame.Path.Length == 0 && service.IsDemo) still = DemoData.Paint(selected % 7, frame.Seconds);
        else loading = RgbImage.LoadAsync(frame.Path, CancellationToken.None);
    }

    private static int NearestIndex(IEnumerable<double> times, double t) => times.Select((time, i) => (time, i))
        .OrderBy(x => Math.Abs(x.time - t)).FirstOrDefault().i;

    private void Jump(double at)
    {
        if (ActiveVideo is not { } result) return;
        panelMessage = service.IsDemo ? "Demo reel. No actual popcorn was harmed." : Desktop.Open(result.Source.DeepLink(at, result.Video.WebpageUrl));
    }

    private void SwitchSource(int step)
    {
        if (Result is not { } result) return;
        var count = result.Videos().Count;
        sourceIndex = (sourceIndex + step + count) % count;
        evidenceScroll = 0;
        selected = 0;
        if (panel == Panel.Transcript) FilterCues();
        if (panel == Panel.Frames) { focusedOnly = false; FilterFrames(); }
    }

    private List<(string Key, string Label, Action Run)> Actions()
    {
        List<(string, string, Action)> actions = [];
        if (state.Screen == Screen.Results)
        {
            actions.Add(("A", "Ask a follow-up", () => Open(Panel.Ask)));
            actions.Add(("V /", "Search the transcript", () => Open(Panel.Transcript)));
            actions.Add(("F", "Browse stills & smart close-ups", () => Open(Panel.Frames)));
            actions.Add(("D", "Inspect evidence & diagnostics", () => Open(Panel.Evidence)));
            actions.Add(("S", "Export HTML, JSON or Markdown", () => Open(Panel.Export)));
            actions.Add(("R", "Watch again with current settings", Retry));
            actions.Add(("N", "New screening", () => { Open(Panel.Closed); Restart(true); }));
        }
        actions.Add(("F5", "Control room · all options", () => Open(Panel.Settings)));
        actions.Add(("F7", "Library & cross-video search", () => Open(Panel.History)));
        actions.Add(("F4", "Change theme", state.NextTheme));
        return actions;
    }

    private void Retry()
    {
        Open(Panel.Closed);
        if (VideoSource.TryParse(state.Url.Text, out var source, out var error) && ValidSettings())
            StartWatching(source, NullIfEmpty(state.Question.Text), animate: false);
        else { Restart(false); state.Say(state.IntakeError ?? error); }
    }

    private bool ValidSettings()
    {
        try
        {
            var o = state.Options;
            o.Settings.Validate(o.SpeechToText);
            if (o.Job == Job.Compare && !VideoSource.TryParse(o.Other, out _, out _))
                throw new ArgumentException("F5 → Watch → Second video needs a link or file.");
            return true;
        }
        catch (ArgumentException ex) { state.IntakeError = ex.Message; state.IntakeErrorAt = state.Time; return false; }
    }

    private void SnapshotStudio(string? name)
    {
        if (!Enum.TryParse<Panel>(name, true, out var view)) return;
        panel = view;
        if (view == Panel.Transcript) FilterCues();
        if (view == Panel.Frames) FilterFrames();
        if (view == Panel.Ask) entry.Set("What did the thermal camera show?");
        if (view == Panel.Revisit) proposal = new(DemoData.Video.Title!, "The transcript mentions a gauge. I need a closer look at its reading.", "capture frames (may download media)", 0, [225, 227]);
        if (view == Panel.History) library = [new("demo", DemoData.Video.Title!, DateTimeOffset.Now, "Popcorn, explained.", 311, 0)];
    }
}
