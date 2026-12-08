# Changelog

## [Unreleased]

- Kam runs on .NET 10 (.NET 9 support ended on 2026-11-10). Building from source needs the .NET 10 SDK.

## [0.3.0] - 2026-11-29

Third pre-release. Same download and first run as before: unzip `Kam-0.3.0-win-x64.zip` (Windows 10/11 x64, self-contained, not code-signed) and run `Kam.exe`, then add a model in Settings > AI Runtime.

Highlights: subagents with a `task` tool and a live Graphs page; a calmer window without the Activity panel; stricter permission rules for file paths, plugin tools and web fetches; Kam shows a notice instead of closing on an interface error.

Known limits:

- Windows x64 only, not code-signed, no installer.
- Read-only tool calls run together; writes and commands run one at a time. A turn starts at most 12 subagents, and a subagent cannot start subagents.
- The local Whisper `large-v3-turbo` model needs a GPU with a Vulkan driver to be usable.

Changes:

- Permission rules normalise file paths before they match, cover the arguments of move, copy and create-folder calls, and "Always allow" on a file call saves a rule for that folder instead of one for every path.
- Tools from plugin MCP servers always ask for approval.
- Web fetch refuses addresses that resolve or redirect to the local network.
- MCP tool calls time out after 2 minutes instead of waiting without limit.
- A single long task can now be compacted.
- A tool provider that fails to load no longer breaks the turn; the other tools still work.
- Subagent tokens count toward the turn's total, and a turn starts at most 12 subagents.
- Kam shows a notice instead of closing when an interface error happens, no longer blocks Windows sign-out, runs as a single instance, and checks for a new version once a day.
- Diagnostics and the error dialog follow the interface language.
- Shell commands: the destructive-command check now sees through `iex`, encoded PowerShell commands, more wrappers (`wsl`, `timeout`, `xargs -n 1`, `sudo -u`), a single `&` and in-word escapes. "Always allow" on a command with flags, such as `git -C x status` or `cmd /c dir`, saves that exact command instead of every `git` or `cmd` call, and saved rules never match a command that spans lines or nests another in parentheses.
- Shell commands no longer inherit environment variables that look like keys or tokens (`*_TOKEN`, `*_API_KEY`, `*_SECRET`, `OPENAI_*` and similar). List a variable in the `shell.passEnvironment` skill option to pass it, for example `GH_TOKEN` for `gh`.
- Shell output is kept in a bounded buffer, and a command returns two seconds after it exits even when a background process it started keeps the output open.
- Fixed: the update check found nothing while every release was a pre-release. A 0.x build now sees newer pre-releases.
- Subagents: the agent starts subagents on its own with a `task` tool when work splits well. An explorer reads files and local state, a researcher also reads the web, and a general subagent may change things. Each one runs its own tool loop with its own context on the task's model and returns a report to the main agent; it cannot start subagents itself. Starting one needs no approval, but every risky call it makes asks you in the task like the main agent's. Explorers and researchers started in one response run at the same time; a general subagent runs alone. In the chat, a subagent's steps sit indented under the step that started it, labelled with its type, and that step shows how many steps it took and what it is doing now.
- Graphs is a working page: for every task that started subagents it draws a live graph of the main agent, the subagents that ran at the same time and the points where the main agent picked up their reports. Select a subagent to see its brief, tool calls, time, tokens and report, or stop it; the main agent is told and carries on. "View in graph" on a chat step or a Runs row opens it there. Runs lists subagent runs too. Finished runs are kept in `%AppData%/Kam/subagent-runs.jsonl`.
- A calmer window: the Activity panel beside the chat is gone, and how full a task's context is now shows as a small percentage in the composer bar; click it to compact the task. The rail lists Prompts, Agents, Loops and Graphs without step numbers or "partial"/"planned" badges, and drops Agent Builder, the "Spend today" card, Skills and Diagnostics. Skills opens from Extensions ("Skill tests and policies") and Diagnostics from Settings, and both from Ctrl+K. The key hints under the composer moved into its placeholder, the "Hey Kam" pill shows only while the wake phrase is listening, and Loops, Runs and Agents lost their "coming soon" cards, top counters and repeated CLI details. In command mode (`AgentRuntime:Enabled=false`) skill previews that wait for approval now show on Needs you.
- Fixed: Kam could close without a message ("internal error in the .NET Runtime", 0x80131506) a while after start, or when you changed settings. The microphone list's device-change listener was not kept alive, so the next audio device notification from Windows reached an object the garbage collector had already freed. It is now kept for as long as it is registered and unregistered on close.
- Fixed: a subagent that was stopped or ran out of steps showed as done in the chat while Graphs and Runs called it cancelled or failed. Its step now shows a cross and why it stopped, live and in a reopened task.
- Narrow windows: the task title shortens before the model picker and chat menu do, and a graph that does not fit shrinks until every node shows (never past 100%) until you zoom or move a node. Settings > Advanced shows the app's real version instead of a fixed "v1.0.0". The Turkish rail says "İstemler" like the Prompts page.

