using Shofli.Rendering;
using Shofli.Watching;

namespace Shofli.Ui;

internal sealed partial class ShofliUi
{
    private int evidenceScroll, evidenceOverflow;
    private (WatchResult Result, int Width, Theme Theme, string? Waiting, List<StyledLine> Lines)? chatCache;

    private List<StyledLine> ChatLines(WatchResult result, int width, Theme theme)
    {
        if (chatCache is { } prior && ReferenceEquals(prior.Result, result) && prior.Width == width &&
            prior.Theme == theme && prior.Waiting == QuestionInFlight) return prior.Lines;
        var lines = new List<StyledLine>();
        void Chat(string who, string text, Rgb color)
        {
            lines.Add(new StyledLine([new Span(who, color, CellStyle.Bold)]));
            lines.AddRange(Markdown.Layout(text, width - 2, theme, result.Sources.Count == 0 ? t => result.Source.DeepLink(t, result.Video.WebpageUrl) : null));
            lines.Add(StyledLine.Empty);
        }
        if (result.Question is { } question) Chat("YOU", question, theme.Accent);
        Chat("SHOFLI", result.Answer ?? result.TlDr, theme.Primary);
        foreach (var turn in result.Conversation)
        {
            Chat("YOU", turn.Question, theme.Accent);
            Chat($"SHOFLI {Separator} {DisplayText.Sanitize(turn.Confidence)} confidence {Separator} {DisplayText.Sanitize(turn.Basis)}", turn.Answer, theme.Primary);
        }
        if (QuestionInFlight is { } draft) Chat("YOU", draft, theme.Accent);
        chatCache = (result, width, theme, QuestionInFlight, lines);
        return lines;
    }

