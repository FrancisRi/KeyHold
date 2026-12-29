using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Windows.Forms;

namespace KeyHoldMacro;

internal sealed partial class MainForm
{
    private static readonly string PresetPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "KeyHoldMacro", "keys", "预设按键.json");
    private PresetKeys presets = PresetKeys.Defaults();
    private PresetEditor presetEditor;

    private void LoadPresetFile(string path)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            try { presets = PresetKeys.Read(path); }
            catch (FileNotFoundException) { presets.Save(path); }
            presetsUnavailable = false;
        }
        catch (Exception ex)
        {
            presetsUnavailable = true;
            status.Text = L.T("预设加载失败。请打开“预设按键”，核对并确认应用后再启用。") + ex.Message;
            status.ForeColor = Palette.Danger;
        }
    }

    private void EditPresets()
    {
        if (settingsOpen || editing != null) return;
        EmergencyStop(false);
        settingsOpen = true;
        try
        {
            using var dialog = new PresetEditor(this);
            presetEditor = dialog;
            dialog.ShowDialog(this);
        }
        finally
        {
            presetEditor = null;
            settingsOpen = false;
        }
    }

    private sealed class PresetEditor : SettingsForm
    {
        private readonly MainForm owner;
        private readonly DataGridView list = new FluentGrid
        {
            Dock = DockStyle.Fill, AllowUserToAddRows = false, AllowUserToDeleteRows = false,
            AllowUserToResizeRows = false, MultiSelect = false, ReadOnly = true, RowHeadersVisible = false,
            SelectionMode = DataGridViewSelectionMode.FullRowSelect, AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill
        };
        private readonly TextBox hotkey = new() { MaxLength = 48 };
        private readonly CheckBox enabled = new FluentToggle { Text = L.T("已启用") };
        private readonly CheckBox exact = new FluentToggle { Text = L.T("精确匹配修饰键") };
        private readonly Button capture;
        private readonly CheckBox individual = new FluentToggle { Text = L.T("仅本项独立时序") };
        private readonly Label[] captions = { Info(""), Info(""), Info("") };
        private readonly TextBox[] gaps = Enumerable.Range(0, 3).Select(_ => new TextBox { MaxLength = 6 }).ToArray();
        private readonly Label instant = Info("");
        private readonly Label sequence = Info("");
        private readonly Button resetTiming;
        private BattleSettings timing;
        private PresetKeys draft;
        private bool updating, capturing, imported;
        private string Role => PresetKeys.Roles[list.CurrentCell?.RowIndex ?? 0];
        private PresetBinding Selected => draft.Presets[Role];

        internal PresetEditor(MainForm window) : base("预设按键", 706)
        {
            owner = window;
            draft = owner.presets.Copy();
            timing = owner.battle?.Copy() ?? new BattleSettings();
            FluentUi.ConfigureGrid(list);
            list.Columns.Add("role", L.T("功能"));
            list.Columns.Add("key", L.T("触发按键"));
            list.Columns.Add("time", L.T("动作间隔 (ms)"));
            list.Columns.Add("enabled", L.T("启用"));
            foreach (DataGridViewColumn column in list.Columns) column.SortMode = DataGridViewColumnSortMode.NotSortable;
            list.Columns["enabled"].FillWeight = 45;
            foreach (string role in PresetKeys.Roles) list.Rows.Add(PresetKeys.Label(role));
            hotkey.TextChanged += (_, _) => Changed();
            enabled.CheckedChanged += (_, _) => Changed();
            exact.CheckedChanged += (_, _) => Changed();
            capture = Command("录入按键", BeginKeyCapture);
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
            resetTiming = Command("恢复默认间隔", () =>
            {
                timing.SetIntervals(Role, new BattleSettings().Intervals(Role), individual.Checked);
                LoadSelected();
            });
            individual.CheckedChanged += (_, _) =>
            {
                if (updating) return;
                if (individual.Checked)
                {
                    var shared = timing.Intervals(Role);
                    if (shared.Any(ms => ms < 0) || (Role.StartsWith("spam_") && shared.All(ms => ms == 0)))
                    {
                        updating = true;
                        individual.Checked = false;
                        updating = false;
                        Message.Text = L.T("请先修正共用间隔，再切换到独立时序。");
                        return;
                    }
                    timing.SetIntervals(Role, shared, true);
                }
                else timing.UseSharedIntervals(Role);
                LoadSelected();
            };
            AddRow(40, Info(L.T("按键全局共用。间隔属于当前配置，应用后请保存配置。* 表示独立时序。")));
            AddRow(268, list);
            AddRow(46, Framed(hotkey), capture);
            AddRow(44, enabled, exact, individual);
            var panel = new FluentTableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 3, RowCount = 2 };
            panel.RowStyles.Add(new RowStyle(SizeType.Absolute, 23));
            panel.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            for (int i = 0; i < gaps.Length; i++)
            {
                panel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F / gaps.Length));
                panel.Controls.Add(captions[i], i, 0);
                panel.Controls.Add(Framed(gaps[i]), i, 1);
                gaps[i].TextChanged += (_, _) => EditGaps();
            }
            var details = new Panel { Dock = DockStyle.Fill, Margin = Padding.Empty };
            details.Controls.Add(panel);
            details.Controls.Add(instant);
            AddRow(63, details);
            AddRow(34, sequence);
            AddRow(44, reset, restore, resetTiming);
            AddRow(44, import, export);
            list.CurrentCellChanged += (_, _) => { if (!updating && list.CurrentCell != null) LoadSelected(); };
            FormClosing += (_, _) => CancelCapture();
            LoadSelected();
            FinishLayout();
        }

        private void LoadSelected()
        {
            updating = true;
            CancelCapture();
            enabled.Enabled = Role != "global_stop";
            enabled.Checked = Selected.Enabled;
            hotkey.AccessibleName = PresetKeys.Label(Role);
            string text = Selected.Hotkey ?? "";
            exact.Checked = text.StartsWith("=", StringComparison.Ordinal);
            hotkey.Text = exact.Checked ? text.Substring(1) : text;
            individual.Visible = BattleSettings.CanOverride(Role);
            individual.Checked = timing.HasOverride(Role);
            var values = timing.Intervals(Role);
            instant.Visible = values.Length == 0;
            if (values.Length == 0)
            {
                instant.BringToFront();
                instant.Text = Role switch
                {
                    "global_stop" => L.T("按下立即停止所有宏，释放程序按住的键和鼠标。暂停时也有效。"),
                    "record" => L.T("按一次记录当前光标位置，无需点击。"),
                    "pause" => L.F("单次点按 {0}", "Esc"),
                    "auto" => L.F("单次点按 {0}", "A"),
                    "speed" => L.F("单次点按 {0}", "S"),
                    _ => L.F("单次点按 {0}", Role[Role.Length - 1])
                };
            }
            resetTiming.Enabled = values.Length != 0;
            string[] labels = Role switch
            {
                "frame_fast" => new[] { "快 · Esc 间隔" },
                "frame_slow" => new[] { "慢 · Esc 间隔" },
                "click_spam" => new[] { "鼠标连点间隔" },
                _ when Role.StartsWith("spam_") => new[] { "选牌到点击", "点击到下一轮" },
                _ when Role.StartsWith("card_") => new[] { "Esc 到选牌", "选牌到点击", "点击到 Esc" },
                _ => Array.Empty<string>()
            };
            for (int i = 0; i < gaps.Length; i++)
            {
                gaps[i].Parent.Visible = captions[i].Visible = i < values.Length;
                gaps[i].AccessibleName = i < labels.Length ? L.T(labels[i]) : "";
                captions[i].Text = gaps[i].AccessibleName + " (ms)";
                gaps[i].Text = i < values.Length && values[i] >= 0 ? values[i].ToString() : "";
            }
            updating = false;
            Changed();
        }

        private void EditGaps()
        {
            if (updating) return;
            var values = timing.Intervals(Role);
            for (int i = 0; i < values.Length; i++)
                values[i] = int.TryParse(gaps[i].Text, out int ms) && ms is >= 0 and <= 60000 ? ms : -1;
            timing.SetIntervals(Role, values, individual.Checked);
            Changed();
        }

        private string SequenceText()
        {
            var v = timing.Intervals(Role);
            if (v.Any(ms => ms < 0)) return L.T("动作间隔须为 0～60000 ms。");
            char key = Role[Role.Length - 1];
            return Role switch
            {
                "frame_fast" or "frame_slow" => $"Esc → {v[0]} ms → Esc",
                "click_spam" => L.F("左键 → {0} ms → 下一轮，松开停止", v[0]),
                _ when Role.StartsWith("spam_") =>
                    L.F("{0} → {1} ms → 左键 → {2} ms → 下一轮，共 {3} ms，松开停止", key, v[0], v[1], v[0] + v[1]),
                _ when Role.StartsWith("card_") =>
                    L.F("Esc → {0} ms → {1} → {2} ms → 左键 → {3} ms → Esc", v[0], key, v[1], v[2]),
                _ => L.T("本项没有可调的动作间隔。")
            };
        }

        private void Changed()
        {
            if (updating || draft == null || list.CurrentCell == null) return;
            string input = hotkey.Text.Trim();
            Selected.Hotkey = input == "" ? null : (exact.Checked ? "=" : "") + input;
            Selected.Enabled = enabled.Checked;
            for (int i = 0; i < list.Rows.Count; i++)
            {
                var item = draft.Presets[PresetKeys.Roles[i]];
                list.Rows[i].Cells["key"].Value = item.Hotkey ?? "—";
                list.Rows[i].Cells["enabled"].Value = L.T(item.Enabled ? "已启用" : "已停用");
                string role = PresetKeys.Roles[i];
                var values = timing.Intervals(role);
                list.Rows[i].Cells["time"].Value = values.Length == 0 ? "—" :
                    string.Join(" / ", values.Select(ms => ms < 0 ? "?" : ms.ToString())) +
                    (timing.HasOverride(role) ? " *" : "");
            }
            sequence.Text = SequenceText();
            try
            {
                draft.Validate();
                timing.Validate();
                Message.Text = imported ? L.T("应用后将更新当前配置的 BAauto 时序。") :
                    individual.Checked ? L.T("仅修改本项，取消勾选可恢复共用间隔。") :
                    BattleSettings.CanOverride(Role) ? L.T("同类动作共用间隔，勾选后可单独调整。") : Role switch
                {
                    "frame_fast" or "frame_slow" => L.T("按一次执行两次 Esc。"),
                    "click_spam" => L.T("按住重复点击鼠标左键。"),
                    _ => L.T("F6、F8、F12 为保留键。")
                };
            }
            catch (ArgumentException ex) { Message.Text = ex.Message; }
        }

        private void BeginKeyCapture()
        {
            if (capturing) { CancelCapture(); return; }
            try
            {
                owner.worker?.CapturePreset();
                capturing = true;
                capture.Text = L.T("取消");
                Message.Text = L.T("请按键或单击鼠标侧键、中键、右键。Esc 取消，退格清除。");
            }
            catch (Exception ex) { Message.Text = ex.Message; }
        }

        internal void EndCapture()
        {
            if (!capturing) return;
            capturing = false;
            capture.Text = L.T("录入按键");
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
                if (Role != "global_stop") { hotkey.Text = ""; enabled.Checked = false; }
                return;
            }
            hotkey.Text = PresetChord.Format(vk | (mods << 8));
            enabled.Checked = true;
            Changed();
        }

        private void PickFile(bool import)
        {
            CancelCapture();
            try
            {
                using FileDialog picker = import ? new OpenFileDialog() : new SaveFileDialog { FileName = "baauto-keys.json" };
                picker.Filter = L.T("JSON 配置 (*.json)|*.json");
                if (!import) { draft.Validate(); timing.Validate(); }
                if (picker.ShowDialog(this) != DialogResult.OK) return;
                if (import)
                {
                    var keys = PresetKeys.Read(picker.FileName);
                    timing = keys.ReadTiming(owner.battle);
                    draft = keys;
                    imported = true;
                    LoadSelected();
                }
                else
                {
                    draft.Save(picker.FileName, timing);
                    Message.Text = timing.PresetIntervals == null ? L.T("配置已导出。") :
                        L.T("已导出共用间隔。独立时序请随主配置导出。");
                }
            }
            catch (Exception ex) { Message.Text = ex.Message; }
        }

        protected override void Apply()
        {
            CancelCapture();
            try
            {
                draft.Validate();
                timing.Validate();
                bool changed = JsonSerializer.Serialize(timing) != JsonSerializer.Serialize(owner.battle ?? new BattleSettings());
                if (!owner.previewOnly)
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(PresetPath));
                    draft.Save(PresetPath);
                    owner.worker.SetPresets(draft);
                }
                owner.presets = draft;
                owner.presetsUnavailable = false;
                if (changed)
                {
                    owner.battle = timing;
                    owner.Changed(this, EventArgs.Empty);
                }
                owner.RefreshSummary();
                owner.status.Text = changed ? L.T("时序已应用，请保存当前配置。") : L.T("预设按键已保存。");
                base.Apply();
            }
            catch (Exception ex) { Message.Text = ex.Message; }
        }
    }
}
