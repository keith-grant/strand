using System.Text.Json.Serialization;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Playwright;
using NUnit.Framework;

namespace Strand.ApplicationPoc;

public sealed class StrandDriver
{
    public ApplicationSession App => ApplicationSession.Shared;
    public IPage Page => App.Page;
    public ILocator Editor => Page.Locator(".cm-content");
    public Book Draft { get; } = new();
    public string Baseline { get; private set; } = "";
    public string? SavedPath { get; private set; }
    public string ScenarioPath { get; } = Path.Combine(ApplicationSession.Shared.Temp, Guid.NewGuid().ToString("N") + ".strand");
    public bool Prepared { get; private set; }
    public string TraceName { get; set; } = "scenario";
    private static readonly string DomScript = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Driver", "editor-dom.js"));
    public sealed record Point([property: JsonPropertyName("x")] float X, [property: JsonPropertyName("y")] float Y);
    public sealed record Boundary([property: JsonPropertyName("at")] Point At, [property: JsonPropertyName("steps")] int Steps);
    public sealed record Snapshot([property: JsonPropertyName("doc")] string Doc, [property: JsonPropertyName("visible")] string Visible,
        [property: JsonPropertyName("from")] int From, [property: JsonPropertyName("to")] int To);
    private async Task<T> Dom<T>(object arguments) => (await Page.EvaluateAsync<JsonElement>(DomScript, arguments)).Deserialize<T>()!;
    public Task<Snapshot> Observe() => Dom<Snapshot>(new { action = "snapshot" });
    public ILocator Row(string title) => Page.Locator("aside .tree-node").Filter(new() { Has = Page.Locator(".name").GetByText(title, new() { Exact = true }) });
    public async Task<string> Id(string title) => await Row(title).GetAttributeAsync("data-node") ?? throw new InvalidOperationException("No node ID");
    public Task Press(string key) => Page.Keyboard.PressAsync(key);

    public async Task Prepare()
    {
        if (Prepared) return;
        if (!App.Running) await App.Launch();
        else await Press("Control+n");
        await Assertions.Expect(Page.GetByLabel("Title", new() { Exact = true })).ToHaveValueAsync("Manuscript");
        await ApplicationSession.Eventually(async () => Assert.That((await Observe()).Visible, Is.Empty, "New project has no prose (placeholder is not prose)"));
        await App.StartTrace(TraceName);
        await Page.GetByLabel("Title", new() { Exact = true }).FillAsync(Draft.Nodes.Single(n => n.Id == Draft.Root).Title);
        await Editor.ClickAsync();
        await Press("Control+Home");
        await BuildContents(Draft.Root);
        Baseline = Draft.Compose();
        Assert.That((await Observe()).Visible, Is.EqualTo(Baseline), "UI fixture must exactly match its description");
        await Assertions.Expect(Page.GetByRole(AriaRole.Status)).Not.ToContainTextAsync(new Regex(@"\bSaved\b"));
        Prepared = true;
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
            Assert.That((snapshot.From, snapshot.To), Is.EqualTo((from, to)), "Exact DOM caret/selection offsets");
        });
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
        var boundary = await Dom<Boundary>(new { action = "boundary", scene = id, edge });
        await Page.Mouse.ClickAsync(boundary.At.X, boundary.At.Y);
        for (int i = 0; i < boundary.Steps + (side == "parent" ? 1 : 0); i++) await Press(edge == "start" ? "ArrowLeft" : "ArrowRight");
        var doc = (await Observe()).Doc;
        var token = (edge == "start" ? "\ue000" : "\ue001") + id + "\ue002";
        int expected = doc.IndexOf(token, StringComparison.Ordinal);
        Assert.That(expected, Is.GreaterThanOrEqualTo(0));
        if ((edge == "start" && side == "child") || (edge == "end" && side == "parent")) expected += token.Length;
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
        await App.Native.OpenSaveAs();
        if (injectFailure) {
            await ApplicationSession.Eventually(() => {
                Assert.That(App.Native.FileDialogOpen, Is.True, "The cleanup probe must fail with an owned native dialog open");
                return Task.CompletedTask;
            });
            throw new InvalidOperationException("Deliberate cleanup probe after opening native Save As");
        }
        await App.Native.CompleteFileDialog(path, saving: true);
        SavedPath = path;
        await Saved();
    }
    private async Task Saved()
    {
        await Assertions.Expect(Page.GetByRole(AriaRole.Status)).ToContainTextAsync(Path.GetFileName(SavedPath!));
        await Assertions.Expect(Page.GetByRole(AriaRole.Status)).ToContainTextAsync(new Regex(@"•\s+Saved(\s|$)"));
        Assert.That(File.Exists(SavedPath), Is.True);
    }
    public async Task<Book> Checkpoint()
    {
        await Prepare();
        if (SavedPath is null) {
            await Press("Control+s");
            await App.Native.CompleteFileDialog(ScenarioPath, saving: true);
            SavedPath = ScenarioPath;
        } else await Press("Control+s");
        await Saved();
        return Book.Read(SavedPath!);
    }
    public async Task Restart()
    {
        await Checkpoint();
        int oldPid = App.Pid;
        await App.StopTrace(TraceName + "-before-restart");
        await App.Close(requireGraceful: true);
        await App.Launch(SavedPath);
        Assert.That(App.Pid, Is.Not.EqualTo(oldPid));
        await App.StartTrace(TraceName + "-after-restart");
    }
    public async Task Copy()
    {
        await Page.EvaluateAsync("() => new Promise(done => requestAnimationFrame(() => requestAnimationFrame(done)))");
        var box = await Page.Locator(".cm-selectionBackground").First.BoundingBoxAsync() ?? throw new InvalidOperationException("Selection not painted");
        await Page.Mouse.ClickAsync(box.X + box.Width / 2, box.Y + box.Height / 2, new() { Button = MouseButton.Right });
        await Page.Locator(".popup-menu").GetByRole(AriaRole.Menuitem, new() { Name = "Copy", Exact = true }).ClickAsync();
    }
}
