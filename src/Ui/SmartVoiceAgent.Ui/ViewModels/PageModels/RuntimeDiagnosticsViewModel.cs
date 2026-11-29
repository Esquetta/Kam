using Avalonia.Threading;
using ReactiveUI;
using SmartVoiceAgent.Core.Interfaces;
using SmartVoiceAgent.Core.Models.AI;
using SmartVoiceAgent.Core.Models.GitHub;
using SmartVoiceAgent.Core.Models.Skills;
using SmartVoiceAgent.Core.Models.Updates;
using SmartVoiceAgent.Core.Security;
using SmartVoiceAgent.Ui.Services;
using SmartVoiceAgent.Ui.ViewModels;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Input;

namespace SmartVoiceAgent.Ui.ViewModels.PageModels;

public sealed class RuntimeDiagnosticsViewModel : ViewModelBase
{
    private readonly ISettingsService _settingsService;
    private readonly IVoiceAgentHostControl? _hostControl;
    private readonly ISkillHealthService? _skillHealthService;
    private readonly IModelConnectionTestService? _modelConnectionTestService;
    private readonly ISkillEvalHarness? _skillEvalHarness;
    private readonly ISkillEvalCaseCatalog? _skillEvalCaseCatalog;
    private readonly ISkillExecutionHistoryService? _skillExecutionHistoryService;
    private readonly ISkillPlannerTraceStore? _skillPlannerTraceStore;
    private readonly IApplicationUpdateService? _applicationUpdateService;
    private readonly IApplicationRestartPlanner? _applicationRestartPlanner;
    private readonly IApplicationVersionProvider? _applicationVersionProvider;
    private readonly IGitHubAppClient? _githubAppClient;
    private readonly IApplicationUpdateSession? _applicationUpdateSession;
    private readonly Action<string, string>? _copyReport;

    private ApplicationUpdateCheckResult? _lastApplicationUpdateCheck;
    private ApplicationUpdateDownloadResult? _lastApplicationUpdateDownload;
    private ApplicationRestartPlan? _lastApplicationRestartPlan;
    private bool _isApplicationRestartBlocked;
    private string _coreReadinessStatus = "ACTION_NEEDED";
    private string _hostStatus = "Unknown";
    private string _skillStatus = "Unavailable";
    private Func<string> _skillSmokeStatusSource = () => Loc.Get("Diagnostics.SkillSmoke.NotRun");
    private string _skillSmokeStatus = Loc.Get("Diagnostics.SkillSmoke.NotRun");
    private Func<string>? _skillSmokeSummary;
    private Func<string> _skillStatusValue = V("Unavailable");
    private readonly List<Func<string>> _blockingSources = [];
    private string _applicationVersionText = Loc.Get("Diagnostics.Value.Unknown");
    private string _applicationUpdateStatus = "Not checked";
    private Func<string> _applicationUpdateActionStatusSource = () => Loc.Get("Diagnostics.Updates.NotChecked");
    private string _applicationUpdateActionStatus = Loc.Get("Diagnostics.Updates.NotChecked");
    private string _downloadedUpdatePackagePath = string.Empty;
    private string _liveTestStatus = "NEEDS_ACTION";
    private string _liveTestNextAction = string.Empty;
    private Func<string> _liveTestNextActionSource = () => string.Empty;
    private Func<string> _readinessReportCopyStatusSource = () => string.Empty;
    private string _readinessReportCopyStatus = string.Empty;
    private ModelProviderProfile? _agentModelProfile;
    private bool _modelConnectionVerified;
    private bool _modelConnectionFailed;
    private int _skillTotal = -1;
    private int _skillReview;
    private int _skillBlocked;
    private Func<string> _lastRefreshTextSource = () => Loc.Get("Diagnostics.Refresh.Never");
    private string _lastRefreshText = Loc.Get("Diagnostics.Refresh.Never");
    private bool _isRefreshing;
    private bool _isRunningSkillSmoke;
    private bool _isCoreReady;
    private bool _isLiveTestReady;

    public RuntimeDiagnosticsViewModel()
        : this(new JsonSettingsService())
    {
    }

    public RuntimeDiagnosticsViewModel(
        ISettingsService settingsService,
        IVoiceAgentHostControl? hostControl = null,
        ISkillHealthService? skillHealthService = null,
        IModelConnectionTestService? modelConnectionTestService = null,
        ISkillEvalHarness? skillEvalHarness = null,
        ISkillEvalCaseCatalog? skillEvalCaseCatalog = null,
        ISkillExecutionHistoryService? skillExecutionHistoryService = null,
        ISkillPlannerTraceStore? skillPlannerTraceStore = null,
        IApplicationUpdateService? applicationUpdateService = null,
        IApplicationRestartPlanner? applicationRestartPlanner = null,
        IApplicationVersionProvider? applicationVersionProvider = null,
        IGitHubAppClient? githubAppClient = null,
        IApplicationUpdateSession? applicationUpdateSession = null,
        Action<string, string>? copyReport = null)
    {
        _settingsService = settingsService;
        _hostControl = hostControl;
        _skillHealthService = skillHealthService;
        _modelConnectionTestService = modelConnectionTestService;
        _skillEvalHarness = skillEvalHarness;
        _skillEvalCaseCatalog = skillEvalCaseCatalog;
        _skillExecutionHistoryService = skillExecutionHistoryService;
        _skillPlannerTraceStore = skillPlannerTraceStore;
        _applicationUpdateService = applicationUpdateService;
        _applicationRestartPlanner = applicationRestartPlanner;
        _applicationVersionProvider = applicationVersionProvider;
        _githubAppClient = githubAppClient;
        _applicationUpdateSession = applicationUpdateSession;
        _copyReport = copyReport;

        Title = Loc.Get("Diagnostics.Title");
        RefreshCommand = ReactiveCommand.CreateFromTask(RefreshAsync);
        RunSkillSmokeCommand = ReactiveCommand.CreateFromTask(RunSkillSmokeAsync);
        CheckApplicationUpdateCommand = ReactiveCommand.CreateFromTask(CheckApplicationUpdateAsync);
        DownloadApplicationUpdateCommand = ReactiveCommand.CreateFromTask(DownloadApplicationUpdateAsync);
        PlanApplicationRestartCommand = ReactiveCommand.Create(PlanApplicationRestart);
        CopyReadinessReportCommand = ReactiveCommand.Create(CopyReadinessReport);

        if (_hostControl is not null)
        {
            _hostControl.StateChanged += OnHostStateChanged;
        }

        if (_skillExecutionHistoryService is not null)
        {
            _skillExecutionHistoryService.Changed += OnCommandLoopEvidenceChanged;
        }

        if (_skillPlannerTraceStore is not null)
        {
            _skillPlannerTraceStore.Changed += OnCommandLoopEvidenceChanged;
        }

        LocalizationService.Instance.LanguageChanged += OnLanguageChanged;
        RefreshLocalState();
    }

    public ICommand RefreshCommand { get; }

    public ICommand RunSkillSmokeCommand { get; }

    public ICommand CheckApplicationUpdateCommand { get; }

    public ICommand DownloadApplicationUpdateCommand { get; }

    public ICommand PlanApplicationRestartCommand { get; }

    public ICommand CopyReadinessReportCommand { get; }

    public ObservableCollection<RuntimeDiagnosticItemViewModel> SummaryCards { get; } = [];

    /// <summary>
    /// Gets the four cards at the top of the page: model, tools, MCP servers and voice.
    /// </summary>
    public ObservableCollection<RuntimeDiagnosticItemViewModel> StatusCards { get; } = [];

    public ObservableCollection<RuntimeDiagnosticItemViewModel> AiRuntimeItems { get; } = [];

    public ObservableCollection<RuntimeDiagnosticItemViewModel> IntegrationItems { get; } = [];

    public ObservableCollection<RuntimeDiagnosticItemViewModel> RuntimeItems { get; } = [];

    public ObservableCollection<RuntimeDiagnosticItemViewModel> ApplicationUpdateItems { get; } = [];

    public ObservableCollection<RuntimeDiagnosticItemViewModel> LiveTestSteps { get; } = [];

    public ObservableCollection<RuntimeDiagnosticItemViewModel> SetupActionItems { get; } = [];

    public ObservableCollection<string> BlockingItems { get; } = [];

    /// <summary>
    /// Gets the core readiness code, <c>READY</c> or <c>ACTION_NEEDED</c>, as the readiness report writes it.
    /// </summary>
    public string CoreReadinessStatus
    {
        get => _coreReadinessStatus;
        private set
        {
            this.RaiseAndSetIfChanged(ref _coreReadinessStatus, value);
            this.RaisePropertyChanged(nameof(CoreReadinessStatusText));
        }
    }

    /// <summary>
    /// Gets the core readiness status in the interface language, shown in the page header.
    /// </summary>
    public string CoreReadinessStatusText => CoreReadinessStatus == "READY"
        ? Loc.Get("Diagnostics.Status.Ready")
        : Loc.Get("Diagnostics.Status.ActionNeeded");

    public bool IsCoreReady
    {
        get => _isCoreReady;
        private set => this.RaiseAndSetIfChanged(ref _isCoreReady, value);
    }

    public string HostStatus
    {
        get => _hostStatus;
        private set => this.RaiseAndSetIfChanged(ref _hostStatus, value);
    }

    public string SkillStatus
    {
        get => _skillStatus;
        private set => this.RaiseAndSetIfChanged(ref _skillStatus, value);
    }

    public string SkillSmokeStatus
    {
        get => _skillSmokeStatus;
        private set => this.RaiseAndSetIfChanged(ref _skillSmokeStatus, value);
    }

    public string ApplicationVersionText
    {
        get => _applicationVersionText;
        private set => this.RaiseAndSetIfChanged(ref _applicationVersionText, value);
    }

    public string ApplicationUpdateStatus
    {
        get => _applicationUpdateStatus;
        private set => this.RaiseAndSetIfChanged(ref _applicationUpdateStatus, value);
    }

