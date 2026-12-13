using System.Diagnostics;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Playwright;
using NUnit.Framework;
using Reqnroll;
using Reqnroll.Bindings;

[assembly: LevelOfParallelism(1)]

namespace Strand.ApplicationTests;

[Binding]
public sealed class Steps(StrandDriver strand, ScenarioContext context, FeatureContext feature)
{
    private readonly Stopwatch timer = Stopwatch.StartNew();
    private Observation? beforeAssertion;
    private bool skipped;
    // Desktop scenarios check results through the UI and the saved book, never through the observation hooks.
    private bool Desktop => feature.FeatureInfo.Tags.Contains("desktop");

    [BeforeScenario]
    public void Begin()
    {
        strand.TraceName = string.Concat(context.ScenarioInfo.Title.Select(c => char.IsLetterOrDigit(c) ? c : '-'));
        strand.NormalProfile = context.ScenarioInfo.Tags.Contains("normal-profile");
        if (context.ScenarioInfo.Tags.Contains("todo")) { skipped = true; Assert.Ignore("Existing deferred behaviour (@todo)"); }
    }

    [BeforeStep]
    public async Task BeforeStep()
    {
        if (context.StepContext.StepInfo.StepDefinitionType == StepDefinitionType.When && !Desktop)
            await strand.CaptureBaseline();
        beforeAssertion = context.StepContext.StepInfo.StepDefinitionType == StepDefinitionType.Then && strand.Prepared && strand.App.Running && !Desktop
            ? await strand.ReadState() : null;
    }

    [AfterStep]
    public async Task AfterStep()
    {
        if (beforeAssertion is null || context.TestError is not null) return;
        var after = await strand.ReadState();
        // The application's timers may synchronize the model or finish autosave.
        // An assertion must never edit, move the selection, change history, or save an unsaved book.
        Assert.That((after.Text, after.Selection, after.OpenId, after.Path, after.UndoDepth, after.RedoDepth),
            Is.EqualTo((beforeAssertion.Text, beforeAssertion.Selection, beforeAssertion.OpenId, beforeAssertion.Path, beforeAssertion.UndoDepth, beforeAssertion.RedoDepth)),
            "Assertions must only observe the application");
    }

    [AfterScenario]
    public async Task End()
    {
        if (skipped) return;
        Exception? cleanupError = null;
        bool failed = context.TestError is not null;
        try {
            if (failed) await strand.App.Diagnostics(strand.TraceName);
            await strand.App.StopTrace(strand.TraceName);
        } catch (Exception e) { cleanupError = e; failed = true; }
        try {
            if (failed || Desktop) await strand.App.Close(requireGraceful: !failed);
        } catch (Exception e) { cleanupError ??= e; }
        strand.App.Record(new { kind = "scenario", name = context.ScenarioInfo.Title, seconds = timer.Elapsed.TotalSeconds,
            passed = !failed && cleanupError is null, pid = strand.App.Pid, error = context.TestError?.Message ?? cleanupError?.Message });
        if (cleanupError is not null) throw new InvalidOperationException("Scenario cleanup failed", cleanupError);
    }

    [Given("a project with a root manuscript named {string}")]
    public void Root(string title) => strand.Draft.Add(title);
    [Given("a saved project with a root manuscript named {string}")]
    public void SavedRoot(string title) { Root(title); strand.SavedFixture = true; }
    [Given("{string} contains a child scene {string}")]
    public void Child(string parent, string child) { var reference = strand.Draft.Add(child); strand.Draft.Set(parent, strand.Draft.Node(parent).Prose + reference); }
    [Given("{string} contains the prose {string}")]
    [Given("{string} contains the prose:")]
    public void Prose(string title, string text) => strand.Draft.Set(title, strand.Draft.Node(title).Prose + text.ReplaceLineEndings("\n"));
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

