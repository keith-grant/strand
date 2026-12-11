using System.Diagnostics;
using System.Text.Json;
using Microsoft.Playwright;
using NUnit.Framework;
using Reqnroll;

[assembly: LevelOfParallelism(1)]

namespace Strand.ApplicationPoc;

[Binding]
public sealed class Steps(StrandDriver strand, ScenarioContext context)
{
    private readonly Stopwatch timer = Stopwatch.StartNew();
    private Dictionary<string, string>? identities;

    [BeforeScenario]
    public void Begin()
    {
        strand.TraceName = string.Concat(context.ScenarioInfo.Title.Select(c => char.IsLetterOrDigit(c) ? c : '-'));
    }

    [AfterScenario]
    public async Task End()
    {
        Exception? cleanupError = null;
        bool failed = context.TestError is not null;
        try {
            if (!failed && strand.Prepared) await strand.Checkpoint(); // Leave no unsaved book before reuse.
        } catch (Exception e) { cleanupError = e; failed = true; }
        try {
            if (failed) await strand.App.Diagnostics(strand.TraceName);
            await strand.App.StopTrace(strand.TraceName);
        } catch (Exception e) { cleanupError ??= e; failed = true; }
        try {
            if (failed || strand.App.Fresh) await strand.App.Close(requireGraceful: !failed);
        } catch (Exception e) { cleanupError ??= e; }
        strand.App.Record(new { kind = "scenario", name = context.ScenarioInfo.Title, seconds = timer.Elapsed.TotalSeconds,
            passed = !failed && cleanupError is null, pid = strand.App.Pid, lifetime = strand.App.Fresh ? "fresh" : "reuse", error = context.TestError?.Message ?? cleanupError?.Message });
        if (cleanupError is not null) throw new InvalidOperationException("Scenario cleanup failed", cleanupError);
    }

    [Given("a project with a root manuscript named {string}")]
    public void Root(string title) => strand.Draft.Add(title);

    [Given("{string} contains a child scene {string}")]
    public void Child(string parent, string child)
    {
        var reference = strand.Draft.Add(child);
        strand.Draft.Set(parent, strand.Draft.Node(parent).Prose + reference);
    }

    [Given("{string} contains the prose {string}")]
    public void Prose(string title, string text) => strand.Draft.Set(title, strand.Draft.Node(title).Prose + text);

    [Given("{string} contains the following content in order:")]
    public void Content(string title, DataTable table)
    {
        var parts = new List<string>();
        foreach (var row in table.Rows) {
            string text = string.IsNullOrWhiteSpace(row["text"]) ? "" : JsonSerializer.Deserialize<string>(row["text"])!;
            parts.Add(row["kind"] == "prose" ? text : strand.Draft.Add(row["title"], text));
        }
        strand.Draft.Set(title, string.Concat(parts));
    }

    [Given("I open {string} in the editor")]
    [When("I open {string} in the editor")]
    public Task Open(string title) => strand.OpenNode(title);

    [Given("I select the text {string}")]
    [When("I select the text {string}")]
    public Task SelectText(string text) => strand.Select(text, text);

    [Given("I select from the text {string} to the text {string}")]
    [When("I select from the text {string} to the text {string}")]
    public Task Select(string from, string to) => strand.Select(from, to);

    [Given(@"^I place the caret at the (start|end) of ""(.+)"" on the (parent|child) side$")]
    public Task Caret(string edge, string title, string side) => strand.Caret(title, edge, side);

    [Given("I place the caret between {string} and {string}")]
    public Task Between(string before, string after) => strand.CaretBetween(before, after);

    [When("I type {string}")]
    public async Task Type(string text) { await strand.Prepare(); await strand.Page.Keyboard.TypeAsync(text); }

    [When("I press {string} {int} times")]
    public async Task Press(string key, int count) { for (int i = 0; i < count; i++) await strand.Press(key); }

    [When("I copy the selection")]
    public Task Copy() => strand.Copy();

    [When("I create a child scene named {string} from the selection")]
    public Task Extract(string title) => strand.NewScene(title);

    [When("I undo")]
    public Task Undo() => strand.Press("Control+z");

    [When("I redo")]
    public Task Redo() => strand.Press("Control+y");

    [When("I move {string} into {string} using the manuscript tree")]
    public async Task Move(string title, string destination) { await strand.Prepare(); await strand.Row(title).DragToAsync(strand.Row(destination)); }

    [Then("{string} should own the prose {string}")]
    public async Task Owned(string title, string prose) => Assert.That((await strand.Checkpoint()).Owned(title), Does.Contain(prose));

    [Then("{string} should be a child of {string}")]
    public async Task IsChild(string child, string parent) => Assert.That((await strand.Checkpoint()).Children(parent), Does.Contain(child));

    [Then("{string} should not contain a child scene {string}")]
    public async Task NotChild(string parent, string child) => Assert.That((await strand.Checkpoint()).Children(parent), Does.Not.Contain(child));

    [Then("{string} should contain exactly {int} child scenes")]
    public async Task ChildCount(string parent, int count) => Assert.That((await strand.Checkpoint()).Children(parent), Has.Length.EqualTo(count));

    [Then("the project structure should remain valid")]
    public async Task Valid() => (await strand.Checkpoint()).AssertValid();

    [Then("the assembled manuscript prose should be unchanged")]
    public async Task Unchanged() => Assert.That((await strand.Checkpoint()).Compose(), Is.EqualTo(strand.Baseline));

    [Then("the clipboard should contain {string}")]
    public Task Clipboard(string text) => ApplicationSession.Eventually(() => {
        Assert.That(WindowsDesktop.ClipboardText(), Is.EqualTo(text));
        return Task.CompletedTask;
    });

    [Given("I remember the scene identities")]
    public async Task Remember()
    {
        identities = new();
        foreach (var node in strand.Draft.Nodes) identities.Add(node.Title, await strand.Id(node.Title));
    }

    [When("I save a new file using the native File menu and Save As dialog")]
    public Task SaveAs() => strand.SaveAsNative(strand.ScenarioPath, Environment.GetEnvironmentVariable("STRAND_POC_FAIL_AFTER_NATIVE_OPEN") == "1");

    [When("I restart the application on the saved project")]
    public Task Restart() => strand.Restart();

    [Then("the editor should show the prose {string}")]
    public Task Shown(string text) => Assertions.Expect(strand.Editor).ToHaveTextAsync(text);

    [Then("all scene identities should be unchanged")]
    public async Task Identities()
    {
        var saved = await strand.Checkpoint();
        Assert.That(saved.Nodes.ToDictionary(n => n.Title, n => n.Id), Is.EquivalentTo(identities!));
        foreach (var pair in identities!) Assert.That(await strand.Id(pair.Key), Is.EqualTo(pair.Value));
    }
}
