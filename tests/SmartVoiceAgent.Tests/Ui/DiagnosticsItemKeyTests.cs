using FluentAssertions;
using System.Globalization;
using System.Text.RegularExpressions;

namespace SmartVoiceAgent.Tests.Ui;

/// <summary>
/// The diagnostics page builds item names and values from keys it assembles at run time
/// (<c>Diagnostics.Item.*</c> and <c>Diagnostics.Value.*</c>), which the literal key scan cannot see.
/// </summary>
public sealed partial class DiagnosticsItemKeyTests
{
    // Status codes the view model keeps in English and maps through VCode.
    private static readonly string[] StatusCodes =
    [
        "Unavailable", "Online", "Offline", "Not checked", "Check failed", "Update available", "Up to date"
    ];

    [Fact]
    public void ItemNamesAndValues_ExistInEveryLanguage()
    {
        var source = File.ReadAllText(Path.Combine(
            LanguageResourceProductCopyTests.FindLanguageResourceDirectory(),
            "..", "..", "ViewModels", "PageModels", "RuntimeDiagnosticsViewModel.cs"));

        var keys = new SortedSet<string>(StringComparer.Ordinal);

        foreach (Match call in ValueCall().Matches(source))
        {
            foreach (Match literal in StringLiteral().Matches(call.Groups["args"].Value))
            {
                keys.Add("Diagnostics.Value." + literal.Groups["text"].Value);
            }
        }

        foreach (Match item in ItemId().Matches(source))
        {
            keys.Add("Diagnostics.Item." + new string(item.Groups["id"].Value.Where(char.IsLetter).ToArray()));
        }

        foreach (var code in StatusCodes)
        {
            keys.Add("Diagnostics.Value." + CultureInfo.InvariantCulture.TextInfo.ToTitleCase(code).Replace(" ", string.Empty));
        }

        keys.Should().NotBeEmpty();

        foreach (var language in new[] { "en-US", "tr-TR" })
        {
            var text = File.ReadAllText(Path.Combine(
                LanguageResourceProductCopyTests.FindLanguageResourceDirectory(),
                language + ".Diagnostics.json"));
            foreach (var key in keys)
            {
                text.Should().Contain($"\"{key}\":", $"{language} needs {key}");
            }
        }
    }

    [GeneratedRegex(@"\bV\((?<args>[^;]*?)\)(?=[,;)])")]
    private static partial Regex ValueCall();

    [GeneratedRegex("\"(?<text>[A-Za-z]+)\"")]
    private static partial Regex StringLiteral();

    [GeneratedRegex("\\b(?:Item|ReplaceRuntimeItem|CreateOptionalSecretItem|BuildRuntimeEvidenceLiveTestStep)\\(\\s*\"(?<id>[A-Za-z /]+)\"")]
    private static partial Regex ItemId();
}
