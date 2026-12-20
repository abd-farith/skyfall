using System.Text.RegularExpressions;
using Wpf.Ui.Controls;

namespace Skyfall.Windows.Tests;

/// <summary>Icon names in XAML are only checked when the window loads; check them all here instead.</summary>
public sealed partial class XamlIconTests
{
    [Fact]
    public void Every_icon_named_in_xaml_exists()
    {
        var root = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "src", "Skyfall.App"));
        var missing = new List<string>();
        foreach (var file in Directory.EnumerateFiles(root, "*.xaml", SearchOption.AllDirectories).Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}")))
        {
            var text = File.ReadAllText(file);
            foreach (Match m in IconRegex().Matches(text))
            {
                var name = m.Groups[1].Success ? m.Groups[1].Value : m.Groups[2].Value;
                if (!Enum.TryParse<SymbolRegular>(name, out _)) missing.Add($"{Path.GetFileName(file)}: {name}");
            }
        }
        Assert.True(missing.Count == 0, "Unknown icons: " + string.Join(", ", missing));
    }

    [GeneratedRegex(@"SymbolIcon (\w+)\}|Symbol=""(\w+)""")]
    private static partial Regex IconRegex();
}
