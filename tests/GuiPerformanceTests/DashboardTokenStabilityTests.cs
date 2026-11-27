using System.IO;
using Microsoft.Extensions.DependencyInjection;
using NetworkDiagnostic.GUI.Services;
using Xunit;

namespace GuiPerformanceTests;

/// <summary>
/// v2.9.1 (forensic addendum to Item 2): the owner's 2.9.0
/// application.log shows the dashboard stop/started several times in
/// one session (00:43–00:48) while the browser page logged repeated
/// "Dashboard auth rejected (401) for /events" and
/// "for /api/snapshot". WebDashboardService regenerated both access
/// tokens on EVERY StartAsync, so each restart invalidated the
/// already-open page: its feed died and the charts sat empty until a
/// manual refresh. The tokens are now generated once at
/// construction and stay stable for the process lifetime — this
/// test pins that: the token-carrying URLs are identical across a
/// stop/start cycle. Windows-CI only (binds a real localhost
/// listener), like the rest of this project.
/// </summary>
[Collection(AppHostCollectionDefinition.Name)]
public sealed class DashboardTokenStabilityTests
{
    [Fact]
    public async Task DashboardTokens_SurviveAStopStartCycle()
    {
        await StaAppHost.RunAsync(async () =>
        {
            var appData = Path.Combine(Path.GetTempPath(), "ndsp-token-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(appData);
            using var provider = AppServices.BuildServiceProvider(appData);
            var dashboard = provider.GetRequiredService<WebDashboardService>();

            await dashboard.StartAsync();
            Assert.True(dashboard.IsRunning);
            var firstShareUrl = dashboard.ShareUrl;
            var firstBrowserUrl = dashboard.BrowserUrl;
            Assert.Contains("?t=", firstShareUrl);
            await dashboard.StopAsync();
            Assert.False(dashboard.IsRunning);

            await dashboard.StartAsync();
            try
            {
                Assert.True(dashboard.IsRunning);
                // The already-open page's token must still be valid:
                // both token-carrying URLs are byte-identical.
                Assert.Equal(firstShareUrl, dashboard.ShareUrl);
                Assert.Equal(firstBrowserUrl, dashboard.BrowserUrl);
            }
            finally
            {
                await dashboard.StopAsync();
            }
        });
    }
}
