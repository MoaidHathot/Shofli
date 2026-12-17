# Shofli

**I watch videos so you don't have to.**

Give Shofli a YouTube link (or any video page, or a local file) and, if you like, a question. It
watches the video with [Zakira.Replay](https://github.com/MoaidHathot/Zakira.Replay), thinks it over
with GitHub Copilot (GPT-6.3 Astra at `xhigh` reasoning by default), and puts on a show in your
terminal: the TL;DW, the answer to your question, and the 5-10 moments that matter, with their
frames on a timeline.

*Shofli* is Arabic for "watch it for me".

![The verdict: a TL;DW, the answer, and the key moments on a timeline](https://raw.githubusercontent.com/MoaidHathot/Shofli/main/docs/images/results.png)

## Try it

You need the [.NET 11 SDK](https://dot.net) and a GitHub Copilot subscription you're signed in to.
First time? Run through [Setup](#setup) once.

```
dnx Shofli
```

That opens the card: paste a link, ask a question (or don't), and press **GO WATCH IT**. To skip
the card, pass the link and the question:

```
dnx Shofli -- https://www.youtube.com/watch?v=jNQXAC9IVRw "what animal is in it?"
```

If you'll use it often, install it:

```
dotnet tool install --global Shofli
shofli https://youtu.be/jNQXAC9IVRw
```

Two more commands are worth knowing:

- `shofli --doctor` checks .NET, your Copilot sign-in, the model, Zakira.Replay and its yt-dlp and
  ffmpeg toolchain, in about ten seconds. Run it before a live demo.
- `shofli --demo` puts on the whole show with scripted data. It needs no network and spends no tokens.

## Setup

Once per machine:

1. **Install the [.NET 11 SDK](https://dot.net).** Shofli runs on .NET 11, and it launches
   Zakira.Replay with `dotnet dnx`.
2. **Sign in to GitHub Copilot.** Shofli uses the account you're already signed in to with the
   GitHub Copilot CLI (run `copilot`, then `/login`) or the GitHub CLI (`gh auth login`), or a token
   in `GH_TOKEN`. You don't need the Copilot CLI installed for Shofli itself: the Copilot runtime
   ships inside Shofli's package.
3. **Install the video toolchain.** Zakira.Replay needs yt-dlp and ffmpeg, and yt-dlp needs a
   JavaScript runtime (deno or node) for YouTube:
   - Windows: `dotnet dnx Zakira.Replay --yes -- deps install media` installs yt-dlp and ffmpeg.
   - Linux and macOS: the same command installs yt-dlp; install ffmpeg with your package manager
     (`sudo apt install ffmpeg`, `brew install ffmpeg`).
   - All platforms: install [deno](https://deno.com) (or node) if you don't have either.
4. **Run `shofli --doctor`.** Every line should be green. The first run also downloads
   Zakira.Replay itself (about 170 MB) through `dnx`.

## The show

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

## Options

| Option | What it does |
|---|---|
| `shofli <video> [question...]` | Watch right away. Everything after the link is the question. |
| `-q`, `--question <text>` | The question, as an option. |
| `-m`, `--model <id or name>` | The Copilot model: `gpt-6.3-astra` by default. |
| `-r`, `--reasoning <effort>` | `none`, `low`, `medium`, `high`, `xhigh` or `max`: `xhigh` by default. |
| `--moments <5-10>` | How many key moments to pick (8 by default). |
| `--captions <langs>` | Override Replay's caption preferences, e.g. `fr,auto` for French first, then automatic selection. |
| `--stt` | Transcribe locally if captions can't be retrieved (slow; downloads a Whisper model). |
| `--cookies-from-browser <browser>` | Watch as you: use your browser's sign-in (see the [FAQ](#faq)). |
| `--cookies <file>` | The same, from an exported cookies file. |
| `--fresh` | Analyze again instead of reusing an earlier run of the same video. |
| `--plain`, `--json` | No animation: progress goes to stderr and the report (Markdown or JSON) to stdout. |
| `-o`, `--output <file>` | Also save the report (`.md` or `.json`). |
| `--theme <name>` | `matinee`, `popcorn`, `synthwave` or `noir`. |
| `--list-models` | Your Copilot models and the reasoning efforts each one supports. |
| `--doctor` | Check everything Shofli needs (add `--json` for machine-readable results). |
| `--demo` | The whole show with scripted data. |

`shofli --help` lists everything, including the display options (`--image`, `--ascii`,
`--no-motion`, `--no-mouse` and `--fps`). Shofli also respects `NO_COLOR` and `NO_MOTION`.

| Environment variable | What it does |
|---|---|
| `SHOFLI_MODEL`, `SHOFLI_REASONING` | The default model and reasoning effort. |
| `SHOFLI_REPLAY` | The Zakira.Replay package to run (`Zakira.Replay@0.17.5` by default). |
| `SHOFLI_COPILOT_HOME` | Copilot's home folder (otherwise `COPILOT_HOME`, then `~/.copilot`). |

## Keys

| Screen | Keys |
|---|---|
| Card | `Tab` next, `Enter` go, `Ctrl+V` paste, `F2` model, `F3` reasoning, `F4` theme, `Esc` quit |
| Watching | `Esc` stop, `Space` pause the animation, `T` theme |
| Verdict | `←` `→` moments, `Enter` open at that moment, `↑` `↓` scroll, `O` open the video, `C` copy the report, `N` new video, `Q` quit |

`F1` shows every key (so does `?`, except while you're typing in a text field). The mouse works
too: click the fields, the button, the model and reasoning chips, and the moments on the timeline.

## How it works

1. **Eyes.** Shofli runs `dotnet dnx Zakira.Replay@0.17.5 -- analyze`, a pinned version, launched
   without a shell. Zakira.Replay uses yt-dlp and ffmpeg to collect the metadata, the captions and
   24 frames, and lays the frames out on a labeled contact sheet. Its progress drives the pipeline
   on screen. When YouTube answers with its bot check, Shofli knocks again (see the [FAQ](#faq)).
2. **Brains.** One Copilot session, two prompts. The model reads the transcript and the contact
   sheet, then picks the key moments. Shofli captures the exact frames at those timestamps and tiles
   them into one labeled image, and the model writes the verdict, the summary and the answer,
   citing timestamps.
3. **The show.** Shofli draws everything itself: a diffing ANSI renderer, 2×4 subpixel block art, a
   Sixel encoder, and a critter made of anti-aliased shapes.

The Copilot session has no tools at all, so the model can only read what Shofli hands it and write
back. The session is deleted afterwards.

## Your data

What leaves your machine: the video's metadata, its transcript and two images (the contact sheet
and the key moments) go to the model through your own Copilot account.

What stays: Zakira.Replay keeps each run, including any downloaded media, where your Zakira.Replay
configuration says. Without one, runs go to `Shofli/runs` in your local application data folder:
`%LOCALAPPDATA%\Shofli\runs` on Windows, `~/.local/share/Shofli/runs` on Linux, and
`~/Library/Application Support/Shofli/runs` on macOS. Each watch saves `report.md` and `report.json`
in its run's `shofli` folder.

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
report its cell size.

**What's the `yt-dlp.conf` in Shofli's folder?**
Shofli writes it to give yt-dlp the extra YouTube clients described above. yt-dlp reads it only
when Zakira.Replay runs from Shofli's folder, so your own yt-dlp setup isn't affected.

**Copilot says I'm not signed in, or the model isn't available.**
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
`tools/pack.ps1` packs this machine's platform and prints the `dnx` command to try the result.
Releases are described in [docs/RELEASING.md](docs/RELEASING.md).

## License

[MIT](LICENSE)
