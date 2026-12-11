using System.Xml.Linq;
using Xunit;

namespace GvRv.Tests;

public class ResourceAndThemeParityTests
{
    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "gv-rv.sln")))
            {
                return dir.FullName;
            }
            dir = dir.Parent;
        }

        throw new DirectoryNotFoundException("Could not locate repository root containing gv-rv.sln.");
    }

    private static Dictionary<string, string> ReadResxEntries(string path)
    {
        var doc = XDocument.Load(path);
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var data in doc.Root?.Elements("data") ?? [])
        {
            var name = data.Attribute("name")?.Value;
            Assert.False(string.IsNullOrWhiteSpace(name), $"Empty resource key in {path}");
            Assert.True(result.TryAdd(name!, data.Element("value")?.Value ?? string.Empty),
                $"Duplicate resource key '{name}' in {path}");
        }
        return result;
    }

    private static HashSet<string> ReadThemeKeys(string path)
    {
        var doc = XDocument.Load(path);
        XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";
        var keys = new HashSet<string>(StringComparer.Ordinal);
        foreach (var el in doc.Root?.Elements() ?? [])
        {
            var key = el.Attribute(x + "Key")?.Value;
            if (!string.IsNullOrWhiteSpace(key))
            {
                Assert.True(keys.Add(key), $"Duplicate x:Key '{key}' in {path}");
            }
        }
        return keys;
    }

    [Theory]
    [InlineData("gv-rv")]
    [InlineData("gv-live")]
    public void LocalizationResources_HaveMatchingNonEmptyKeys(string project)
    {
        var root = FindRepoRoot();
        var en = ReadResxEntries(Path.Combine(root, project, "Resources", "Strings.resx"));
        var uk = ReadResxEntries(Path.Combine(root, project, "Resources", "Strings.uk.resx"));

        Assert.NotEmpty(en);
        Assert.Equal(en.Keys.OrderBy(k => k), uk.Keys.OrderBy(k => k));

        foreach (var (key, value) in en)
        {
            Assert.False(string.IsNullOrWhiteSpace(value), $"Empty EN value for key '{key}'");
            Assert.False(string.IsNullOrWhiteSpace(uk[key]), $"Empty UK value for key '{key}'");
        }
    }

    [Fact]
    public void ThemeDictionaries_ContainAllSharedBrushKeys()
    {
        var root = FindRepoRoot();
        var themesDir = Path.Combine(root, "gv-rv", "Themes");
        var lightKeys = ReadThemeKeys(Path.Combine(themesDir, "LightTheme.xaml"));
        var darkKeys = ReadThemeKeys(Path.Combine(themesDir, "DarkTheme.xaml"));
        var classicKeys = ReadThemeKeys(Path.Combine(themesDir, "ClassicViewLogTheme.xaml"));

        Assert.NotEmpty(lightKeys);
        Assert.Equal(lightKeys.OrderBy(k => k), darkKeys.OrderBy(k => k));
        Assert.Subset(classicKeys, lightKeys);
    }

    [Fact]
    public void LiveThemeDictionaries_HaveMatchingKeys()
    {
        var root = FindRepoRoot();
        var themesDir = Path.Combine(root, "gv-live", "Themes");
        var lightKeys = ReadThemeKeys(Path.Combine(themesDir, "LightTheme.xaml"));
        var darkKeys = ReadThemeKeys(Path.Combine(themesDir, "DarkTheme.xaml"));

        Assert.NotEmpty(lightKeys);
        Assert.Equal(lightKeys.OrderBy(k => k), darkKeys.OrderBy(k => k));
    }

    [Theory]
    [InlineData("gv-rv")]
    [InlineData("gv-live")]
    public void AppXamlAndResxFiles_AreValidXml(string project)
    {
        var root = FindRepoRoot();
        var appDir = Path.Combine(root, project);
        var files = Directory.EnumerateFiles(appDir, "*.xaml", SearchOption.AllDirectories)
            .Concat(Directory.EnumerateFiles(appDir, "*.resx", SearchOption.AllDirectories))
            .Where(path => !path.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase)
                        && !path.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase))
            .ToList();

        Assert.NotEmpty(files);
        foreach (var file in files)
        {
            var doc = XDocument.Load(file);
            Assert.NotNull(doc.Root);
        }
    }

    [Fact]
    public void ApplicationIcon_IsValidMultiSizeIcoWith256PxFrame()
    {
        var root = FindRepoRoot();
        var icoPath = Path.Combine(root, "gv-rv", "Resources", "gv-rv.ico");
        Assert.True(File.Exists(icoPath), $"Missing application icon at {icoPath}");

        var bytes = File.ReadAllBytes(icoPath);
        Assert.True(bytes.Length > 22);
        Assert.Equal(0, BitConverter.ToUInt16(bytes, 0));
        Assert.Equal(1, BitConverter.ToUInt16(bytes, 2)); // ICO type
        var count = BitConverter.ToUInt16(bytes, 4);
        Assert.True(count >= 4, $"Expected multi-size ICO (>=4 frames), got {count}");

        // First entry (0 width byte = 256px)
        Assert.Equal(0, bytes[6]);
        Assert.Equal(0, bytes[7]);
    }

    [Fact]
    public void MainWindowXaml_BindsTreeItemSelectionToCanSelect()
    {
        var root = FindRepoRoot();
        var xaml = File.ReadAllText(Path.Combine(root, "gv-rv", "Views", "MainWindow.xaml"));
        Assert.Contains("Focusable\" Value=\"{Binding CanSelect}\"", xaml);
        Assert.Contains("IsHitTestVisible\" Value=\"{Binding CanSelect}\"", xaml);
        Assert.Contains("Binding=\"{Binding CanSelect}\" Value=\"False\"", xaml);
        Assert.Contains("VideoViewportFrame_MouseLeftButtonDown", xaml);
    }

    [Theory]
    [InlineData("gv-rv")]
    [InlineData("gv-live")]
    public void SharedUpdateDialog_FindsItsStringsInBothLanguages(string project)
    {
        // gv-live/Views/UpdateDialog.cs is compiled into both WPF applications and reads their own resources.
        var root = FindRepoRoot();
        var source = File.ReadAllText(Path.Combine(root, "gv-live", "Views", "UpdateDialog.cs"));
        var keys = System.Text.RegularExpressions.Regex
            .Matches(source, @"texts?\[""(\w+)""\]|Format\(""(\w+)""")
            .Select(m => m.Groups[1].Success ? m.Groups[1].Value : m.Groups[2].Value)
            .ToHashSet(StringComparer.Ordinal);
        Assert.Contains("UpdateAvailableHeaderFormat", keys);
        Assert.Contains("UpdatePackagePendingFormat", keys);

        foreach (var file in new[] { "Strings.resx", "Strings.uk.resx" })
        {
            var entries = ReadResxEntries(Path.Combine(root, project, "Resources", file));
            foreach (var key in keys)
            {
                Assert.True(
                    entries.TryGetValue(key, out var value) && !string.IsNullOrWhiteSpace(value),
                    $"{project}/{file}: missing {key}");
            }
        }
    }
}