    public string ApplicationUpdateActionStatus
    {
        get => _applicationUpdateActionStatus;
        private set => this.RaiseAndSetIfChanged(ref _applicationUpdateActionStatus, value);
    }

    public string DownloadedUpdatePackagePath
    {
        get => _downloadedUpdatePackagePath;
        private set => this.RaiseAndSetIfChanged(ref _downloadedUpdatePackagePath, value);
    }

    /// <summary>
    /// Gets the live test code, <c>READY_FOR_LIVE_TEST</c> or <c>NEEDS_ACTION</c>, as the readiness report writes it.
    /// </summary>
    public string LiveTestStatus
    {
        get => _liveTestStatus;
        private set
        {
            this.RaiseAndSetIfChanged(ref _liveTestStatus, value);
            this.RaisePropertyChanged(nameof(LiveTestStatusText));
        }
    }

    /// <summary>
    /// Gets the live test status in the interface language, shown next to the live test heading.
    /// </summary>
    public string LiveTestStatusText => LiveTestStatus == "READY_FOR_LIVE_TEST"
        ? Loc.Get("Diagnostics.LiveTest.Ready")
        : Loc.Get("Diagnostics.LiveTest.NeedsAction");

    public string LiveTestNextAction
    {
        get => _liveTestNextAction;
        private set => this.RaiseAndSetIfChanged(ref _liveTestNextAction, value);
    }

    public bool IsLiveTestReady
    {
        get => _isLiveTestReady;
        private set => this.RaiseAndSetIfChanged(ref _isLiveTestReady, value);
    }

    public string ReadinessReportCopyStatus
    {
        get => _readinessReportCopyStatus;
        private set
        {
            this.RaiseAndSetIfChanged(ref _readinessReportCopyStatus, value);
            this.RaisePropertyChanged(nameof(HasReadinessReportCopyStatus));
        }
    }

    /// <summary>
    /// Gets whether the user has tried to copy the report, so the status line is worth showing.
    /// </summary>
    public bool HasReadinessReportCopyStatus => !string.IsNullOrEmpty(ReadinessReportCopyStatus);

    public string LastRefreshText
    {
        get => _lastRefreshText;
        private set => this.RaiseAndSetIfChanged(ref _lastRefreshText, value);
    }

    public bool IsRefreshing
    {
        get => _isRefreshing;
        private set => this.RaiseAndSetIfChanged(ref _isRefreshing, value);
    }

    public bool IsRunningSkillSmoke
    {
        get => _isRunningSkillSmoke;
        private set => this.RaiseAndSetIfChanged(ref _isRunningSkillSmoke, value);
    }

    public bool HasBlockingItems => BlockingItems.Count > 0;

    public bool HasSetupActionItems => SetupActionItems.Count > 0;

    public override void OnNavigatedTo()
    {
        _ = RefreshAsync();
    }

    public override void OnNavigatedFrom()
    {
        if (_hostControl is not null)
        {
            _hostControl.StateChanged -= OnHostStateChanged;
        }

        if (_skillExecutionHistoryService is not null)
        {
            _skillExecutionHistoryService.Changed -= OnCommandLoopEvidenceChanged;
        }

        if (_skillPlannerTraceStore is not null)
        {
            _skillPlannerTraceStore.Changed -= OnCommandLoopEvidenceChanged;
        }
    }

    public async Task RefreshAsync()
    {
        if (IsRefreshing)
        {
            return;
        }

        IsRefreshing = true;
        try
        {
            var plannerProfile = RefreshLocalState();

            if (_githubAppClient is not null)
            {
                await ApplyGitHubAppDiagnosticsAsync();
            }

            if (plannerProfile is not null
                && _modelConnectionTestService is not null
                && IsReadyForLiveConnectionTest(plannerProfile))
            {
                await ApplyPlannerLiveConnectionAsync(plannerProfile);
            }

            if (_skillHealthService is not null)
            {
                var reports = await _skillHealthService.GetHealthAsync();
                ApplySkillHealth(reports);
            }
            else
            {
                SkillStatus = "Unavailable";
                _skillStatusValue = V("Unavailable");
                ReplaceRuntimeItem(
                    "Skill Health",
                    V("Unavailable"),
                    T("Diagnostics.Detail.SkillHealthUnregistered"),
                    RuntimeDiagnosticSeverity.Warning);
            }

            RebuildSummary();
            var refreshedAt = FormatClockTime(DateTimeOffset.Now);
            SetLastRefreshText(() => Loc.Format("Diagnostics.Refresh.Updated", refreshedAt));
        }
        finally
        {
            IsRefreshing = false;
        }
    }

    public async Task RunSkillSmokeAsync()
    {
        if (IsRunningSkillSmoke)
        {
            return;
        }

        if (_skillEvalHarness is null || _skillEvalCaseCatalog is null)
        {
            SetSkillSmokeStatus(() => Loc.Get("Diagnostics.SkillSmoke.ServicesUnavailable"));
            _skillSmokeSummary = V("Unavailable");
            ReplaceRuntimeItem(
                "Skill Smoke",
                V("Unavailable"),
                T("Diagnostics.Detail.SmokeHarnessUnregistered"),
                RuntimeDiagnosticSeverity.Warning);
            RebuildSummary();
            return;
        }

        IsRunningSkillSmoke = true;
        try
        {
            var summary = await _skillEvalHarness.RunAsync(
                _skillEvalCaseCatalog.CreateSmokeCases()).ConfigureAwait(true);
            ApplySkillSmokeSummary(summary);
            var smokeAt = FormatClockTime(DateTimeOffset.Now);
            SetLastRefreshText(() => Loc.Format("Diagnostics.Refresh.SkillSmoke", smokeAt));
        }
        catch (Exception ex)
        {
            SetSkillSmokeStatus(() => Loc.Get("Diagnostics.SkillSmoke.FailedToRun"));
            _skillSmokeSummary = V("Failed");
            ReplaceRuntimeItem(
                "Skill Smoke",
                V("Failed"),
                Raw(ex.Message),
                RuntimeDiagnosticSeverity.Blocked);
            AddBlockingItem(T("Diagnostics.Blocking.SkillSmokeFailedWith", ex.Message));
            RebuildSummary();
        }
        finally
        {
            IsRunningSkillSmoke = false;
        }
    }

    public async Task CheckApplicationUpdateAsync()
    {
        if (_applicationUpdateService is null)
        {
            _lastApplicationUpdateCheck = ApplicationUpdateCheckResult.Failed(
                CurrentApplicationVersion(),
                Loc.Get("Diagnostics.Updates.ServiceUnavailable"));
            _applicationUpdateSession?.RecordCheck(_lastApplicationUpdateCheck);
            SetApplicationUpdateActionStatus(_lastApplicationUpdateCheck.Message);
            ApplyApplicationUpdateDiagnostics();
            RebuildSummary();
            return;
        }

        SetApplicationUpdateActionStatus(() => Loc.Get("Diagnostics.Updates.Checking"));
        try
        {
            _lastApplicationUpdateCheck = await _applicationUpdateService
                .CheckForUpdatesAsync()
                .ConfigureAwait(true);
            _applicationUpdateSession?.RecordCheck(_lastApplicationUpdateCheck);
            SetApplicationUpdateActionStatus(_lastApplicationUpdateCheck.Message);
        }
        catch (Exception ex)
        {
            _lastApplicationUpdateCheck = ApplicationUpdateCheckResult.Failed(
                CurrentApplicationVersion(),
                Loc.Format("Diagnostics.Updates.CheckFailed", ex.Message));
            _applicationUpdateSession?.RecordCheck(_lastApplicationUpdateCheck);
            SetApplicationUpdateActionStatus(_lastApplicationUpdateCheck.Message);
        }

        ApplyApplicationUpdateDiagnostics();
        RebuildSummary();
        var checkedAt = FormatClockTime(DateTimeOffset.Now);
        SetLastRefreshText(() => Loc.Format("Diagnostics.Refresh.Updates", checkedAt));
    }

    public async Task DownloadApplicationUpdateAsync()
    {
        if (_applicationUpdateService is null)
        {
            _lastApplicationUpdateDownload = ApplicationUpdateDownloadResult.Failed(
                Loc.Get("Diagnostics.Updates.ServiceUnavailable"));
            _lastApplicationRestartPlan = null;
            _isApplicationRestartBlocked = false;
            _applicationUpdateSession?.ClearDownload();
            SetApplicationUpdateActionStatus(_lastApplicationUpdateDownload.Message);
            ApplyApplicationUpdateDiagnostics();
            RebuildSummary();
            return;
        }

        SetApplicationUpdateActionStatus(() => Loc.Get("Diagnostics.Updates.Downloading"));
        try
        {
            _lastApplicationUpdateDownload = await _applicationUpdateService
                .DownloadLatestAsync()
                .ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            _lastApplicationUpdateDownload = ApplicationUpdateDownloadResult.Failed(
                Loc.Format("Diagnostics.Updates.DownloadFailed", ex.Message));
        }

        _applicationUpdateSession?.RecordDownload(_lastApplicationUpdateDownload);

        if (_lastApplicationUpdateDownload.Success)
        {
            DownloadedUpdatePackagePath = _lastApplicationUpdateDownload.FilePath ?? string.Empty;
            SetApplicationUpdateActionStatus(() => Loc.Get("Diagnostics.Updates.Downloaded"));
            if (_lastApplicationUpdateDownload.IsVerified)
            {
                PlanApplicationRestart();
                SetApplicationUpdateActionStatus(() => Loc.Get("Diagnostics.Updates.Downloaded"));
                return;
            }

            _lastApplicationRestartPlan = null;
            _isApplicationRestartBlocked = true;
            ApplyApplicationUpdateDiagnostics();
            RebuildSummary();
            SetApplicationUpdateActionStatus(() => Loc.Get("Diagnostics.Updates.VerifyBeforeRestart"));
            return;
        }

        _applicationUpdateSession?.ClearDownload();
        SetApplicationUpdateActionStatus(_lastApplicationUpdateDownload.Message);
        _lastApplicationRestartPlan = null;
        _isApplicationRestartBlocked = false;
        ApplyApplicationUpdateDiagnostics();
        RebuildSummary();
    }

