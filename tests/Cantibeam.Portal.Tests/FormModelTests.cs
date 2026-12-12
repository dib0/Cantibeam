using System.Text.RegularExpressions;

namespace Cantibeam.Portal.Tests;

/// <summary>
/// A page whose form model comes from <c>[SupplyParameterFromForm]</c> must make it in <c>OnInitialized</c>. Made
/// later (<c>OnParametersSet</c>), a page whose <c>OnInitializedAsync</c> really waits renders once without it and
/// EditForm throws. SQLite answers at once, so only MySQL and SQL Server showed it (sign-in with two-factor
/// authentication failed in production); the tests run on SQLite, hence this check of the pages themselves.
/// </summary>
public sealed partial class FormModelTests
{
    [GeneratedRegex(@"protected override void OnInitialized\(\)\s*\{(?<body>[^}]*)\}", RegexOptions.CultureInvariant)]
    private static partial Regex OnInitialized();

    [GeneratedRegex(@"\[SupplyParameterFromForm[^\]]*\]\s*(?:private|public|protected|internal)\s+\w+\??\s+(?<name>\w+)\s*\{", RegexOptions.CultureInvariant)]
    private static partial Regex FormModel();

    [Fact]
    public void Form_models_are_made_before_the_first_render()
    {
        var pages = Directory.GetFiles(Path.Combine(RepoRoot(), "src", "Cantibeam.Portal", "Components"), "*.razor", SearchOption.AllDirectories);
        var checkedModels = 0;
        foreach (var page in pages)
        {
            var source = File.ReadAllText(page);
            var editFormModels = Regex.Matches(source, @"<EditForm\s+Model=""(\w+)""").Select(m => m.Groups[1].Value).ToHashSet(StringComparer.Ordinal);
            var initialised = OnInitialized().Match(source) is { Success: true } match ? match.Groups["body"].Value : string.Empty;
            foreach (var name in FormModel().Matches(source).Select(m => m.Groups["name"].Value).Where(editFormModels.Contains))
            {
                Assert.True(initialised.Contains(name + " ??= new()", StringComparison.Ordinal),
                    $"{Path.GetFileName(page)}: {name} must be set in OnInitialized (\"{name} ??= new();\"), before the first render.");
                checkedModels++;
            }
        }

        Assert.True(checkedModels >= 9, $"Only {checkedModels} form models found; has the page layout changed?");
    }

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Cantibeam.slnx")))
        {
            dir = dir.Parent;
        }

        return dir?.FullName ?? throw new InvalidOperationException("Repository root not found.");
    }
}
