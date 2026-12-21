using Shofli.Watching;

namespace Shofli.Ui;

internal sealed partial class ShofliUi
{
    private void MoveStudio(int delta)
    {
        var count = panel switch
        {
            Panel.Settings => SettingsRows().Count, Panel.Actions => Actions().Count, Panel.History => library.Count,
            Panel.Transcript => cues.Count, Panel.Frames => frames.Count, Panel.Doctor => checks.Count, _ => 0
        };
        if (panel == Panel.Ask) chatScroll = Math.Max(0, chatScroll - delta);
        if (panel == Panel.Evidence) evidenceScroll = Math.Clamp(evidenceScroll + delta, 0, evidenceOverflow);
        if (count == 0) return;
        selected = Math.Clamp(selected + delta, 0, count - 1);
        if (panel == Panel.Frames) LoadFrame();
    }

    private void Activate(int direction = 1)
    {
        panelMessage = null;
        switch (panel)
        {
            case Panel.Settings:
                var row = SettingsRows()[selected];
                if (row.Edit is not null)
                {
                    editing = row;
                    entry.Set(row.Value, state.Time);
                }
                else row.Cycle?.Invoke(direction);
                break;
            case Panel.Actions: Actions()[selected].Run(); break;
            case Panel.Export: Export(); break;
            case Panel.Ask: Ask(entry.Text); break;
            case Panel.History when library.ElementAtOrDefault(selected) is { } hit: Resume(hit.Id, hit); break;
            case Panel.Transcript when cues.ElementAtOrDefault(selected) is { } cue: Jump(cue.Start); break;
            case Panel.Frames when frames.ElementAtOrDefault(selected) is { } frame: Jump(frame.Seconds); break;
        }
    }

    private void EditDone()
    {
        try
        {
            editing?.Edit?.Invoke(entry.Text.Trim());
            editing = null;
            panelMessage = null;
        }
        catch (ArgumentException ex) { panelMessage = ex.Message; }
    }

