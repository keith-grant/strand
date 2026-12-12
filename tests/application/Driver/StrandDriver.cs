using System.Text.Json.Serialization;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Playwright;
using NUnit.Framework;

namespace Strand.ApplicationTests;

public sealed class StrandDriver
{
    public ApplicationSession App => ApplicationSession.Shared;
    public IPage Page => App.Page;
    public ILocator Editor => Page.Locator(".cm-content");
    public Book Draft { get; } = new();
    public string Baseline { get; private set; } = "";
    public Book? BaselineProject { get; private set; }
    public bool SavedFixture { get; set; }
    public bool NormalProfile { get; set; }
    public Dictionary<string, int> Remembered { get; } = [];
    public Dictionary<string, string> RememberedIds { get; } = [];
    public string? SavedPath { get; private set; }
    public string ScenarioDirectory { get; } = Directory.CreateDirectory(Path.Combine(ApplicationSession.Shared.Temp, Guid.NewGuid().ToString("N"))).FullName;
    public string ScenarioPath => Path.Combine(ScenarioDirectory, "book.strand");
    public string ExportPath => Path.Combine(ScenarioDirectory, "book.md");
    public Dictionary<string, string>? FilesBeforeExport { get; private set; }
    public bool Prepared { get; private set; }
    public string TraceName { get; set; } = "scenario";
    private static readonly string DomScript = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Driver", "editor-dom.js"));
    public sealed record Point([property: JsonPropertyName("x")] float X, [property: JsonPropertyName("y")] float Y);
    public sealed record Boundary([property: JsonPropertyName("at")] Point At, [property: JsonPropertyName("steps")] int Steps);
    public sealed record Snapshot([property: JsonPropertyName("doc")] string Doc, [property: JsonPropertyName("visible")] string Visible,
        [property: JsonPropertyName("from")] int From, [property: JsonPropertyName("to")] int To);
    private async Task<T> Dom<T>(object arguments) => (await Page.EvaluateAsync<JsonElement>(DomScript, arguments)).Deserialize<T>()!;
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    public async Task<Observation> ReadState() => JsonSerializer.Deserialize<Observation>(await Page.EvaluateAsync<string>("() => JSON.stringify(window.__strandSnapshot())"), JsonOptions)!;
    public async Task<Book> Project()
    {
        Observation? state = null;
        await ApplicationSession.Eventually(async () => {
            state = await ReadState();
            if (!state.Synchronized) throw new InvalidOperationException("Waiting for the application's own model update");
        });
        return state!.Project;
    }
    public async Task<Snapshot> Observe()
    {
        var state = await ReadState();
        return new(state.Text, StripMarkers(state.Text), state.Selection.From, state.Selection.To);
    }
    public static string StripMarkers(string text) => Regex.Replace(text, "[\ue000\ue001][A-Za-z0-9-]+\ue002", "");
    public async Task CaptureBaseline()
    {
        if (BaselineProject is not null) return;
        await Prepare();
        BaselineProject = await Project();
        Baseline = BaselineProject.Compose();
    }
    public ILocator Row(string title) => Page.Locator("aside .tree-node").Filter(new() { Has = Page.Locator(".name").GetByText(title, new() { Exact = true }) });
    public async Task<string> Id(string title) => await Row(title).GetAttributeAsync("data-node") ?? throw new InvalidOperationException("No node ID");
    public Task Press(string key) => Page.Keyboard.PressAsync(key);

