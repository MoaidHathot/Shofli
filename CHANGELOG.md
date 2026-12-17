# Changelog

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
