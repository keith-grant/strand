using System.Diagnostics;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Definitions;
using FlaUI.UIA3;

namespace Strand.ApplicationTests;

public sealed class WindowsDesktop : IDisposable
{
    private readonly UIA3Automation automation = new();
    private readonly FlaUI.Core.Application application;
    private readonly int processId;
    // Attach by PID so disposing FlaUI does not dispose the lifecycle owner's Process object.
    public WindowsDesktop(Process process) { processId = process.Id; application = FlaUI.Core.Application.Attach(processId); }
    private Window Window => application.GetAllTopLevelWindows(automation).First(w => w.Title.Contains("Strand"));
    private static string Label(AutomationElement e) => e.Name.Replace("&", "").Split('\t')[0];
    public bool FileDialogOpen => application.GetAllTopLevelWindows(automation).Any(w => w.ClassName == "#32770")
        || Window.FindFirstDescendant(cf => cf.ByClassName("#32770")) is not null;

    public async Task OpenSaveAs()
    {
        // Win32 popup menus are separate desktop children, not stable descendants of File.
        await ApplicationSession.Eventually(() => {
            if (FileDialogOpen) return Task.CompletedTask;
            var roots = automation.GetDesktop().FindAllChildren(cf => cf.ByProcessId(processId));
            var save = roots.SelectMany(r => r.FindAllDescendants(cf => cf.ByControlType(ControlType.MenuItem)))
                .SingleOrDefault(e => Label(e).StartsWith("Save as", StringComparison.OrdinalIgnoreCase));
            if (save is not null) save.AsMenuItem().Invoke();
            else {
                var window = Window;
                window.SetForeground();
                window.Focus();
                window.FindAllDescendants(cf => cf.ByControlType(ControlType.MenuItem))
                    .Single(e => Label(e) == "File").Click();
            }
            throw new InvalidOperationException("Waiting for native File > Save as to open its dialog");
        });
    }

    public async Task CompleteFileDialog(string path, bool saving)
    {
        await ApplicationSession.Eventually(async () =>
        {
            var dialog = application.GetAllTopLevelWindows(automation).FirstOrDefault(w => w.ClassName == "#32770")
                ?? Window.FindFirstDescendant(cf => cf.ByClassName("#32770"))?.AsWindow();
            if (dialog is null) throw new InvalidOperationException("Waiting for the owned file dialog");
            var name = dialog.FindFirstDescendant(cf => cf.ByAutomationId("1001").And(cf.ByControlType(ControlType.Edit)))
                ?? dialog.FindFirstDescendant(cf => cf.ByControlType(ControlType.Edit).And(cf.ByName("File name:")));
            if (name is null) throw new InvalidOperationException("File name control not found\n" + Dump());
            name.AsTextBox().Text = path;
            var button = dialog.FindFirstDescendant(cf => cf.ByAutomationId("1").And(cf.ByControlType(ControlType.Button)))
                ?? dialog.FindFirstDescendant(cf => cf.ByName(saving ? "Save" : "Open").And(cf.ByControlType(ControlType.Button)));
            if (button is null) throw new InvalidOperationException("Dialog confirmation button not found");
            button.AsButton().Invoke();
            await Task.CompletedTask;
        }, 10000);
        await ApplicationSession.Eventually(() => {
            if (FileDialogOpen) throw new InvalidOperationException("Waiting for the owned file dialog to close");
            return Task.CompletedTask;
        });
    }

    public string Dump()
    {
        var result = new List<string>();
        foreach (var window in application.GetAllTopLevelWindows(automation))
        {
            result.Add($"WINDOW: {window.Title} ({window.ClassName})");
            foreach (var e in window.FindAllDescendants().Take(200))
            {
                try { result.Add($"{e.ControlType} name={e.Name} id={e.Properties.AutomationId.ValueOrDefault} class={e.Properties.ClassName.ValueOrDefault}"); }
                catch (Exception ex) { result.Add(ex.Message); }
            }
        }
        return string.Join(Environment.NewLine, result);
    }
    public static string ClipboardText()
    {
        string text = "";
        Exception? error = null;
        var thread = new Thread(() => { try { text = System.Windows.Forms.Clipboard.GetText(); } catch (Exception ex) { error = ex; } });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (error is not null) throw error;
        return text;
    }
    public static void SetClipboard(string text)
    {
        Exception? error = null;
        var thread = new Thread(() => { try { System.Windows.Forms.Clipboard.SetText(text); } catch (Exception ex) { error = ex; } });
        thread.SetApartmentState(ApartmentState.STA); thread.Start(); thread.Join();
        if (error is not null) throw error;
    }
    public void Dispose() { application.Dispose(); automation.Dispose(); }
}
