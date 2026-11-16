using NetworkDiagnostic.Core.Options;
using NetworkDiagnostic.Core.Plugins;
using NetworkDiagnostic.Infrastructure.Plugins;
using Xunit;

namespace IntegrationTests;

/// <summary>
/// v2.0.0 plugin system: manifest parse/validate (Core), folder discovery
/// (PluginCatalog) and the gated, fault-isolated process runner (PluginRunner).
/// The real-run test launches <c>dotnet --version</c> — harmless and present
/// wherever the tests themselves run. The timeout test needs a process that
/// reliably sleeps: <c>sleep</c> on Unix, <c>ping -n</c> on Windows; where
/// neither exists it returns early (see the comment in that test).
/// </summary>
public sealed class PluginTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "ndsp-plugin-tests-" + Guid.NewGuid().ToString("N"));

    public PluginTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        try { Directory.Delete(_root, true); } catch (IOException) { }
    }

    private string WriteFile(string name, string content)
    {
        var path = Path.Combine(_root, name);
        File.WriteAllText(path, content);
        return path;
    }

    private static PluginManifest ValidManifest(string id = "hello", string command = "dotnet") => new()
    {
        Id = id,
        Name = "Hello plugin",
        Command = command,
        Args = ["--version"],
        Enabled = true
    };

    private static PluginDescriptor Descriptor(PluginManifest manifest, string? sourcePath = null) =>
        new(manifest, sourcePath ?? Path.Combine(Path.GetTempPath(), manifest.Id + ".json"), []);

    // ---------- Manifest parse / validate ----------

    [Fact]
    public void Manifest_ValidJson_ParsesAllFields()
    {
        const string json = """
        {
          "id": "my-check",
          "name": "My Check",
          "description": "Checks a thing",
          "command": "python",
          "args": ["check.py", "{target}"],
          "timeoutSeconds": 30,
          "enabled": true
        }
        """;
        var ok = PluginManifest.TryParse(json, out var manifest, out var errors);
        Assert.True(ok, string.Join("; ", errors));
        Assert.Empty(errors);
        Assert.NotNull(manifest);
        Assert.Equal("my-check", manifest!.Id);
        Assert.Equal("My Check", manifest.Name);
        Assert.Equal("Checks a thing", manifest.Description);
        Assert.Equal("python", manifest.Command);
        Assert.Equal(["check.py", "{target}"], manifest.Args);
        Assert.Equal(30, manifest.TimeoutSeconds);
        Assert.True(manifest.Enabled);
    }

    [Fact]
    public void Manifest_MinimalJson_UsesDefaults()
    {
        var ok = PluginManifest.TryParse("""{ "id": "x", "name": "X", "command": "dotnet" }""",
            out var manifest, out var errors);
        Assert.True(ok, string.Join("; ", errors));
        Assert.NotNull(manifest);
        Assert.Equal(string.Empty, manifest!.Description);
        Assert.Empty(manifest.Args);
        Assert.Equal(PluginManifest.DefaultTimeoutSeconds, manifest.TimeoutSeconds);
        // A plugin never runs unless its manifest explicitly enables it.
        Assert.False(manifest.Enabled);
    }

    [Fact]
    public void Manifest_MissingName_FailsWithClearError()
    {
        var ok = PluginManifest.TryParse("""{ "id": "x", "command": "dotnet" }""", out _, out var errors);
        Assert.False(ok);
        Assert.Contains(errors, e => e.Contains("'name'"));
    }

    [Fact]
    public void Manifest_MissingCommand_FailsWithClearError()
    {
        var ok = PluginManifest.TryParse("""{ "id": "x", "name": "X" }""", out _, out var errors);
        Assert.False(ok);
        Assert.Contains(errors, e => e.Contains("'command'"));
    }

    [Fact]
    public void Manifest_MissingId_FailsWithClearError()
    {
        var ok = PluginManifest.TryParse("""{ "name": "X", "command": "dotnet" }""", out _, out var errors);
        Assert.False(ok);
        Assert.Contains(errors, e => e.Contains("'id'"));
    }

    [Fact]
    public void Manifest_NonSlugId_FailsValidation()
    {
        var ok = PluginManifest.TryParse("""{ "id": "not a slug!", "name": "X", "command": "dotnet" }""",
            out _, out var errors);
        Assert.False(ok);
        Assert.Contains(errors, e => e.Contains("slug"));
    }

    [Fact]
    public void Manifest_BrokenJson_FailsWithoutThrowing()
    {
        var ok = PluginManifest.TryParse("{ this is not json", out var manifest, out var errors);
        Assert.False(ok);
        Assert.Null(manifest);
        Assert.NotEmpty(errors);
    }

    [Theory]
    [InlineData(0, PluginManifest.MinTimeoutSeconds)]
    [InlineData(-30, PluginManifest.MinTimeoutSeconds)]
    [InlineData(1, 1)]
    [InlineData(45, 45)]
    [InlineData(600, 600)]
    [InlineData(601, PluginManifest.MaxTimeoutSeconds)]
    [InlineData(99999, PluginManifest.MaxTimeoutSeconds)]
    public void Manifest_Timeout_IsClamped(int given, int expected)
    {
        var json = $$"""{ "id": "x", "name": "X", "command": "dotnet", "timeoutSeconds": {{given}} }""";
        var ok = PluginManifest.TryParse(json, out var manifest, out var errors);
        Assert.True(ok, string.Join("; ", errors));
        Assert.Equal(expected, manifest!.TimeoutSeconds);
    }

    [Fact]
    public void Manifest_Enabled_DefaultsToFalse()
    {
        var manifest = new PluginManifest { Id = "x", Name = "X", Command = "dotnet" };
        Assert.False(manifest.Enabled);
        Assert.Empty(manifest.Validate());
    }

    // ---------- {target} substitution (pure helper) ----------

    [Fact]
    public void SubstituteTarget_ReplacesEveryOccurrence()
    {
        var result = PluginRunner.SubstituteTarget(
            ["ping", "{target}", "--host={target}", "plain"], "1.1.1.1");
        Assert.Equal(["ping", "1.1.1.1", "--host=1.1.1.1", "plain"], result);
    }

    [Fact]
    public void SubstituteTarget_NullTarget_BecomesEmptyString()
    {
        var result = PluginRunner.SubstituteTarget(["{target}"], null);
        Assert.Equal([string.Empty], result);
        Assert.Equal("host=", PluginRunner.SubstituteTarget("host={target}", null));
    }

    [Fact]
    public void SubstituteTarget_NoPlaceholder_PassesThrough()
    {
        var result = PluginRunner.SubstituteTarget(["--version"], "ignored");
        Assert.Equal(["--version"], result);
        Assert.Empty(PluginRunner.SubstituteTarget((IEnumerable<string>?)null, "x"));
    }

    // ---------- Catalog discovery ----------

    [Fact]
    public void Catalog_DiscoversValid_RecordsBroken_IgnoresNonJson()
    {
        WriteFile("good.json", """{ "id": "good", "name": "Good", "command": "dotnet", "enabled": true }""");
        WriteFile("broken.json", "{ nope");
        WriteFile("invalid.json", """{ "id": "invalid", "command": "dotnet" }""");
        WriteFile("notes.txt", """{ "id": "txt", "name": "Txt", "command": "dotnet" }""");
        WriteFile("script.py", "print('hi')");

        var catalog = new PluginCatalog(appDataDirectory: _root);
        var found = catalog.Discover(_root);

        // Exactly the three .json files; .txt/.py are ignored.
        Assert.Equal(3, found.Count);
        var good = Assert.Single(found, d => d.IsValid);
        Assert.Equal("good", good.Manifest!.Id);
        Assert.Empty(good.Errors);
        var broken = Assert.Single(found, d => Path.GetFileName(d.SourcePath) == "broken.json");
        Assert.False(broken.IsValid);
        Assert.Null(broken.Manifest);
        Assert.NotEmpty(broken.Errors);
        var invalid = Assert.Single(found, d => Path.GetFileName(d.SourcePath) == "invalid.json");
        Assert.False(invalid.IsValid);
        Assert.Null(invalid.Manifest);
        Assert.Contains(invalid.Errors, e => e.Contains("'name'"));
    }

    [Fact]
    public void Catalog_MissingFolder_ReturnsEmpty()
    {
        var catalog = new PluginCatalog(appDataDirectory: _root);
        var found = catalog.Discover(Path.Combine(_root, "does-not-exist"));
        Assert.Empty(found);
    }

    [Fact]
    public void Catalog_RelativeFolder_ResolvesUnderAppData()
    {
        var pluginsDir = Path.Combine(_root, "plugins");
        Directory.CreateDirectory(pluginsDir);
        File.WriteAllText(Path.Combine(pluginsDir, "a.json"),
            """{ "id": "a", "name": "A", "command": "dotnet" }""");

        // Static resolution: relative under app data, absolute untouched.
        Assert.Equal(Path.GetFullPath(pluginsDir), PluginCatalog.ResolveFolder("plugins", _root));
        Assert.Equal(Path.GetFullPath(_root), PluginCatalog.ResolveFolder(_root, Path.Combine(_root, "elsewhere")));

        var settings = new PluginSettings { Folder = "plugins" };
        var catalog = new PluginCatalog(settings, _root);
        var found = catalog.Discover();
        var only = Assert.Single(found);
        Assert.True(only.IsValid);
        Assert.Equal("a", only.Manifest!.Id);
    }

    [Fact]
    public void Catalog_DefaultAppData_MatchesSettingsService()
    {
        var expected = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "NetworkDiagnosticSuiteProfessional");
        Assert.Equal(expected, PluginCatalog.DefaultAppDataDirectory());
    }

    // ---------- Runner gates ----------

    [Fact]
    public async Task Runner_MasterSwitchOff_RefusesWithGateError()
    {
        var runner = new PluginRunner(new PluginSettings { Enabled = false, Folder = _root });
        var result = await runner.RunAsync(Descriptor(ValidManifest()), "1.1.1.1");
        Assert.False(result.Success);
        Assert.False(result.TimedOut);
        Assert.Null(result.ExitCode);
        Assert.NotNull(result.Error);
        Assert.Contains("Plugins.Enabled", result.Error);
        Assert.Contains("master switch", result.Error, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Runner_ManifestDisabled_RefusesWithGateError()
    {
        var manifest = ValidManifest();
        manifest.Enabled = false;
        var runner = new PluginRunner(new PluginSettings { Enabled = true, Folder = _root });
        var result = await runner.RunAsync(Descriptor(manifest), "1.1.1.1");
        Assert.False(result.Success);
        Assert.Null(result.ExitCode);
        Assert.NotNull(result.Error);
        Assert.Contains("manifest", result.Error, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("'enabled'", result.Error);
    }

    [Fact]
    public async Task Runner_InvalidDescriptor_RefusesWithRecordedErrors()
    {
        var runner = new PluginRunner(new PluginSettings { Enabled = true, Folder = _root });
        var descriptor = new PluginDescriptor(null, Path.Combine(_root, "bad.json"),
            ["Plugin manifest is missing required field 'name'."]);
        var result = await runner.RunAsync(descriptor, null);
        Assert.Null(result.ExitCode);
        Assert.NotNull(result.Error);
        Assert.Contains("'name'", result.Error);
    }

    [Fact]
    public async Task Runner_DefaultSettings_RefuseEverything()
    {
        // PluginSettings.Enabled defaults to false, so a default runner refuses.
        var runner = new PluginRunner(new AppSettings());
        var result = await runner.RunAsync(Descriptor(ValidManifest()), null);
        Assert.NotNull(result.Error);
        Assert.Contains("Plugins.Enabled", result.Error);
    }

    // ---------- Runner execution ----------

    [Fact]
    public async Task Runner_DotnetVersion_RunsAndCapturesOutput()
    {
        var manifest = ValidManifest(command: "dotnet");
        manifest.Args = ["--version"];
        var source = WriteFile("dotnet-version.json", "{}"); // working dir = _root
        var runner = new PluginRunner(new PluginSettings { Enabled = true, Folder = _root });
        var result = await runner.RunAsync(Descriptor(manifest, source), null);
        Assert.Null(result.Error);
        Assert.False(result.TimedOut);
        Assert.Equal(0, result.ExitCode);
        Assert.True(result.Success);
        Assert.False(string.IsNullOrWhiteSpace(result.StandardOutput));
        Assert.True(result.DurationMs >= 0);
    }

    [Fact]
    public async Task Runner_UnknownCommand_ReturnsErrorInsteadOfThrowing()
    {
        var manifest = ValidManifest(command: "ndsp-no-such-executable-4f2c9a");
        manifest.Args = [];
        var runner = new PluginRunner(new PluginSettings { Enabled = true, Folder = _root });
        var result = await runner.RunAsync(Descriptor(manifest), null);
        Assert.Null(result.ExitCode);
        Assert.False(result.TimedOut);
        Assert.NotNull(result.Error);
        Assert.Contains("failed to start", result.Error, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Runner_NonZeroExit_IsResultNotError()
    {
        // `dotnet` with an unknown verb exits non-zero without any runner fault.
        var manifest = ValidManifest(command: "dotnet");
        manifest.Args = ["ndsp-no-such-verb"];
        var runner = new PluginRunner(new PluginSettings { Enabled = true, Folder = _root });
        var result = await runner.RunAsync(Descriptor(manifest), null);
        Assert.Null(result.Error);
        Assert.False(result.TimedOut);
        Assert.NotNull(result.ExitCode);
        Assert.NotEqual(0, result.ExitCode!.Value);
        Assert.False(result.Success);
    }

    [Fact]
    public async Task Runner_Timeout_KillsSleepingProcess()
    {
        // A reliable cross-platform sleeper: `sleep` on Unix, `ping -n` on
        // Windows (ping exists on both but is not permitted to open sockets in
        // this Linux sandbox, so it cannot be trusted as the Unix sleeper).
        // If neither sleeper exists the test is skipped by early return —
        // timeout behaviour is then covered only by the clamp/gate tests.
        string? command = null;
        string[] args = [];
        if (OperatingSystem.IsWindows())
        {
            command = "ping";
            args = ["-n", "30", "127.0.0.1"];
        }
        else if (File.Exists("/usr/bin/sleep") || File.Exists("/bin/sleep"))
        {
            command = "sleep";
            args = ["30"];
        }
        if (command is null) return; // no reliable sleeper on this platform — skip

        var manifest = ValidManifest(command: command);
        manifest.Args = [.. args];
        manifest.TimeoutSeconds = PluginManifest.MinTimeoutSeconds; // 1 s vs a 30 s sleep
        var runner = new PluginRunner(new PluginSettings { Enabled = true, Folder = _root });
        var result = await runner.RunAsync(Descriptor(manifest), null);
        Assert.True(result.TimedOut);
        Assert.Null(result.ExitCode);
        Assert.NotNull(result.Error);
        Assert.Contains("timed out", result.Error, StringComparison.OrdinalIgnoreCase);
        Assert.True(result.DurationMs < 20_000, $"timeout run took {result.DurationMs} ms");
    }
}
