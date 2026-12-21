# Changelog

## [0.5.1]

- Sign in to GitHub Copilot with `shofli --login` or `tldw --login`. The interactive app also offers sign-in before a watch or follow-up and resumes your request once you're signed in. No separate Copilot CLI installation is needed.
- On Sixel terminals, the mascot now uses native resolution on the intake, watching, verdict and error screens. The verdict animation reuses poses for smoother motion and gives moment navigation priority.
- Ask, Help and other dialogs keep the visible portions of photos and the mascot sharp. The background stays dimmed without resending the same images as you type.

## [0.5.0]

- `shofli` and `tldw` now use [Masrah](https://github.com/MoaidHathot/Masrah) for terminal rendering and input. Both commands share your existing watch history and reports.
- The verdict mascot gets a sharper portrait on Sixel terminals and more room in large windows. When you step through moments, the selected frame takes priority over the animation.
- `--ascii` simplifies the artwork while keeping Unicode text readable. Long Arabic and Hebrew questions scroll with the caret, and Shift+arrow keys move without silently selecting text.
- With motion paused, theme changes take effect immediately and notices disappear on time. The final summary respects your theme and terminal color settings.
- Cancelling a follow-up or encountering an error restores your draft. A request to revisit the video must be shown before a keypress or click can approve it.
- `--snapshot --color none` now writes plain UTF-8 with one LF per row, without terminal escape sequences or a byte order mark.

## [0.4.1]

- Shofli adapts to the terminal as you resize it. The main card now grows beyond 132 columns and 40 rows. F5 → Terminal shows the available columns and rows.
- The verdict uses extra room for a larger frame, more report text and a clickable **Jump to** list of moments. Tall panes stack the report and picture; small panes use tabs.
- The frame viewer, transcript and library expand with the window. Photos fit the available space using the terminal's cell proportions.

## [0.4.0]

- Full-duration visual overviews, chapter-aware long transcripts, bounded sampling, original audio and partial-run recovery with Zakira.Replay 0.17.6.
- Quick, Balanced and Deep modes. Smart close-ups follow the transcript, question, scene changes and model requests. Inspect actual coverage with D.
- F5 opens the control room. Ask follow-ups with A, review a proposed revisit before retrieving more evidence, and browse transcript or frames with V and F.
- Search and resume saved sessions with F7. Export Markdown, JSON and standalone HTML with S. Choose a report style and answer language, including RTL text.
- Compare videos or watch a limited playlist or channel. Use F8 for all actions.

## [0.1.1]

- Shofli uses Zakira.Replay 0.17.5 to prefer original captions over translations, including on dubbed YouTube videos. Replay tries the next track if a download fails and stops at the first usable transcript.
- If no transcript is available, the Captions row now shows a warning with the reason (including HTTP 429). One activity message explains the fallback to frames and metadata.
- Use `--captions fr,auto` to try French before automatic selection, or `--stt` for speech-to-text when captions cannot be retrieved.

## [0.1.0]

The first release.

- `shofli <video> [question]` watches YouTube links, other video pages and local files with
  Zakira.Replay, then answers with GitHub Copilot: GPT-6.3 Astra at `xhigh` reasoning by default,
  changeable with `--model` and `--reasoning`.
- An animated terminal show: the card for pasting a link and a question (`shofli` with no
  arguments), the live watch with the video's card, a pipeline and a filmstrip, and the verdict
  with a TL;DW, the answer, a summary, takeaways and 5-10 key moments with frames on a timeline.
- Sixel photos where the terminal supports them and block art everywhere else, four themes, mouse
  support, and ASCII, no-motion and no-color fallbacks.
- `--plain` and `--json` for scripts, `--doctor` for a preflight check, and `--demo` for a scripted
  show that needs no network and spends no tokens.
- YouTube's sporadic "Sign in to confirm you're not a bot" check is handled: yt-dlp also tries
  YouTube's embedded and mobile clients, and Shofli retries before giving up. Failures read as one
  plain sentence, without local paths.
- Ships as a dotnet tool with one package per platform, so `dnx Shofli` downloads only what your
  machine needs.
