namespace MonitorControl;

internal sealed record SearchHit(string Title, string Page, string Anchor, string? Section = null, string? Tab = null, string Aliases = "")
{
    public string SearchText { get; } = $"{Title} {Section} {Aliases}";
}

internal static class SearchIndex
{
    private static readonly SearchHit[] Items = Build().ToArray();

    public static SearchHit[] Find(string term)
    {
        var words = term.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return Items.Where(hit => words.All(word => hit.SearchText.Contains(word, StringComparison.OrdinalIgnoreCase)))
            .OrderByDescending(hit => hit.Title.StartsWith(term, StringComparison.OrdinalIgnoreCase))
            .ThenBy(hit => hit.Title.Length).Take(16).ToArray();
    }

    private static IEnumerable<SearchHit> Build()
    {
        foreach (var page in Settings.Pages)
        {
            yield return new(page.Name, page.Name, page.Name);
            foreach (var section in page.Sections)
            {
                yield return new(section.Title, page.Name, section.Title, section.Title, section.Tab);
                foreach (var key in section.Keys)
                {
                    var label = Settings.Label(key);
                    yield return new(label, page.Name, label, section.Title, section.Tab, key);
                }
            }
        }
        yield return new("Picture mode", "Image", "Picture mode", Tab: "Picture", Aliases: string.Join(" ", Settings.CreatorSlots.Select(i => Settings.PictureModes["CreatorMode"][i]).Concat(Settings.PictureModes["HDRMode"])));
        yield return new("Custom HDR curve", "Image", "Custom HDR curve", "Custom HDR curve", "HDR", "luminance nits");
        yield return new("Panel Protect", "OLED Care", "Panel Protect", Tab: "Panel care", Aliases: "maintenance");
        yield return new("Restore defaults", "Shortcuts", "Defaults", Aliases: "joystick navi key reset");
        yield return new("USB upstream assignments", Settings.InputsPage, "USB upstream assignments", Aliases: "KVM routing");
        yield return new("Launch on startup", "General", "Launch on startup");
        yield return new("Factory reset", "General", "Factory reset", Aliases: "reset to defaults");
        yield return new("New preset", Settings.SavedSettingsPage, "Save current settings", Aliases: "snapshot save named preset");
        yield return new("Link an app", Settings.SavedSettingsPage, "Save current settings", Aliases: "app linked presets");
        yield return new("Export picture profiles", Settings.SavedSettingsPage, "Export picture profiles");
        yield return new("Import picture profiles", Settings.SavedSettingsPage, "Import picture profiles");
        yield return new("G Key", "Shortcuts", "G Key");
        yield return new("Keyboard shortcuts", "Shortcuts", "Keyboard shortcuts", Aliases: "hotkeys");
        yield return new("Window layouts", "Windows settings", "Window layouts", Aliases: "arrange windows zones");
        foreach (var title in new[] { "Target display", "Saved layouts", "Windows display settings", "Projection mode", "Mouse", "Pointer speed", "Double-click interval", "Vertical scrolling" })
            yield return new(title, "Windows settings", title);
        yield return new("Install firmware", "Firmware", "Install firmware", Aliases: "update flash");
    }
}
