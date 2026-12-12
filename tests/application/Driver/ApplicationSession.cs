using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using Microsoft.Playwright;
using NUnit.Framework;

namespace Strand.ApplicationTests;

public sealed class ApplicationSession
{
    public static ApplicationSession Shared { get; } = new();
    public string Root { get; } = Environment.GetEnvironmentVariable("STRAND_TEST_ROOT") ?? throw new InvalidOperationException("Run with run.ps1");
    public string Configuration { get; } = Environment.GetEnvironmentVariable("STRAND_TEST_CONFIGURATION") ?? "Release";
    public string Temp { get; } = Path.Combine(Path.GetTempPath(), "strand-application-tests-" + Guid.NewGuid().ToString("N"));
    public string Artifacts { get; }
    public IPage Page { get; private set; } = null!;
    public WindowsDesktop Native { get; private set; } = null!;
    private IPlaywright? playwright;
    private IBrowser? browser;
    private Process? process;
    private readonly List<int> pids = [];
    private readonly List<Process> ownedProcesses = [];
    private readonly List<int> ports = [];
    private readonly List<string> log = [];
    private int launches;
    private bool tracing;
    public bool Running => process is { HasExited: false };
    public int Pid => process?.Id ?? 0;
    public bool Fresh => Environment.GetEnvironmentVariable("STRAND_TEST_LIFETIME") == "fresh";
    public bool Production { get; private set; }
    public string NormalProfileFolder => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "org.strand.writer.application-tests.production");
    private bool ownsNormalProfile;

    private ApplicationSession()
    {
        Artifacts = Path.Combine(Root, "artifacts", Environment.GetEnvironmentVariable("STRAND_TEST_RUN") ?? DateTime.UtcNow.ToString("yyyyMMdd-HHmmss"));
        Directory.CreateDirectory(Temp);
        Directory.CreateDirectory(Artifacts);
        Record(new { kind = "suite", temp = Temp, configuration = Configuration });
    }
    public static async Task Eventually(Func<Task> check, int milliseconds = 10000)
    {
        var timer = Stopwatch.StartNew();
        Exception? last = null;
        do {
            try { await check(); return; }
            catch (Exception e) { last = e; }
            await Task.Delay(100);
        } while (timer.ElapsedMilliseconds < milliseconds);
        throw new TimeoutException($"Condition not met within {milliseconds} ms", last);
    }

    public async Task Launch(string? file = null, bool production = false, bool normalProfile = false)
    {
        Assert.That(Running, Is.False, "A session owns only one application instance");
        var timer = Stopwatch.StartNew();
        int port = 0;
        Production = production;
        var start = new ProcessStartInfo(Path.Combine(Root, "app", Configuration, production ? "strand-production.exe" : "strand-observed.exe")) {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true, RedirectStandardOutput = true
        };
        if (file is not null) { start.ArgumentList.Add("--open"); start.ArgumentList.Add(file); }
        var profile = normalProfile ? NormalProfileFolder : Path.Combine(Temp, "profile-" + (++launches));
        if (normalProfile) {
            Assert.That(production, Is.True);
            Assert.That(Directory.Exists(profile), Is.False, "A previous application-test profile is still present");
            start.Environment.Remove("WEBVIEW2_USER_DATA_FOLDER");
            ownsNormalProfile = true;
        } else start.Environment["WEBVIEW2_USER_DATA_FOLDER"] = profile;
        process = Process.Start(start) ?? throw new InvalidOperationException("Strand did not start");
        ownedProcesses.Add(process);
        pids.Add(process.Id);
        process.OutputDataReceived += (_, e) => { if (e.Data is not null) lock (log) log.Add(e.Data); };
        process.ErrorDataReceived += (_, e) => { if (e.Data is not null) lock (log) log.Add(e.Data); };
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
        Native = new WindowsDesktop(process);
        Record(new { kind = "starting", pid = process.Id, port, file });
        playwright ??= await Playwright.CreateAsync();
        await Eventually(async () => {
            if (process.HasExited) throw new InvalidOperationException($"Strand exited: {process.ExitCode}");
            var activePort = await File.ReadAllLinesAsync(Path.Combine(profile, "EBWebView", "DevToolsActivePort"));
            port = int.Parse(activePort[0]);
        }, 30000);
        ports.Add(port);
        // This is the owned loopback endpoint; never send discovery through a system proxy.
        using var http = new HttpClient(new HttpClientHandler { UseProxy = false }) { Timeout = TimeSpan.FromSeconds(2) };
        await Eventually(async () => {
            if (process.HasExited) throw new InvalidOperationException($"Strand exited: {process.ExitCode}");
            using var result = await http.GetAsync($"http://127.0.0.1:{port}/json/version");
            result.EnsureSuccessStatusCode();
        }, 30000);
        browser = await playwright.Chromium.ConnectOverCDPAsync($"http://127.0.0.1:{port}", new() { Timeout = 10000 });
        await Eventually(async () => {
            Page = browser.Contexts.SelectMany(c => c.Pages).Single(p => p.Url.Contains("tauri.localhost"));
            await Assertions.Expect(Page.Locator(".cm-content")).ToBeVisibleAsync(new() { Timeout = 1000 });
        });
        Page.SetDefaultTimeout(10000);
        Page.Dialog += async (_, dialog) => {
            if (dialog.Type == "beforeunload" || (dialog.Type == "confirm" && dialog.Message == "Discard the unsaved project?")) await dialog.AcceptAsync();
            else { lock (log) log.Add($"Unexpected dialog: {dialog.Type}: {dialog.Message}"); await dialog.DismissAsync(); }
        };
        Assert.That(await Page.EvaluateAsync<bool>("() => '__strand' in window"), Is.False, "The production frontend must not expose acceptance hooks");
        Assert.That(await Page.EvaluateAsync<bool>("() => typeof window.__strandSnapshot === 'function'"), Is.EqualTo(!production), "Only the observation build exposes snapshots");
        Record(new { kind = "launch", pid = process.Id, port, seconds = timer.Elapsed.TotalSeconds, file, production, normalProfile });
    }

    public async Task StartTrace(string name)
    {
        await Page.Context.Tracing.StartAsync(new() { Screenshots = true, Snapshots = true, Sources = true, Title = name });
        tracing = true;
    }
    public async Task StopTrace(string name)
    {
        if (!tracing || browser is null) return;
        tracing = false;
        await Page.Context.Tracing.StopAsync(new() { Path = Path.Combine(Artifacts, name + ".zip") });
    }
    public async Task Diagnostics(string name)
    {
        try { if (Page is not null) await Page.ScreenshotAsync(new() { Path = Path.Combine(Artifacts, name + ".png") }); } catch { }
        try { if (Native is not null) await File.WriteAllTextAsync(Path.Combine(Artifacts, name + "-native.txt"), Native.Dump()); } catch { }
        lock (log) File.WriteAllLines(Path.Combine(Artifacts, name + "-app.log"), log);
    }

    public async Task Close(bool requireGraceful)
    {
        if (process is null) return;
        var timer = Stopwatch.StartNew();
        bool graceful = process.HasExited;
        try {
            if (!process.HasExited) {
                process.CloseMainWindow();
                using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(requireGraceful ? 15 : 3));
                try { await process.WaitForExitAsync(limit.Token); graceful = true; }
                catch (OperationCanceledException) { process.Kill(entireProcessTree: true); await process.WaitForExitAsync(); }
            }
        } finally {
            tracing = false;
            if (browser is not null) { try { await browser.CloseAsync(); } catch { } browser = null; }
            Native?.Dispose();
            Native = null!;
            Record(new { kind = "close", pid = process.Id, graceful, seconds = timer.Elapsed.TotalSeconds });
            // Retain this handle until final verification. A numeric PID can be reused
            // after exit and is not a safe way to identify a previously owned process.
            process = null;
        }
        if (requireGraceful) Assert.That(graceful, Is.True, "Strand required forced termination");
    }

    public void Record(object data) => File.AppendAllText(Path.Combine(Artifacts, "events.jsonl"), JsonSerializer.Serialize(data) + Environment.NewLine);

    public async Task Finish()
    {
        Exception? error = null;
        try { await Close(requireGraceful: true); }
        catch (Exception e) { error = e; }
        finally { playwright?.Dispose(); }
        bool exited = ownedProcesses.All(p => p.HasExited);
        foreach (var owned in ownedProcesses) owned.Dispose();
        bool portClosed = false, removed = false;
        try {
            await Eventually(async () => {
                await Task.WhenAll(ports.Distinct().Select(async port => {
                    using var client = new TcpClient();
                    try { await client.ConnectAsync(IPAddress.Loopback, port); }
                    catch (SocketException) { return; }
                    throw new InvalidOperationException($"Debugging port {port} still answers");
                }));
            });
            portClosed = true;
            // Temp is created above, never supplied by a test/user. Guard recursive deletion anyway.
            var full = Path.GetFullPath(Temp);
            if (!full.StartsWith(Path.GetFullPath(Path.GetTempPath()), StringComparison.OrdinalIgnoreCase) || !Path.GetFileName(full).StartsWith("strand-application-tests-"))
                throw new InvalidOperationException("Unexpected cleanup path");
            await Eventually(() => { if (Directory.Exists(full)) Directory.Delete(full, true); return Task.CompletedTask; }, 15000);
            removed = !Directory.Exists(full);
            if (ownsNormalProfile && Directory.Exists(NormalProfileFolder)) {
                // This exact identity was created by this suite; the cleanup-behaviour
                // scenario asserts application deletion before this fallback runs.
                await Eventually(() => { if (Directory.Exists(NormalProfileFolder)) Directory.Delete(NormalProfileFolder, true); return Task.CompletedTask; });
            }
        } catch (Exception e) { error ??= e; }
        await File.WriteAllTextAsync(Path.Combine(Artifacts, "cleanup.json"), JsonSerializer.Serialize(new {
            temp = Temp, tempRemoved = removed, processesExited = exited, portClosed, pids, ports, error = error?.ToString()
        }, new JsonSerializerOptions { WriteIndented = true }));
        Assert.That(error, Is.Null, "Application resource cleanup failed");
        Assert.That(exited && portClosed && removed, Is.True);
    }
}

[SetUpFixture]
public sealed class SuiteLifetime
{
    [OneTimeTearDown]
    public Task Finish() => ApplicationSession.Shared.Finish();
}