    public void PlanApplicationRestart()
    {
        HydrateApplicationUpdateSessionState();

        if (_lastApplicationUpdateDownload?.Success == true
            && !_lastApplicationUpdateDownload.IsVerified)
        {
            _lastApplicationRestartPlan = null;
            _isApplicationRestartBlocked = true;
            SetApplicationUpdateActionStatus(() => Loc.Get("Diagnostics.Updates.VerifyBeforeRestart"));
            ApplyApplicationUpdateDiagnostics();
            RebuildSummary();
            return;
        }

        _isApplicationRestartBlocked = false;
        var packagePath = string.IsNullOrWhiteSpace(DownloadedUpdatePackagePath)
            ? null
            : DownloadedUpdatePackagePath;
        if (!string.IsNullOrWhiteSpace(packagePath)
            && _applicationUpdateSession is not null)
        {
            var validation = _applicationUpdateSession.ValidateRestartPackage(packagePath);
            if (!validation.CanRestart)
            {
                _isApplicationRestartBlocked = true;
                _lastApplicationRestartPlan = new ApplicationRestartPlan(
                    false,
                    validation.Message,
                    null,
                    validation.NormalizedPackagePath ?? packagePath,
                    [Loc.Get("Diagnostics.Updates.DownloadAgain")]);
                SetApplicationUpdateActionStatus(validation.Message);
                ApplyApplicationUpdateDiagnostics();
                RebuildSummary();
                return;
            }

            packagePath = validation.NormalizedPackagePath ?? packagePath;
        }

        if (_applicationRestartPlanner is null)
        {
            _lastApplicationRestartPlan = new ApplicationRestartPlan(
                false,
                Loc.Get("Diagnostics.Updates.PlannerUnavailable"),
                null,
                packagePath,
                [Loc.Get("Diagnostics.Updates.PlannerNotRegistered")]);
        }
        else
        {
            _lastApplicationRestartPlan = _applicationRestartPlanner.CreateRestartPlan(packagePath);
        }

        SetApplicationUpdateActionStatus(_lastApplicationRestartPlan.Message);
        ApplyApplicationUpdateDiagnostics();
        RebuildSummary();
    }

    public string BuildReadinessReport()
    {
        var report = new StringBuilder();
        report.AppendLine("Kam Runtime Readiness Report");
        report.AppendLine($"Generated: {DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss zzz}");
        report.AppendLine($"Core Status: {CoreReadinessStatus}");
        report.AppendLine($"Live Test: {LiveTestStatus}");
        report.AppendLine($"Next Action: {LiveTestNextAction}");
        report.AppendLine();

        AppendReportSection(report, "Live Production Test", LiveTestSteps);
        AppendReportSection(report, "Setup Actions", SetupActionItems);
        AppendReportSection(report, "Summary", SummaryCards);
        AppendReportSection(report, "AI Runtime", AiRuntimeItems);
        AppendReportSection(report, "Application Updates", ApplicationUpdateItems);
        AppendReportSection(report, "Local Runtime", RuntimeItems);
        AppendReportSection(report, "Integrations", IntegrationItems);

        report.AppendLine("Blocking Items");
        if (BlockingItems.Count == 0)
        {
            report.AppendLine("- None");
        }
        else
        {
            foreach (var item in BlockingItems)
            {
                report.AppendLine($"- {item}");
            }
        }

        return SecretRedactor.Redact(report.ToString().TrimEnd());
    }

    private void CopyReadinessReport()
    {
        var report = BuildReadinessReport();
        if (_copyReport is null)
        {
            SetReadinessReportCopyStatus(() => Loc.Get("Diagnostics.Report.ClipboardUnavailable"));
            return;
        }

        _copyReport("readiness_report", report);
        SetReadinessReportCopyStatus(() => Loc.Get("Diagnostics.Report.Copied"));
    }

    private ModelProviderProfile? RefreshLocalState()
    {
        AiRuntimeItems.Clear();
        IntegrationItems.Clear();
        RuntimeItems.Clear();
        ApplicationUpdateItems.Clear();
        ClearBlockingItems();
        SetSkillSmokeStatus(() => Loc.Get("Diagnostics.SkillSmoke.NotRun"));
        _skillSmokeSummary = null;
        _modelConnectionVerified = false;
        _modelConnectionFailed = false;

        var profiles = _settingsService.ModelProviderProfiles.ToArray();
        var plannerProfile = FindProfile(
            profiles,
            _settingsService.ActivePlannerProfileId,
            ModelProviderRole.Planner);
        var chatProfile = FindProfile(
            profiles,
            _settingsService.ActiveChatProfileId,
            ModelProviderRole.Chat);

        _agentModelProfile = chatProfile ?? plannerProfile;
        ApplyPlannerDiagnostics(plannerProfile);
        ApplyChatDiagnostics(chatProfile, plannerProfile);
        ApplyIntegrationDiagnostics();
        ApplyHostDiagnostics();
        ApplyCommandLoopDiagnostics();
        HydrateApplicationUpdateSessionState();
        ApplyApplicationUpdateDiagnostics();
        RebuildSummary();

        return plannerProfile;
    }

    private void HydrateApplicationUpdateSessionState()
    {
        if (_applicationUpdateSession is null)
        {
            return;
        }

        _lastApplicationUpdateCheck ??= _applicationUpdateSession.LastCheck;
        if (_lastApplicationUpdateDownload?.Success == true
            || _applicationUpdateSession.LastVerifiedPackage is not { } package)
        {
            return;
        }

        DownloadedUpdatePackagePath = package.FilePath;
        _lastApplicationUpdateDownload = ApplicationUpdateDownloadResult.Succeeded(
            package.FilePath,
            package.Version,
            package.SizeBytes ?? 0,
            isVerified: true,
            verificationStatus: package.VerificationStatus,
            expectedSha256: package.ExpectedSha256,
            actualSha256: package.ActualSha256);
    }

    private void ApplyPlannerDiagnostics(ModelProviderProfile? plannerProfile)
    {
        if (plannerProfile is null)
        {
            IsCoreReady = false;
            CoreReadinessStatus = "ACTION_NEEDED";
            AddBlockingItem(T("Diagnostics.Blocking.PlannerMissing"));
            AiRuntimeItems.Add(Item(
                "Planner Model",
                V("Missing"),
                T("Diagnostics.Detail.PlannerConfigure"),
                RuntimeDiagnosticSeverity.Blocked));
            return;
        }

        var validation = plannerProfile.Validate();
        var provider = plannerProfile.Provider;
        var modelId = plannerProfile.ModelId;
        var requiresKey = RequiresApiKey(provider);
        var hasKey = HasValue(plannerProfile.ApiKey);
        var modelSeverity = validation.IsValid ? RuntimeDiagnosticSeverity.Ready : RuntimeDiagnosticSeverity.Blocked;

        AiRuntimeItems.Add(Item(
            "Planner Model",
            () => $"{provider} / {ValueOrMissing(modelId)}",
            T(plannerProfile.Enabled ? "Diagnostics.Detail.PlannerEnabled" : "Diagnostics.Detail.PlannerDisabled"),
            plannerProfile.Enabled ? modelSeverity : RuntimeDiagnosticSeverity.Blocked));

        AiRuntimeItems.Add(Item(
            "Planner API Key",
            V(requiresKey ? (hasKey ? "Present" : "Missing") : "NotRequired"),
            T(requiresKey ? "Diagnostics.Detail.KeyHidden" : "Diagnostics.Detail.KeyNotNeeded"),
            requiresKey && !hasKey
                ? RuntimeDiagnosticSeverity.Blocked
                : RuntimeDiagnosticSeverity.Ready));

        AiRuntimeItems.Add(Item(
            "Planner Endpoint",
            V(HasValue(plannerProfile.Endpoint) ? "Configured" : "Missing"),
            T("Diagnostics.Detail.EndpointHidden"),
            HasValue(plannerProfile.Endpoint) ? RuntimeDiagnosticSeverity.Ready : RuntimeDiagnosticSeverity.Blocked));

        if (!plannerProfile.Enabled)
        {
            AddBlockingItem(T("Diagnostics.Blocking.PlannerDisabled"));
        }

        if (requiresKey && !hasKey)
        {
            AddBlockingItem(T("Diagnostics.Blocking.PlannerKeyMissing"));
        }

        foreach (var error in validation.Errors)
        {
            AddBlockingItem(T("Diagnostics.Blocking.PlannerError", error));
        }

        IsCoreReady = validation.IsValid && plannerProfile.Enabled;
        CoreReadinessStatus = IsCoreReady ? "READY" : "ACTION_NEEDED";
    }

    private void ApplyChatDiagnostics(
        ModelProviderProfile? chatProfile,
        ModelProviderProfile? plannerProfile)
    {
        if (chatProfile is null)
        {
            AiRuntimeItems.Add(Item(
                "Chat / Skill Model",
                V(plannerProfile is null ? "Missing" : "PlannerFallback"),
                T(plannerProfile is null ? "Diagnostics.Detail.ChatMissing" : "Diagnostics.Detail.ChatFallback"),
                plannerProfile is null ? RuntimeDiagnosticSeverity.Blocked : RuntimeDiagnosticSeverity.Warning));
            return;
        }

        var validation = chatProfile.Validate();
        var provider = chatProfile.Provider;
        var modelId = chatProfile.ModelId;
        AiRuntimeItems.Add(Item(
            "Chat / Skill Model",
            () => $"{provider} / {ValueOrMissing(modelId)}",
            T(chatProfile.Enabled ? "Diagnostics.Detail.ChatEnabled" : "Diagnostics.Detail.ChatProfileDisabled"),
            validation.IsValid && chatProfile.Enabled
                ? RuntimeDiagnosticSeverity.Ready
                : RuntimeDiagnosticSeverity.Warning));
    }

