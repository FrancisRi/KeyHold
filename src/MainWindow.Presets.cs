using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.Windows.Storage.Pickers;

namespace KeyHoldMacro;

public sealed partial class MainWindow
{
#if DIALOG_TESTS
    private static readonly string PresetPath = Path.Combine(AppContext.BaseDirectory, "dialog-test-keys.json");
#else
    private static readonly string PresetPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "KeyHoldMacro", "keys", "预设按键.json");
#endif
    private PresetKeys presets = PresetKeys.Defaults();
    private PresetEditor presetEditor;
    private HashSet<int> occupied = new();

    private void LoadPresetFile()
    {
        try
        {
            if (File.Exists(PresetPath)) presets = PresetKeys.Read(PresetPath);
            else
            {
                Directory.CreateDirectory(Path.GetDirectoryName(PresetPath));
                presets.Save(PresetPath);
            }
        }
        catch (Exception ex) { Status.Text = L.T("预设文件不可用，已使用默认按键。") + ex.Message; }
        battle ??= presets.DefaultTiming();
        RefreshPresets();
    }

    private bool Occupied(string key) => KeyCatalog.TryGet(key, out int vk) && occupied.Contains(vk);

    private void RefreshPresets()
    {
        bool off = UsePresets.IsChecked != true;
        occupied = presets.Reserved(off);
        var conflicts = new List<string>();
        for (int i = 0; i < rows.Count; i++)
        {
            string trigger = rows[i].EnabledKey;
            bool conflict = Occupied(trigger);
            rows[i].ShowConflict(conflict);
            if (conflict) conflicts.Add($"{i + 1} ({trigger})");
        }
        string record = presets.Presets["record"].Enabled ? presets.Presets["record"].Hotkey : L.T("已停用");
        string summary = conflicts.Count > 0
            ? L.F("预设优先，以下行暂停使用：{0}", string.Join(", ", conflicts))
            : L.F("急停 {0}   ·   录制点位 {1}", presets.Presets["global_stop"].Hotkey, record);
        if (PresetSummary.Text != summary) PresetSummary.Text = summary;
    }

    private async Task EditPresets()
    {
        EmergencyStop(false);
        presetEditor ??= new PresetEditor(this);
        await presetEditor.Show();
    }

    private sealed class PresetEditor
    {
        private readonly MainWindow owner;
        private readonly ContentDialog dialog;
        private readonly ListView list = new() { SelectionMode = ListViewSelectionMode.Single };
        private readonly List<(TextBlock Key, TextBlock State)> labels = new();
        private readonly TextBox hotkey = new() { MaxLength = 48, MinWidth = 0 };
        private readonly CheckBox enabled = new() { Content = L.T("已启用"), MinWidth = 0 };
        private readonly CheckBox exact = new() { Content = L.T("精确匹配修饰键"), MinWidth = 0 };
        private readonly TextBlock message = Info("");
        private readonly Button capture;
        private PresetKeys draft;
        private bool updating, capturing, imported;
        private string Role => PresetKeys.Roles[Math.Max(0, list.SelectedIndex)];
        private PresetBinding Selected => draft.Presets[Role];

        internal PresetEditor(MainWindow window)
        {
            owner = window;
            foreach (var role in PresetKeys.Roles)
            {
                var key = Info("");
                var state = Info("");
                var line = Line(Info(PresetKeys.Label(role)), key, state);
                line.ColumnDefinitions[2].Width = new GridLength(68);
                list.Items.Add(new ListViewItem { Content = line, HorizontalContentAlignment = HorizontalAlignment.Stretch });
                labels.Add((key, state));
            }
            list.SelectionChanged += (_, _) =>
            {
                if (updating || draft == null) return;
                if (list.SelectedIndex < 0) list.SelectedIndex = 0;
                else LoadSelected();
            };
            hotkey.TextChanging += (_, _) => Changed();
            enabled.Checked += (_, _) => Changed();
            enabled.Unchecked += (_, _) => Changed();
            exact.Checked += (_, _) => Changed();
            exact.Unchecked += (_, _) => Changed();

            capture = Command("录入按键", Capture);
            var reset = Command("恢复本项", () =>
            {
                draft.Presets[Role] = PresetKeys.Defaults().Presets[Role];
                LoadSelected();
            });
            var restore = Command("恢复全部按键", () =>
            {
                draft.Presets = PresetKeys.Defaults().Presets;
                LoadSelected();
            });
            var import = Command("导入按键和时序", () => PickFile(true));
            var export = Command("导出按键和时序", () => PickFile(false));
            var body = new StackPanel { Spacing = 6 };
            body.Children.Add(Info(L.T("按键由所有配置共用。急停和录制点位在暂停时也有效。")));
            body.Children.Add(list);
            var edit = Line(hotkey, capture);
            edit.ColumnDefinitions[1].Width = GridLength.Auto;
            body.Children.Add(edit);
            body.Children.Add(Line(enabled, exact));
            body.Children.Add(Line(reset, restore));
            body.Children.Add(Line(import, export));
            body.Children.Add(message);
            dialog = new ContentDialog
            {
                Title = L.T("预设按键"), Language = L.Language, XamlRoot = owner.Root.XamlRoot,
                PrimaryButtonText = L.T("确认并应用"), CloseButtonText = L.T("取消"),
                Content = new ScrollViewer { Content = body }
            };
            dialog.PrimaryButtonClick += Apply;
        }

        private void LoadSelected()
        {
            updating = true;
            CancelCapture();
            enabled.IsEnabled = Role != "global_stop";
            enabled.IsChecked = Selected.Enabled;
            hotkey.Header = PresetKeys.Label(Role);
            string text = Selected.Hotkey ?? "";
            exact.IsChecked = text.StartsWith('=');
            hotkey.Text = exact.IsChecked == true ? text[1..] : text;
            updating = false;
            Changed();
        }

        private void Changed()
        {
            if (updating || draft == null || list.SelectedIndex < 0) return;
            string input = hotkey.Text.Trim();
            Selected.Hotkey = input == "" ? null : (exact.IsChecked == true ? "=" : "") + input;
            Selected.Enabled = enabled.IsChecked == true;
            for (int i = 0; i < labels.Count; i++)
            {
                var item = draft.Presets[PresetKeys.Roles[i]];
                labels[i].Key.Text = item.Hotkey ?? "—";
                labels[i].State.Text = L.T(item.Enabled ? "已启用" : "已停用");
            }
            try
            {
                draft.Validate();
                message.Text = imported ? L.T("应用后将更新当前配置的 BAauto 时序。") : Role switch
                {
                    "record" => L.T("在目标窗口按快捷键，15 秒内单击左键，坐标写入选中行。"),
                    "global_stop" => L.T("支持 Ctrl、Shift、Alt、Win 组合键。F6、F8、F12 保留。"),
                    "pause" => "Esc",
                    "frame_fast" or "frame_slow" => "Esc → Esc",
                    "auto" => "A", "speed" => "S",
                    "click_spam" => L.T("按住重复点击鼠标左键。"),
                    _ when Role.StartsWith("skill_") => L.F("单次点按 {0}", Role[^1]),
                    _ when Role.StartsWith("spam_") => L.F("按住重复 {0} → 左键", Role[^1]),
                    _ => L.F("Esc → {0} → 左键 → Esc", Role[^1])
                };
            }
            catch (ArgumentException ex) { message.Text = ex.Message; }
        }

        private void Capture()
        {
            if (capturing) { CancelCapture(); return; }
            try
            {
                owner.worker?.CapturePreset();
                capturing = true;
                capture.Content = L.T("取消");
                message.Text = L.T("请按键或单击鼠标侧键、中键、右键。Esc 取消，退格清除。");
            }
            catch (Exception ex) { message.Text = ex.Message; }
        }

        internal void EndCapture()
        {
            if (!capturing) return;
            capturing = false;
            capture.Content = L.T("录入按键");
            Changed();
        }

        private void CancelCapture()
        {
            if (capturing) owner.worker?.Stop(WorkerReason.Requested);
            EndCapture();
        }

        internal void Receive(int vk, int mods)
        {
            if (!capturing) return;
            EndCapture();
            if (vk == 27) return;
            if (vk == 8)
            {
                if (Role != "global_stop") { hotkey.Text = ""; enabled.IsChecked = false; }
                return;
            }
            hotkey.Text = PresetChord.Format(vk | (mods << 8));
            enabled.IsChecked = true;
            Changed();
        }

        private async void PickFile(bool import)
        {
            CancelCapture();
            try
            {
                if (import)
                {
                    var picker = new FileOpenPicker(owner.AppWindow.Id);
                    picker.FileTypeFilter.Add(".json");
                    var file = await picker.PickSingleFileAsync();
                    if (file == null) return;
                    draft = PresetKeys.Read(file.Path);
                    imported = true;
                    LoadSelected();
                }
                else
                {
                    draft.Validate();
                    var picker = new FileSavePicker(owner.AppWindow.Id) { SuggestedFileName = "baauto-keys" };
                    picker.FileTypeChoices.Add(L.T("JSON 配置"), new[] { ".json" });
                    var file = await picker.PickSaveFileAsync();
                    if (file == null) return;
                    draft.Save(file.Path, imported ? null : owner.battle ?? new BattleSettings());
                    message.Text = L.T("配置已导出。");
                }
            }
            catch (Exception ex) { message.Text = ex.Message; }
        }

        private void Apply(ContentDialog sender, ContentDialogButtonClickEventArgs args)
        {
            CancelCapture();
            try
            {
                draft.Validate();
                var settings = imported ? draft.ReadTiming(owner.battle) : null;
                Directory.CreateDirectory(Path.GetDirectoryName(PresetPath));
                draft.Save(PresetPath);
                owner.worker?.SetPresets(draft);
                owner.presets = draft;
                if (settings != null)
                {
                    owner.battle = settings;
                    owner.MarkDirty();
                    owner.RefreshBattleSummary();
                }
                owner.RefreshPresets();
                owner.Status.Text = L.T("预设按键已保存。");
            }
            catch (Exception ex) { args.Cancel = true; message.Text = ex.Message; }
        }

        internal async Task Show()
        {
            draft = owner.presets.Copy();
            imported = false;
            list.Height = Math.Clamp(owner.Root.ActualHeight - 505, 140, 340);
            updating = true;
            list.SelectedIndex = 0;
            updating = false;
            LoadSelected();
            list.ScrollIntoView(list.Items[0]);
            owner.ObserveSettings(dialog);
            try { await dialog.ShowAsync(); }
            finally { CancelCapture(); draft = null; }
        }
    }
}
