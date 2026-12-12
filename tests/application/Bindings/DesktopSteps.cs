using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Playwright;
using NUnit.Framework;
using Reqnroll;

namespace Strand.ApplicationTests;

[Binding]
public sealed class DesktopSteps(StrandDriver strand)
{
    [Given("the book has grammar checking disabled")]
    public void DisableGrammar() => strand.Draft.Settings["grammar"] = JsonSerializer.SerializeToElement(false);

    [Given("the production application opens this project from the command line:")]
    public async Task Start(DataTable table)
    {
        foreach (var row in table.Rows) strand.Draft.Add(row["title"]);
        foreach (var row in table.Rows) strand.Draft.Set(row["title"], Regex.Replace(row["prose"], @"\{\{([^}]+)\}\}", m =>
            "{{node:" + (strand.Draft.Nodes.SingleOrDefault(n => n.Title == m.Groups[1].Value)?.Id ?? "Missing") + "}}"));
        await strand.StartDesktop(damaged: table.Rows.Any(r => r["prose"].Contains("{{Missing}}")));
    }
    [Then("the manuscript tree should contain {string}")]
    public Task Tree(string title) => Assertions.Expect(strand.Row(title)).ToBeVisibleAsync();
    [Then("the status should contain {string}")]
    public Task Status(string text) => Assertions.Expect(strand.Page.GetByRole(AriaRole.Status)).ToContainTextAsync(text);
    [When("I append {string} in the desktop editor")]
    public async Task Append(string text) { await strand.Editor.ClickAsync(); await strand.Press("Control+End"); await strand.Page.Keyboard.TypeAsync(text); }
    [When("I save the desktop project")]
    public Task Save() => strand.Save();
    [Then("the SQLite manuscript prose should equal {string}")]
    public void SavedText(string text) => Assert.That(Book.Read(strand.SavedPath!).Nodes.Single(n => n.Id == strand.Draft.Root).Prose, Is.EqualTo(text));
    private ILocator Mark(string kind) => strand.Page.Locator(kind == "spelling" ? ".cm-misspelt" : ".cm-grammar");
    [Then("the {word} mark should contain exactly {string}")]
    public Task MarkText(string kind, string text) => Assertions.Expect(Mark(kind)).ToHaveTextAsync(text);
    [Then("grammar checking should flag {string}")]
    public async Task GrammarFlags(string text)
    {
        var mark = Mark("grammar").Filter(new() { HasTextRegex = new Regex($"^{Regex.Escape(text)}$") });
        await Assertions.Expect(mark).ToHaveCountAsync(1);
        await Assertions.Expect(mark).ToBeVisibleAsync();
    }
    [When("I open the {word} correction menu")]
    public Task Correction(string kind) => Mark(kind).ClickAsync(new() { Button = MouseButton.Right });
    [When("I switch grammar checking off")]
    public Task GrammarOff() => strand.Press("Control+Shift+G");
    [Then("there should be no grammar marks")]
    public Task NoGrammar() => Assertions.Expect(Mark("grammar")).ToHaveCountAsync(0);
    [Then("the SQLite grammar setting should be off")]
    public void GrammarSetting() => Assert.That(Book.Read(strand.SavedPath!).Settings["grammar"].GetBoolean(), Is.False);
    [Then("the default application browser profile should exist")]
    public void ProfileExists() => Assert.That(Directory.Exists(strand.App.NormalProfileFolder), Is.True);
    [When("I close the application normally")]
    public Task Close() => strand.CloseApplication();
    [Then("the application should have removed its default browser profile")]
    public Task ProfileRemoved() => ApplicationSession.Eventually(() => { if (Directory.Exists(strand.App.NormalProfileFolder)) throw new InvalidOperationException("Application browser profile still exists"); return Task.CompletedTask; });
    [Then("the empty editor placeholder should be visible")]
    public Task Empty() => Assertions.Expect(strand.Page.Locator(".cm-placeholder")).ToBeVisibleAsync();
}
