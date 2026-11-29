# Live Readiness

What Kam needs before a hands-on test on a workstation, and how to check it.

## Required

Kam needs one working model. Open Settings > AI Runtime, pick a provider and a model, add the key, and press Test Connection.

Starting options:

- OpenAI, OpenRouter, Anthropic or DeepSeek: API key and a model from the live list.
- Ollama: no key; a local server at `http://localhost:11434/v1`.
- Any OpenAI-compatible endpoint.

For the headless smoke (`scripts/local-production-smoke.ps1 -RequireAiConfig`) the same model can come from configuration keys instead of the UI:

- `AIService:Provider`
- `AIService:ApiKey`
- `AIService:ModelId`
- `AIService:Endpoint` (the script also accepts `AIService:EndPoint`)

The script reads these from `dotnet user-secrets` or environment variables (`AIService__ApiKey`), or from the enabled command-mode ("planner") profile in the settings file at `%LocalAppData%\SmartVoiceAgent\settings.json`.

## Optional

- Todoist MCP token: only for Todoist task operations.
- HuggingFace API key: only if you prefer cloud speech-to-text over local Whisper.
- SMTP email and Twilio credentials: only for sending email or SMS.
- Google Custom Search key and search engine id (Integrations > Web search): only if you want Google instead of the keyless DuckDuckGo/Bing search.

## Local live gate

Run from the repository root:

```powershell
.\scripts\local-production-smoke.ps1 -Configuration Release -Runtime win-x64 -RequireAiConfig -ReleaseCandidate rc-local-<date>
```

See [local-production-smoke.md](local-production-smoke.md) for what it checks and its options. Then launch the published app and check:

- `artifacts/local-production-smoke/<timestamp>/summary.md` lists the release candidate id, git commit, tracked worktree state, the smoke report paths and the published `SmartVoiceAgent.Ui.exe`.
- `command-smoke.md` shows the headless `list applications` command completed through the command runtime.
- Settings > AI Runtime > Test Connection reports a successful check.
- Diagnostics shows the Model, Tools, MCP servers and Voice cards as ready. Under "Details for troubleshooting", the live test checklist reads "Ready for a live test"; if it reads "Needs action", follow the action it names.
- Diagnostics > Run Skill Smoke reports every smoke eval passing.
- Diagnostics > Copy Report produces a report without API keys or endpoint values.
- A simple request in a task ("list my applications") finishes, and any approval it needs appears in the task or on Needs you.
- Optional integrations are tested only when their credentials are intentionally configured.
