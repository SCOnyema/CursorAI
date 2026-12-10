# Gander AI

Gander AI is a Windows-native AI desktop companion being built incrementally.

Current status: **V1.0 — Working Without a Terminal**

Technology stack: C#, .NET 10, WPF

**Formerly CursorAI.** On first start Gander AI moves its data from `%LOCALAPPDATA%\CursorAI` to `%LOCALAPPDATA%\GanderAI` (settings, saved keys, logs, speech models), so nothing needs setting up again. Environment variables are now `GANDER_*`; the old `CURSORAI_*` names still work for now, and the log names each one to rename. Gander AI will not start while an old CursorAI is still running.

V0.1 Cursor Companion and V0.2 Controls & State are complete. V0.3.3 now includes two implementations of the provider-neutral vision boundary:

- `GeminiVisionProvider`, selected by default, using `gemini-3.8-flash` through the Gemini Interactions API
- `OpenAIVisionProvider`, using `gpt-5.4-mini` through the Responses API
- `ClaudeVisionProvider`, using `claude-opus-5-5` through the Anthropic Messages API (official Anthropic SDK)
- `OpenAICompatibleVisionProvider`, reaching any endpoint that speaks the OpenAI chat-completions API

There is no automatic fallback between providers unless you ask for one (see *Backup providers* below). The active provider is chosen by `GANDER_VISION_PROVIDER`, or in the settings window (**Ctrl + Alt + K**), which offers `gemini`, `openai` and `claude` along with their keys and models. A changed provider, key or model applies to the next request, with no restart. `compatible` is configured through environment variables only:

| Value | Reaches | Credential |
|---|---|---|
| `gemini` (default) | Google Gemini Interactions API | `GEMINI_API_KEY` |
| `openai` | OpenAI Responses API | `OPENAI_API_KEY` |
| `claude` | Anthropic Messages API | `ANTHROPIC_API_KEY` (model: `CLAUDE_MODEL`) |
| `compatible` | anything speaking the OpenAI chat-completions API | `GANDER_COMPATIBLE_API_KEY` (optional) |

```powershell
$env:GANDER_VISION_PROVIDER = "openai"
$env:OPENAI_API_KEY           = "<key>"
$env:OPENAI_MODEL             = "gpt-5.4-mini"   # optional; this is the default
```

Like Gemini, OpenAI requests are sent with storage turned off (`store=false`), so the response is not kept for later retrieval. Anthropic's API has no per-request retention setting, so Claude requests fall under Anthropic's API data-retention terms; the privacy disclosure says so. The request timeout is 120 seconds on every provider.

Claude responses are streamed, so first and last byte are measured like the other hand-rolled paths. Requests opt into Anthropic's server-side refusal fallbacks: if a safety classifier declines, Anthropic answers with a fallback model inside the same call instead of returning nothing. `CLAUDE_MODEL` (or the settings window) switches model, for example `claude-sonnet-5-5` or `claude-haiku-5-5` for faster, cheaper answers.

### Backup providers

Optional. List providers to try, in order, when the chosen one is temporarily unavailable - rate-limited (including an exhausted daily quota), overloaded, failing on the vendor's side, timed out or unreachable - in the settings window or as an environment variable:

```powershell
$env:GANDER_FALLBACK_PROVIDERS = "openai, gemini"
```

Nothing else moves a request on: a bad key, a bad request, a refusal or an unreadable answer is reported as it is, because another vendor would not fix it. When a backup answers, the response panel says which one and why (for example `answered by openai (claude unavailable)`), and the turn log records it as `answered_by` and `fallback_from`, so a screen is never sent to a second vendor silently.

### Other providers through the compatible endpoint

`compatible` exists so that one provider reaches many vendors: OpenRouter, Groq, Together, Azure OpenAI, and local model servers such as Ollama or LM Studio all expose `/chat/completions` with image content parts. Only the base URL and model change.