## [0.2.0] - 2026-11-25

Second pre-release. Same download and first run as 0.1.0: unzip `Kam-0.2.0-win-x64.zip` (Windows 10/11 x64, self-contained, not code-signed) and run `Kam.exe`, then add a model in Settings > AI Runtime.

Highlights: the Kam Studio look with a Tasks workbench, Needs you and Runs; the Build pages (Prompts, Agents, Loops) and a Ctrl+K command palette; retries on temporary model errors; read-only tool calls run in parallel; optional Codex CLI handoff (off by default); DeepSeek as a provider.

Known limits:

- Windows x64 only, no installer and no automatic updates.
- One agent loop per turn. Read-only tool calls run together; writes and commands run one at a time. There is no `task` tool for full subagents, and Graphs and Agent Builder are not built yet.
- The local Whisper `large-v3-turbo` model needs a GPU with a Vulkan driver to be usable.

Changes:

- Model errors: a request that fails with a temporary error (timeout, 429, 5xx, a dropped connection or stream) is sent again up to three times, after 2, 4 and 8 seconds. The provider SDKs' own hidden retries are off for the agent loop, so three is the real cap and every retry is visible. Stop cancels the wait. If the stream broke after some text, the reply starts over and the partial text is removed. Errors you have to fix end the turn at once and say what to do: a rejected API key, no quota or balance, an unknown model or endpoint, a conversation too long for the model (send `/compact`) or a request the provider refused. `AgentRuntime:MaxModelRetries` and `AgentRuntime:ModelRetryBaseDelayMilliseconds` change the cap and the first wait; each retry is an `AgentModelRetryScheduled` event and a `MODEL_RETRY` line in the activity log.
- Parallel tool calls: when the model asks for several tools in one response, the read-only ones (Read and Network risk) run at the same time, up to 8 (`AgentRuntime:MaxParallelToolCalls`; 1 turns it off). A call that writes, runs a command, acts outside the machine or delegates waits for the reads before it and runs alone. Every call still passes the permission rules on its own, approvals are asked one at a time, and results go back to the model in the order it asked.
- Tasks: a tool step's header shows what the call acts on (the command, file or search text) next to the tool's name, so six "Read File" steps can be told apart without opening them; the tool id moved to the header's tooltip. Steps in a reopened task keep their name and risk badge: a saved shell command showed as "shell_run shell_run" with a "read" badge.
- The Build ladder works: Prompts lists your Markdown prompts (slash commands) with a preview, and can use one in a new task, open it, or start a new one in your commands folder. Agents lists the role agents tasks created (task, model, tool calls, answer or error) and the coding CLIs Kam found. Loops lets you set the step limit, the longest tool result and the context budget; changes apply to the next message. Graphs and Agent Builder are not built yet, and their pages say what already works toward them and link to it. Runs lists every task and role-agent run with model, status and time; the spend card opens it.
- Ctrl+K and the top bar search open a command palette: tasks, pages, prompts and actions in one search, with arrow keys, Enter and Esc.
- DeepSeek is a provider in Settings: pick it, paste a key from platform.deepseek.com, and Kam uses https://api.deepseek.com/v1 with DeepSeek V4 Flash (the default) or V4 Pro, or any model from the live list.
- The window buttons line up with the 48px top bar, also maximized on a second monitor. Pages use the full window width instead of a centered 1040px column, and rail tooltips open beside the rail so they no longer cover the next row.
- Codex CLI as a subagent: Integrations has a "Coding agent CLIs" card that lists Codex and Claude Code with their versions and sign-in state. With Codex switched on, the agent gets a `cli_agent_run` tool that hands a task to your signed-in Codex CLI (`codex exec --json`), so it runs on your ChatGPT plan. Runs start read-only, need your approval every time (even in Full auto, and without "Always allow"), and return Codex's answer, the files it changed and the commands it ran. Kam never reads the CLI's tokens. Claude Code is shown but not offered yet, because Anthropic's terms do not clearly allow it.
- Contrast fixes from the Kam Studio review: off switches use a track that stands out from cards and the knob (3:1), the light theme's muted text and error red are darker (4.5:1 on hovered rows and surfaces), and the light accent tint applied at start matches the theme file.
- Kam Studio look: the app takes the prototype's palettes (dark and light), Geist and Geist Mono type (bundled, SIL OFL) and its controls: smaller buttons, chips, risk badges (read, write, shell), panels, segmented tabs and a 30x17 switch. The sidebar is a 232px rail with Work, a numbered Build ladder (Prompts, Agents, Loops, Graphs, Agent Builder) and Manage. The top bar is 48px with search, the wake phrase pill and a mic button. Tasks is a three-pane workbench (270px list, thread, 290px Activity pane) with flat task rows, accent user bubbles, plain agent replies (Kam's own notices keep a System label), risk badges on tool steps and a composer with Attach, mode, mic and Send plus key hints. Needs you lists approvals as rows in one panel. Layout follows 1280, 980 and 760px breakpoints; the window can shrink to 640px.
- Settings > Appearance: pick the theme (dark or light, now remembered across starts) and an accent color: Violet, Blue, Teal, Green, Rose or Graphite. The choice recolors buttons, links, selection, switches and the logo at once. Every preset keeps button and accent text at 4.5:1 contrast or more; the dark theme's button hover is darker so its text stays readable.
- Tasks: the list is grouped into Needs you, Running and Recent, and drops the "Chats" header; search says tasks. The title bar has a search field (Ctrl+K) and shows when the "Hey Kam" wake phrase is on. The Activity panel's Context tab shows only the task's context; Plan trace and Skill results moved to Event stream.
- Activity panel, Context tab: a "This task" section shows how full the selected task's context window is (for example "54.4k of 64k tokens", with a meter that turns orange near the budget), how often it was compacted, and a Compact now button. After a compaction the size is measured again on the next turn. The size comes from the last model request of the latest turn; `AgentTurnCompleted` now carries it as `ContextTokens`.
- Sidebar: grouped into Work (Tasks, Needs you), Build (Skills, Extensions) and Manage (Integrations, Diagnostics, Settings). Tasks shows how many tasks are running. The new Needs you page lists every tool call waiting for approval across all tasks, with Approve, Always allow, Deny and Open task, and its count shows in the sidebar.
- The agent prompt says to reply in the language of the latest message, even when tool output or files are in another language, and gives the time zone as an offset (UTC+03:00) instead of a city name. An English request on a Turkish-region PC got a Turkish reply.
- Settings: while the agent model has no key, its card names the planner model chat actually runs on ("No key here yet, so chat uses gpt-5.5 on OpenAI from the planner profile") instead of saying nothing is set up.
- A tool step's time no longer includes the wait for your approval: a command approved after 25 s that ran in 0.4 s shows 0.4 s.
- Tasks: the workbench page is now called Tasks (Görevler) and lives in its own view. Task rows show an orange dot and "Needs approval" while a tool call waits for you, and an accent dot while the agent works. Finished tool steps fold to one line with their duration; click one to see its arguments and result. Steps waiting for approval or that failed stay open.
- Activity panel: shown only beside the chat, with a close button and a way back from the chat header. Its first tab, Steps, shows the latest turn in the selected chat: each tool call with its outcome and time, then the totals for tools, time and tokens. The second message box on other pages is gone, so those pages use the full width.
- Diagnostics leads with four plain status cards (model, tools, MCP servers, voice), each with one action when something needs attention; the technical checklist and reports moved under "Details for troubleshooting".
- Skills, Integrations and Extensions: no developer message on a clean profile, status badges in sentence case with colours that match their meaning, and the Docs link in the same place on every Discover card.
- Settings says whether the agent model still needs a key instead of showing an internal profile id.
- The window is named "Kam" for the taskbar and Alt-Tab, without drawing the name over the logo, and the separate full-screen button is gone. The light theme separates sidebar, page and cards more clearly, and off switches use a muted knob.
- First run: with no model connected, the empty workbench shows a setup card (OpenRouter, Ollama, OpenAI, Anthropic) that opens Settings on that provider, and a chat that already has messages shows a "Set up" strip above the composer.
- Settings: the agent model comes first, with Test Connection next to its key; the command mode planner moved under an "advanced" toggle. Test Connection checks whichever profiles are set up instead of always requiring the planner. The duplicate "Start minimized" switch is gone.
- Workbench copy: the thread list and chat header drop the "Agent threads" and "Conversation timeline" subtitles, thread rows show the status only while the agent works, and 22 icon-only buttons have accessible names.
- File writes, moves, copies and deletes retry briefly when another process (usually the virus scanner) holds a file it just wrote. Moving a file 300 ms after writing it failed about one time in four on a test machine.
- Agent task eval: `--agent-task-eval` in the console host runs 16 multi-step file tasks (8 in English and Turkish) through the real agent loop, each in a fresh temp workspace where only file tools inside it may run, and checks the files afterwards. First results in [evals/agent-tasks](evals/agent-tasks/README.md).
- File, app and web-research tools return English text, with failures starting with `Error:`. They returned Turkish, and models often answered English requests in Turkish.
- Skill routing eval: `--skill-routing-eval` in the console host sends 48 English and Turkish requests through the JSON planner and through native tool calling, and scores the skill and arguments each model picks. First results in [evals/skill-routing](evals/skill-routing/README.md).
- Skill arguments can list allowed values: they reach the tool schema as `enum` and the planner prompt as "one of", and the validator enforces them. Device control now lists its devices and actions, so models no longer send values such as `volume_up` that the handler rejects.
- Clipboard skills have descriptions, including the Turkish word *pano*, so "Panoda ne var?" routes to the clipboard.
- The agent prompt tells the model to make a requested risky call and let Kam's approval settings ask, instead of asking "are you sure?" in its reply first.