    [Given("I open {string} in the editor"), When("I open {string} in the editor")]
    public Task Open(string title) => strand.OpenNode(title);
    [Given("I select the text {string}"), When("I select the text {string}")]
    public Task SelectText(string text) => strand.Select(text, text);
    [Given("I select from the text {string} to the text {string}"), When("I select from the text {string} to the text {string}")]
    public Task Select(string from, string to) => strand.Select(from, to);
    [Given("I select all prose in the editor"), When("I select all prose in the editor")]
    public Task SelectAll() => strand.SelectAll();
    [When("I clear the selection")]
    public Task Clear() => strand.ClearSelection();
    [Given(@"^I place the caret at the (start|end) of ""(.+)"" on the (parent|child) side$"), When(@"^I place the caret at the (start|end) of ""(.+)"" on the (parent|child) side$")]
    public Task Caret(string edge, string title, string side) => strand.Caret(title, edge, side);
    [Given("I place the caret between {string} and {string}"), When("I place the caret between {string} and {string}")]
    public Task Between(string before, string after) => strand.CaretBetween(before, after);
    [When("I type {string}")]
    public async Task Type(string text) { await strand.Prepare(); await strand.Page.Keyboard.TypeAsync(text); }
    [When("I press {string}")]
    public Task Press(string key) => strand.Press(key);
    [When("I press {string} {int} times")]
    public async Task PressMany(string key, int count) { for (int i = 0; i < count; i++) await strand.Press(key); }
    [When("I copy the selection")]
    public Task Copy() => strand.Copy();
    [When("I paste text containing reserved editor boundary characters")]
    public async Task Paste()
    {
        var before = (await strand.ReadState()).Text;
        WindowsDesktop.SetClipboard("smuggled\ue000Evil\ue002text\ue001Evil\ue002");
        await strand.ChooseFromMenu("Paste");
        // Strand reads the clipboard asynchronously, so the paste lands after the menu closes. Wait for it.
        await ApplicationSession.Eventually(async () => { if ((await strand.ReadState()).Text == before) throw new InvalidOperationException("Waiting for the paste to reach the editor"); });
    }
    [Given("I create a child scene named {string} from the selection"), When("I create a child scene named {string} from the selection")]
    [When("I insert an empty child scene named {string} at the caret")]
    public Task Extract(string title) => strand.NewScene(title);
    [When("I split {string} at the caret")]
    public Task Split(string title) => strand.Split();
    [When("I merge {string} into {string}")]
    public Task Merge(string source, string destination) => strand.Merge(source, destination);
    [When("I merge {string} into its parent")]
    public Task MergeParent(string title) => strand.MergeIntoParent(title);
    [Given("{string} is collapsed")]
    public Task Collapsed(string title) => strand.Toggle(title);
    [When(@"^I (?:collapse|expand) ""(.+)""$")]
    public Task Toggle(string title) => strand.Toggle(title);
    [When("I undo")]
    public Task Undo() => strand.Press("Control+z");
    [When("I redo")]
    public Task Redo() => strand.Press("Control+y");
    [When(@"^I (?:attempt to )?move ""(.+)"" into ""(.+)"" using the manuscript tree$")]
    public async Task Move(string title, string destination) { await strand.Prepare(); await strand.Row(title).DragToAsync(strand.Row(destination)); }
    [When("I open the editor context menu")]
    public Task Menu() => strand.OpenMenu();
    [When("I save the project")]
    public async Task Save() { await Remember(); await strand.Save(); }
    [When("I close the project")]
    public Task Close() => strand.CloseProject();
    [When("I reopen the saved project")]
    public Task Reopen() => strand.Reopen();
    [When("autosave completes")]
    public Task Autosave() => strand.Saved();
    [When("I export the manuscript as Markdown")]
    public Task Export() => strand.Export();
    [When("I view the word counts")]
    public Task ViewCounts() => Assertions.Expect(strand.Page.Locator("aside .tree-node").First).ToBeVisibleAsync();