```powershell
$env:GANDER_VISION_PROVIDER     = "compatible"
$env:GANDER_COMPATIBLE_BASE_URL = "https://openrouter.ai/api/v1"
$env:GANDER_COMPATIBLE_MODEL    = "<a vision-capable model at that endpoint>"
$env:GANDER_COMPATIBLE_API_KEY  = "<key>"
```

Neither value has a default, because which models exist depends entirely on which endpoint is configured. The API key is optional, since local servers usually need none.

Chat-completions is used rather than OpenAI's newer Responses API precisely because third-party endpoints implement the former and almost none implement the latter. That is what makes this provider portable, and it is why `openai` remains a separate provider.

**Pointed at a local model server this sends nothing off the machine at all**, which removes both the request quota and the external trust boundary. Speech is already fully local, so that would make a build where nothing leaves the computer. The trade is real: local vision models read fine screen text less reliably, and guidance coordinates depend on exactly that.

Two cautions. Model identifiers and pricing move — this project has already had a default model head for retirement, and many older OpenAI identifiers stop working on 2026-10-23, so verify before committing to one. And nothing in the `openai` or `compatible` paths has been exercised against a live endpoint: no key and no local server were available when they were written, so treat the first real call as the test.

## Installing

Gander AI publishes as a single self-contained executable, so no .NET runtime install is needed:

```powershell
dotnet publish .\src\GanderAI.App\GanderAI.App.csproj -c Release -p:PublishProfileActive=true -o .\dist
```

That produces one file of roughly 78 MB at `.\dist\GanderAI.App.exe`. Copy it anywhere and run it. The build is unsigned, so Windows SmartScreen will warn on first launch.

On first run Gander AI shows what leaves your machine and asks you to agree before anything is sent. Declining is supported: local-only screenshots keep working and nothing is transmitted. It then opens settings if no key is configured, and shows a card listing every shortcut.

A **notification-area icon** is Gander AI's persistent surface: right-click it for every action with its shortcut beside it, or double-click to type a question. Without it an installed build would present a cursor-following eye and nothing else, with no way to learn that any shortcut exists.

Diagnostics are written to `%LOCALAPPDATA%\GanderAI\logs\ganderai-YYYYMMDD.log`, kept for seven days. Everything the console shows goes there too, so a problem is reportable even when Gander AI was never launched from a terminal. Logs can include window titles, which is why they are pruned rather than kept indefinitely.

