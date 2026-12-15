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
| `-m`, `--model <id or name>` | The Copilot model: `gpt-6.3-astra` by default, or set `SHOFLI_MODEL`. |
| `-r`, `--reasoning <effort>` | `none`, `low`, `medium`, `high`, `xhigh` or `max`: `xhigh` by default, or set `SHOFLI_REASONING`. |
| `--moments <5-10>` | How many key moments to pick (8 by default). |
| `--stt` | Transcribe locally when a video has no captions (slow; downloads a Whisper model). |
| `--cookies-from-browser <browser>` | For age-restricted or members-only videos (`edge`, `chrome`, `firefox`). |
| `--plain`, `--json` | No animation: progress goes to stderr and the report (Markdown or JSON) to stdout. |
| `-o`, `--output <file>` | Also save the report (`.md` or `.json`). |
| `--theme <name>` | `matinee`, `popcorn`, `synthwave` or `noir`. |
| `--list-models` | Your Copilot models and the reasoning efforts each one supports. |
| `--doctor` | Check everything Shofli needs (add `--json` for machine-readable results). |
| `--demo` | The whole show with scripted data. |

`shofli --help` lists everything, including the display options (`--image`, `--ascii`,
`--no-motion`, `--no-mouse` and `--fps`). Shofli also respects `NO_COLOR` and `NO_MOTION`.

## Keys

| Screen | Keys |
|---|---|
| Card | `Tab` next, `Enter` go, `Ctrl+V` paste, `F2` model, `F3` reasoning, `F4` theme, `Esc` quit |
| Watching | `Esc` stop, `Space` pause the animation, `T` theme |
| Verdict | `←` `→` moments, `Enter` open at that moment, `↑` `↓` scroll, `O` open the video, `C` copy the report, `N` new video, `Q` quit |

`F1` shows every key (so does `?`, except while you're typing in a text field). The mouse works
too: click the fields, the button, the model and reasoning chips, and the moments on the timeline.

## How it works

1. **Eyes.** Shofli runs `dotnet dnx Zakira.Replay@0.17.4 -- analyze`, a pinned version, launched
   without a shell. Zakira.Replay uses yt-dlp and ffmpeg to collect the metadata, the captions and
   24 frames, and lays the frames out on a labeled contact sheet. Its progress drives the pipeline
   on screen.
2. **Brains.** One Copilot session, two prompts. The model reads the transcript and the contact
   sheet, then picks the key moments. Shofli captures the exact frames at those timestamps and tiles
   them into one labeled image, and the model writes the verdict, the summary and the answer,
   citing timestamps.
3. **The show.** Shofli draws everything itself: a diffing ANSI renderer, 2×4 subpixel block art, a
   Sixel encoder, and a critter made of anti-aliased shapes.

The Copilot session has no tools at all, so the model can only read what Shofli hands it and write
back. The session is deleted afterwards.

## Requirements and your data

- **.NET 11 SDK.** Shofli runs on .NET 11 and launches Zakira.Replay with `dotnet dnx`.
- **GitHub Copilot.** Shofli uses the account you're signed in to: the GitHub Copilot CLI's login,
  the GitHub CLI (`gh auth login`), or a token in `GH_TOKEN`. The Copilot runtime itself ships
  inside Shofli's package, which comes in one build per platform (Windows, Linux and macOS, each on
  x64 and Arm64), so `dnx` downloads only yours.
- **yt-dlp and ffmpeg**, which Zakira.Replay uses. `shofli --doctor` tells you whether they're
  missing, and `dotnet dnx Zakira.Replay --yes -- deps install media` installs them. For YouTube,
  yt-dlp also needs a JavaScript runtime such as deno or node.

What leaves your machine: the video's metadata, its transcript and two images (the contact sheet
and the key moments) go to the model through your own Copilot account.

What stays: Zakira.Replay keeps each run (including any downloaded media) where your Zakira.Replay
configuration says, or in `Shofli/runs` under your local application data folder. Each watch saves
`report.md` and `report.json` in its run's `shofli` folder.

| Variable | What it does |
|---|---|
| `SHOFLI_MODEL`, `SHOFLI_REASONING` | The default model and reasoning effort. |
| `SHOFLI_REPLAY` | The Zakira.Replay package to run (`Zakira.Replay@0.17.4` by default). |
| `SHOFLI_COPILOT_HOME` | Copilot's home folder (otherwise `COPILOT_HOME`, then `~/.copilot`). |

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
