using System.Text.RegularExpressions;
using OrthoFlowAI.Web.Localization;

namespace OrthoFlowAI.Tests;

/// <summary>
/// Every text the pages mark with L["..."] / L.Format("...") must have a translation,
/// so switching language never leaves a text in the other language.
/// </summary>
public class LocalizationTests
{
    private static readonly Regex ArabicChar = new("[؀-ۿ]");

    private static string ComponentsDir()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !Directory.Exists(Path.Combine(dir.FullName, "src", "OrthoFlowAI.Web", "Components")))
            dir = dir.Parent;
        Assert.NotNull(dir);
        return Path.Combine(dir!.FullName, "src", "OrthoFlowAI.Web", "Components");
    }

    private static IEnumerable<(string Key, string File)> KeysInPages()
    {
        foreach (var file in Directory.EnumerateFiles(ComponentsDir(), "*.*", SearchOption.AllDirectories).Where(f => f.EndsWith(".razor") || f.EndsWith(".cs")))
        {
            var text = File.ReadAllText(file);
            var name = Path.GetFileName(file);
            foreach (Match m in Regex.Matches(text, @"[Ll]\[""((?:[^""\\]|\\.)*)""\]"))
                yield return (m.Groups[1].Value, name);
            foreach (Match m in Regex.Matches(text, @"[Ll]\.Format\(""((?:[^""\\]|\\.)*)"""))
                yield return (m.Groups[1].Value, name);
            // Navigation labels are translated where they are shown (L[navItem.Label]).
            foreach (Match m in Regex.Matches(text, @"new\(""/[^""]*"", Icons\.[\w.]+, ""([^""]+)"""))
                yield return (m.Groups[1].Value, name);
            // Arabic-first constants shown through L[...].
            if (!file.EndsWith(".razor")) continue;
            foreach (Match m in Regex.Matches(text, @"const string \w+ = ""([^""]*)"""))
                yield return (m.Groups[1].Value, name);
        }
    }

    [Fact]
    public void Every_marked_text_has_a_translation()
    {
        var missing = KeysInPages()
            .Where(k => ArabicChar.IsMatch(k.Key)
                ? !Arabic.English.ContainsKey(k.Key)
                : !Arabic.Texts.ContainsKey(k.Key))
            .Select(k => $"{k.File}: {k.Key}")
            .Distinct()
            .OrderBy(s => s)
            .ToList();

        Assert.True(missing.Count == 0, "Missing translations:\n" + string.Join("\n", missing));
    }

    [Fact]
    public void Every_enum_value_has_an_arabic_text()
    {
        var enums = typeof(OrthoFlowAI.Domain.Enums.UserRole).Assembly.GetTypes()
            .Where(t => t.IsEnum && t.Namespace == "OrthoFlowAI.Domain.Enums");

        var missing = enums
            .SelectMany(t => Enum.GetValues(t).Cast<Enum>().Select(v => (t.Name, Text: Arabic.EnumText(v))))
            .Where(e => !Arabic.Texts.ContainsKey(e.Text))
            .Select(e => $"{e.Name}: {e.Text}")
            .ToList();

        Assert.True(missing.Count == 0, "Missing enum translations:\n" + string.Join("\n", missing));
    }

    [Theory]
    [InlineData("OnHold", "On Hold")]
    [InlineData("NoShow", "No Show")]
    [InlineData("in_progress", "In Progress")]
    [InlineData("XRay", "X Ray")]
    public void Codes_become_readable_text(string code, string expected) =>
        Assert.Equal(expected, Arabic.CodeText(code));

    [Fact]
    public void Arabic_mode_translates_and_english_mode_keeps_or_restores_english()
    {
        Assert.Equal("المرضى", Lang.Translate("Patients", arabic: true));
        Assert.Equal("Patients", Lang.Translate("Patients", arabic: false));
        Assert.Equal("Saving failed", Lang.Translate("الحفظ فشل", arabic: false));
        Assert.Equal("الحفظ فشل", Lang.Translate("الحفظ فشل", arabic: true));
        Assert.Equal("Some unknown text", Lang.Translate("Some unknown text", arabic: true));
    }
}