## [0.1.0] - 2026-11-24

First downloadable build. Pre-release: expect rough edges.

**Download:** `Kam-0.1.0-win-x64.zip` for Windows 10/11 x64. It is self-contained, so no .NET install is needed. Unzip and run `Kam.exe`. The build is not code-signed; SmartScreen may ask for "More info" > "Run anyway".

**First run:** open Settings > AI Runtime and add a model (OpenRouter, OpenAI, Anthropic, Ollama or another OpenAI-compatible endpoint). Until then the title bar shows "Set up a model" and chat tells you what is missing.

What is in it:

- A tool-calling agent loop with built-in skills for apps, files, shell, web search, clipboard and windows.
- Permission modes (Ask, Auto-edit, Full auto) with allow and deny rules for every tool call.
- MCP servers, Agent Skills, plugins and Markdown slash commands, managed on the Extensions page.
- Chat threads saved to disk, a model per thread, and context compaction.
- Voice: push to talk, an optional "Hey Kam" wake phrase and spoken replies, with local Whisper speech-to-text.
- English and Turkish interface, dark and light themes.

Known limits:

- Windows x64 only, no installer and no automatic updates.
- One agent per turn: no subagents, no parallel tool calls, no retry on model errors.
- The local Whisper `large-v3-turbo` model needs a GPU with a Vulkan driver to be usable.