    private void ApplyIntegrationDiagnostics()
    {
        IntegrationItems.Add(CreateOptionalSecretItem(
            "Todoist",
            HasValue(_settingsService.TodoistApiKey),
            "Diagnostics.Detail.TodoistToken"));

        var isSmtpConfigured =
            HasValue(_settingsService.SmtpHost)
            && _settingsService.SmtpPort > 0
            && HasValue(_settingsService.SmtpUsername)
            && HasValue(_settingsService.SmtpPassword)
            && HasValue(_settingsService.SenderEmail);
        IntegrationItems.Add(CreateOptionalSecretItem(
            "Email SMTP",
            isSmtpConfigured,
            "Diagnostics.Detail.SmtpOptional"));

        var isSmsConfigured =
            _settingsService.SmsEnabled
            && HasValue(_settingsService.TwilioAccountSid)
            && HasValue(_settingsService.TwilioAuthToken)
            && HasValue(_settingsService.TwilioPhoneNumber);
        IntegrationItems.Add(CreateOptionalSecretItem(
            "Twilio SMS",
            isSmsConfigured,
            "Diagnostics.Detail.SmsOptional"));
    }

    private async Task ApplyGitHubAppDiagnosticsAsync()
    {
        try
        {
            var status = await _githubAppClient!.GetStatusAsync();
            var repositories = status.IsConnected
                ? await _githubAppClient.ListRepositoriesAsync()
                : null;
            ReplaceIntegrationItem(BuildGitHubAppIntegrationItem(status, repositories));
        }
        catch (Exception ex)
        {
            ReplaceIntegrationItem(Item(
                "GitHub App",
                V("Unavailable"),
                () => SecretRedactor.Redact(Loc.Format("Diagnostics.Detail.GitHubCheckFailed", ex.Message)),
                RuntimeDiagnosticSeverity.Warning));
        }
    }

    private void ApplyHostDiagnostics()
    {
        HostStatus = _hostControl is null
            ? "Unavailable"
            : (_hostControl.IsRunning ? "Online" : "Offline");

        RuntimeItems.Add(Item(
            "Agent Host",
            VCode(HostStatus),
            T(_hostControl is null ? "Diagnostics.Detail.HostNotAttached" : "Diagnostics.Detail.HostReflects"),
            _hostControl is null
                ? RuntimeDiagnosticSeverity.Warning
                : (_hostControl.IsRunning ? RuntimeDiagnosticSeverity.Ready : RuntimeDiagnosticSeverity.Blocked)));
    }

    private void ApplyApplicationUpdateDiagnostics()
    {
        ApplicationUpdateItems.Clear();
        ApplicationVersionText = CurrentApplicationVersion();

        ApplicationUpdateItems.Add(Item(
            "Current Version",
            CurrentApplicationVersion,
            T("Diagnostics.Detail.VersionAssembly"),
            RuntimeDiagnosticSeverity.Ready));

        if (_applicationUpdateService is null)
        {
            ApplicationUpdateStatus = "Unavailable";
            ApplicationUpdateItems.Add(Item(
                "Release Feed",
                V("Unavailable"),
                T("Diagnostics.Detail.UpdateServiceUnregistered"),
                RuntimeDiagnosticSeverity.Warning));
            AddPackageVerificationDiagnostic();
            AddDownloadedPackageDiagnostic();
            AddRestartPlanDiagnostic();
            return;
        }

        if (_lastApplicationUpdateCheck is null)
        {
            ApplicationUpdateStatus = "Not checked";
            ApplicationUpdateItems.Add(Item(
                "Release Feed",
                V("NotChecked"),
                T("Diagnostics.Detail.UseCheckUpdates"),
                RuntimeDiagnosticSeverity.Warning));
            AddPackageVerificationDiagnostic();
            AddDownloadedPackageDiagnostic();
            AddRestartPlanDiagnostic();
            return;
        }

        var check = _lastApplicationUpdateCheck;
        ApplicationUpdateStatus = FormatApplicationUpdateStatus(check);
        ApplicationUpdateItems.Add(Item(
            "Release Feed",
            VCode(ApplicationUpdateStatus),
            () => BuildApplicationUpdateFeedDetail(check),
            GetApplicationUpdateSeverity(check)));

        if (check.Asset is not null)
        {
            var asset = check.Asset;
            ApplicationUpdateItems.Add(Item(
                "Release Asset",
                Raw(asset.Name),
                () => Loc.Format("Diagnostics.Detail.AssetSelected", FormatBytes(asset.SizeBytes)),
                RuntimeDiagnosticSeverity.Ready));
        }
        else
        {
            ApplicationUpdateItems.Add(Item(
                "Release Asset",
                V(check.IsUpdateAvailable ? "Missing" : "NotNeeded"),
                T(check.IsUpdateAvailable ? "Diagnostics.Detail.AssetMissing" : "Diagnostics.Detail.AssetNotNeeded"),
                check.IsUpdateAvailable
                    ? RuntimeDiagnosticSeverity.Warning
                    : RuntimeDiagnosticSeverity.Ready));
        }

        AddPackageVerificationDiagnostic();
        AddDownloadedPackageDiagnostic();
        AddRestartPlanDiagnostic();
    }

    private void ApplyCommandLoopDiagnostics()
    {
        ApplyPlannerTraceDiagnostic();
        ApplySkillResultDiagnostic();
    }

    private void ApplyPlannerTraceDiagnostic()
    {
        var trace = _skillPlannerTraceStore?.GetRecent(1).FirstOrDefault();
        if (trace is null)
        {
            ReplaceRuntimeItem(
                "Planner Trace",
                V("NoTrace"),
                T(_skillPlannerTraceStore is null
                    ? "Diagnostics.Detail.TraceStoreMissing"
                    : "Diagnostics.Detail.TraceSubmit"),
                RuntimeDiagnosticSeverity.Warning);
            return;
        }

        if (trace.IsValid)
        {
            ReplaceRuntimeItem(
                "Planner Trace",
                V("Valid"),
                () => Loc.Format(
                    "Diagnostics.Detail.TraceValid",
                    ValueOrMissing(trace.SkillId),
                    trace.Confidence.ToString("0.00", CultureInfo.CurrentCulture),
                    FormatDuration(trace.DurationMilliseconds)),
                RuntimeDiagnosticSeverity.Ready);
            return;
        }

        ReplaceRuntimeItem(
            "Planner Trace",
            V("Invalid"),
            string.IsNullOrWhiteSpace(trace.ErrorMessage)
                ? T("Diagnostics.Detail.TraceInvalid")
                : () => SecretRedactor.Redact(trace.ErrorMessage),
            RuntimeDiagnosticSeverity.Blocked);
        AddBlockingItem(T("Diagnostics.Blocking.TraceInvalid"));
    }

    private void ApplySkillResultDiagnostic()
    {
        var entry = _skillExecutionHistoryService?.GetRecent(1).FirstOrDefault();
        if (entry is null)
        {
            ReplaceRuntimeItem(
                "Skill Result",
                V("NoResult"),
                T(_skillExecutionHistoryService is null
                    ? "Diagnostics.Detail.ResultServiceMissing"
                    : "Diagnostics.Detail.ResultRun"),
                RuntimeDiagnosticSeverity.Warning);
            return;
        }

        var statusText = FormatSkillExecutionStatus(entry.Status);
        Func<string> detail = () => BuildSkillResultDetail(entry);
        if (entry.Success)
        {
            ReplaceRuntimeItem(
                "Skill Result",
                statusText,
                detail,
                RuntimeDiagnosticSeverity.Ready);
            return;
        }

        ReplaceRuntimeItem(
            "Skill Result",
            statusText,
            detail,
            RuntimeDiagnosticSeverity.Blocked);
        AddBlockingItem(() => Loc.Format("Diagnostics.Blocking.SkillExecFailed", entry.SkillId, statusText()));
    }

    private async Task ApplyPlannerLiveConnectionAsync(ModelProviderProfile plannerProfile)
    {
        var result = await _modelConnectionTestService!.TestAsync(plannerProfile).ConfigureAwait(true);
        var isAgentModel = _agentModelProfile is not null
            && _agentModelProfile.Id.Equals(plannerProfile.Id, StringComparison.OrdinalIgnoreCase);
        _modelConnectionVerified = isAgentModel && result.Success;
        _modelConnectionFailed = isAgentModel && !result.Success;
        if (result.Success)
        {
            AiRuntimeItems.Add(Item(
                "Planner Live Connection",
                V("Verified"),
                T("Diagnostics.Detail.LiveModels", result.LiveModelCount),
                RuntimeDiagnosticSeverity.Ready));
            return;
        }

        var message = SanitizeDiagnosticMessage(result.Message, plannerProfile.ApiKey);
        IsCoreReady = false;
        CoreReadinessStatus = "ACTION_NEEDED";
        AddBlockingItem(T("Diagnostics.Blocking.LiveFailed", message));
        AiRuntimeItems.Add(Item(
            "Planner Live Connection",
            V("Failed"),
            Raw(message),
            RuntimeDiagnosticSeverity.Blocked));
    }

    private void ApplySkillHealth(IReadOnlyCollection<SkillHealthReport> reports)
    {
        var total = reports.Count;
        var healthy = reports.Count(report => report.Status == SkillHealthStatus.Healthy);
        var needsReview = reports.Count(report => report.Status == SkillHealthStatus.ReviewRequired);
        var blocked = reports.Count(report =>
            report.Status is SkillHealthStatus.MissingExecutor or SkillHealthStatus.PermissionDenied);
        _skillTotal = total;
        _skillReview = needsReview;
        _skillBlocked = blocked;

        SkillStatus = total == 0 ? "No skills" : $"{healthy}/{total} healthy";
        _skillStatusValue = total == 0 ? V("NoSkills") : T("Diagnostics.Value.Healthy", healthy, total);
        ReplaceRuntimeItem(
            "Skill Health",
            _skillStatusValue,
            total == 0
                ? T("Diagnostics.Detail.NoSkillsRegistered")
                : T("Diagnostics.Detail.SkillHealthCounts", needsReview, blocked),
            blocked > 0
                ? RuntimeDiagnosticSeverity.Blocked
                : (needsReview > 0 ? RuntimeDiagnosticSeverity.Warning : RuntimeDiagnosticSeverity.Ready));
    }

