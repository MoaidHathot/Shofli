# Shofli

**I watch videos so you don't have to.**

Give Shofli a YouTube link (or any video page, or a local file) and, if you like, a question. It
watches the video with [Zakira.Replay](https://github.com/MoaidHathot/Zakira.Replay), thinks it over
with GitHub Copilot (GPT-6.3 Astra at `xhigh` reasoning by default), and puts on a show in your
terminal: the TL;DW, the answer to your question, and the 5-10 moments that matter, with their
frames on a timeline.

*Shofli* is Arabic for "watch it for me".

**TL;DW** means **Too Long; Didn't Watch**. `tldw` is the official short command for
Shofli. Both packages run the same app and share watch history, settings and reports.

![The verdict: a TL;DW, the answer, and the key moments on a timeline](https://raw.githubusercontent.com/MoaidHathot/Shofli/main/docs/images/results.png)

## Try it

You need the [.NET 11 SDK](https://dot.net) and a GitHub Copilot subscription you're signed in to.
First time? Run through [Setup](#setup) once.

```
dnx Shofli
```

`dnx Shofli` and `dnx tldw` both open the card: paste a link, ask a question (or don't),
and press **GO WATCH IT**. To skip the card, pass the link and the question to either name:

```
dnx Shofli -- https://www.youtube.com/watch?v=jNQXAC9IVRw "what animal is in it?"
dnx tldw -- https://youtu.be/jNQXAC9IVRw "what animal is in it?"
```

If you'll use it often, install it:

```
dotnet tool install --global Shofli
shofli https://youtu.be/jNQXAC9IVRw
```

Prefer the short name? `dotnet tool install --global tldw` gives you the `tldw` command.
The two commands can be installed side by side. Both report `Shofli` in `--version`.

Two more commands are worth knowing:

- `shofli --doctor` checks .NET, your Copilot sign-in, the model, Zakira.Replay and its yt-dlp and
  ffmpeg toolchain, in about ten seconds. Run it before a live demo.
- `shofli --demo` puts on the whole show with scripted data. It needs no network and spends no tokens.

## Setup

Once per machine:

1. **Install the [.NET 11 SDK](https://dot.net).** Shofli runs on .NET 11, and it launches
   Zakira.Replay with `dotnet dnx`.
2. **Sign in to GitHub Copilot.** Run `shofli --login` (or `tldw --login`) in a terminal, then
   enter the one-time code at [github.com/login/device](https://github.com/login/device).
   The interactive app also offers sign-in before a watch or follow-up if needed. Press **Y**
   to get a code, **O** to open GitHub, or **Esc** to go back. After sign-in, Shofli continues
   your request. The Copilot SDK runtime ships with the app; neither `copilot` nor `gh` needs
   to be installed. Existing Copilot and GitHub CLI sign-ins and `GH_TOKEN` still work.
3. **Install the video toolchain.** Zakira.Replay needs yt-dlp and ffmpeg, and yt-dlp needs a
   JavaScript runtime (deno or node) for YouTube:
   - Windows: `dotnet dnx Zakira.Replay --yes -- deps install media` installs yt-dlp and ffmpeg.
   - Linux and macOS: the same command installs yt-dlp; install ffmpeg with your package manager
     (`sudo apt install ffmpeg`, `brew install ffmpeg`).
   - All platforms: install [deno](https://deno.com) (or node) if you don't have either.
4. **Run `shofli --doctor`.** Every line should be green. The first run also downloads
   Zakira.Replay itself (about 170 MB) through `dnx`.

## The show

Shofli adapts to the terminal pane as you resize it. The verdict uses tabs in small panes,
stacks the report and frame in tall panes, and adds a clickable **Jump to** list when there's
room on the right. **F5 → Terminal** shows the usable columns and rows. Shofli reserves the
last column to avoid wrapping at the bottom of the terminal.

**The card.** A little critter glued to its TV, a link field, a question field, and a big button.
Run `shofli` with no arguments to get here.

![The card: a link, an optional question, and GO WATCH IT](https://raw.githubusercontent.com/MoaidHathot/Shofli/main/docs/images/intake.png)

**The watch.** The video's own card (thumbnail, title, channel, subscribers, views, likes, upload
date, description and tags), a live pipeline, frames landing in a filmstrip as they're extracted,
and the model's thoughts while it reasons.

![Watching: the video's card, the pipeline, the frames, and the model's thoughts](https://raw.githubusercontent.com/MoaidHathot/Shofli/main/docs/images/watching.png)

**The verdict.** Curtains, confetti, then a TL;DW with a rating, your answer with clickable
timestamps, a summary, takeaways and the key moments. Step through the moments with the arrow keys
and press Enter to open the video at that moment.

Frames are real photos in terminals that support Sixel (Windows Terminal 1.22+, WezTerm, foot and
others) and block art everywhere else. When Shofli exits, the verdict stays in your scrollback.

## Choose how I watch

Press **F5** for the control room. `Tab` changes pages, arrows change choices, and `Enter` edits
a value. `Esc` applies your settings. Click the mode chips or press **F6** to cycle modes. Use
**F8** on a verdict for the remote. Everything below is available from these screens.

| Mode | Baseline | What happens |
|---|---:|---|
| Quick | 12 | One verdict pass for ordinary videos, plus up to two smart checks. |
| Balanced (default) | 36 | Whole-video overview, up to four smart checks, then close-ups and a second pass. |
| Deep | 96 | Up to eight smart checks, local OCR, visual detail passes in groups of 24 and chapter notes. |

`--frames` overrides the baseline, not the additional captures. Shofli samples the selected
interval, looks for chapter boundaries, changes between frame hashes, question matches and
interesting transcript cues, then requests exact times from Replay. In Balanced and Deep, the
model can also nominate extra stills for verification. `F` opens the smart stills; press it
again for every frame, including those that didn't make the highlights. `D` shows the number
of frames actually supplied, their distribution, OCR, caption source, audio and cache status.
Coverage is the union of timed caption intervals. HIGH means at least 65% cue coverage and
stills in five of six time bins on a complete run. FAIR requires 45% cue coverage or four bins.
These measure evidence breadth, separately from the model's confidence in an answer.

```sh
dnx Shofli -- --quick https://youtu.be/wGzd_8Dv1ZA
dnx Shofli -- --deep --from 10:00 --to 18:00 --style technical --language he https://youtu.be/wGzd_8Dv1ZA
dnx Shofli -- --transcript-only --stt --style meeting recording.mp4
dnx Shofli -- compare first.mp4 second.mp4 "Where do they disagree?"
dnx Shofli -- playlist "https://www.youtube.com/playlist?list=..." --latest 5
dnx Shofli -- channel https://www.youtube.com/@channel --latest 3
```

On **F5 → Watch**, change Source to Compare (enter the second link or file here), Playlist or
Channel. Put the first video or collection URL on the main card. Collections use the first
1–50 entries returned by yt-dlp (default 5), one watch at a time, then a comparison with
numbered sources. Each video uses model calls. `Tab` changes sources inside viewers.

### Ask, revisit, search and export

**A** opens the conversation. Shofli reads matching speech, surrounding context, OCR,
moments, earlier questions and available stills before proposing another look. **Ask** shows
the reason, video and times; `Y` approves just that check. `N`, `Esc`, `Enter` or redirected
stdin declines. **Never** limits follow-ups to saved evidence. **Auto** allows a bounded check
without asking. Each question can trigger at most one visit: up to five timestamps or a
speech window of up to 45 seconds. Replay may need to download media. Enable STT separately
for local Whisper when retrying captions. The policy is under **F5 → Watch**. It applies to
fetching new footage, not to sending evidence to Copilot for the answer.

```sh
dnx Shofli -- history --plain
dnx Shofli -- search "OLED color accuracy" --json
dnx Shofli -- resume latest --follow-up "What did he measure at 5:17?" --revisit never
dnx Shofli -- resume <history-id> --plain -o report.html
```

**F7** opens the library. Type to search across saved titles, summaries, spoken words, OCR and
moments. Enter reopens a report without re-analyzing the video. Use its history ID, `latest`,
or the Replay run ID for the most recent matching watch. **S** exports the current verdict
and conversation. `Tab` changes formats. HTML embeds moment pictures, links, chapter sections
and searchable captions. The TUI uses system ICU for Arabic shaping and bidirectional text
where available; clipboard and exported text stay in logical order.

## Options

| Option | What it does |
|---|---|
| `shofli <video> [question...]` | Watch right away. Everything after the link is the question. |
| `-q`, `--question <text>` | The question, as an option. |
| `-m`, `--model <id or name>` | The Copilot model: `gpt-6.3-astra` by default. |
| `-r`, `--reasoning <effort>` | `none`, `low`, `medium`, `high`, `xhigh` or `max`: `xhigh` by default. |
| `--moments <5-10>` | How many key moments to pick (8 by default). |
| `--quick`, `--balanced`, `--deep` | Choose a mode, also `--mode <name>`. |
| `--frames <4-120>`, `--no-smart-frames` | Set the baseline budget or disable extra cue/scene inspections. Key moments still get stills. |
| `--transcript-only`, `--require-transcript`, `--visual-only` | Skip all frames, insist on speech, or skip speech. Visual only needs a vision model. |
| `--from`, `--to` | Focus on a time range in seconds, m:ss or h:mm:ss. Keep source timestamps. |
| `--ocr auto\|on\|off` | Auto uses local OCR in Deep and for questions about screen text in Balanced. May download models. |
| `--style <name>` | `classic`, `technical`, `executive`, `study-notes`, `recipe` or `meeting`. |
| `--language <name or code>` | Output language, independent of caption selection. |
| `--revisit ask\|never\|auto`, `--follow-up <text>` | Extra evidence policy and next question. |
| `--no-history` | Don't save a new library entry. Replay artifacts and run reports are separate. |
| `--captions <langs>` | Override Replay's caption preferences, e.g. `fr,auto` for French first, then automatic selection. |
| `--stt` | Transcribe locally if captions can't be retrieved (slow; downloads a Whisper model). |
| `--cookies-from-browser <browser>` | Watch as you: use your browser's sign-in (see the [FAQ](#faq)). |
| `--cookies <file>` | The same, from an exported cookies file. |
| `--fresh` | Analyze again instead of reusing an earlier run of the same video. |
| `--plain`, `--json` | No animation: progress goes to stderr and the report (Markdown or JSON) to stdout. |
| `-o`, `--output <file>` | Also save the report (`.md`, `.json` or self-contained `.html`). |
| `--theme <name>` | `matinee`, `popcorn`, `synthwave` or `noir`. |
| `--login` | Sign in to GitHub Copilot from a terminal. Run this separately before using scripts. |
| `--list-models` | Your Copilot models and the reasoning efforts each one supports. |
| `--doctor` | Check everything Shofli needs (add `--json` for machine-readable results). |
| `--demo` | The whole show with scripted data. |

`shofli --help` lists everything, including the display options (`--image`, `--ascii`,
`--no-motion`, `--no-mouse` and `--fps`). Shofli also respects `NO_COLOR` and `NO_MOTION`.

| Environment variable | What it does |
|---|---|
| `SHOFLI_MODEL`, `SHOFLI_REASONING` | The default model and reasoning effort. |
| `SHOFLI_REPLAY` | The Zakira.Replay package to run (`Zakira.Replay@0.17.6` by default). |
| `SHOFLI_LIBRARY` | Override the local history folder. |
| `SHOFLI_COPILOT_HOME` | Copilot's home folder (otherwise `COPILOT_HOME`, then `~/.copilot`). |

## Keys

| Screen | Keys |
|---|---|
| Card | `Tab` next, `Enter` go, `Ctrl+V` paste, `F2` model, `F3` reasoning, `F4` theme, `Esc` quit |
| Card or verdict | `F5` settings, `F6` mode, `F7` library, `F8` actions |
| Watching | `Esc` stop, `Space` pause the animation, `D` evidence, `T` theme |
| Verdict tools | `A` ask, `V` or `/` transcript, `F` frames, `D` evidence, `H` history, `R` retry, `S` export |
| Viewers | `Tab` source, `Enter` open timestamp, `Ctrl+F` jump from speech to frame, `V` jump back to speech |
| Verdict | `←` `→` moments, `Enter` open at that moment, `↑` `↓` scroll, `O` open the video, `C` copy the report, `N` new video, `Q` quit |

`F1` shows every key (so does `?`, except while you're typing in a text field). The mouse works
too: click the fields, the button, the model and reasoning chips, and the moments on the timeline.

## How it works

1. **Eyes.** Shofli runs `dotnet dnx Zakira.Replay@0.17.6 -- analyze` without a shell. It sets an
   explicit baseline budget and makes a labeled overview spanning the selected interval. It keeps
   a rolling filmstrip and loads detailed images when needed.
2. **Brains.** Copilot reads timestamped evidence and picks key moments. Very long transcripts are
   split near chapters and condensed in independent sessions before synthesis, including the end.
   Text-only models receive no attachments. Partial runs recover usable evidence from the manifest.
3. **The show.** Shofli draws everything itself: a diffing ANSI renderer, 2×4 subpixel block art, a
   Sixel encoder, and a critter made of anti-aliased shapes.

The Copilot session has no tools at all, so the model can only read what Shofli hands it and write
back. The session is deleted afterwards.

## Your data

What leaves your machine: the selected video's metadata, transcript, OCR, questions, relevant
conversation and labeled images go to the model through your own Copilot account. The number
of model calls and images varies by mode, length and follow-ups.

What stays: Zakira.Replay keeps each run, including any downloaded media, where your Zakira.Replay
configuration says. Without one, runs go to `Shofli/runs` in your local application data folder:
`%LOCALAPPDATA%\Shofli\runs` on Windows, `~/.local/share/Shofli/runs` on Linux, and
`~/Library/Application Support/Shofli/runs` on macOS. Each watch saves `report.md` and `report.json`
in its run's `shofli` folder. The local `Shofli/library` folder stores dated snapshots containing
report text, conversation, transcript, settings and frame paths. Deleting Replay's images means
those stills won't be available on resume. Export HTML first for a portable copy.

## FAQ

**YouTube says "Sign in to confirm you're not a bot".**
YouTube sometimes asks yt-dlp to prove it's human, more often on VPNs and corporate or cloud
networks. Shofli handles the usual case by itself: it has yt-dlp also try YouTube's embedded and
mobile clients, and it retries up to three times. If YouTube still insists, let yt-dlp borrow your
browser's YouTube sign-in with `--cookies-from-browser firefox`. On Windows, Edge and Chrome lock
their cookies while they're open, so close the browser first, or export your YouTube cookies to a
file and pass `--cookies <file>`.

**Can it watch age-restricted, private or members-only videos?**
Yes, with the cookies of an account that can watch them: `--cookies-from-browser` or `--cookies`,
as above.

**It says there's no transcript.**
Replay looks for manual subtitles in the video's language, then original automatic captions.
On dubbed YouTube videos, `en` can be a translation, so Replay prefers `en-orig` for English
speech. If a track fails, Replay tries the next choice. You can request a specific track with
`--captions en-orig`.

If Shofli has to use just the frames and metadata, the Captions row shows `!` and a reason.
`HTTP 429` means the source rate-limited caption downloads. Retry later or use `--stt` to
transcribe the audio locally. The first time, that downloads a Whisper model, and transcribing
takes a while.

**yt-dlp fails with "Unable to extract", "nsig" or HTTP 403.**
YouTube changed something, and yt-dlp needs an update:
`dotnet dnx Zakira.Replay --yes -- deps install yt-dlp --force`. Also check that deno or node is
installed.

**The frames are block art instead of photos.**
Your terminal doesn't support Sixel, or didn't say so. Windows Terminal 1.22+, WezTerm and foot do.
`--image sixel` forces photos, and `--cell-size 9x18` corrects their size if your terminal doesn't
report its cell size. Sixel also draws the mascot at your font's pixel resolution throughout
the show. Opening Ask dims the background but keeps the exposed photos sharp. Use
`--image blocks` or `--ascii` for character art, or `--no-motion` for a still portrait.

The report printed after closing the card uses the final theme and color mode, including
changes made in F5. `--color 16` uses the standard 16 terminal colors, `--color 256` uses
indexed colors, and redirected reports stay plain.

**What's the `yt-dlp.conf` in Shofli's folder?**
Shofli writes it to give yt-dlp the extra YouTube clients described above. yt-dlp reads it only
when Zakira.Replay runs from Shofli's folder, so your own yt-dlp setup isn't affected.

**Copilot says I'm not signed in, or the model isn't available.**
Use `shofli --login` to sign in. Plain, JSON and redirected commands never initiate a login.
`shofli --doctor` shows which account and model Shofli found, and `shofli --list-models` shows what
your plan offers. Pick another model with `--model`, or set `SHOFLI_MODEL`.

## Development

```
dotnet test --solution Shofli.slnx
dotnet run --project src/Shofli -- --demo
dotnet run --project src/Shofli -- --snapshot results --width 132 --height 42
./tools/pack.ps1
./tools/smoke-test.ps1 -Version <the version pack.ps1 printed>
```

`--snapshot` prints one frame of a screen with demo data, which is handy for checking layouts.
`--snapshot intake --width 80 --height 24 --time 9 --color none` writes UTF-8 without a BOM,
one LF-terminated line per row (including the last), without cursor escapes, OSC links or image packets.
`--ascii` simplifies drawing characters and uses ASCII art instead of native images. It preserves
Unicode questions, video titles and transcripts. `--plain` and `--json` are report formats, independent
of this screen snapshot contract. The same behavior applies to `tldw`.

The normal build pins `Masrah`, `Masrah.Globalization` and `Masrah.Imaging.Stb` to `0.5.0-alpha.3`
from NuGet.org. To develop against a sibling `Masrah` checkout, pass `-p:UseMasrahSource=true`.
Use `dotnet test --solution Shofli.slnx -c Release -p:CopilotSkipCliDownload=true` for offline tests.
Set `SHOFLI_TEST_CLIP` to a local MP4 (at least four seconds) to also exercise Replay and FFmpeg
with a deterministic analyst. The optional clip test requires `Zakira.Replay` and its media tools.

`tools/pack.ps1` packs this machine's platform and prints the `dnx` command to try the result.
For both command names, use `tools/pack-tldw.ps1` on the same packages and run
`tools/smoke-test.ps1 -Full -Package <Shofli or tldw> -Version <version> -Source <package directory>`
for each. This checks the installed command and `dnx`, including raw snapshots, reports and the
bundled Copilot runtime.
Releases are described in [docs/RELEASING.md](docs/RELEASING.md).

## License

[MIT](LICENSE)
