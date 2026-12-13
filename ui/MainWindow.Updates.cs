using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Windows;

namespace MonitorControl;

public partial class MainWindow
{
    private const string Repository = "Kirkland-Pickles/MSI-PRO-MAX-341QPXW14G";
    private const string RepositoryUrl = $"https://github.com/{Repository}";
    private string? updateUrl;

    internal async Task CheckForUpdateAsync()
    {
        try
        {
            using var client = new HttpClient { Timeout = TimeSpan.FromSeconds(5) };
            client.DefaultRequestHeaders.UserAgent.ParseAdd("OpenMonitorControl");
            var release = await client.GetFromJsonAsync<GitHubRelease>($"https://api.github.com/repos/{Repository}/releases/latest");
            var installed = typeof(MainWindow).Assembly.GetName().Version;
            if (!closed && installed is not null && release?.Tag is { } tag && IsNewerRelease(tag, installed))
            {
                updateUrl = $"{RepositoryUrl}/releases/tag/{Uri.EscapeDataString(tag)}";
                UpdateNotice.ToolTip = $"View {tag} on GitHub";
                UpdateNotice.Visibility = Visibility.Visible;
                ContentPanel.Margin = new Thickness(34, 24, 34, 56);
            }
        }
        catch (Exception error) when (error is HttpRequestException or OperationCanceledException or JsonException) { }
    }

    private static bool IsNewerRelease(string tag, Version installed) =>
        Version.TryParse(tag.TrimStart('v', 'V'), out var version) && Normalize(version) > Normalize(installed);

    private static Version Normalize(Version version) => new(version.Major, version.Minor,
        Math.Max(0, version.Build), Math.Max(0, version.Revision));

    private void OpenGitHub_Click(object sender, RoutedEventArgs e) => ExecuteWindows(() => DesktopSettings.Open(RepositoryUrl));

    private void OpenRelease_Click(object sender, RoutedEventArgs e)
    {
        if (updateUrl is { } url)
            ExecuteWindows(() => DesktopSettings.Open(url));
    }

    private sealed record GitHubRelease([property: JsonPropertyName("tag_name")] string? Tag);
}