    private void ApplySkillSmokeSummary(SkillEvalSummary summary)
    {
        if (summary.Total <= 0)
        {
            SetSkillSmokeStatus(() => Loc.Get("Diagnostics.SkillSmoke.NoneConfigured"));
            _skillSmokeSummary = V("NoSmoke");
            ReplaceRuntimeItem(
                "Skill Smoke",
                V("NoCases"),
                T("Diagnostics.Detail.SmokeNoCases"),
                RuntimeDiagnosticSeverity.Warning);
            RebuildSummary();
            return;
        }

        var passed = summary.Passed;
        var total = summary.Total;
        SetSkillSmokeStatus(() => Loc.Format("Diagnostics.SkillSmoke.Passing", passed, total));
        _skillSmokeSummary = T("Diagnostics.Value.SmokeScore", passed, total);

        var isPassing = summary.Failed == 0;
        Func<string> detail = isPassing
            ? T("Diagnostics.Detail.SmokeRan", total)
            : () => BuildSkillSmokeFailureDetail(summary);

        ReplaceRuntimeItem(
            "Skill Smoke",
            T("Diagnostics.Value.Passing", passed, total),
            detail,
            isPassing ? RuntimeDiagnosticSeverity.Ready : RuntimeDiagnosticSeverity.Blocked);

        if (!isPassing)
        {
            AddBlockingItem(T("Diagnostics.Blocking.SmokeFailed", passed, total));
        }

        RebuildSummary();
    }

    private void RebuildStatusCards()
    {
        StatusCards.Clear();
        StatusCards.Add(BuildModelCard());
        StatusCards.Add(BuildToolsCard());
        StatusCards.Add(BuildMcpCard());
        StatusCards.Add(BuildVoiceCard());
    }

    private static RuntimeDiagnosticItemViewModel SettingsCard(
        string name,
        string valueKey,
        string hintKey,
        string actionKey = "Diagnostics.Card.OpenSettings")
    {
        return new RuntimeDiagnosticItemViewModel(
            name,
            Loc.Get(valueKey),
            Loc.Get(hintKey),
            RuntimeDiagnosticSeverity.Blocked,
            Loc.Get(actionKey),
            "Settings");
    }

    private RuntimeDiagnosticItemViewModel BuildModelCard()
    {
        var name = Loc.Get("Diagnostics.Card.Model");
        var profile = _agentModelProfile;
        if (profile is null)
        {
            return SettingsCard(
                name,
                "Diagnostics.Card.Model.Missing",
                "Diagnostics.Card.Model.MissingHint",
                "Diagnostics.Card.Model.Action");
        }

        if (!profile.Enabled)
        {
            return SettingsCard(name, "Diagnostics.Card.Model.Off", "Diagnostics.Card.Model.OffHint");
        }

        if (RequiresApiKey(profile.Provider) && !HasValue(profile.ApiKey))
        {
            return SettingsCard(name, "Diagnostics.Card.Model.NoKey", "Diagnostics.Card.Model.NoKeyHint");
        }

        if (!profile.Validate().IsValid)
        {
            return SettingsCard(name, "Diagnostics.Card.Model.Incomplete", "Diagnostics.Card.Model.IncompleteHint");
        }

        if (_modelConnectionFailed)
        {
            return SettingsCard(name, "Diagnostics.Card.Model.Unreachable", "Diagnostics.Card.Model.UnreachableHint");
        }

        return new RuntimeDiagnosticItemViewModel(
            name,
            Loc.Get(_modelConnectionVerified ? "Diagnostics.Card.Model.Connected" : "Diagnostics.Card.Model.Ready"),
            profile.ModelId,
            RuntimeDiagnosticSeverity.Ready);
    }

    private RuntimeDiagnosticItemViewModel BuildToolsCard()
    {
        var name = Loc.Get("Diagnostics.Card.Tools");
        var action = Loc.Get("Diagnostics.Card.Tools.Action");
        if (_skillTotal < 0)
        {
            return new RuntimeDiagnosticItemViewModel(
                name,
                Loc.Get("Diagnostics.Card.NotChecked"),
                string.Empty,
                RuntimeDiagnosticSeverity.Neutral);
        }

        if (_skillTotal == 0)
        {
            return new RuntimeDiagnosticItemViewModel(
                name,
                Loc.Get("Diagnostics.Card.Tools.None"),
                string.Empty,
                RuntimeDiagnosticSeverity.Warning,
                action,
                "Skills");
        }

        if (_skillBlocked > 0)
        {
            return new RuntimeDiagnosticItemViewModel(
                name,
                Loc.Format("Diagnostics.Card.Tools.Unavailable", _skillBlocked, _skillTotal),
                string.Empty,
                RuntimeDiagnosticSeverity.Blocked,
                action,
                "Skills");
        }

        if (_skillReview > 0)
        {
            return new RuntimeDiagnosticItemViewModel(
                name,
                Loc.Format("Diagnostics.Card.Tools.NeedReview", _skillReview),
                string.Empty,
                RuntimeDiagnosticSeverity.Warning,
                action,
                "Skills");
        }

        return new RuntimeDiagnosticItemViewModel(
            name,
            Loc.Format("Diagnostics.Card.Tools.Ready", _skillTotal),
            string.Empty,
            RuntimeDiagnosticSeverity.Ready);
    }

    private static RuntimeDiagnosticItemViewModel BuildMcpCard()
    {
        // The page has no view of the MCP host, so it points to where servers are managed
        // instead of promising a check that never runs.
        return new RuntimeDiagnosticItemViewModel(
            Loc.Get("Diagnostics.Card.Mcp"),
            Loc.Get("Diagnostics.Card.Mcp.Managed"),
            string.Empty,
            RuntimeDiagnosticSeverity.Neutral,
            Loc.Get("Diagnostics.Card.Mcp.Action"),
            "Extensions");
    }

    private RuntimeDiagnosticItemViewModel BuildVoiceCard()
    {
        var name = Loc.Get("Diagnostics.Card.Voice");
        if (string.Equals(_settingsService.SpeechEngine, "OpenAI", StringComparison.OrdinalIgnoreCase))
        {
            if (!HasValue(_settingsService.SpeechApiKey))
            {
                return SettingsCard(name, "Diagnostics.Card.Voice.NoKey", "Diagnostics.Card.Voice.NoKeyHint");
            }

            return new RuntimeDiagnosticItemViewModel(
                name,
                Loc.Get("Diagnostics.Card.Voice.Service"),
                _settingsService.SpeechApiModel,
                RuntimeDiagnosticSeverity.Ready);
        }

        return new RuntimeDiagnosticItemViewModel(
            name,
            Loc.Get("Diagnostics.Card.Voice.Local"),
            _settingsService.LocalSpeechModel,
            RuntimeDiagnosticSeverity.Ready);
    }

    private void RebuildSummary()
    {
        RebuildStatusCards();
        SummaryCards.Clear();
        var coreReady = IsCoreReady;
        SummaryCards.Add(Item(
            "Core AI",
            V(coreReady ? "Ready" : "ActionNeeded"),
            T(coreReady ? "Diagnostics.Detail.CorePlannerOk" : "Diagnostics.Detail.CoreFixModel"),
            coreReady ? RuntimeDiagnosticSeverity.Ready : RuntimeDiagnosticSeverity.Blocked));
        var hasSmokeSummary = _skillSmokeSummary is not null;
        SummaryCards.Add(Item(
            "Skills",
            _skillSmokeSummary ?? _skillStatusValue,
            T(hasSmokeSummary ? "Diagnostics.Detail.SkillsSmoke" : "Diagnostics.Detail.SkillsHealth"),
            GetSkillSummarySeverity()));
        var commandLoopSummary = GetCommandLoopSummary();
        SummaryCards.Add(Item(
            "Command Loop",
            commandLoopSummary.Value,
            commandLoopSummary.Detail,
            commandLoopSummary.Severity));
        var configured = IntegrationItems.Count(item => item.IsReady);
        var integrationTotal = IntegrationItems.Count;
        SummaryCards.Add(Item(
            "Integrations",
            T("Diagnostics.Value.ConfiguredCount", configured, integrationTotal),
            T("Diagnostics.Detail.IntegrationsOptional"),
            configured > 0
                ? RuntimeDiagnosticSeverity.Ready
                : RuntimeDiagnosticSeverity.Warning));
        SummaryCards.Add(Item(
            "Host",
            VCode(HostStatus),
            T("Diagnostics.Detail.HostSummary"),
            HostStatus == "Online"
                ? RuntimeDiagnosticSeverity.Ready
                : RuntimeDiagnosticSeverity.Warning));
        SummaryCards.Add(Item(
            "Updates",
            VCode(ApplicationUpdateStatus),
            T("Diagnostics.Detail.CurrentVersion", ApplicationVersionText),
            GetApplicationUpdateSummarySeverity()));

        RebuildLiveTestSession();
        RebuildSetupActions();
        this.RaisePropertyChanged(nameof(HasBlockingItems));
        this.RaisePropertyChanged(nameof(HasSetupActionItems));
    }

