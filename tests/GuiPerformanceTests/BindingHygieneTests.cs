using System.IO;
using System.Reflection;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using NetworkDiagnostic.GUI;
using NetworkDiagnostic.GUI.Controls;
using NetworkDiagnostic.GUI.Services;
using NetworkDiagnostic.GUI.ViewModels;
using Xunit;

namespace GuiPerformanceTests;

/// <summary>
/// v3.0.0 (§2.5): the binding-hygiene gate. The owner's 2.9.2 smoke
/// showed the Reports comparison dropdowns rendering raw record
/// dumps ("SessionRow { Id = 13, Name = … }") even though the XAML
/// declared DisplayMemberPath="Name" — under this app's custom
/// ComboBox template the member path is not honored, so the fix is
/// an explicit ItemTemplate. This test renders the REAL pages,
/// selects real items, reads the text the selection box actually
/// displays, and fails if ANY ComboBox in ANY page renders an
/// object-dump pattern — or if the comparison selectors show
/// anything other than the session's Name.
/// Windows-CI only, like the rest of this project.
/// </summary>
[Collection(AppHostCollectionDefinition.Name)]
public sealed class BindingHygieneTests
{
    private static readonly Regex DumpPattern = new(@"\{\s*[A-Za-z_][A-Za-z0-9_]*\s*=", RegexOptions.Compiled);

    private static void Host(Action host)
    {
        StaAppHost.Run(() =>
        {
            var appData = Path.Combine(Path.GetTempPath(), "ndsp-binding-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(appData);
            var provider = AppServices.BuildServiceProvider(appData);
            var servicesField = typeof(App).GetField("_services", BindingFlags.Instance | BindingFlags.NonPublic)
                ?? throw new InvalidOperationException("App._services field not found.");
            servicesField.SetValue(Application.Current, provider);
            try { host(); }
            finally
            {
                servicesField.SetValue(Application.Current, null);
                provider.Dispose();
            }
            return true;
        });
    }

    private static IEnumerable<T> Descendants<T>(DependencyObject root) where T : DependencyObject
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T hit) yield return hit;
            foreach (var nested in Descendants<T>(child)) yield return nested;
        }
    }

    /// <summary>The text the combo's selection box actually renders for its current selection.</summary>
    private static string SelectionBoxText(ComboBox combo)
    {
        combo.ApplyTemplate();
        combo.UpdateLayout();
        if (combo.Template.FindName("ContentSite", combo) is not ContentPresenter presenter)
            return combo.SelectionBoxItem?.ToString() ?? string.Empty;
        var texts = Descendants<TextBlock>(presenter).Select(t => t.Text).Where(t => !string.IsNullOrEmpty(t)).ToList();
        return texts.Count > 0 ? string.Join(" ", texts) : presenter.Content?.ToString() ?? string.Empty;
    }

    private static void AssertNoDumpAnywhere(FrameworkElement page, string pageName)
    {
        page.Measure(new Size(1600, 1000));
        page.Arrange(new Rect(0, 0, 1600, 1000));
        page.UpdateLayout();
        foreach (var combo in Descendants<ComboBox>(page))
        {
            if (combo.Items.Count == 0) continue;
            combo.SelectedIndex = 0;
            var text = SelectionBoxText(combo);
            Assert.False(DumpPattern.IsMatch(text),
                $"{pageName}: a ComboBox renders an object dump: '{text}'");
            Assert.False(text.Contains(" { ", StringComparison.Ordinal) && text.EndsWith('}'),
                $"{pageName}: a ComboBox renders an object dump: '{text}'");
        }
    }

    [Fact]
    public void Reports_comparison_selectors_show_session_names_not_object_dumps()
    {
        Host(() =>
        {
            var vm = App.GetService<ReportsViewModel>();
            vm.Sessions.Clear();
            vm.Sessions.Add(new SessionRow(13, "Session Alpha", "Quick", DateTimeOffset.UtcNow, 90, 42.0, 0.5, 3, 120));
            vm.Sessions.Add(new SessionRow(14, "Session Beta", "Full", DateTimeOffset.UtcNow, 80, 55.0, 1.5, 5, 240));
            var page = new ReportsPage();
            page.Measure(new Size(1600, 1000));
            page.Arrange(new Rect(0, 0, 1600, 1000));
            page.UpdateLayout();

            var combos = Descendants<ComboBox>(page)
                .Where(c => c.ItemsSource is System.Collections.IEnumerable src && src.OfType<SessionRow>().Any())
                .ToList();
            Assert.True(combos.Count >= 2, $"expected the two comparison selectors, found {combos.Count}");
            foreach (var combo in combos)
            {
                combo.SelectedIndex = 0;
                Assert.Equal("Session Alpha", SelectionBoxText(combo));
                combo.SelectedIndex = 1;
                Assert.Equal("Session Beta", SelectionBoxText(combo));
            }
        });
    }

    [Fact]
    public void Adapter_selector_shows_the_adapter_label()
    {
        Host(() =>
        {
            var vm = App.GetService<TrafficInspectorViewModel>();
            vm.AdapterOptions.Clear();
            vm.AdapterOptions.Add(new TrafficInspectorViewModel.AdapterChoice("Auto (recommended)", null));
            vm.AdapterOptions.Add(new TrafficInspectorViewModel.AdapterChoice("Ethernet0 — 192.168.1.2", null));
            var page = new TrafficInspectorPage();
            page.Measure(new Size(1600, 1000));
            page.Arrange(new Rect(0, 0, 1600, 1000));
            page.UpdateLayout();

            var combo = Descendants<ComboBox>(page)
                .Single(c => c.ItemsSource is System.Collections.IEnumerable src
                             && src.OfType<TrafficInspectorViewModel.AdapterChoice>().Any());
            combo.SelectedIndex = 1;
            Assert.Equal("Ethernet0 — 192.168.1.2", SelectionBoxText(combo));
        });
    }

    [Fact]
    public void No_combo_box_on_any_page_renders_an_object_dump()
    {
        Host(() => AssertNoDumpAnywhere(new MonitoringPage(), "Monitoring"));
        Host(() => AssertNoDumpAnywhere(new SettingsPage(), "Settings"));
        Host(() => AssertNoDumpAnywhere(new TimelinePage(), "Timeline"));
        Host(() => AssertNoDumpAnywhere(new ReportsPage(), "Reports"));
        Host(() => AssertNoDumpAnywhere(new TrafficInspectorPage(), "TrafficInspector"));
    }
}
