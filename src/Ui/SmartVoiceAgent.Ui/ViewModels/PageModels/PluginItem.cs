using Avalonia.Media;
using ReactiveUI;
using SmartVoiceAgent.Core.Models.Skills;
using SmartVoiceAgent.Infrastructure.Skills.BuiltIn;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Collections.ObjectModel;
using System.Threading.Tasks;
using System.Windows.Input;
using SmartVoiceAgent.Infrastructure.Skills.Importing;
using SmartVoiceAgent.Infrastructure.Skills.Policy;
using SmartVoiceAgent.Ui.Services;

namespace SmartVoiceAgent.Ui.ViewModels.PageModels
{
    public class PluginItem : ReactiveObject
    {
        private bool _hasEvalResult;
        private string _lastEvalStatus = string.Empty;
        private string _lastEvalDetail = string.Empty;
        private bool _hasLastRun;
        private string _lastRunStatus = string.Empty;
        private string _lastRunDetail = string.Empty;
        private string _healthMetricsText = string.Empty;
        private string _failureMetricsText = string.Empty;
        private string _requiredPermissionsText =
            Loc.Format("Skills.Permissions.Requires", Loc.Get("Skills.Permissions.None"));
        private string _grantedPermissionsText =
            Loc.Format("Skills.Permissions.Granted", Loc.Get("Skills.Permissions.None"));
        private string _missingPermissionsText = string.Empty;
        private string _policyGuardrailText = string.Empty;
        private bool _isOn;
        private bool _isSelected;
        private bool _isVisible = true;

        public string SkillId { get; set; } = string.Empty;
        public string Name { get; set; } = string.Empty;
        public string Description { get; set; } = string.Empty;
        public string Status { get; set; } = string.Empty;
        public string Source { get; set; } = string.Empty;
        public string ExecutorType { get; set; } = string.Empty;
        public string SourceText { get; set; } = string.Empty;

        /// <summary>Gets or sets the second line of the row: what needs fixing, the description, or the permissions it uses.</summary>
        public string Summary { get; set; } = string.Empty;

        /// <summary>Gets whether the details repeat the description because the row shows what needs fixing instead.</summary>
        public bool ShowsDescriptionInDetails => NeedsAttention && !string.IsNullOrWhiteSpace(Description) && Description != Summary;
        public string ExecutorText { get; set; } = string.Empty;
        public string RiskLevelText { get; set; } = string.Empty;
        public string ChecksumText { get; set; } = string.Empty;
        public string InstalledFromText { get; set; } = string.Empty;
        public string HealthDetail { get; set; } = string.Empty;
        public bool IsActive { get; set; }
        public bool CanTestSkill { get; set; }
        public bool CanApproveReview { get; set; }
        public bool CanEnable { get; set; }
        public bool CanDisable { get; set; }
        public bool CanGrantPermissions { get; set; }
        public bool CanRevokePermissions { get; set; }
        public ICommand? SelectCommand { get; set; }
        public ICommand? TestSkillCommand { get; set; }
        public ICommand? ApproveReviewCommand { get; set; }
        public ICommand? EnableCommand { get; set; }
        public ICommand? DisableCommand { get; set; }
        public ICommand? GrantPermissionsCommand { get; set; }
        public ICommand? RevokePermissionsCommand { get; set; }
        public IBrush LastRunColor { get; set; } = Brush.Parse("#71717A");
        public Dictionary<string, string> RuntimeOptions { get; set; } =
            new(StringComparer.OrdinalIgnoreCase);

        public bool HasEvalResult
        {
            get => _hasEvalResult;
            set => this.RaiseAndSetIfChanged(ref _hasEvalResult, value);
        }

        public string LastEvalStatus
        {
            get => _lastEvalStatus;
            set => this.RaiseAndSetIfChanged(ref _lastEvalStatus, value);
        }

        public string LastEvalDetail
        {
            get => _lastEvalDetail;
            set => this.RaiseAndSetIfChanged(ref _lastEvalDetail, value);
        }

        public bool HasLastRun
        {
            get => _hasLastRun;
            set => this.RaiseAndSetIfChanged(ref _hasLastRun, value);
        }

        public string LastRunStatus
        {
            get => _lastRunStatus;
            set => this.RaiseAndSetIfChanged(ref _lastRunStatus, value);
        }

        public string LastRunDetail
        {
            get => _lastRunDetail;
            set => this.RaiseAndSetIfChanged(ref _lastRunDetail, value);
        }

        public string HealthMetricsText
        {
            get => _healthMetricsText;
            set => this.RaiseAndSetIfChanged(ref _healthMetricsText, value);
        }

        public bool HasHealthMetrics => !string.IsNullOrWhiteSpace(HealthMetricsText);

        public string FailureMetricsText
        {
            get => _failureMetricsText;
            set => this.RaiseAndSetIfChanged(ref _failureMetricsText, value);
        }

        public bool HasFailureMetrics => !string.IsNullOrWhiteSpace(FailureMetricsText);

        public string RequiredPermissionsText
        {
            get => _requiredPermissionsText;
            set => this.RaiseAndSetIfChanged(ref _requiredPermissionsText, value);
        }

        public string GrantedPermissionsText
        {
            get => _grantedPermissionsText;
            set => this.RaiseAndSetIfChanged(ref _grantedPermissionsText, value);
        }

        public string MissingPermissionsText
        {
            get => _missingPermissionsText;
            set => this.RaiseAndSetIfChanged(ref _missingPermissionsText, value);
        }