    private void RebuildLiveTestSession()
    {
        LiveTestSteps.Clear();

        var coreReady = IsCoreReady;
        LiveTestSteps.Add(Item(
            "Core AI",
            V(coreReady ? "Ready" : "ActionNeeded"),
            T(coreReady ? "Diagnostics.Detail.CoreStructured" : "Diagnostics.Detail.CoreNeedsAttention"),
            coreReady ? RuntimeDiagnosticSeverity.Ready : RuntimeDiagnosticSeverity.Blocked));

        LiveTestSteps.Add(BuildPlannerLiveConnectionLiveTestStep());
        var host = HostStatus;
        LiveTestSteps.Add(Item(
            "Agent Host",
            VCode(host),
            T(host == "Online" ? "Diagnostics.Detail.HostActive" : "Diagnostics.Detail.HostMustBeOnline"),
            host == "Online"
                ? RuntimeDiagnosticSeverity.Ready
                : (host == "Offline" ? RuntimeDiagnosticSeverity.Blocked : RuntimeDiagnosticSeverity.Warning)));
        LiveTestSteps.Add(BuildSkillSmokeLiveTestStep());
        LiveTestSteps.Add(BuildRuntimeEvidenceLiveTestStep("Planner Trace"));
        LiveTestSteps.Add(BuildRuntimeEvidenceLiveTestStep("Skill Result"));

        var commandLoopSummary = GetCommandLoopSummary();
        LiveTestSteps.Add(Item(
            "Command Loop",
            commandLoopSummary.Value,
            commandLoopSummary.Detail,
            commandLoopSummary.Severity));

        IsLiveTestReady = LiveTestSteps.All(step => step.IsReady);
        LiveTestStatus = IsLiveTestReady ? "READY_FOR_LIVE_TEST" : "NEEDS_ACTION";
        _liveTestNextActionSource = IsLiveTestReady
            ? T("Diagnostics.Next.CommandLoop")
            : GetLiveTestNextAction(LiveTestSteps.First(step => !step.IsReady));
        LiveTestNextAction = _liveTestNextActionSource();
    }

    private RuntimeDiagnosticItemViewModel BuildPlannerLiveConnectionLiveTestStep()
    {
        var liveConnection = AiRuntimeItems.FirstOrDefault(item =>
            item.Id.Equals("Planner Live Connection", StringComparison.OrdinalIgnoreCase));
        if (liveConnection is not null)
        {
            return liveConnection.Relocalized();
        }

        if (!IsCoreReady)
        {
            return Item(
                "Planner Live Connection",
                V("Blocked"),
                T("Diagnostics.Detail.LiveFixCore"),
                RuntimeDiagnosticSeverity.Blocked);
        }

        return Item(
            "Planner Live Connection",
            V("NeedsRefresh"),
            T(_modelConnectionTestService is null
                ? "Diagnostics.Detail.LiveServiceMissing"
                : "Diagnostics.Detail.LiveClickRefresh"),
            RuntimeDiagnosticSeverity.Warning);
    }

    private RuntimeDiagnosticItemViewModel BuildSkillSmokeLiveTestStep()
    {
        var skillSmoke = RuntimeItems.FirstOrDefault(item =>
            item.Id.Equals("Skill Smoke", StringComparison.OrdinalIgnoreCase));
        if (skillSmoke is not null)
        {
            return skillSmoke.Relocalized();
        }

        return Item(
            "Skill Smoke",
            V("NotRun"),
            T("Diagnostics.Detail.SmokeRunHint"),
            RuntimeDiagnosticSeverity.Warning);
    }

    private RuntimeDiagnosticItemViewModel BuildRuntimeEvidenceLiveTestStep(string id)
    {
        var item = RuntimeItems.FirstOrDefault(runtimeItem =>
            runtimeItem.Id.Equals(id, StringComparison.OrdinalIgnoreCase));
        if (item is not null)
        {
            return item.Relocalized();
        }

        return Item(
            id,
            V("Unavailable"),
            () => Loc.Format("Diagnostics.Detail.EvidenceMissing", ItemName(id)),
            RuntimeDiagnosticSeverity.Warning);
    }

    private static Func<string> GetLiveTestNextAction(RuntimeDiagnosticItemViewModel step)
    {
        return step.Id switch
        {
            "Core AI" => T("Diagnostics.Next.CoreAi"),
            "Planner Live Connection" when step.IsBlocked => T("Diagnostics.Next.LiveBlocked"),
            "Planner Live Connection" => T("Diagnostics.Next.LiveRefresh"),
            "Agent Host" => T("Diagnostics.Next.Host"),
            "Skill Smoke" when step.IsBlocked => T("Diagnostics.Next.SmokeBlocked"),
            "Skill Smoke" => T("Diagnostics.Next.SmokeRun"),
            "Planner Trace" when step.IsBlocked => T("Diagnostics.Next.TraceBlocked"),
            "Planner Trace" => T("Diagnostics.Next.TraceRun"),
            "Skill Result" when step.IsBlocked => T("Diagnostics.Next.ResultBlocked"),
            "Skill Result" => T("Diagnostics.Next.ResultRun"),
            "Command Loop" when step.IsBlocked => T("Diagnostics.Next.LoopBlocked"),
            "Command Loop" => T("Diagnostics.Next.CommandLoop"),
            _ => T("Diagnostics.Next.Other")
        };
    }

