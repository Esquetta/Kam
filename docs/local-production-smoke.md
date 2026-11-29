# Local Production Smoke

`scripts/local-production-smoke.ps1` is the gate to run before a hands-on test of a build. CI runs it on every push and pull request with `-SkipTests -SkipSkillSmoke -RequireAiConfig:$false`.

## Command

```powershell
.\scripts\local-production-smoke.ps1 -Configuration Release -Runtime win-x64 -RequireAiConfig -ReleaseCandidate rc-local-<date>
```

Variants:

```powershell
.\scripts\local-production-smoke.ps1 -PlanOnly -ReleaseCandidate rc-plan-<date> -AllowDirtyWorktree
.\scripts\local-production-smoke.ps1 -Configuration Release -Runtime win-x64 -RequireAiConfig -ReleaseCandidate rc-local-<date> -Launch
```

Other switches: `-SkipTests`, `-SkipSkillSmoke`, `-SkipCommandSmoke`, `-SkipPublish`, `-MaxBuildWarnings`, `-StepTimeoutSeconds` and `-CommandSmokeTimeoutSeconds`.

## What it checks

- Restores `Kam.sln`, builds it in `Release` and runs the test project in `Release`.
- Records release evidence: the release candidate id, the git commit, the tracked worktree state, and the paths of `summary.md`, `skill-smoke.md`, `command-smoke.md` (with `-RequireAiConfig`) and the published `SmartVoiceAgent.Ui.exe`.
- Checks the model configuration without printing secrets. It accepts `dotnet user-secrets` or environment values for `AIService:ApiKey`, `AIService:ModelId` and `AIService:Endpoint` (or `AIService:EndPoint`), or the enabled command-mode ("planner") profile saved by Settings.
- Publishes the Avalonia UI to `artifacts/local-production-smoke/<timestamp>/publish`.
- Runs the skill smoke evals (`--skill-smoke` in the console host) and writes `skill-smoke.md`.
- With `-RequireAiConfig`, runs a headless command smoke (`--command-smoke`, default command `list applications`) through the command runtime and writes `command-smoke.md`. This is the single-skill command path used when `AgentRuntime:Enabled=false`; it does not exercise the agent loop.
- Writes the summary to `artifacts/local-production-smoke/<timestamp>/summary.md`.

## Manual smoke after launch

1. Start the published app with `-Launch`.
2. In Settings, pick a provider and model; the API key stays hidden.
3. Send a simple request such as "list my applications" or "read this small file" in a new task, and approve the tool call if asked.
4. Open Diagnostics. The model, tools, MCP servers and voice cards show what needs attention, and the live test checklist under "Details for troubleshooting" shows "Ready for a live test" or "Needs action" with the next step.
5. Use Run Skill Smoke there, and Copy Report when you share a readiness snapshot. The report does not include API keys or endpoint values.

## Notes

- `-ReleaseCandidate` must be a concrete identifier such as `rc-local-20260502`, a commit-based CI id or a build number. Ambiguous values such as `latest` are rejected.
- Tracked local changes are rejected by default, because the evidence must map to a reproducible source state. Use `-AllowDirtyWorktree` only for non-release validation.
- Without `-RequireAiConfig`, a missing model configuration is a warning, so build-only checks can run on a clean machine.
- Use `-SkipCommandSmoke` only for build-only or CI-style runs that have no model credentials.
- Build warnings above `-MaxBuildWarnings` (default 0) fail the run; a failing step's exit code is the gate.