        public bool HasMissingPermissions => !string.IsNullOrWhiteSpace(MissingPermissionsText);

        public string PolicyGuardrailText
        {
            get => _policyGuardrailText;
            set => this.RaiseAndSetIfChanged(ref _policyGuardrailText, value);
        }

        public ObservableCollection<SkillExecutionHistoryItem> ExecutionHistory { get; set; } = new();

        public bool HasExecutionHistory => ExecutionHistory.Count > 0;

        /// <summary>Gets or sets the group the skill is listed under, such as Files or Web.</summary>
        public SkillCategory Category { get; set; } = SkillCategory.Other;

        /// <summary>Gets or sets the icon resource shown on the row.</summary>
        public string IconKey { get; set; } = "IconSparkles";

        /// <summary>Gets whether the skill is turned on but cannot run until someone acts on it.</summary>
        public bool NeedsAttention { get; set; }

        /// <summary>Gets whether the skill is turned off.</summary>
        public bool IsOff { get; set; }

        /// <summary>Gets whether the details end with actions: test the skill or revoke its permissions.</summary>
        public bool HasDetailActions => CanTestSkill || CanRevokePermissions;

        /// <summary>Gets whether the row shows a one-click fix: approve the review or grant permissions.</summary>
        public bool HasQuickFix => CanApproveReview || CanGrantPermissions;

        /// <summary>Gets whether the row shows an on/off switch.</summary>
        public bool CanToggle => SetEnabled is not null && (CanEnable || CanDisable);

        /// <summary>Gets or sets what turns the skill on or off; set by the page.</summary>
        public Func<bool, Task>? SetEnabled { get; set; }

        /// <summary>
        /// Gets or sets whether the skill is on. Changing it turns the skill on or off.
        /// </summary>
        public bool IsOn
        {
            get => _isOn;
            set
            {
                if (_isOn == value)
                {
                    return;
                }

                this.RaiseAndSetIfChanged(ref _isOn, value);
                _ = SetEnabled?.Invoke(value);
            }
        }

        /// <summary>Gets or sets whether the row is expanded to show its details.</summary>
        public bool IsSelected
        {
            get => _isSelected;
            set => this.RaiseAndSetIfChanged(ref _isSelected, value);
        }

        /// <summary>Gets or sets whether the row matches the page search and filter.</summary>
        public bool IsVisible
        {
            get => _isVisible;
            set => this.RaiseAndSetIfChanged(ref _isVisible, value);
        }

        /// <summary>
        /// Sets the switch without turning the skill on or off, for example after the change failed.
        /// </summary>
        /// <param name="isOn">Whether the switch shows on.</param>
        public void ShowIsOn(bool isOn)
        {
            _isOn = isOn;
            this.RaisePropertyChanged(nameof(IsOn));
        }
    }

    /// <summary>
    /// The groups the Skills page lists skills under, in display order.
    /// </summary>
    public enum SkillCategory
    {
        Apps,
        Files,
        Code,
        Web,
        Communication,
        System,
        Automation,
        Other
    }

    /// <summary>
    /// Which skills the Skills page lists.
    /// </summary>
    public enum SkillsFilter
    {
        All,
        On,
        Attention,
        Off
    }

    /// <summary>
    /// A titled group of skills on the Skills page.
    /// </summary>
    public sealed class SkillGroupViewModel : ReactiveObject
    {
        private int _visibleCount;

        /// <summary>
        /// Initializes a new instance of the <see cref="SkillGroupViewModel"/> class.
        /// </summary>
        /// <param name="category">The group.</param>
        /// <param name="title">The display title.</param>
        /// <param name="items">The skills in the group.</param>
        public SkillGroupViewModel(SkillCategory category, string title, IReadOnlyList<PluginItem> items)
        {
            Category = category;
            Title = title;
            Items = items;
            _visibleCount = items.Count;
        }

        /// <summary>Gets the group.</summary>
        public SkillCategory Category { get; }

        /// <summary>Gets the display title.</summary>
        public string Title { get; }

        /// <summary>Gets the skills in the group.</summary>
        public IReadOnlyList<PluginItem> Items { get; }

        /// <summary>Gets how many skills match the search and filter.</summary>
        public int VisibleCount
        {
            get => _visibleCount;
            private set
            {
                this.RaiseAndSetIfChanged(ref _visibleCount, value);
                this.RaisePropertyChanged(nameof(IsVisible));
            }
        }

        /// <summary>Gets whether any skill in the group matches.</summary>
        public bool IsVisible => VisibleCount > 0;

        /// <summary>Recounts the skills that match.</summary>
        public void Refresh()
        {
            VisibleCount = Items.Count(item => item.IsVisible);
        }
    }

    public sealed class SkillExecutionHistoryItem
    {
        public string TimestampText { get; set; } = string.Empty;

        public string StatusText { get; set; } = string.Empty;

        public string DetailText { get; set; } = string.Empty;

        public IBrush StatusColor { get; set; } = Brush.Parse("#71717A");
    }

    public sealed class SkillEvalResultItem
    {
        public string Name { get; set; } = string.Empty;

        public string SkillId { get; set; } = string.Empty;

        public string StatusText { get; set; } = string.Empty;

        public string ExpectedActualText { get; set; } = string.Empty;

        public string DetailText { get; set; } = string.Empty;

        public IBrush StatusColor { get; set; } = Brush.Parse("#71717A");
    }
}