    private void RebuildSetupActions()
    {
        SetupActionItems.Clear();

        if (!IsCoreReady)
        {
            SetupActionItems.Add(Item(
                "Configure AI Runtime",
                V("Required"),
                T("Diagnostics.Detail.SetupConfigure"),
                RuntimeDiagnosticSeverity.Blocked));
        }

        foreach (var step in LiveTestSteps.Where(step => !step.IsReady))
        {
            if (!IsCoreReady && step.Id.Equals("Planner Live Connection", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var action = BuildSetupAction(step);
            if (SetupActionItems.Any(item => item.Id.Equals(action.Id, StringComparison.OrdinalIgnoreCase)))
            {
                continue;
            }

            SetupActionItems.Add(action);
        }
    }

    private static RuntimeDiagnosticItemViewModel BuildSetupAction(RuntimeDiagnosticItemViewModel step)
    {
        return step.Id switch
        {
            "Core AI" => Item(
                "Configure AI Runtime",
                V("Required"),
                T("Diagnostics.Detail.SetupConfigure"),
                RuntimeDiagnosticSeverity.Blocked),
            "Planner Live Connection" => Item(
                "Verify Planner Connection",
                V(step.IsBlocked ? "Required" : "Review"),
                T(step.IsBlocked ? "Diagnostics.Next.LiveBlocked" : "Diagnostics.Next.LiveRefresh"),
                step.Severity),
            "Agent Host" => Item(
                "Start Agent Host",
                V("Required"),
                T("Diagnostics.Next.Host"),
                step.IsBlocked ? RuntimeDiagnosticSeverity.Blocked : RuntimeDiagnosticSeverity.Warning),
            "Skill Smoke" => Item(
                "Run Skill Smoke",
                V(step.IsBlocked ? "Required" : "Recommended"),
                T(step.IsBlocked ? "Diagnostics.Next.SmokeBlocked" : "Diagnostics.Detail.SmokeRunHint"),
                step.Severity),
            "Planner Trace" or "Skill Result" or "Command Loop" => Item(
                "Run Command Loop",
                V(step.IsBlocked ? "Required" : "Recommended"),
                T(step.IsBlocked ? "Diagnostics.Next.LoopBlocked" : "Diagnostics.Detail.SetupSubmitCommand"),
                step.Severity),
            _ => new RuntimeDiagnosticItemViewModel(
                $"Resolve {step.Id}",
                T("Diagnostics.Item.Resolve", step.Name),
                V(step.IsBlocked ? "Required" : "Review"),
                GetLiveTestNextAction(step),
                step.Severity)
        };
    }

    private static void AppendReportSection(
        StringBuilder report,
        string title,
        IEnumerable<RuntimeDiagnosticItemViewModel> items)
    {
        report.AppendLine(title);

        var hasItems = false;
        foreach (var item in items)
        {
            hasItems = true;
            report.AppendLine($"- {item.Name}: {item.Value}");
            if (!string.IsNullOrWhiteSpace(item.Detail))
            {
                report.AppendLine($"  {item.Detail}");
            }
        }

        if (!hasItems)
        {
            report.AppendLine("- None");
        }

        report.AppendLine();
    }

    private void AddDownloadedPackageDiagnostic()
    {
        var download = _lastApplicationUpdateDownload;
        if (download?.Success == true && !string.IsNullOrWhiteSpace(download.FilePath))
        {
            ApplicationUpdateItems.Add(Item(
                "Downloaded Package",
                V(download.IsVerified ? "Ready" : "NeedsVerification"),
                () => Loc.Format(
                    "Diagnostics.Detail.PackageDownloaded",
                    Path.GetFileName(download.FilePath),
                    download.Version ?? Loc.Get("Diagnostics.Value.UnknownVersion"),
                    download.IsVerified
                        ? Loc.Get("Diagnostics.Detail.PackageVerified")
                        : Loc.Format("Diagnostics.Detail.PackageVerification", download.VerificationStatus)),
                download.IsVerified
                    ? RuntimeDiagnosticSeverity.Ready
                    : RuntimeDiagnosticSeverity.Warning));
            return;
        }

        if (download is not null)
        {
            ApplicationUpdateItems.Add(Item(
                "Downloaded Package",
                V("Failed"),
                () => SecretRedactor.Redact(download.Message),
                RuntimeDiagnosticSeverity.Warning));
            return;
        }

        ApplicationUpdateItems.Add(Item(
            "Downloaded Package",
            V("NotDownloaded"),
            T("Diagnostics.Detail.DownloadExplicit"),
            RuntimeDiagnosticSeverity.Warning));
    }

    private void AddPackageVerificationDiagnostic()
    {
        var download = _lastApplicationUpdateDownload;
        if (download is not null)
        {
            if (download.Success && download.IsVerified)
            {
                ApplicationUpdateItems.Add(Item(
                    "Package Verification",
                    V("Verified"),
                    () => BuildVerificationDetail(download),
                    RuntimeDiagnosticSeverity.Ready));
                return;
            }

            if (download.VerificationStatus.Contains(
                    "mismatch",
                    StringComparison.OrdinalIgnoreCase))
            {
                ApplicationUpdateItems.Add(Item(
                    "Package Verification",
                    V("Mismatch"),
                    () => BuildVerificationDetail(download),
                    RuntimeDiagnosticSeverity.Blocked));
                return;
            }

            ApplicationUpdateItems.Add(Item(
                "Package Verification",
                V("NotVerified"),
                () => BuildVerificationDetail(download),
                RuntimeDiagnosticSeverity.Warning));
            return;
        }

        var asset = _lastApplicationUpdateCheck?.Asset;
        if (asset is null)
        {
            return;
        }

        if (string.IsNullOrWhiteSpace(asset.ChecksumDownloadUrl))
        {
            ApplicationUpdateItems.Add(Item(
                "Package Verification",
                V("NotVerified"),
                T("Diagnostics.Detail.NoChecksumAsset"),
                RuntimeDiagnosticSeverity.Warning));
            return;
        }

        ApplicationUpdateItems.Add(Item(
            "Package Verification",
            V("Pending"),
            () => Loc.Format(
                "Diagnostics.Detail.ChecksumPending",
                asset.ChecksumName ?? Loc.Get("Diagnostics.Value.Checksum")),
            RuntimeDiagnosticSeverity.Warning));
    }

    private void AddRestartPlanDiagnostic()
    {
        if (_lastApplicationUpdateDownload?.Success == true
            && !_lastApplicationUpdateDownload.IsVerified)
        {
            ApplicationUpdateItems.Add(Item(
                "Restart Plan",
                V("Blocked"),
                T("Diagnostics.Updates.VerifyBeforeRestart"),
                RuntimeDiagnosticSeverity.Blocked));
            return;
        }

        var plan = _lastApplicationRestartPlan;
        if (plan is null)
        {
            ApplicationUpdateItems.Add(Item(
                "Restart Plan",
                V("NotPlanned"),
                T("Diagnostics.Detail.RestartNotPlanned"),
                RuntimeDiagnosticSeverity.Warning));
            return;
        }

        if (_isApplicationRestartBlocked)
        {
            ApplicationUpdateItems.Add(Item(
                "Restart Plan",
                V("Blocked"),
                () => SecretRedactor.Redact(plan.Message),
                RuntimeDiagnosticSeverity.Blocked));
            return;
        }

        ApplicationUpdateItems.Add(Item(
            "Restart Plan",
            V(plan.CanRestart ? "Ready" : "Manual"),
            () => SecretRedactor.Redact(plan.CanRestart
                ? Loc.Format("Diagnostics.Detail.RestartVerifyInstaller", plan.Message)
                : plan.Message),
            plan.CanRestart
                ? RuntimeDiagnosticSeverity.Ready
                : RuntimeDiagnosticSeverity.Warning));
    }

    private static string BuildVerificationDetail(ApplicationUpdateDownloadResult download)
    {
        var detail = string.IsNullOrWhiteSpace(download.VerificationStatus)
            ? Loc.Get("Diagnostics.Detail.NoVerificationStatus")
            : download.VerificationStatus;

        if (!string.IsNullOrWhiteSpace(download.ExpectedSha256)
            && !string.IsNullOrWhiteSpace(download.ActualSha256))
        {
            detail += " " + Loc.Format(
                "Diagnostics.Detail.ChecksumCompare",
                download.ExpectedSha256,
                download.ActualSha256);
        }

        return SecretRedactor.Redact(detail);
    }

    private string CurrentApplicationVersion()
    {
        return _applicationVersionProvider?.CurrentVersion
            ?? _applicationUpdateService?.CurrentVersion
            ?? Loc.Get("Diagnostics.Value.Unknown");
    }

    private static string FormatApplicationUpdateStatus(ApplicationUpdateCheckResult update)
    {
        if (!update.Success)
        {
            return "Check failed";
        }

        return update.IsUpdateAvailable ? "Update available" : "Up to date";
    }

    private static string BuildApplicationUpdateFeedDetail(ApplicationUpdateCheckResult update)
    {
        if (!update.Success)
        {
            return SecretRedactor.Redact(update.Message);
        }

        var latestVersion = string.IsNullOrWhiteSpace(update.LatestVersion)
            ? Loc.Get("Diagnostics.Value.UnknownVersion")
            : update.LatestVersion;
        var releaseName = string.IsNullOrWhiteSpace(update.ReleaseName)
            ? Loc.Get("Diagnostics.Value.LatestRelease")
            : update.ReleaseName;

        return Loc.Format("Diagnostics.Detail.FeedLatest", releaseName, latestVersion);
    }

    private static RuntimeDiagnosticSeverity GetApplicationUpdateSeverity(ApplicationUpdateCheckResult update)
    {
        if (!update.Success)
        {
            return RuntimeDiagnosticSeverity.Warning;
        }

        return update.IsUpdateAvailable
            ? RuntimeDiagnosticSeverity.Warning
            : RuntimeDiagnosticSeverity.Ready;
    }

    private RuntimeDiagnosticSeverity GetApplicationUpdateSummarySeverity()
    {
        if (_applicationUpdateService is null || _lastApplicationUpdateCheck is null)
        {
            return RuntimeDiagnosticSeverity.Warning;
        }

        return GetApplicationUpdateSeverity(_lastApplicationUpdateCheck);
    }

    private static string FormatBytes(long bytes)
    {
        if (bytes < 1024)
        {
            return $"{bytes} B";
        }

        if (bytes < 1024 * 1024)
        {
            return $"{bytes / 1024d:0.#} KB";
        }

        return $"{bytes / 1024d / 1024d:0.#} MB";
    }

    private static ModelProviderProfile? FindProfile(
        IReadOnlyCollection<ModelProviderProfile> profiles,
        string activeProfileId,
        ModelProviderRole role)
    {
        var activeProfile = profiles.FirstOrDefault(profile =>
            profile.Id.Equals(activeProfileId, StringComparison.OrdinalIgnoreCase)
            && profile.Roles.Contains(role));

        return activeProfile
            ?? profiles.FirstOrDefault(profile => profile.Enabled && profile.Roles.Contains(role))
            ?? profiles.FirstOrDefault(profile => profile.Roles.Contains(role));
    }

    private static RuntimeDiagnosticItemViewModel CreateOptionalSecretItem(
        string id,
        bool isConfigured,
        string detailKey)
    {
        return Item(
            id,
            V(isConfigured ? "Configured" : "NotConfigured"),
            isConfigured
                ? () => Loc.Get(detailKey) + " " + Loc.Get("Diagnostics.Detail.SecretHidden")
                : T(detailKey),
            isConfigured ? RuntimeDiagnosticSeverity.Ready : RuntimeDiagnosticSeverity.Warning);
    }

    private static RuntimeDiagnosticItemViewModel BuildGitHubAppIntegrationItem(
        GitHubAppConnectionStatus status,
        GitHubRepositoryListResult? repositories = null)
    {
        if (!status.IsConfigured)
        {
            return Item(
                "GitHub App",
                V("NotConfigured"),
                () => SecretRedactor.Redact(status.MissingSettings is { Count: > 0 }
                    ? $"{status.Message} {Loc.Format("Diagnostics.Detail.GitHubMissing", string.Join(", ", status.MissingSettings))}"
                    : status.Message),
                RuntimeDiagnosticSeverity.Warning);
        }

        if (!status.IsConnected)
        {
            return Item(
                "GitHub App",
                V("NeedsAction"),
                () => SecretRedactor.Redact(status.Message),
                RuntimeDiagnosticSeverity.Warning);
        }

        if (repositories is { Success: false })
        {
            return Item(
                "GitHub App",
                V("NeedsAction"),
                () => SecretRedactor.Redact(
                    Loc.Format("Diagnostics.Detail.GitHubRepoListFailed", repositories.Message)),
                RuntimeDiagnosticSeverity.Warning);
        }

        var repositoryCount = status.RepositoryCount ?? repositories?.Repositories.Count ?? 0;
        var appName = string.IsNullOrWhiteSpace(status.AppName)
            ? null
            : status.AppName.Trim();

        return Item(
            "GitHub App",
            repositoryCount == 1 ? V("RepoOne") : T("Diagnostics.Value.RepoMany", repositoryCount),
            () => SecretRedactor.Redact(Loc.Format(
                "Diagnostics.Detail.GitHubVerified",
                appName ?? Loc.Get("Diagnostics.Value.GitHubAppDefault"),
                FormatGitHubRepositoryPreview(repositories?.Repositories ?? [], repositoryCount))),
            RuntimeDiagnosticSeverity.Ready);
    }

    private static string FormatGitHubRepositoryPreview(
        IReadOnlyList<GitHubRepositorySummary> repositories,
        int expectedRepositoryCount)
    {
        if (repositories.Count == 0)
        {
            return string.Empty;
        }

        const int maxVisibleRepositories = 3;
        var visible = repositories
            .OrderBy(repository => repository.FullName, StringComparer.OrdinalIgnoreCase)
            .Take(maxVisibleRepositories)
            .Select(repository => Loc.Format(
                "Diagnostics.Value.RepoEntry",
                repository.FullName,
                Loc.Get(repository.IsPrivate ? "Diagnostics.Value.Private" : "Diagnostics.Value.Public"),
                repository.DefaultBranch))
            .ToArray();
        var list = string.Join("; ", visible);
        var hiddenCount = Math.Max(expectedRepositoryCount, repositories.Count) - visible.Length;
        if (hiddenCount > 0)
        {
            list += "; " + Loc.Format("Diagnostics.Detail.GitHubMore", hiddenCount);
        }

        return " " + Loc.Format("Diagnostics.Detail.GitHubRepositories", list) + ".";
    }

    private void ReplaceIntegrationItem(RuntimeDiagnosticItemViewModel item)
    {
        var existing = IntegrationItems.FirstOrDefault(existingItem =>
            existingItem.Id.Equals(item.Id, StringComparison.OrdinalIgnoreCase));
        if (existing is not null)
        {
            IntegrationItems.Remove(existing);
        }

        IntegrationItems.Add(item);
    }

    private void ReplaceRuntimeItem(
        string id,
        Func<string> value,
        Func<string> detail,
        RuntimeDiagnosticSeverity severity)
    {
        var existing = RuntimeItems.FirstOrDefault(item =>
            item.Id.Equals(id, StringComparison.OrdinalIgnoreCase));
        if (existing is not null)
        {
            RuntimeItems.Remove(existing);
        }

        RuntimeItems.Add(Item(id, value, detail, severity));
    }

    private void AddBlockingItem(Func<string> source)
    {
        var text = source();
        if (!BlockingItems.Contains(text))
        {
            BlockingItems.Add(text);
            _blockingSources.Add(source);
        }
    }

    private void ClearBlockingItems()
    {
        BlockingItems.Clear();
        _blockingSources.Clear();
    }

    private void RelocalizeBlockingItems()
    {
        var sources = _blockingSources.ToArray();
        ClearBlockingItems();
        foreach (var source in sources)
        {
            AddBlockingItem(source);
        }
    }

    private static void Relocalize(ObservableCollection<RuntimeDiagnosticItemViewModel> items)
    {
        for (var index = 0; index < items.Count; index++)
        {
            items[index] = items[index].Relocalized();
        }
    }

    private static Func<string> T(string key) => () => Loc.Get(key);

    private static Func<string> T(string key, params object?[] args) => () => Loc.Format(key, args);

    private static Func<string> Raw(string text) => () => text;

    private static Func<string> V(string key) => T("Diagnostics.Value." + key);

    /// <summary>
    /// Maps an English status code such as <c>Not checked</c> to the value text of the current language.
    /// </summary>
    private static Func<string> VCode(string code) =>
        V(CultureInfo.InvariantCulture.TextInfo.ToTitleCase(code).Replace(" ", string.Empty));

    private const string ItemKeyPrefix = "Diagnostics.Item.";

    private static string ItemName(string id) =>
        Loc.Get(ItemKeyPrefix + new string(id.Where(char.IsLetter).ToArray()));

    private static RuntimeDiagnosticItemViewModel Item(
        string id,
        Func<string> value,
        Func<string> detail,
        RuntimeDiagnosticSeverity severity) =>
        new(id, () => ItemName(id), value, detail, severity);

    private void SetSkillSmokeStatus(Func<string> source)
    {
        _skillSmokeStatusSource = source;
        SkillSmokeStatus = source();
    }

    private void SetApplicationUpdateActionStatus(string text) => SetApplicationUpdateActionStatus(() => text);

    private void SetApplicationUpdateActionStatus(Func<string> source)
    {
        _applicationUpdateActionStatusSource = source;
        ApplicationUpdateActionStatus = source();
    }

    private void SetReadinessReportCopyStatus(Func<string> source)
    {
        _readinessReportCopyStatusSource = source;
        ReadinessReportCopyStatus = source();
    }

    private void SetLastRefreshText(Func<string> source)
    {
        _lastRefreshTextSource = source;
        LastRefreshText = source();
    }

    private static string FormatClockTime(DateTimeOffset time) =>
        time.ToString("HH:mm:ss", CultureInfo.InvariantCulture);

    private void OnLanguageChanged(object? sender, EventArgs e)
    {
        if (global::Avalonia.Application.Current is not null && !Dispatcher.UIThread.CheckAccess())
        {
            Dispatcher.UIThread.Post(ApplyLanguage);
            return;
        }

        ApplyLanguage();
    }

    private void ApplyLanguage()
    {
        Title = Loc.Get("Diagnostics.Title");
        this.RaisePropertyChanged(nameof(CoreReadinessStatusText));
        this.RaisePropertyChanged(nameof(LiveTestStatusText));
        ApplicationVersionText = CurrentApplicationVersion();
        Relocalize(AiRuntimeItems);
        Relocalize(IntegrationItems);
        Relocalize(RuntimeItems);
        Relocalize(ApplicationUpdateItems);
        RelocalizeBlockingItems();
        RebuildSummary();
        SkillSmokeStatus = _skillSmokeStatusSource();
        ApplicationUpdateActionStatus = _applicationUpdateActionStatusSource();
        ReadinessReportCopyStatus = _readinessReportCopyStatusSource();
        LastRefreshText = _lastRefreshTextSource();
    }

    private void OnHostStateChanged(object? sender, bool isRunning)
    {
        HostStatus = isRunning ? "Online" : "Offline";
        ReplaceRuntimeItem(
            "Agent Host",
            VCode(HostStatus),
            T("Diagnostics.Detail.HostReflects"),
            isRunning ? RuntimeDiagnosticSeverity.Ready : RuntimeDiagnosticSeverity.Blocked);
        RebuildSummary();
    }

    private void OnCommandLoopEvidenceChanged(object? sender, EventArgs e)
    {
        ApplyCommandLoopDiagnostics();
        RebuildSummary();
    }

    private RuntimeDiagnosticSeverity GetSkillSummarySeverity()
    {
        var skillSmokeItem = RuntimeItems.FirstOrDefault(item =>
            item.Id.Equals("Skill Smoke", StringComparison.OrdinalIgnoreCase));
        if (skillSmokeItem is not null)
        {
            return skillSmokeItem.Severity;
        }

        return SkillStatus.Contains("healthy", StringComparison.OrdinalIgnoreCase)
            ? RuntimeDiagnosticSeverity.Ready
            : RuntimeDiagnosticSeverity.Warning;
    }

    private CommandLoopSummary GetCommandLoopSummary()
    {
        var plannerTrace = RuntimeItems.FirstOrDefault(item =>
            item.Id.Equals("Planner Trace", StringComparison.OrdinalIgnoreCase));
        var skillResult = RuntimeItems.FirstOrDefault(item =>
            item.Id.Equals("Skill Result", StringComparison.OrdinalIgnoreCase));

        if (plannerTrace?.IsBlocked == true || skillResult?.IsBlocked == true)
        {
            return new CommandLoopSummary(
                V("ActionNeeded"),
                T("Diagnostics.Detail.LoopBlocked"),
                RuntimeDiagnosticSeverity.Blocked);
        }

        if (plannerTrace?.IsReady == true && skillResult?.IsReady == true)
        {
            return new CommandLoopSummary(
                V("Ready"),
                T("Diagnostics.Detail.LoopReady"),
                RuntimeDiagnosticSeverity.Ready);
        }

        return new CommandLoopSummary(
            V("NeedsCommand"),
            T("Diagnostics.Detail.LoopNeedsCommand"),
            RuntimeDiagnosticSeverity.Warning);
    }

    private static string BuildSkillSmokeFailureDetail(SkillEvalSummary summary)
    {
        var failedResult = summary.Results.FirstOrDefault(result => !result.Passed);
        if (failedResult is null)
        {
            return Loc.Format("Diagnostics.Detail.SmokeFailedCount", summary.Failed);
        }

        var skillId = string.IsNullOrWhiteSpace(failedResult.SkillId)
            ? failedResult.Name
            : failedResult.SkillId;
        return $"{skillId}: {failedResult.Message}";
    }

    private static string BuildSkillResultDetail(SkillExecutionHistoryEntry entry)
    {
        var parts = new List<string>
        {
            $"{ValueOrMissing(entry.SkillId)}, {FormatDuration(entry.DurationMilliseconds)}"
        };

        if (!string.IsNullOrWhiteSpace(entry.ResultSummary))
        {
            parts.Add(SecretRedactor.Redact(entry.ResultSummary));
        }

        if (!string.IsNullOrWhiteSpace(entry.ErrorCode))
        {
            parts.Add(Loc.Format("Diagnostics.Detail.ErrorCode", SecretRedactor.Redact(entry.ErrorCode)));
        }

        return string.Join(". ", parts) + ".";
    }

    private static Func<string> FormatSkillExecutionStatus(SkillExecutionStatus status)
    {
        return status switch
        {
            SkillExecutionStatus.Cancelled => V("Cancelled"),
            SkillExecutionStatus.Disabled => V("Disabled"),
            SkillExecutionStatus.ExecutorNotFound => V("ExecutorMissing"),
            SkillExecutionStatus.Failed => V("Failed"),
            SkillExecutionStatus.PermissionDenied => V("PermissionDenied"),
            SkillExecutionStatus.ReviewRequired => V("ReviewRequired"),
            SkillExecutionStatus.SkillNotFound => V("SkillMissing"),
            SkillExecutionStatus.Succeeded => V("Succeeded"),
            SkillExecutionStatus.TimedOut => V("TimedOut"),
            SkillExecutionStatus.ValidationFailed => V("ValidationFailed"),
            _ => Raw(status.ToString())
        };
    }

    private static string FormatDuration(long durationMilliseconds)
    {
        return durationMilliseconds <= 0 ? "<1 ms" : $"{durationMilliseconds} ms";
    }

    private sealed record CommandLoopSummary(
        Func<string> Value,
        Func<string> Detail,
        RuntimeDiagnosticSeverity Severity);

    private static bool RequiresApiKey(ModelProviderType provider) => provider != ModelProviderType.Ollama;

    private static bool HasValue(string value) => !string.IsNullOrWhiteSpace(value);

    private static string ValueOrMissing(string value) => HasValue(value) ? value : Loc.Get("Diagnostics.Value.Missing");

    private static bool IsReadyForLiveConnectionTest(ModelProviderProfile profile)
    {
        return profile.Enabled && profile.Validate().IsValid;
    }

    private static string SanitizeDiagnosticMessage(string message, string secret)
    {
        if (string.IsNullOrWhiteSpace(message) || string.IsNullOrWhiteSpace(secret))
        {
            return message;
        }

        return message.Replace(secret, "[redacted]", StringComparison.Ordinal);
    }
}