    public async Task Prepare()
    {
        if (Prepared) return;
        // Do not save an unsaved book merely to make reuse possible. WebView2's
        // discard confirmation is not consistently exposed through CDP here.
        if (App.Running && (App.Production || (await ReadState()).Path is null)) await App.Close(requireGraceful: true);
        if (!App.Running) await App.Launch();
        else await Press("Control+n");
        await Assertions.Expect(Page.GetByLabel("Title", new() { Exact = true })).ToHaveValueAsync("Manuscript");
        await ApplicationSession.Eventually(async () => { if ((await Observe()).Visible != "") throw new InvalidOperationException("Waiting for an empty new project"); });
        await App.StartTrace(TraceName);
        await Page.GetByLabel("Title", new() { Exact = true }).FillAsync(Draft.Nodes.Single(n => n.Id == Draft.Root).Title);
        await Editor.ClickAsync();
        await Press("Control+Home");
        await BuildContents(Draft.Root);
        Assert.That((await Observe()).Visible, Is.EqualTo(Draft.Compose()), "UI fixture must exactly match its description");
        await Assertions.Expect(Page.GetByRole(AriaRole.Status)).Not.ToContainTextAsync(new Regex(@"\bSaved\b"));
        Prepared = true;
        if (SavedFixture) await Save();
    }
    private async Task BuildContents(string id)
    {
        var prose = Draft.Nodes.Single(n => n.Id == id).Prose;
        int previous = 0;
        foreach (Match m in Book.Reference.Matches(prose)) {
            await Page.Keyboard.TypeAsync(prose[previous..m.Index]);
            var child = Draft.Nodes.Single(n => n.Id == m.Groups[1].Value);
            await NewScene(child.Title);
            await BuildContents(child.Id);
            await Press("ArrowRight");
            previous = m.Index + m.Length;
        }
        await Page.Keyboard.TypeAsync(prose[previous..]);
    }
    public async Task OpenNode(string title)
    {
        await Prepare();
        await Row(title).ClickAsync();
        await Assertions.Expect(Page.GetByLabel("Title", new() { Exact = true })).ToHaveValueAsync(title);
    }
    public async Task NewScene(string title)
    {
        await Press("Control+Shift+E");
        var name = Page.Locator("input.rename");
        await Assertions.Expect(name).ToBeVisibleAsync();
        await name.FillAsync(title);
        await name.PressAsync("Enter");
        await Assertions.Expect(name).ToHaveCountAsync(0);
    }
    private async Task AssertSelection(int from, int to)
    {
        await ApplicationSession.Eventually(async () => {
            var snapshot = await Observe();
            if ((snapshot.From, snapshot.To) != (from, to)) throw new InvalidOperationException($"Expected exact editor selection {from}..{to}, observed {snapshot.From}..{snapshot.To}");
        });
        Remembered[from == to ? "caret" : "selection"] = StripMarkers((await Observe()).Doc[..from]).Length;
    }
    public async Task Select(string from, string to)
    {
        await Prepare();
        var points = await Dom<Point[]>(new { action = "points", from, to });
        await Page.Mouse.MoveAsync(points[0].X, points[0].Y);
        await Page.Mouse.DownAsync();
        await Page.Mouse.MoveAsync(points[1].X, points[1].Y, new() { Steps = 5 });
        await Page.Mouse.UpAsync();
        var doc = (await Observe()).Doc;
        int a = doc.IndexOf(from, StringComparison.Ordinal), b = doc.IndexOf(to, a, StringComparison.Ordinal) + to.Length;
        await AssertSelection(a, b);
    }
    public async Task Caret(string title, string edge, string side)
    {
        await Prepare();
        string id = await Id(title);
        var state = await ReadState();
        if (id == state.OpenId) {
            await Editor.ClickAsync();
            await Press(edge == "start" ? "Control+Home" : "Control+End");
            await AssertSelection(edge == "start" ? 0 : state.Text.Length, edge == "start" ? 0 : state.Text.Length);
            return;
        }
        var scene = state.Scenes.Single(s => s.Id == id);
        var placeholder = Editor.Locator($"[data-scene=\"{id}\"] .cm-empty-scene");
        if (await placeholder.CountAsync() > 0) await placeholder.ClickAsync();
        else {
            var boundary = await Dom<Boundary>(new { action = "boundary", scene = id, edge });
            await Page.Mouse.ClickAsync(boundary.At.X, boundary.At.Y);
            for (int i = 0; i < boundary.Steps; i++) await Press(edge == "start" ? "ArrowLeft" : "ArrowRight");
        }
        if (side == "parent") await Press(edge == "start" ? "ArrowLeft" : "ArrowRight");
        int expected = edge == "start" ? (side == "parent" ? scene.From : scene.InnerFrom) : (side == "parent" ? scene.To : scene.InnerTo);
        await AssertSelection(expected, expected);
    }
    public async Task CaretBetween(string before, string after)
    {
        await Prepare();
        var points = await Dom<Point[]>(new { action = "points", from = before, to = before });
        await Page.Mouse.ClickAsync(points[1].X, points[1].Y);
        var doc = (await Observe()).Doc;
        int pos = doc.IndexOf(before, StringComparison.Ordinal) + before.Length;
        Assert.That(doc[pos..].TrimStart().StartsWith(after.TrimStart(), StringComparison.Ordinal), Is.True);
        await AssertSelection(pos, pos);
    }
    public async Task SaveAsNative(string path, bool injectFailure = false)
    {
        await Project(); // Let ordinary typing and its UI updates settle before opening the menu.
        await App.Native.OpenSaveAs();
        if (injectFailure) {
            await ApplicationSession.Eventually(() => {
                if (!App.Native.FileDialogOpen) throw new InvalidOperationException("Waiting for the owned native dialog before the cleanup probe");
                return Task.CompletedTask;
            });
            throw new InvalidOperationException("Deliberate cleanup probe after opening native Save As");
        }
        await App.Native.CompleteFileDialog(path, saving: true);
        SavedPath = path;
        await Saved();
    }
    public async Task Saved()
    {
        await Assertions.Expect(Page.GetByRole(AriaRole.Status)).ToContainTextAsync(Path.GetFileName(SavedPath!));
        await Assertions.Expect(Page.GetByRole(AriaRole.Status)).ToContainTextAsync(new Regex(@"•\s+Saved(\s|$)"));
        Assert.That(File.Exists(SavedPath), Is.True);
    }
    public async Task Save()
    {
        await Prepare();
        if (SavedPath is null) {
            await Press("Control+s");
            await App.Native.CompleteFileDialog(ScenarioPath, saving: true);
            SavedPath = ScenarioPath;
        } else await Press("Control+s");
        await Saved();
    }
    public async Task Restart()
    {
        Assert.That(SavedPath, Is.Not.Null, "Restart never saves implicitly; the scenario must save or await autosave first");
        bool production = App.Production;
        int oldPid = App.Pid;
        await App.StopTrace(TraceName + "-before-restart");
        await App.Close(requireGraceful: true);
        await App.Launch(SavedPath, production);
        Assert.That(App.Pid, Is.Not.EqualTo(oldPid));
        await App.StartTrace(TraceName + "-after-restart");
    }
    public async Task Copy()
    {
        await ChooseFromMenu("Copy");
    }
    public async Task OpenMenu()
    {
        await Page.EvaluateAsync("() => new Promise(done => requestAnimationFrame(() => requestAnimationFrame(done)))");
        var selection = Page.Locator(".cm-selectionBackground");
        var target = await selection.CountAsync() > 0 ? selection.First : Page.Locator(".cm-cursor-primary");
        var box = await target.BoundingBoxAsync() ?? throw new InvalidOperationException("Neither caret nor selection is painted");
        await Page.Mouse.ClickAsync(box.X + box.Width / 2, box.Y + box.Height / 2, new() { Button = MouseButton.Right });
        await Assertions.Expect(Page.Locator(".popup-menu")).ToBeVisibleAsync();
    }
    public ILocator MenuItem(string label) => Page.Locator(".popup-menu").GetByRole(AriaRole.Menuitem,
        new() { Name = label is "Create child from selection" or "Insert child here" ? "New scene" : label, Exact = true });
    public async Task ChooseFromMenu(string label) { await OpenMenu(); await MenuItem(label).ClickAsync(); }
    public async Task SelectAll()
    {
        await Prepare(); await Editor.ClickAsync(); await Press("Control+a");
        await AssertSelection(0, (await Observe()).Doc.Length);
        Remembered["selection"] = 0;
    }
    public async Task ClearSelection()
    {
        if (await Page.Locator(".popup-menu").CountAsync() > 0) await Press("Escape");
        await Press("ArrowLeft");
        var s = (await ReadState()).Selection;
        Assert.That(s.From, Is.EqualTo(s.To));
    }
    public async Task Split()
    {
        await Press("Control+Shift+Enter");
        var name = Page.Locator("input.rename");
        await Assertions.Expect(name).ToBeVisibleAsync(); await name.PressAsync("Enter");
        await Assertions.Expect(name).ToHaveCountAsync(0);
    }
    public async Task Merge(string source, string destination)
    {
        var p = await Project();
        var parent = p.Nodes.Single(n => p.Children(n.Title).Contains(source));
        var siblings = p.Children(parent.Title);
        Assert.That(Array.IndexOf(siblings, source), Is.GreaterThan(0));
        Assert.That(siblings[Array.IndexOf(siblings, source) - 1], Is.EqualTo(destination));
        await Caret(source, "start", "child"); await ChooseFromMenu("Merge with previous");
    }
    public async Task MergeIntoParent(string title) { await Caret(title,"start","child"); await ChooseFromMenu("Merge with parent"); }
    public async Task<ILocator> Label(string title) => Page.Locator($".cm-scene-label[data-id=\"{await Id(title)}\"]");
    public async Task Toggle(string title) { await Prepare(); await (await Label(title)).Locator(".toggle").ClickAsync(); }
    public async Task CloseProject()
    {
        await Press("Control+n");
        await Assertions.Expect(Page.GetByRole(AriaRole.Status)).ToContainTextAsync("Unsaved project");
    }
    public async Task Reopen()
    {
        Assert.That(SavedPath, Is.Not.Null);
        await Press("Control+o"); await App.Native.CompleteFileDialog(SavedPath!, saving: false);
        await Assertions.Expect(Page.GetByRole(AriaRole.Status)).ToContainTextAsync(Path.GetFileName(SavedPath!));
        // The filename was already visible when reopening the current book. Wait
        // for the actual load: opening resets editor history, including the edit
        // in the autosave scenario. Otherwise the read can finish in the next test.
        await ApplicationSession.Eventually(async () => {
            var state = await ReadState();
            if (state.Path != SavedPath || state.UndoDepth != 0 || !state.Saved)
                throw new InvalidOperationException("Waiting for the saved project to finish reopening");
        });
    }
    public Dictionary<string, string> ProjectFiles() => Directory.GetFiles(ScenarioDirectory, "*.strand*")
        .ToDictionary(p => Path.GetFileName(p)!, p => Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(p))));
    public async Task Export()
    {
        await Prepare(); FilesBeforeExport = ProjectFiles();
        await Press("Control+e"); await App.Native.CompleteFileDialog(ExportPath, saving: true);
        await ApplicationSession.Eventually(() => { if (!File.Exists(ExportPath)) throw new InvalidOperationException("Waiting for the exported file"); return Task.CompletedTask; });
    }
    public async Task StartDesktop(bool damaged = false)
    {
        Draft.Write(ScenarioPath); SavedPath = ScenarioPath;
        if (App.Running) await App.Close(requireGraceful: true);
        await App.Launch(ScenarioPath, production: true, normalProfile: NormalProfile);
        await App.StartTrace(TraceName);
        await Assertions.Expect(Page.GetByRole(AriaRole.Status)).ToContainTextAsync(damaged ? "Not opened." : "book.strand");
        Prepared = true;
    }
    public async Task CloseApplication()
    {
        await App.StopTrace(TraceName); await App.Close(requireGraceful: true);
    }
}