    [Then("{string} should own the prose {string}")]
    public async Task Owned(string title, string prose) => Assert.That((await strand.Project()).Owned(title), Does.Contain(prose));
    [Then("{string} should own no prose")]
    public async Task Empty(string title) => Assert.That((await strand.Project()).Owned(title), Is.Empty);
    [Then("{string} should be a child of {string}")]
    public async Task IsChild(string child, string parent) => Assert.That((await strand.Project()).Children(parent), Does.Contain(child));
    [Then("{string} should not contain a child scene {string}")]
    public async Task NotChild(string parent, string child) => Assert.That((await strand.Project()).Children(parent), Does.Not.Contain(child));
    [Then("{string} should contain exactly {int} child scenes")]
    public async Task ChildCount(string parent, int count) => Assert.That((await strand.Project()).Children(parent), Has.Length.EqualTo(count));
    [Then("the two child scenes of {string} should own {string} and {string} in that order")]
    public async Task Ordered(string title, string first, string second) { var p = await strand.Project(); var children = p.Children(title); Assert.That(children, Has.Length.EqualTo(2)); Assert.That(p.Owned(children[0]), Is.EqualTo(first)); Assert.That(p.Owned(children[1]), Is.EqualTo(second)); }
    [Then("the project should contain exactly {int} narrative nodes")]
    public async Task Nodes(int count) => Assert.That((await strand.Project()).Nodes, Has.Count.EqualTo(count));
    [Then("the project should not contain a scene named {string}")]
    public async Task Absent(string title) => Assert.That((await strand.Project()).Nodes.Select(n => n.Title), Does.Not.Contain(title));
    [Then("the project structure should remain valid")]
    public async Task Valid() => (await strand.Project()).AssertValid();
    [Then("the assembled manuscript prose should be unchanged")]
    public async Task Unchanged() => Assert.That((await strand.Project()).Compose(), Is.EqualTo(strand.Baseline));
    [Then("the project structure and prose should be unchanged"), Then("the move should be rejected")]
    public async Task SameStructure() => Assert.That((await strand.Project()).Nodes.OrderBy(n => n.Id), Is.EqualTo(strand.BaselineProject!.Nodes.OrderBy(n => n.Id)));
    [Then(@"^""(.+)"" should appear inline at the original (selection|caret) position$")]
    public async Task Position(string title, string which) { var id = await strand.Id(title); var s = await strand.ReadState(); var scene = s.Scenes.Single(n => n.Id == id); Assert.That(StrandDriver.StripMarkers(s.Text[..scene.InnerFrom]).Length, Is.EqualTo(strand.Remembered[which])); }
    [Then(@"^""(.+)"" should report (\d+) (owned|aggregate) words$")]
    public async Task Words(string title, int count, string kind) { await strand.Project(); var s = await strand.ReadState(); var total = s.Totals[await strand.Id(title)]; Assert.That(kind == "owned" ? total.Own : total.Total, Is.EqualTo(count)); }
    [Then("{string} should retain its scene identity")]
    public async Task Identity(string title) => Assert.That(await strand.Id(title), Is.EqualTo(strand.RememberedIds[title]));
    [Then("the clipboard should contain {string}")]
    public Task Clipboard(string text) => ApplicationSession.Eventually(() => { if (WindowsDesktop.ClipboardText() != text) throw new InvalidOperationException("Clipboard differs from expected text: " + text); return Task.CompletedTask; });
    [Given("I remember the scene identities")]
    public async Task Remember() { foreach (var n in (await strand.Project()).Nodes) strand.RememberedIds[n.Title] = n.Id; }
    [When("I save a new file using the native File menu and Save As dialog")]
    public Task SaveAs() => strand.SaveAsNative(strand.ScenarioPath);
    [When("I restart the application on the saved project")]
    public Task Restart() => strand.Restart();
    [Then("the editor should show the prose {string}")]
    public Task Shown(string text) => Assertions.Expect(strand.Editor).ToContainTextAsync(text, new() { UseInnerText = true });
    [Then("the editor should show exactly {string}")]
    public Task Exactly(string text) => Assertions.Expect(strand.Editor).ToHaveTextAsync(text);
    [Then("the editor should not show the prose {string}")]
    public Task Hidden(string text) => Assertions.Expect(strand.Editor).Not.ToContainTextAsync(text, new() { UseInnerText = true });
    private static string Even(string s) => Regex.Replace(s, @"\s+", " ").Trim();
    [Then("the editor should show the assembled prose of {string} in order")]
    public async Task Assembled(string title) { var p = await strand.Project(); Assert.That(Even(await strand.Editor.InnerTextAsync()), Is.EqualTo(Even(p.Compose(p.Node(title).Id)))); }
    [Then("the editor should be a single continuous editing surface")]
    public async Task Surface()
    {
        var surfaces = strand.Page.Locator("[contenteditable=true]"); await Assertions.Expect(surfaces).ToHaveCountAsync(1);
        var shown = Even(await surfaces.InnerTextAsync()); var p = await strand.Project();
        void Visit(string id) { var n = p.Nodes.Single(n => n.Id == id); foreach (var part in Book.Reference.Split(n.Prose).Where((_, i) => i % 2 == 0)) if (Even(part) != "") Assert.That(shown, Does.Contain(Even(part)), n.Title); foreach (Match m in Book.Reference.Matches(n.Prose)) Visit(m.Groups[1].Value); }
        Visit((await strand.ReadState()).OpenId);
    }
    [Then("{string} should have a visible scene boundary")]
    public async Task Boundary(string title)
    {
        var id = await strand.Id(title); var label = await strand.Label(title); await Assertions.Expect(label).ToBeVisibleAsync();
        var ticks = strand.Editor.Locator($"[data-scene=\"{id}\"] .cm-boundary"); await Assertions.Expect(ticks).ToHaveCountAsync(2);
        foreach (var tick in await ticks.AllAsync()) await Assertions.Expect(tick).ToBeVisibleAsync();
        var empty = strand.Editor.Locator($"[data-scene=\"{id}\"] .cm-empty-scene"); if (await empty.CountAsync() > 0) await Assertions.Expect(empty).ToBeVisibleAsync();
        Assert.That(await strand.Page.EvaluateAsync<bool>("""
            id => {
              const marks = [...document.querySelectorAll('.cm-content [data-scene]')].map(e => ({id:e.dataset.scene, box:e.getBoundingClientRect()}));
              let i=marks.findIndex(m=>m.id===id); const {left,top,bottom}=marks[i].box, middle=(top+bottom)/2; let right=marks[i].box.right;
              while(marks[i+1] && marks[i+1].box.top===top && Math.abs(marks[i+1].box.left-right)<1) right=marks[++i].box.right;
              const colour=document.querySelector(`.cm-scene-label[data-id="${id}"]`).className.match(/\bh\d+\b/)[0];
              return [...document.querySelectorAll(`.cm-band.${colour}`)].some(e=>{const b=e.getBoundingClientRect();return b.width>0 && b.left>left-1.5 && b.left<right+1.5 && b.top<=middle && middle<=b.bottom});
            }
            """, id), Is.True, "A band in the scene's colour must start at its first tick");
    }
    [Then("{string} should have a visible collapsed placeholder")]
    public async Task Placeholder(string title) => await Assertions.Expect(strand.Page.Locator($".cm-collapsed[data-scene=\"{await strand.Id(title)}\"]")).ToBeVisibleAsync();
    [Then("the caret should be outside the collapsed content of {string}")]
    public async Task Outside(string title) { var id = await strand.Id(title); var s = await strand.ReadState(); var scene = s.Scenes.Single(n => n.Id == id); Assert.That(s.Selection.From > scene.From && s.Selection.From < scene.To, Is.False); }
    [Then("{string} should be the opened node")]
    public async Task Opened(string title) => Assert.That((await strand.ReadState()).OpenId, Is.EqualTo(await strand.Id(title)));
    [Then("the editor context menu should contain {string}")]
    public Task MenuContains(string title) => Assertions.Expect(strand.MenuItem(title)).ToBeVisibleAsync();
    [Then("all scene identities should be unchanged")]
    public async Task Identities() { Assert.That((await strand.Project()).Nodes.ToDictionary(n => n.Title, n => n.Id), Is.EquivalentTo(strand.RememberedIds)); foreach (var pair in strand.RememberedIds) Assert.That(await strand.Id(pair.Key), Is.EqualTo(pair.Value)); }
    [Then("the exported Markdown should equal {string}")]
    public void Exported(string text) => Assert.That(File.ReadAllText(strand.ExportPath), Is.EqualTo(text));
    [Then("the exported Markdown should contain no scene references or editor markers")]
    public void ExportClean() { var text = File.ReadAllText(strand.ExportPath); Assert.That(text, Does.Not.Contain("{{node:")); Assert.That(text, Does.Not.Match("[\ue000-\ue002]")); }
    [Then("export should not change the saved project")]
    public void ExportUnchanged() => Assert.That(strand.ProjectFiles(), Is.EquivalentTo(strand.FilesBeforeExport!));
}
