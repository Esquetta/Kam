using System;

namespace SmartVoiceAgent.Ui.ViewModels.PageModels;

public sealed class RuntimeDiagnosticItemViewModel
{
    private readonly Func<string> _nameSource;
    private readonly Func<string> _valueSource;
    private readonly Func<string> _detailSource;

    public RuntimeDiagnosticItemViewModel(
        string name,
        string value,
        string detail,
        RuntimeDiagnosticSeverity severity,
        string actionText = "",
        string actionTarget = "")
        : this(name, () => name, () => value, () => detail, severity, actionText, actionTarget)
    {
    }

    /// <summary>
    /// Creates an item whose texts are read from <paramref name="name"/>, <paramref name="value"/> and
    /// <paramref name="detail"/> again by <see cref="Relocalized"/> when the interface language changes.
    /// </summary>
    /// <param name="id">The English identifier the page logic matches on; it never changes with the language.</param>
    public RuntimeDiagnosticItemViewModel(
        string id,
        Func<string> name,
        Func<string> value,
        Func<string> detail,
        RuntimeDiagnosticSeverity severity,
        string actionText = "",
        string actionTarget = "")
    {
        Id = id;
        _nameSource = name;
        _valueSource = value;
        _detailSource = detail;
        Name = name();
        Value = value();
        Detail = detail();
        Severity = severity;
        ActionText = actionText;
        ActionTarget = actionTarget;
    }

    /// <summary>
    /// Gets the English identifier of the item, the same in every language.
    /// </summary>
    public string Id { get; }

    public string Name { get; }

    public string Value { get; }

    public string Detail { get; }

    /// <summary>
    /// Returns a copy with its texts read again in the current interface language.
    /// </summary>
    public RuntimeDiagnosticItemViewModel Relocalized() =>
        new(Id, _nameSource, _valueSource, _detailSource, Severity, ActionText, ActionTarget);

    public RuntimeDiagnosticSeverity Severity { get; }

    /// <summary>
    /// Gets the label of the one action offered on a status card, empty when there is none.
    /// </summary>
    public string ActionText { get; }

    /// <summary>
    /// Gets the page the card action opens: <c>Settings</c>, <c>Skills</c> or <c>Extensions</c>.
    /// </summary>
    public string ActionTarget { get; }

    public bool HasAction => !string.IsNullOrEmpty(ActionText);

    public bool IsReady => Severity == RuntimeDiagnosticSeverity.Ready;

    public bool IsWarning => Severity == RuntimeDiagnosticSeverity.Warning;

    public bool IsBlocked => Severity == RuntimeDiagnosticSeverity.Blocked;

    public bool IsNeutral => Severity == RuntimeDiagnosticSeverity.Neutral;
}

public enum RuntimeDiagnosticSeverity
{
    Ready = 0,
    Warning = 1,
    Blocked = 2,
    Neutral = 3
}
