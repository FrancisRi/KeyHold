using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Automation.Provider;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace KeyHoldMacro;

// Optional desktop preview. No worker, user profiles, input injection or tray.
public sealed partial class MainWindow
{
    private ContentDialog observed;
    private TaskCompletionSource<bool> ready;

    partial void ObserveSettings(ContentDialog dialog)
    {
        observed = dialog;
        void Loaded(object sender, RoutedEventArgs args)
        {
            dialog.Loaded -= Loaded;
            DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, () => ready.TrySetResult(true));
        }
        dialog.Loaded += Loaded;
    }

    private static IEnumerable<T> Descendants<T>(DependencyObject root) where T : DependencyObject
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T item) yield return item;
            foreach (var descendant in Descendants<T>(child)) yield return descendant;
        }
    }

    private static void Invoke(Button button)
    {
        var peer = new ButtonAutomationPeer(button);
        ((IInvokeProvider)peer.GetPattern(PatternInterface.Invoke)).Invoke();
    }

    private async Task WaitClosed()
    {
        for (int n = 0; busy && n < 200; n++) await Task.Delay(20);
        if (busy || running) throw new Exception("Dialog failed to return to paused state.");
    }

    private async void RunDialogTests()
    {
        var output = new List<string>();
        var failures = new List<string>();
        try
        {
            var profile = new Profile();
            for (int i = 0; i < 15; i++)
                profile.Macros.Add(new Macro { Key = ((char)('A' + i)).ToString(), X = 100, Y = 150 });
            LoadProfile(profile, null);
            if (!PresetSummary.Text.Contains("1 (A)") || !Occupied("E") || Occupied("C"))
                throw new Exception("Missing preset collision warning.");
            await Task.Delay(700);
            var seen = new Dictionary<Button, ContentDialog>();
            var changes = 0;
            ProfileName.IsEnabledChanged += (_, _) => changes++;
            async Task Open(Button button, int iteration)
            {
                ready = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                var clock = Stopwatch.StartNew();
                Invoke(button);
                await ready.Task.WaitAsync(TimeSpan.FromSeconds(8));
                output.Add($"{button.Name} #{iteration} loaded and idle {clock.ElapsedMilliseconds} ms");
            }

            TextBox FieldWithHeader(string label) => Descendants<TextBox>((DependencyObject)observed.Content)
                .Single(x => Equals(x.Header, L.T(label)));
            void Confirm() => Invoke(Descendants<Button>(observed)
                .Single(button => button.Name == "PrimaryButton"));

            for (int i = 0; i < 4; i++)
            {
                foreach (Button button in new[] { TimingButton, HandButton })
                {
                    await Open(button, i + 1);
                    if (seen.TryGetValue(button, out var previous) && previous != observed)
                        failures.Add(button.Name + " rebuilt the dialog.");
                    seen[button] = observed;
                    var field = FieldWithHeader(button == TimingButton ? "屏幕刷新率 Hz" : "左 X");
                    string expected = button == TimingButton ? (battle?.RefreshHz ?? 160).ToString() : (battle?.Left ?? 0).ToString();
                    if (field.Text != expected) failures.Add("Stale value on " + button.Name);
                    field.Text = "99";
                    observed.Hide();
                    await WaitClosed();
                    if (dirty || timingConfirmed || actionPoint != null) failures.Add("Cancel leaked edits or capture.");
                    await Task.Delay(100);
                }
                if (i == 1)
                    LoadProfile(new Profile { Name = "Second", Battle = new BattleSettings {
                        RefreshHz = 144, Left = -600, Top = 700, Right = -300, Bottom = 800 } }, null);
            }
            await Open(PresetButton, 1);
            var initial = observed;
            var hotkey = FieldWithHeader("紧急停止");
            if (hotkey.Text != "Ctrl+F9") failures.Add("Wrong global stop default.");
            hotkey.Text = "Ctrl+F10";
            Confirm();
            await Task.Delay(150);
            if (!busy || presets.Id("global_stop") != 0x178) throw new Exception("Conflicting hotkeys saved.");
            observed.Hide();
            await WaitClosed();
            await Open(PresetButton, 2);
            if (observed != initial || FieldWithHeader("紧急停止").Text != "Ctrl+F9")
                failures.Add("Preset editor rebuilt or leaked changes.");
            var list = Descendants<ListView>((DependencyObject)observed.Content).Single();
            if (list.Items.Count != 23) failures.Add("Missing preset rows.");
            list.SelectedIndex = 2;
            FieldWithHeader(PresetKeys.Label("skill_1")).Text = "Alt+q";
            Confirm();
            await WaitClosed();
            if (presets.Id("skill_1") != 0x451 || PresetKeys.Read(PresetPath).Id("skill_1") != 0x451 || dirty)
                failures.Add("Saving global keys affected profile or failed.");
            await Open(PresetButton, 3);
            Invoke(Descendants<Button>((DependencyObject)observed.Content)
                .Single(b => Equals(b.Content, L.T("恢复全部按键"))));
            await Task.Delay(100);
            Confirm();
            await WaitClosed();
            if (presets.Id("skill_1") != 87) failures.Add("Restore defaults failed.");
            await Open(TimingButton, 5);
            FieldWithHeader("屏幕刷新率 Hz").Text = "0";
            Confirm();
            await Task.Delay(100);
            if (!busy || timingDialog.Warning.Visibility != Visibility.Visible) throw new Exception("Missing validation.");
            observed.Hide();
            await WaitClosed();
            await Open(TimingButton, 6);
            if (timingDialog.Warning.Visibility == Visibility.Visible || FieldWithHeader("屏幕刷新率 Hz").Text != "144")
                failures.Add("Validation leaked across sessions.");
            FieldWithHeader("屏幕刷新率 Hz").Text = "120";
            Confirm();
            await WaitClosed();
            if (!dirty || !timingConfirmed || battle.RefreshHz != 120 || battle.KeyHoldMs != 9)
                failures.Add("Reopened timing form did not apply the recommendation.");
            await Open(HandButton, 5);
            FieldWithHeader("左 X").Text = "-510";
            Confirm();
            await WaitClosed();
            if (battle.Left != -510 || battle.RefreshHz != 120 || battle.Slots != 3)
                failures.Add("Calibration overwrote timing settings or failed to apply.");
            if (changes != 0) failures.Add($"Underlying profile controls changed enabled state {changes} times.");
            if (failures.Count > 0) throw new Exception(string.Join(" ", failures));
            output.Add("PASS");
        }
        catch (Exception ex)
        {
            Environment.ExitCode = 1;
            output.Add("FAIL " + ex);
        }
        finally
        {
            File.WriteAllLines(Path.Combine(AppContext.BaseDirectory, "DialogTests.log"), output);
            allowClose = true;
            Close();
        }
    }
}