    private void StudioInput(InputEvent input)
    {
        if (input is KeyInput { Kind: KeyEventKind.Release }) return;
        if (panel == Panel.SignIn) { SignInInput(input); return; }
        if (input is MouseInput m)
        {
            if (state.Options.NoMouse || lastCanvas is null) return;
            var id = lastCanvas.HitTest(m.X, m.Y, out var index);
            if (m.Kind == MouseKind.Move) { state.HoverId = id; state.HoverIndex = index; return; }
            if (m.Kind is MouseKind.WheelUp or MouseKind.WheelDown && editing is null)
                MoveStudio(m.Kind == MouseKind.WheelUp ? -1 : 1);
            if (m.Kind != MouseKind.Press || m.Button != 0) return;
            if (id == "close") StudioInput(new KeyInput(ConsoleKey.Escape, '\0', 0));
            else if (id == "input") studioEditor.PlaceCursor(m.X);
            else if (id == "no" || id == "yes" && m.Modifiers == 0) Decide(id == "yes");
            else if (id == "apply") EditDone();
            else if (editing is null && !Busy)
            {
                switch (id)
                {
                    case "page": settingsPage = index; selected = 0; break;
                    case "row": selected = index; Activate(); break;
                    case "next": MoveStudio(1); break;
                    case "prev": MoveStudio(-1); break;
                    case "all-frames": focusedOnly = !focusedOnly; FilterFrames(); break;
                    case "send": Activate(); break;
                    case "source": SwitchSource(1); break;
                }
            }
            return;
        }
        if (panel == Panel.Revisit)
        {
            if (input is KeyInput { Key: ConsoleKey.Y, Kind: KeyEventKind.Press, Control: false, Alt: false } confirm &&
                (confirm.Flags & (KeyFlags.Control | KeyFlags.Alt | KeyFlags.Meta | KeyFlags.Hyper | KeyFlags.Super)) == 0) Decide(true);
            if (input is KeyInput { Key: ConsoleKey.N or ConsoleKey.Escape or ConsoleKey.Enter }) Decide(false);
            return;
        }
        if (input is KeyInput { Key: ConsoleKey.Escape })
        {
            if (editing is not null) { editing = null; panelMessage = null; return; }
            if (Busy && panel == Panel.Ask) { CancelWork(restoreDraft: true); panelMessage = "Cut! Question cancelled."; return; }
            if (panel == Panel.Settings && !ValidSettings()) { panelMessage = state.IntakeError; return; }
            Open(Panel.Closed);
            return;
        }
        if (Busy && panel != Panel.History) return;
        if (input is PasteInput && !Typing) return;
        if (Typing && (input is PasteInput || input is KeyInput { Key: ConsoleKey.V, Control: true }))
        {
            entry.Insert(input is PasteInput paste ? paste.Text : Desktop.ReadClipboard() ?? "", state.Time);
            FieldChanged();
            return;
        }
        if (input is not KeyInput key) return;
        if (editing is not null)
        {
            if (key.Key == ConsoleKey.Enter) EditDone();
            else entry.Handle(key, state.Time);
            return;
        }
        switch (key.Key)
        {
            case ConsoleKey.F4: state.NextTheme(); return;
            case ConsoleKey.UpArrow: MoveStudio(-1); return;
            case ConsoleKey.DownArrow: MoveStudio(1); return;
            case ConsoleKey.PageUp: MoveStudio(-visibleRows); return;
            case ConsoleKey.PageDown: MoveStudio(visibleRows); return;
            case ConsoleKey.Home when !Typing: MoveStudio(-100000); return;
            case ConsoleKey.End when !Typing: MoveStudio(100000); return;
            case ConsoleKey.Enter when !Busy: Activate(); return;
            case ConsoleKey.Spacebar when panel == Panel.Settings: Activate(); return;
            case ConsoleKey.Tab:
                var step = key.Shift ? -1 : 1;
                if (panel == Panel.Settings) { settingsPage = (settingsPage + Pages.Length + step) % Pages.Length; selected = 0; }
                else if (panel == Panel.Export)
                {
                    var ext = Path.GetExtension(entry.Text).ToLowerInvariant() switch { ".html" => ".md", ".md" => ".json", _ => ".html" };
                    entry.Set(Path.ChangeExtension(entry.Text.Length == 0 ? "shofli" : entry.Text, ext));
                }
                else if (panel is Panel.Transcript or Panel.Frames or Panel.Evidence) SwitchSource(step);
                return;
            case ConsoleKey.LeftArrow or ConsoleKey.RightArrow when panel is Panel.Settings or Panel.Frames:
                var delta = key.Key == ConsoleKey.LeftArrow ? -1 : 1;
                if (panel == Panel.Frames) MoveStudio(delta);
                else Activate(delta);
                return;
            case ConsoleKey.F when panel == Panel.Frames: focusedOnly = !focusedOnly; FilterFrames(); return;
            case ConsoleKey.F5 when panel == Panel.Settings && ValidSettings(): Open(Panel.Closed); return;
            case ConsoleKey.F6 when panel == Panel.Settings: ChangeMode(1); return;
            case ConsoleKey.F2 when panel == Panel.Settings: NextModel(); return;
            case ConsoleKey.F3 when panel == Panel.Settings: NextEffort(); return;
            case ConsoleKey.R when panel == Panel.Settings && Result is not null: Retry(); return;
            case ConsoleKey.F when panel == Panel.Transcript && key.Control && cues.ElementAtOrDefault(selected) is { } cue:
                Open(Panel.Frames); focusedOnly = false; FilterFrames(); selected = NearestIndex(frames.Select(f => f.Seconds), cue.Start); LoadFrame(); return;
            case ConsoleKey.V when panel == Panel.Frames && frames.ElementAtOrDefault(selected) is { } stillAt:
                Open(Panel.Transcript); selected = NearestIndex(cues.Select(c => c.Start), stillAt.Seconds); return;
            case ConsoleKey.F when panel == Panel.Ask && key.Control:
                var target = Result?.Conversation.LastOrDefault()?.Captures.FirstOrDefault();
                Open(Panel.Frames);
                if (target is not null)
                {
                    focusedOnly = false;
                    FilterFrames();
                    selected = NearestIndex(frames.Select(f => f.Seconds), target.Seconds);
                    LoadFrame();
                }
                return;
        }
        if (Typing && entry.Handle(key, state.Time)) FieldChanged();
    }

    private void FieldChanged()
    {
        panelMessage = null;
        if (panel == Panel.Transcript) FilterCues();
        if (panel == Panel.History) Find();
    }
}