On first run, with no key configured, Gander AI opens its settings window and says so in the response panel. Paste a Gemini API key there; a free one can be created at [aistudio.google.com/apikey](https://aistudio.google.com/apikey). Press **Ctrl + Alt + K** to reopen settings at any time.

Keys are encrypted with DPAPI for your Windows account and stored in `%LOCALAPPDATA%\GanderAI\settings.json`. The plaintext key never touches disk. That is better than a plain configuration file and is not a secret vault: anything running as your Windows account can decrypt it, which is unavoidable for a desktop application that has to use the key itself.

Environment variables still take precedence over anything saved in settings, so an existing development workflow is unaffected. The settings window names any field the environment is currently controlling rather than appearing to accept a value that will not take effect.

## Development shortcuts

- **Ctrl + Alt + A** (*Ask*) starts a spoken turn: Gander AI listens, captures the monitor containing the cursor, asks the active vision provider your spoken question, then reads the answer aloud. Where speech recognition is unavailable it falls back to toggling the Idle and Listening states.
- **Ctrl + Alt + S** (*Screenshot*) performs a local-only capture of the monitor containing the cursor and writes a PNG plus JSON context beneath `artifacts/captures/`. It sends nothing externally.
- **Ctrl + Alt + T** (*Type*) opens the response panel focused on its input box, so a question can be typed instead of spoken.
- **Ctrl + Alt + K** (*Keys*) opens settings, where API keys, the provider, and the model can be set without a terminal.
- **Ctrl + Alt + X** (*Stop*) stops whatever Gander AI is doing (a request, speech, a walkthrough or a task) from any application. Esc does the same only while the panel has keyboard focus.

Every action is also on the notification-area icon's menu, with its shortcut shown beside it.

A request in flight can be abandoned: press **Esc** in the response panel, click **Cancel** there, or use *Cancel the current request* on the tray menu. While a request is running Esc cancels it; otherwise Esc dismisses the panel. Cancelling stops Gander AI waiting but cannot un-send a request that has already left, so the provider's daily allowance may still have been spent — the panel says so rather than implying a refund.
- **Ctrl + Alt + Q** (*Quit*) shuts Gander AI down. The buddy is click-through with no taskbar entry, so this is the only way to stop it from the keyboard.
- **Ctrl + Alt + D** (*Explain*) captures the monitor containing the cursor and asks the active provider what the thing under your cursor is and what it does, in one or two sentences. (It used to ask for “what I'm looking at and what I can do here”, which got a tour of the whole screen every time.) During a walkthrough it means “I've done this step” instead.

When a provider locates the elements its answer refers to, Gander AI draws a highlight and label over each one on the monitor that was captured, and the buddy switches to its Guiding state. The overlay clears when the next turn begins and otherwise dismisses itself after twelve seconds. It is excluded from screen capture for the same reason the buddy is: highlights drawn for one question must not appear in the screenshot for the next.

Where the focused application exposes its contents through Windows UI Automation, each highlight is snapped from the model's estimate onto the element's exact bounds. Coverage varies enormously by application: measured 2026-10-12, Notepad exposed 42 usable elements in about 200 ms, while an Electron window exposed only its three window-chrome buttons behind nameless panes spanning the whole window. Applications that expose nothing usable keep the model's own coordinates, which are typically within a couple of pixels, so guidance never regresses because of this step.

Asking for coordinates roughly triples latency — measured 25.5s for a plain description against a real desktop versus 66s to 73s with element detection — which is why the request timeout is 120 seconds. It costs no extra requests: the answer and the coordinates arrive in the same call.

## Response panel

Answers, provider metadata, and failures appear in a panel beside the cursor, and the panel shows the current activity so a twenty-second request does not look like a hang. Press **Esc** to dismiss it.

It also takes typed input. That exists because dictation measurably mishears: open recognition returned “what about Michael and so” for a question about Kotter’s change model. Typing avoids that without giving up on-device speech, which costs nothing and sends no audio anywhere. A typed question runs through exactly the same pipeline as a spoken one.

Before this panel existed, everything went to the console, which only exists when Gander AI is launched from a terminal — so running the executable directly produced a cursor-following eye that reported nothing at all, including its own errors.

## Walkthroughs (“Show me”)

Ask to be led through a task, by voice or typing: “show me how to export this as a PDF”, “walk me through adding a printer”, “guide me to the display settings”. Gander AI then works one step at a time:

1. It takes a screenshot and asks for the single next step only.
2. It highlights that one control, shows and speaks one short instruction, and moves the panel out of the way if it covers the highlight. The highlight stays until you act.
3. Click the highlighted control and it looks again after a short pause, so a menu or dialog has time to open. For a step a click cannot signal, such as typing into a field, press **Ctrl + Alt + D** once you've done it.
4. It ends when the model sees the goal reached, or says it cannot see how to continue.

Guardrails, enforced in code rather than left to the prompt: at most 12 steps (12 paid requests) per walkthrough; the same step three times in a row stops it, since that usually means the click did not do what was expected; **Cancel** in the panel stops it at any point and clears the highlight. Only phrasings that ask to be led through a task start one: “show me what this does” is still an ordinary question.

A walkthrough sends a screenshot after each click on a highlight, not only on a shortcut, so the privacy disclosure says so and is asked again (version 4).

## Doing tasks for you

Ask Gander AI to do the task instead, as an instruction: “open adobe”, “close the window”, “can you open a new tab?”, “create a new folder for me”, or “do it for me”. Instructions starting with *open, close, click, start, launch, run, save, export, switch, go to, turn on/off, enable, disable, toggle, press, pin, minimise, maximise, quit* act directly. Verbs that more often ask about content (*make, find, change, add, show, create…*) act only with “for me”, so “make this paragraph shorter” stays an ordinary question, except when they make something new: “create a new folder on my desktop” acts. A plain question mark keeps it a question (“Open source licences: which one is this?”) unless it is a polite request (“could you close this window?”). It uses the same one-step-at-a-time loop as a walkthrough, but each step proposes an action:

- **click** or **right-click** one highlighted control (right-click opens context menus, such as the desktop's *New › Folder*),
- **press** one key or shortcut, such as Ctrl + S, Enter or Escape, or
- **type** one line of text into a highlighted field, such as a web address, a search or a file name. The panel shows the exact text before you approve, and typing never presses Enter: that is its own approved step, or
- **scroll** up or down over a highlighted area, at most 10 notches at a time. Scrolling only changes the view, so it carries no warning, and repeated scrolls do not count as repeating steps, or
- **wait** two seconds and look again, while a page or window is still loading. That needs no approval.

Nothing happens until you approve it. The panel says exactly what it will do (“Approve to let Gander AI click "File"”); press **Approve** or **Ctrl + Alt + D** to go ahead, or **Ctrl + Alt + X** to stop. Clicking the control yourself counts too.

**Approve all** approves the action on offer and every later *ordinary* action in the same task. Each one is then shown for a moment (“About to click "New tab"”) before it happens, so you can read it and press **Ctrl + Alt + X**. Anything with an amber warning still stops and asks, and Approve all is never offered on those. That includes **Enter**, which can submit a form or send a message. It ends with the task: the next task asks again from the start. After each action it takes a fresh screenshot to check the action worked before proposing the next.

Safety rules, applied in code whatever the model says:

- **Never into secrets.** Gander AI refuses to type into a field Windows marks as a password box, checked both before clicking and on whatever has the focus after the click, or into anything labelled or described as a password, PIN, card number, security or verification code, or recovery key. Those steps are handed back to you.
- **One line at a time, at most 500 characters.** Text with a line break or other control character is refused, because a line break sends the message in most chat boxes.
- **Dragging is not supported.** Those steps are handed back to you.
- **Windows-key shortcuts are refused**, because they act on Windows itself rather than on the application. So are key names Gander AI does not recognise.
- **Warnings for actions that are hard to undo.** Anything that looks like sending, posting, paying, buying, deleting, installing or uninstalling, signing out, or closing a window (Alt + F4, Ctrl + W, Ctrl + Q, Delete) is flagged in amber before you approve. The model's own risk flag can add a warning but never remove one.
- **The target is checked just before acting.** A click is refused if Gander AI's own window, or a different program from the one under the spot when it was highlighted, now covers it. That allows taskbar targets, which belong to Windows Explorer rather than the application in front, and apps such as Edge and VS Code that run several processes. Keys are refused if a different application has come to the front. If you approved with the shortcut, Gander AI waits until you let go of Ctrl and Alt, so the click is not sent as Ctrl + Alt + click.
- **The walkthrough limits still apply:** at most 12 steps, and three identical steps in a row stop it.
- **What Gander AI did is listed in the terminal at the end, never in the log file.**

**Highlight accuracy.** Highlights snap to the exact bounds of the control Windows reports under them, when the application reports its controls. Chrome-based applications (Edge, Chrome, VS Code, other Electron apps) build that list only when asked and drop it when idle, so Gander AI asks as soon as the screenshot is taken, while the model is thinking, and asks once more if the list still looks empty. Measured 2026-12-04 once awake: VS Code 404 on-screen controls (1.9 s to read), Edge 71 (0.14 s). The read runs in the background, so the buddy no longer freezes on large windows. The log says which program was read and how many targets snapped.

**Tasks are quiet until the end.** In a task each step's sentence is shown in the panel but not spoken, so a step takes as long as the model and the action, not as long as reading it aloud. The final result, done or stuck, is spoken, and so is any step that needs you.

**Your turn, and talking to a task.** When the model needs you, to answer a question (“Which size do you want?”) or to do something it may not (a password), the panel says *Your turn* and reads the step aloud. Type into the panel while a task runs and your message goes to the task: any action on offer is dropped, not performed, and the next step is worked out with your message, which is sent with every later step. Typing *stop* or *cancel* stops the task. Typing a new task (“open settings”) stops this one and starts that.

**Administrator windows are handed back up front.** Windows does not let an ordinary program send clicks or keys to a window running as administrator, and it drops them without saying so. Gander AI checks before offering approval and, if the target window is elevated and Gander AI is not, hands the step back with that explanation instead of acting and then seeing nothing change.

## Conversations and follow-ups

Every question, whether spoken, typed or from **Ctrl + Alt + D**, is answered with the last few questions and answers of the conversation as context, so “and then what?” or “where is that?” makes sense. The current screenshot is always attached and wins over anything said earlier; earlier screenshots are never kept or re-sent.

- Up to six earlier exchanges are kept, as text, **in memory only**. Nothing is written to disk and quitting forgets it.
- A conversation ends after ten minutes without a question, or immediately with *New conversation* on the tray menu.
- The response panel shows `follow-up to N earlier` whenever history was sent, so it is never sent unnoticed.
- Only answered questions are remembered; a failed or cancelled one is not.

The model is told what Gander AI is and how to answer: answer the question asked rather than narrating the screen, mention the cursor only when it matters, and give numbered steps for “how do I”. Before this the prompt was screen geometry plus the question, and Ctrl + Alt + D asked a fixed development question, *“What am I looking at, and what is under my cursor?”*, which is why answers kept opening with exactly that.

While a request is in flight it owns the buddy's visual state: the idle/listening toggle is refused rather than cancelling the Thinking animation, and when the request ends the state that was current beforehand is restored.

If another application already owns one of these shortcuts, Gander AI starts anyway and lists the unavailable ones on stderr; only losing all three is fatal.

The defaults are three-key combinations rather than four-key chords, so each is one left-hand motion, and the letters are mnemonic: **A**sk, **S**creenshot, **D**escribe, **Q**uit.

Only one Gander AI process may run per signed-in user. A second launch exits immediately with an explanation rather than starting, because two instances compete for the same global hotkeys and the loser reports them as owned by “another application” — true, but confusing when that application is itself.

Shortcuts are configurable because `RegisterHotKey` is a system-wide, first-come claim: whichever process registers a combination first owns it until it exits, and Windows offers no way to ask who that is. Measured on the development machine, only `Ctrl + Alt + Space` and `Alt + F4` were already owned out of 51 combinations tried, while all 26 `Ctrl + Alt + <letter>` combinations were free. The earlier `Ctrl + Alt + Space` default was simply unlucky; input-method switchers and launcher tools commonly claim it.

```powershell
$env:GANDER_HOTKEY_ACTIVATE = "Ctrl + Alt + A"
$env:GANDER_HOTKEY_CAPTURE  = "Ctrl + Alt + S"
$env:GANDER_HOTKEY_VISION   = "Ctrl + Alt + D"
$env:GANDER_HOTKEY_QUIT     = "Ctrl + Alt + Q"
$env:GANDER_HOTKEY_TYPE     = "Ctrl + Alt + T"
$env:GANDER_HOTKEY_SETTINGS = "Ctrl + Alt + K"
$env:GANDER_HOTKEY_STOP     = "Ctrl + Alt + X"
```

On keyboard layouts that use **AltGr** to type accented characters, AltGr is `Ctrl + Alt`, so these defaults can collide with ordinary typing. Override them if that applies to you.

Accepted forms are any combination of `Ctrl`, `Alt`, `Shift`, and `Win` plus one key: a letter, a digit, `F1`-`F24`, or a name such as `Space`, `Enter`, `Delete`, or `PageDown`. Malformed text stops startup and names the variable at fault; a combination with no modifier is rejected, because it would capture that key system-wide.

## Voice

Speech recognition uses **Whisper** and synthesis uses **Piper**, both running locally. Neither sends anything anywhere. Microphone audio never leaves the computer, so voice stays inside the local trust boundary and consumes none of the vision provider's request quota. Only the screenshot and the recognised question cross the boundary, exactly as the **V** shortcut already does.

Voice input is **push-to-talk**: hold **Ctrl + Alt + A** while speaking and release to transcribe. Whisper cannot stream, so the utterance needs an explicit end; this also removes the old engine's voice activity detection, which truncated sentences mid-way. A single utterance is capped at twenty seconds.

### A better voice

The built-in Windows voice sounds robotic. Piper is a local neural synthesiser that sounds markedly better, and like the Whisper model it is supplied rather than bundled — **nothing is downloaded automatically**. With Piper absent, Gander AI uses the Windows voice and prints what to install.

```powershell
# extract piper_windows_amd64.zip from github.com/rhasspy/piper/releases (about 21 MB) into:
#   %LOCALAPPDATA%\GanderAI\tts\piper
# then add a voice (about 60 MB) from huggingface.co/rhasspy/piper-voices:
#   en/en_US/lessac/medium/en_US-lessac-medium.onnx  and  .onnx.json
$env:GANDER_PIPER_VOICE = "en_US-amy-medium"   # optional; default is en_US-lessac-medium
```

The engine binary is the MIT-licensed archived release, deliberately: the maintained repository is GPL-3.0 and ships only a Python wheel for Windows. Gander AI runs Piper as a separate process and distributes no part of it, so it contains no GPL code either way. Voices from `rhasspy/piper-voices` are MIT.

Piper is kept running rather than started per answer. Measured on the development machine: started per answer it took 6.74s for 9.8s of speech, of which only 1.55s was inference; held open, audio begins after about 0.65s on the first answer and 0.45s thereafter. The Windows voice begins effectively instantly, so the half second buys the better voice.

Markdown is stripped before playback either way, since a synthesiser reads `**Export PDF**` aloud as “star star Export PDF star star”.

### Whisper models

Models are read from `%LOCALAPPDATA%\GanderAI\models` and **nothing is ever downloaded automatically** — these files are hundreds of megabytes, which is not a decision software should make behind a hotkey press. With no model present Gander AI falls back to the legacy Windows recognizer and prints exactly which file to fetch and where to put it.

```powershell
mkdir $env:LOCALAPPDATA\GanderAI\models
curl -L -o $env:LOCALAPPDATA\GanderAI\models\ggml-small.en.bin `
  https://huggingface.co/ggerganov/whisper.cpp/resolve/main/ggml-small.en.bin
$env:GANDER_WHISPER_MODEL = "base.en"   # optional; default is small.en
```

Sizes verified by HTTP HEAD on 2026-10-14: `tiny.en` 74 MB, `base.en` 141 MB, `small.en` 465 MB, `medium.en` 1463 MB.

Transcription of a 5.7-second utterance, measured on the development machine: `base.en` 2.9s warm, `small.en` 8.4s warm. Both transcribed the synthesized test phrase perfectly, so that measurement says nothing about their relative accuracy on real speech with background noise and an accent — which is where the larger model is expected to earn its size. `small.en` is the default for that reason; set `GANDER_WHISPER_MODEL=base.en` to trade accuracy for roughly three times the speed. The spoken reply has markdown stripped first, since a synthesiser otherwise reads `**Export PDF**` as “star star Export PDF star star”, and is shortened to roughly 600 characters at a sentence boundary.

### Speaking while the answer streams

With `claude`, the answer appears in the panel and is spoken sentence by sentence while it is still arriving, rather than after the whole reply is in. The model is asked to write its answer first, then a line `<<<TARGETS>>>`, then the highlight boxes as JSON. Everything from that marker on is never shown or spoken; the highlight is drawn once it has arrived. If the block is missing or malformed, the answer is still spoken and shown, no highlight appears, and a warning goes to the console.

A backup provider is only tried before any text has arrived: once a sentence may have been spoken, a failure is reported rather than starting the answer again elsewhere. Esc or a new hotkey stops the stream, the queued sentences and the audio together.

`openai`, `gemini` and `compatible` do not stream yet; their answers are spoken once complete, as before. To turn streaming speech off for every provider:

```powershell
$env:GANDER_STREAMING_SPEECH = "off"
```

The Whisper engine's own native DLLs (about 1.9 MB, MIT) are embedded in the published executable and written to `%LOCALAPPDATA%\GanderAI\runtimes` on first start. Whisper.net only looks for them beside the application, which a single-file build cannot satisfy, so before this every published voice turn recorded the question and then failed with `FileNotFoundException`. They are checked at startup, so if they still cannot load, Gander AI says so and falls back to the Windows recognizer instead of failing mid-question.

Voice depends on machine state Gander AI does not control: an installed speech recognition language, a microphone, an output device. Any of those missing is reported at startup and disables only voice; vision by hotkey keeps working.

## API keys

Keys are normally set in the settings window described above. For development they can also come from the environment, which takes precedence:

```powershell
$env:GEMINI_API_KEY = "<your-api-key>"
dotnet run --project .\src\GanderAI.App\GanderAI.App.csproj
```

Replace the placeholder locally. Never hard-code or commit the real key.

`GEMINI_MODEL` is optional and overrides the default model without a rebuild:

```powershell
$env:GEMINI_MODEL = "gemini-3.5-flash"
```

The default is `gemini-3.8-flash`. Transient capacity failures are retried up to three times. Do not select `gemini-3.6-flash`, which retires 2026-11-19.

### Free-tier quota

The Gemini free tier allows **20 requests per day, per model**. Each **Ctrl + Alt + D** press, and each spoken turn, spends one. When the daily allowance is gone the API answers 429 with `Retry-After` set hours ahead; Gander AI reports that and stops rather than retrying, because retrying would spend further requests to receive the same refusal.

Because the quota is per model, `GEMINI_MODEL` is also the way to keep testing after exhausting one. Measured on 2026-10-08: a full-resolution 1920x1080 call to `gemini-3.5-flash` completed in 4.4 seconds; `gemini-3.8-flash` under heavy load exceeded 30 seconds, which is why the request timeout is 60 seconds.

These assignments affect only the current PowerShell process/session and child processes started from it.

## Privacy boundary

The buddy window is excluded from screen capture via `SetWindowDisplayAffinity(WDA_EXCLUDEFROMCAPTURE)`. Before this, the window—layered because of `AllowsTransparency`—was pulled into Gander AI's own screenshots by `CAPTUREBLT`, covering an 80x80 pixel region at cursor+(20,20) and occluding the very thing the cursor pointed at.

Agreement is recorded per disclosure version, so a future change to what is sent asks again rather than inheriting the old answer. The response panel names the provider while a request is in flight, so the moment your screen leaves the machine is visible rather than implied.

Screenshots and foreground window titles can contain sensitive or private information. No automatic capture, background monitoring, periodic screenshots, or screen recording occurs. The local **Ctrl + Alt + S** shortcut never uploads data. Only an explicit **Ctrl + Alt + D** press, a typed question, a spoken turn started with **Ctrl + Alt + A**, or a click on a highlighted control during a walkthrough you asked for sends the current monitor screenshot and selected context to the active provider: Google’s Gemini Interactions API by default, or OpenAI’s Responses API or a configured compatible endpoint when one of those is selected. A spoken turn additionally sends the recognised *text* of your question. Each request also carries the text of up to six earlier questions and answers from the current conversation, held in memory only and dropped after ten minutes idle; agreeing to the disclosure before this was added does not cover it, so it is asked again. **No audio ever leaves the machine, in either direction.** Recordings are held in memory, transcribed locally by Whisper, and discarded; they are never written to disk. Spoken replies are synthesised locally by Piper, or by the Windows voice, from text that is already on this machine. No cloud speech service is used for recognition or for synthesis. Gander AI explicitly sends `store=false` to Gemini and to OpenAI, so the request is not retained for later retrieval or continuation. That is what Gander AI asks for, not a claim about either provider’s broader processing or data-use practices. Compatible endpoints vary in what they accept, so nothing is promised there.

Developers using Gemini’s free tier should avoid testing with sensitive or private screens and review Google’s current Gemini API data-use terms before submitting real sensitive information.