    private void StudioRender(Canvas c, Theme theme, ImageProtocol? protocol)
    {
        context.Protocol = protocol;
        var (title, sub, keys) = panel switch
        {
            Panel.SignIn => ("GITHUB COPILOT", "Shofli includes the Copilot runtime. No CLI install needed.",
                Busy || checkingAccount != null ? "Esc cancel" : signedIn is null ? "R recheck   Esc back" : "Y sign in   R recheck   Esc back"),
            Panel.Settings => ("CONTROL ROOM", "The knobs are yours. The popcorn is mine.", "Tab page   ↑↓ move   ←→ change   Enter edit   Esc done"),
            Panel.Revisit => ("ONE MORE LOOK?", "I have a lead. You have the remote.", "Y allow once   N / Esc stay local"),
            Panel.Ask => ("ASK SHOFLI", $"Evidence first   /   Revisit: {state.Options.Settings.Revisit}", "Enter send   ↑↓ scroll   Ctrl+F frames   Esc back"),
            Panel.Frames => ("FRAME BY FRAME", focusedOnly ? "Smart close-ups" : "All captured frames", "←→ step   F filter   V speech   Enter open   Tab video"),
            Panel.Transcript => ("THE TRANSCRIPT", "Find that thing they said.", "Type to find   ↑↓ select   Enter open   Ctrl+F frame   Tab video"),
            Panel.History => ("THE LIBRARY", "Past watches. Excellent taste, by the way.", "Type to search   ↑↓ move   Enter resume"),
            Panel.Evidence => ("EVIDENCE", "Receipts. Actual receipts.", "↑↓ scroll   Tab switch video   Esc back"),
            Panel.Export => ("TAKE IT TO GO", "HTML packs the pictures and a searchable transcript.", "Tab format   Enter save   Esc back"),
            Panel.Doctor => ("PROJECTOR CHECK", "A quick look behind the curtain.", "↑↓ scroll   Esc back"),
            _ => ("THE REMOTE", "All the good buttons, in one place.", "↑↓ move   Enter select   Esc back")
        };
        // Content viewers benefit from the full viewport. Keep short dialogs compact.
        var width = Math.Min(c.Width - 2, panel switch
        {
            Panel.Frames or Panel.Transcript or Panel.History => c.Width,
            Panel.Actions or Panel.Revisit or Panel.SignIn => 76,
            _ => 108
        });
        var height = Math.Min(c.Height - 2, panel switch
        {
            Panel.Frames or Panel.Transcript or Panel.History or Panel.Ask => c.Height,
            Panel.Revisit or Panel.Export or Panel.SignIn => 20,
            Panel.Actions => 22,
            _ => 36
        });
        var box = new Rect((c.Width - width) / 2, (c.Height - height) / 2, width, height);
        backdrop.Apply(c, box, context.ImagePixels);
        var paper = context.Paper;
        c.Box(box, theme.Primary, paper, BoxStyle.Rounded);
        var inner = box.Inset(width >= 60 ? 3 : 1, 1);
        var x = inner.X;
        var y = inner.Y;
        var w = inner.Width;
        var bottom = inner.Bottom - 2;
        void Line(int at, string text, Rgb color, CellStyle style = CellStyle.None) =>
            c.Text(x, at, DisplayText.Truncate(DisplayText.Sanitize(text), w, c.Ascii), color, style, maxWidth: w);
        void Button(int left, int row, string text, string id, int index = -1, bool active = false)
        {
            var hot = context.Hovered(id, index);
            var color = hot ? theme.Accent : theme.Primary;
            var n = c.Text(left, row, $" {Widgets.Chrome(c, text)} ", active || hot ? theme.Background : color, CellStyle.Bold,
                maxWidth: inner.Right - left, background: active || hot ? color : Rgb.Lerp(paper, color, .1));
            c.Register(new Rect(left, row, n, 1), id, index);
        }
        if (w < 20 || height < 10) { Line(y, $"Widen me {Separator} Esc", theme.Primary); return; }
        Line(y, title, theme.Primary, CellStyle.Bold);
        Button(inner.Right - 7, y++, c.Ascii ? "Esc x" : "Esc ×", "close");
        if (height >= 18) Line(y++, sub, theme.Secondary, CellStyle.Italic);
        Widgets.Rule(c, x, y++, w, theme, state.Time, paper);
        Line(inner.Bottom - 1, editing is null ? Widgets.Chrome(c, keys) : "Enter apply   Esc cancel   Ctrl+U clear", theme.Accent, CellStyle.Bold);
        if (panelMessage is { } message) Line(bottom, message, theme.Warning);
        else if (working is { } status && panel != Panel.Revisit) Line(bottom, $"{Widgets.Spin(state.Time, c.Ascii)} {status}", theme.Primary);
        c.PushClip(new Rect(x, y, w, Math.Max(1, bottom - y)));
        void Rows(int count, Func<int, (string Key, string Main, string? Detail)> read, int last, int stride = 1)
        {
            visibleRows = Math.Max(1, (last - y) / stride);
            selected = Math.Clamp(selected, 0, Math.Max(0, count - 1));
            var first = Math.Clamp(selected - visibleRows / 2, 0, Math.Max(0, count - visibleRows));
            for (var i = first; i < Math.Min(count, first + visibleRows); i++)
            {
                var row = y + (i - first) * stride;
                var hot = i == selected;
                var (key, text, detail) = read(i);
                var keyWidth = Math.Min(w / 2, panel == Panel.Settings ? 24 : panel == Panel.History ? 13 : 10);
                if (hot || context.Hovered("row", i)) c.Fill(x, row, w, stride, Rgb.Lerp(paper, theme.Primary, hot ? .16 : .07));
                if (hot) c.Set(x, row, c.Ascii ? '>' : '▶', theme.Primary);
                c.Text(x + 2, row, DisplayText.Sanitize(key), hot ? theme.Primary : theme.Muted, CellStyle.Bold, maxWidth: keyWidth - 2);
                c.Text(x + keyWidth, row, DisplayText.Truncate(DisplayText.Sanitize(text), w - keyWidth - 1, c.Ascii),
                    hot ? theme.Text : theme.Text.Scale(.8), hot ? CellStyle.Bold : CellStyle.None, maxWidth: w - keyWidth - 1);
                if (detail is not null && stride > 1) c.Text(x + 2, row + 1, DisplayText.Sanitize(detail), theme.Muted, maxWidth: w - 3);
                c.Register(new Rect(x, row, w, stride), "row", i);
            }
        }
        void Field(int top, string label, string hint)
        {
            Widgets.Field(c, new Rect(x, top, w, 4), label, null, studioEditor, hint, theme, state.Time, true, false, true, "input", paper, state.Paused);
        }
        void Write(string value, Rgb color, int until)
        {
            foreach (var line in DisplayText.Wrap(DisplayText.Sanitize(value), w))
            {
                if (y >= until) break;
                Line(y++, line, color);
            }
        }
        if (panel is Panel.Evidence or Panel.Frames or Panel.Transcript && ActiveVideo is { } current && height >= 16)
        {
            var more = Result!.Sources.Count > 0;
            Line(y, $"{sourceIndex + 1:00} / {current.Video.Title ?? current.Source.DisplayName}", theme.Muted);
            if (more) Button(inner.Right - 12, y, "Next video", "source");
            y++;
        }
        switch (panel)
        {
            case Panel.SignIn:
                if (checkingAccount != null) Line(y, "Checking Copilot sign-in...", theme.Text);
                else if (Busy && deviceCode is { } code)
                {
                    Line(y++, "Enter this code at GitHub:", theme.Text);
                    var url = CopilotHost.DevicePage;
                    c.Text(x, y++, w < url.Length ? url["https://".Length..] : url, theme.Primary, CellStyle.Underline, w, link: url);
                    Line(y++, code, theme.Accent, CellStyle.Bold);
                    Button(x, bottom - 1, "O Open browser", "browser");
                }
                else if (signedIn is null)
                {
                    Write("Couldn't check your Copilot account. Run `shofli --doctor` for details.", theme.Warning, bottom - 1);
                    Button(x, bottom - 1, "R Recheck", "recheck");
                }
                else if (!Busy)
                {
                    Write("This action needs GitHub Copilot. Sign in with a one-time code to continue?", theme.Text, bottom - 1);
                    Button(x, bottom - 1, "Y Sign in", "sign-in");
                    Button(x + 13, bottom - 1, "R Recheck", "recheck");
                }
                break;
            case Panel.Actions:
                var actions = Actions();
                Rows(actions.Count, i => (actions[i].Key, actions[i].Label, null), bottom);
                break;
            case Panel.Settings:
                var offset = x;
                for (var i = 0; i < Pages.Length; i++)
                {
                    var tab = w >= 56 ? Pages[i] : Pages[i][..Math.Min(3, Pages[i].Length)];
                    Button(offset, y, tab, "page", i, i == settingsPage);
                    offset += tab.Length + 3;
                }
                y += height >= 18 ? 2 : 1;
                var settings = SettingsRows();
                var end = bottom - (editing is null ? height >= 18 ? 4 : 1 : 5);
                Rows(settings.Count, i => (settings[i].Label, settings[i].Value.Length == 0 ? Widgets.Chrome(c, "—  default") : DisplayText.RedactHome(settings[i].Value), null), end,
                    (end - y) >= settings.Count * 2 ? 2 : 1);
                if (editing is { } edit)
                {
                    Field(bottom - 4, edit.Label, "Type here…");
                    Button(inner.Right - 7, bottom - 4, "Apply", "apply");
                }
                else
                {
                    y = Math.Max(y, end);
                    Write(Widgets.Chrome(c, settings[selected].Hint), theme.Warning, bottom - 1);
                    var o = state.Options;
                    var status = Pages[settingsPage] == "Terminal"
                        ? $"Usable space: {c.Width} columns x {c.Height} rows  ·  {protocol?.ToString() ?? "blocks"}"
                        : $"{o.Job}  ·  {o.Settings.Mode}  ·  {o.Settings.Budget(o.Frames)} frames  ·  {o.Settings.Range}  ·  {(Result is null ? "Esc to apply" : "R to rewatch")}";
                    Line(bottom - 1, Widgets.Chrome(c, status), theme.Primary);
                }
                break;
            case Panel.Ask:
                if (Result is not { } result) break;
                var lines = ChatLines(result, w, theme);
                visibleRows = Math.Max(1, bottom - 5 - y);
                chatScroll = Math.Clamp(chatScroll, 0, Math.Max(0, lines.Count - visibleRows));
                foreach (var line in lines.Skip(Math.Max(0, lines.Count - visibleRows - chatScroll)).Take(visibleRows)) line.Draw(c, x, y++, w);
                Field(bottom - 4, "FOLLOW-UP", "What did I miss? Give me a timestamp or ask anything…");
                if (!Busy) Button(inner.Right - 6, bottom - 4, "Send", "send");
                break;
            case Panel.Revisit when proposal is { } plan:
                if (height >= 16) Line(y++, plan.Title, theme.Muted);
                Line(y++, plan.Times, theme.Accent, CellStyle.Bold);
                Write(plan.Action, theme.Warning, bottom - 2);
                if (height >= 18) y++;
                Write(plan.Reason, theme.Text, bottom - 2);
                Button(x, bottom - 1, w < 40 ? "Y allow" : "Y · Allow once", "yes");
                Button(x + (w < 40 ? 10 : 19), bottom - 1, w < 40 ? "N skip" : "N · Stick to notes", "no", active: true);
                break;
            case Panel.History:
            case Panel.Transcript:
                var history = panel == Panel.History;
                Field(y, history ? "SEARCH ALL WATCHES" : $"FIND · {cues.Count} cues", history ? "Topics, titles, spoken words…" : "Type a phrase…");
                y += 4;
                if (history && library.Count > 0)
                {
                    Rows(library.Count, i => (library[i].Watched.ToString("MMM dd"), library[i].Title,
                        (library[i].Seconds is { } at ? $"{Time.Stamp(at)}  " : "") + library[i].Excerpt), bottom - 1, 2);
                    Line(bottom - 1, $"{selected + 1}/{library.Count} {(c.Ascii ? '.' : '·')} {library[selected].Id}", theme.Primary);
                }
                else if (!history && cues.Count > 0)
                {
                    var rows = Math.Clamp((bottom - y) / 3, 0, 5);
                    Rows(cues.Count, i => (Time.Stamp(cues[i].Start), cues[i].Text, null), bottom - rows);
                    y = bottom - rows;
                    Write(cues[selected].Text, theme.Text, bottom);
                }
                else if (!Busy) Line(y, history && entry.IsEmpty ? "No tickets yet. Watch something first." : "No matches this time.", theme.Muted);
                break;
            case Panel.Frames:
                if (frames.ElementAtOrDefault(selected) is not { } frame) { Line(y, "No stills here. F toggles all / smart.", theme.Muted); break; }
                Line(y++, $"{selected + 1}/{frames.Count}    {Time.Stamp(frame.Seconds)}   {(c.Ascii ? '.' : '·')}   {frame.Reason ?? "baseline sample"}", theme.Accent, CellStyle.Bold);
                var area = new Rect(x, y, w, bottom - y - 3);
                if (still is not null && area.Height > 0)
                {
                    context.Image(c, context.FitImage(area, still), still);
                    c.Hotspots.Add(new Hotspot(area, "send"));
                }
                else Widgets.Center(c, area, y + Math.Max(0, area.Height / 2), loading is null ? "Still unavailable" : Widgets.Chrome(c, "Developing…"), theme.Muted);
                Line(bottom - 3, ActiveVideo?.Evidence?.Transcript.FirstOrDefault(t => t.Start <= frame.Seconds && t.End >= frame.Seconds)?.Text ?? "", theme.Text);
                Widgets.Progress(c, x, bottom - 2, w, (selected + 1.0) / frames.Count, theme, state.Time, paper);
                Button(x, bottom - 1, "← prev", "prev");
                Button(x + 10, bottom - 1, "next →", "next");
                Button(x + 20, bottom - 1, focusedOnly ? "All" : "Smart", "all-frames");
                break;
            case Panel.Evidence:
                var stats = ActiveVideo?.Stats ?? state.Watch?.Coverage;
                if (stats is null) { Line(y, Widgets.Chrome(c, "Still gathering evidence…"), theme.Primary); break; }
                visibleRows = Math.Max(1, bottom - y);
                c.PushClip(new Rect(x, y, w, visibleRows));
                y -= evidenceScroll;
                void Stat(string name, string value)
                {
                    var col = Math.Min(w / 2, 24);
                    c.Text(x, y, name, theme.Muted, maxWidth: col);
                    c.Text(x + col, y++, Widgets.Chrome(c, DisplayText.Sanitize(value)), theme.Text, CellStyle.Bold, maxWidth: w - col);
                }
                Stat("Transcript", stats.Transcript);
                Stat("Segments", $"{stats.Segments} · {Time.Stamp(stats.CaptionSeconds)} captioned");
                Stat("Cue coverage", stats.End is null ? "duration unknown" : $"{stats.Coverage:P1}");
                Stat("Frames extracted", $"{stats.Extracted} · {stats.Targeted} targeted");
                Stat("Frames sent", stats.Supplied.Count.ToString());
                Stat("Visual span", stats.VisualSpan);
                Stat("Chapters / OCR", $"{stats.Chapters} / {stats.Ocr}");
                Stat("Audio extracted", stats.Audio ? "yes" : "no");
                Stat("Analysis", $"{(stats.Cached ? "cached" : "fresh")} · {stats.Passes} AI calls{(stats.Partial ? " · partial" : "")}");
                Stat("Evidence quality", stats.Quality);
                Stat("Answer confidence", Result?.Confidence ?? "n/a");
                Stat("Session", Result?.HistoryId ?? "—");
                if (stats.End is { } last && last > stats.Start)
                {
                    var covered = stats.Supplied.Select(t => Math.Clamp((int)((t - stats.Start) / (last - stats.Start) * w), 0, w - 1)).ToHashSet();
                    for (var j = 0; j < w; j++) c.Set(x + j, y, covered.Contains(j) ? '┃' : '·', covered.Contains(j) ? theme.Primary : theme.Muted);
                    y++;
                }
                Write("Coverage counts captioned seconds. The strip marks actual frames supplied to the model.", theme.Secondary, int.MaxValue);
                foreach (var warning in ActiveVideo?.Warnings ?? []) Write(warning, theme.Warning, int.MaxValue);
                evidenceOverflow = Math.Max(0, y + evidenceScroll - bottom);
                evidenceScroll = Math.Min(evidenceScroll, evidenceOverflow);
                c.PopClip();
                break;
            case Panel.Export:
                Field(y + 1, "DESTINATION", "shofli.html");
                Button(x, bottom - 1, "Save report", "send", active: true);
                break;
            case Panel.Doctor:
                Rows(checks.Count, i => (i == 0 ? "Engine" : "Tool", checks[i], null), bottom);
                Line(bottom, $"{state.Models.Count} Copilot models", theme.Muted);
                break;
        }
        c.PopClip();
    }
}
