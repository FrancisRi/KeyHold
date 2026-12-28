using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Windows.Forms;
using KeyHoldMacro;

internal static partial class UiTests
{
    private static IEnumerable<Control> Children(Control parent)
    {
        foreach (Control child in parent.Controls)
        {
            yield return child;
            foreach (var item in Children(child)) yield return item;
        }
    }

    private static void CheckSettingsFields(Form dialog, int expected)
    {
        var window = (SettingsForm)dialog;
        var fields = Children(window).OfType<TextBox>().Where(t => t.Visible).ToArray();
        Check(fields.Length == expected, "visible settings input count");
        bool original = window.Palette.Dark;
        foreach (bool dark in new[] { true, false })
        {
            window.PreviewTheme(dark);
            window.Refresh();
            foreach (var box in fields)
            {
                var frame = box.Parent as FluentTextField;
                Check(frame != null && box.BorderStyle == BorderStyle.None, "no native settings border: " + box.AccessibleName);
                Check(frame.Parent.ClientRectangle.Contains(frame.Bounds) && frame.ClientRectangle.Contains(box.Bounds),
                    "input fits its cell: " + box.AccessibleName + " " + frame.Bounds + " in " + frame.Parent.ClientRectangle);
                Check(box.ForeColor == (box.ReadOnly ? window.Palette.Muted : window.Palette.Text),
                    "settings text follows theme: " + box.AccessibleName);
            }
            var first = fields.First(t => !t.ReadOnly);
            Check(first.Focus(), "settings input keeps keyboard focus");
            var border = first.Parent;
            using var pixels = new Bitmap(border.Width, border.Height);
            border.DrawToBitmap(pixels, border.ClientRectangle);
            int x = border.Width / 2;
            var edge = pixels.GetPixel(x, 0);
            Check(edge.B > edge.R + 35, "focused field uses blue accent");
            Check(pixels.GetPixel(x, 2).ToArgb() == window.Palette.Surface.ToArgb(),
                "only a thin stroke surrounds the input");
        }
        window.PreviewTheme(original);
    }

    private static void TestRecording(MainForm main, Action<Form, string> snapshot)
    {
        var grid = Field<DataGridView>(main, "grid");
        var points = Field<ComboBox>(main, "candidates");
        var apply = Field<Button>(main, "applyPoint");
        var recordRow = Field<Button>(main, "recordRow");
        var remove = Field<Button>(main, "removePoint");
        ContextMenuStrip MenuFor(int row) => (ContextMenuStrip)typeof(MainForm)
            .GetMethod("CreateCandidateMenu", BindingFlags.NonPublic | BindingFlags.Instance)
            .Invoke(main, new object[] { grid.Rows[row] });
        void Send(int kind, WorkerReason reason = WorkerReason.None, int x = 0, int y = 0, int key = 0, int request = 0)
        {
            var e = KeyboardWorker.Decode(new WorkerNativeEvent {
                Kind = kind, Reason = (int)reason, X = x, Y = y, Key = key, Request = request
            });
            Call(main, "HandleWorkerEvent", e, new FeedbackBatch(), null);
        }
        void Record(int x, int y, int request = 0)
        {
            Send(3, WorkerReason.RecordReady);
            Check(Field<Label>(main, "runState").Text == L.T("●  录制中"), "ready state visible");
            Send(3, WorkerReason.Point);
            Send(8, x: x, y: y, request: request);
        }
        void Bind(int key)
        {
            apply.PerformClick();
            Send(3, WorkerReason.PointBinding);
            Check(!Field<Button>(main, "start").Enabled, "binding prevents countdown");
            Send(6, WorkerReason.PointBinding, key: key);
        }
        grid.CurrentCell = grid.Rows[0].Cells["number"];
        Record(-135, 220);
        Check(grid.CurrentRow.Cells["candidate"].ReadOnly && string.IsNullOrEmpty(grid.CurrentRow.Cells["candidate"].Value as string),
            "non-coordinate row hides candidate import");
        Check(!apply.Enabled && !recordRow.Enabled && remove.Enabled, "non-coordinate row cannot import a point");
        Call(main, "LoadProfile", new Profile(), null);
        Children(main).OfType<Button>().Single(b => b.Text == L.T("＋ 录制")).PerformClick();
        Record(550, 245);
        Check(points.Items.Count == 2 && points.SelectedIndex == 1 && apply.Enabled &&
            !Field<bool>(main, "dirty") && (int)grid.Rows[0].Cells["x"].Value == 0, "recording stages candidates without touching rows");
        points.SelectedIndex = 0;
        apply.PerformClick();
        Send(3, WorkerReason.PointBinding);
        Send(3, WorkerReason.CaptureCancelled);
        Check(points.Items.Count == 2 && !Field<bool>(main, "dirty") && apply.Enabled, "cancel leaves candidate and row intact");
        Bind(87);
        Check(points.Items.Count == 2 && !Field<bool>(main, "dirty"), "preset conflict keeps candidate");
        Bind(82);
        var row = grid.Rows[0];
        Check((string)row.Cells["key"].Value == "R" && (bool)row.Cells["enabled"].Value &&
            (int)row.Cells["x"].Value == -135 && (int)row.Cells["y"].Value == 220 && points.Items.Count == 1,
            "staged candidate and a free key commit together");
        grid.CurrentCell = grid.Rows[1].Cells["number"];
        Bind(82);
        Check(points.Items.Count == 1 && (int)grid.Rows[1].Cells["x"].Value == 0, "duplicate custom key keeps candidate");
        grid.CurrentCell = row.Cells["number"];
        row.Cells["mode"].Value = L.T("手牌定点");
        row.Cells["label"].Value = "card";
        row.Cells["enabled"].Value = false;
        snapshot(main, "recording");
        apply.PerformClick();
        Check((int)row.Cells["x"].Value == 550 && (int)row.Cells["y"].Value == 245 && points.Items.Count == 0 &&
            !(bool)row.Cells["enabled"].Value && (string)row.Cells["label"].Value == "card" &&
            (string)row.Cells["mode"].Value == L.T("手牌定点"), "apply preserves existing hand binding");
        recordRow.PerformClick();
        int ticket = Field<int>(main, "nextRequest");
        grid.CurrentCell = grid.Rows[1].Cells["number"];
        Record(14, -35, ticket);
        Check(ticket != 0 && (int)row.Cells["x"].Value == 14 && (int)row.Cells["y"].Value == -35 && points.Items.Count == 0,
            "record to row uses original selection");
        recordRow.PerformClick();
        ticket = Field<int>(main, "nextRequest");
        Call(main, "LoadProfile", new Profile(), null);
        Record(-100, 54, ticket);
        Check(!Field<bool>(main, "dirty") && points.Items.Count == 0, "stale result cannot modify a new profile");
        Record(123, 456);
        remove.PerformClick();
        Check(!apply.Enabled && !remove.Enabled && points.Items.Count == 0 && !Field<bool>(main, "dirty"), "remove last candidate");
        Send(3, WorkerReason.Point);
        Send(5, x: 78, y: -99);
        Send(3, WorkerReason.Point);
        Send(5, x: -221, y: 302);
        snapshot(main, "candidates");
        Check(points.Items.Count == 2 && !Field<bool>(main, "dirty") && (int)grid.CurrentRow.Cells["x"].Value == 0,
            "F6 collects successive candidates without overwriting the highlighted row");
        using (var menu = MenuFor(2))
        {
            Check(menu.Items.Count == 2 && menu.Items[0].Text.Contains("78, -99"), "row menu includes all candidate coordinates");
            menu.Items[0].PerformClick();
        }
        Send(3, WorkerReason.PointBinding);
        Send(6, WorkerReason.PointBinding, key: 88);
        var target = grid.Rows[2];
        Check((int)target.Cells["x"].Value == 78 && (int)target.Cells["y"].Value == -99 &&
            (string)target.Cells["key"].Value == "X" && points.Items.Count == 1, "inline menu imports chosen candidate into its own empty row");
        using (var menu = MenuFor(2)) menu.Items[0].PerformClick();
        Check((int)target.Cells["x"].Value == -221 && (string)target.Cells["key"].Value == "X" &&
            points.Items.Count == 0, "inline menu updates an existing row without rebinding");
        var client = new ClientArea { Left = -500, Top = 100, Width = 801, Height = 401 };
        var sample = KeyboardWorker.Decode(new WorkerNativeEvent { Kind = 5, X = -300, Y = 300, Client = client });
        Call(main, "HandleWorkerEvent", sample, new FeedbackBatch(), null);
        using (var menu = MenuFor(2)) menu.Items[0].PerformClick();
        Check((string)target.Cells["x"].Value == "25%" && (string)target.Cells["y"].Value == "50%" &&
            Field<ClientArea>(main, "lastCapturedClient").Left == -500, "candidate imports captured percentages");
        Point? action = null;
        typeof(MainForm).GetField("actionPoint", BindingFlags.Instance | BindingFlags.NonPublic)
            .SetValue(main, new Action<GamePoint>(p => action = new Point(p.X,p.Y)));
        Send(3, WorkerReason.Point);
        Send(5, x: 33, y: 44);
        Check(action == new Point(33,44) && points.Items.Count == 0, "explicit action capture bypasses candidates");
        grid.CurrentCell = grid.Rows[0].Cells["number"];

        Call(main, "LoadProfile", new Profile(), null);
        recordRow.PerformClick();
        Record(133, 234, Field<int>(main, "nextRequest"));
        Check(points.Items.Count == 1 && !Field<bool>(main, "dirty") && (int)row.Cells["x"].Value == 0,
            "record to blank row stages a candidate until a key is bound");
        Bind(82);
        var stored = (Profile)typeof(MainForm).GetMethod("GetProfile", BindingFlags.Instance | BindingFlags.NonPublic)
            .Invoke(main, null);
        var saved = ProfileStore.Deserialize(ProfileStore.Serialize(stored)).Macros.Single();
        Check(saved.Key == "R" && saved.X == 133 && saved.Y == 234 && points.Items.Count == 0,
            "binding a staged point survives save and reload");

        recordRow.PerformClick();
        Call(main, "LoadRow", 0, new Macro { Key = "H", X = 871, Y = 111 });
        Record(10, 20, Field<int>(main, "nextRequest"));
        Check((int)row.Cells["x"].Value == 871 && points.Items.Count == 1,
            "replaced row cannot receive an old point");
        remove.PerformClick();
        recordRow.PerformClick();
        row.Cells["x"].Value = 888;
        Record(11, 12, Field<int>(main, "nextRequest"));
        Check((int)row.Cells["x"].Value == 888 && points.Items.Count == 1,
            "edited row keeps its coordinates");
        remove.PerformClick();

        var other = new Profile { Name = "Second" };
        other.Macros.Add(new Macro { Key = "B", Enabled = false });
        Call(main, "BeginRowCapture");
        Call(main, "LoadProfile", other, null);
        Send(6, key: 67);
        Check((string)row.Cells["key"].Value == "B" && !(bool)row.Cells["enabled"].Value &&
            !Field<bool>(main, "dirty"), "late key cannot edit or enable a different profile");
        Call(main, "BeginRowCapture");
        grid.CurrentCell = grid.Rows[1].Cells["number"];
        Send(6, key: 67);
        Check((string)row.Cells["key"].Value == "B", "changing selection cancels single-key capture");
        grid.CurrentCell = row.Cells["number"];
        Call(main, "BeginRowCapture");
        Send(3, WorkerReason.CaptureCancelled);
        Send(6, key: 67);
        Check((string)row.Cells["key"].Value == "B", "timeout rejects a late key");
        Call(main, "BeginRowCapture");
        Send(3, WorkerReason.KeyCapture);
        Send(6, key: 67);
        Send(6, key: 68);
        Check((string)row.Cells["key"].Value == "C" && (bool)row.Cells["enabled"].Value,
            "single-key capture accepts exactly one result");

        var timer = Field<System.Windows.Forms.Timer>(main, "countdownTimer");
        timer.Interval = 9000;
        timer.Start();
        row.Cells["x"].Value = 812;
        Check(!timer.Enabled, "editing coordinates cancels countdown");
        timer.Start();
        Field<CheckBox>(main, "suppress").Checked = !Field<CheckBox>(main, "suppress").Checked;
        Check(!timer.Enabled, "changing interception cancels countdown");
        timer.Start();
        Call(main, "LoadProfile", new Profile(), null);
        Check(!timer.Enabled, "loading another profile cancels countdown");
    }

    private static void TestBattleWindows(MainForm main, string[] args)
    {
        var grid = Field<DataGridView>(main, "grid");
        Profile Read() => (Profile)typeof(MainForm).GetMethod("GetProfile", BindingFlags.Instance | BindingFlags.NonPublic)
            .Invoke(main, null);
        var sample = ProfileStore.Read(Path.Combine(AppContext.BaseDirectory, "battle.json"));
        Call(main, "LoadProfile", sample, null);
        Check(ProfileStore.Serialize(Read()) == ProfileStore.Serialize(sample), "battle example roundtrips through the production grid");
        Check(grid.Rows[0].Cells["x"].ReadOnly && !grid.Rows[0].Cells["skill"].ReadOnly &&
            grid.Rows[9].Cells["skill"].ReadOnly, "battle mode controls editable cells");
        grid.Rows[0].Cells["x"].Value = "";
        Check(Read().Macros[0].X == 0, "non-coordinate actions ignore empty coordinate fields");
        Call(main, "LoadProfile", sample, null);
        bool NeedsReview() => (bool)typeof(MainForm).GetMethod("NeedsConfirmation", BindingFlags.Instance | BindingFlags.NonPublic)
            .Invoke(main, null);
        Check(NeedsReview(), "fast play requires timing confirmation");

        void Snapshot(Form form, string suffix)
        {
            if (args.Length == 0) return;
            using var bitmap = new Bitmap(form.Width, form.Height);
            var settings = form as SettingsForm;
            bool dark = settings?.Palette.Dark ?? false;
            if (dark)
            {
                settings.PreviewTheme(false);
                settings.Refresh();
            }
            form.DrawToBitmap(bitmap, new Rectangle(Point.Empty, form.Size));
            bitmap.Save(Path.ChangeExtension(args[0], suffix + ".png"), System.Drawing.Imaging.ImageFormat.Png);
            if (settings != null)
            {
                settings.PreviewTheme(true);
                settings.Refresh();
                settings.DrawToBitmap(bitmap, new Rectangle(Point.Empty, form.Size));
                bitmap.Save(Path.ChangeExtension(args[0], suffix + "-dark.png"), System.Drawing.Imaging.ImageFormat.Png);
                settings.PreviewTheme(dark);
            }
        }
        Snapshot(main, "battle");
        Call(main, "SetRunning", true);
        var conflict = KeyboardWorker.Decode(new WorkerNativeEvent {
            Kind = 4, Reason = (int)WorkerReason.PhysicalKey, Key = 50
        });
        object[] conflictArgs = { conflict, new FeedbackBatch(), null };
        Call(main, "HandleWorkerEvent", conflictArgs);
        Check(conflictArgs[2] == null && Field<Label>(main, "status").Text == conflict.Text &&
            Field<Label>(main, "runState").Text == L.T("●  已暂停"),
            "legacy worker reason 22 never queues a modal warning");
        TestRecording(main, Snapshot);
        Call(main, "LoadProfile", sample, null);
        var actions = Children(main).OfType<Button>().ToArray();
        void Open(string label, Action<Form> test)
        {
            var button = actions.Single(b => b.Text == L.T(label));
            Exception failure = null;
            bool opened = false;
            var clock = Stopwatch.StartNew();
            using var timer = new Timer { Interval = 10 };
            timer.Tick += (_, _) =>
            {
                var dialog = Application.OpenForms.OfType<SettingsForm>().FirstOrDefault(f => f.Visible);
                if (dialog == null) return;
                timer.Stop();
                opened = true;
                try
                {
                    dialog.Update();
                    Console.WriteLine("{0} {1} ms", dialog.Text, clock.ElapsedMilliseconds);
                    CheckCommands(dialog);
                    test(dialog);
                }
                catch (Exception ex) { failure = ex; }
                finally { if (dialog.DialogResult == DialogResult.None) dialog.DialogResult = DialogResult.Cancel; }
            };
            timer.Start();
            button.PerformClick();
            if (failure != null) throw failure;
            Check(opened && !Field<bool>(main, "settingsOpen"), "modal closes and returns to paused window");
        }

        TextBox Input(Form dialog, string label) => Children(dialog).OfType<TextBox>().Single(x => x.AccessibleName == L.T(label));
        void Confirm(Form dialog) => ((Button)dialog.AcceptButton).PerformClick();
        Open("启动前确认 · 时序", dialog =>
        {
            Snapshot(dialog, "timing");
            CheckSettingsFields(dialog, 21);
            var auto = Children(dialog).OfType<CheckBox>().Single(box => box.Text == L.T("自动应用推荐值"));
            var stage = Input(dialog, "选牌按住");
            Check(stage.ReadOnly && !stage.TabStop && stage.Enabled, "recommended timing stays readable and locked");
            auto.Checked = false;
            Check(!stage.ReadOnly && stage.TabStop && stage.ForeColor == ((SettingsForm)dialog).Palette.Text,
                "manual timing restores editable colors and tab order");
            Input(dialog, "屏幕刷新率 Hz").Text = "0";
            Confirm(dialog);
            Check(dialog.DialogResult == DialogResult.None, "invalid timing blocked");
        });
        Check(NeedsReview() && !Field<bool>(main, "dirty"), "cancelled timing stays unconfirmed and clean");
        Open("启动前确认 · 时序", dialog =>
        {
            var hz = Input(dialog, "屏幕刷新率 Hz");
            Check(hz.Text == "160", "discard invalid timing on reopen");
            hz.Text = "120";
            Confirm(dialog);
        });
        Check(!NeedsReview() && Read().Battle.KeyHoldMs == 9, "timing recalculation and apply");
        Open("手牌校准", dialog =>
        {
            Children(dialog).OfType<Button>().Single(b => b.Text == L.T("右侧预估")).PerformClick();
            Check(Input(dialog, "右 X").Text == "91%" && Input(dialog, "左 X").Text.EndsWith("%"), "client estimate");
            Snapshot(dialog, "calibration");
            CheckSettingsFields(dialog, 4);
        });
        Check(!Read().Battle.Calibrated, "cancelled calibration discarded");
        Open("手牌校准", dialog =>
        {
            Children(dialog).OfType<Button>().Single(b => b.Text == L.T("连续取两角 · F6")).PerformClick();
            foreach (var point in new[] { new Point(-590, 610), new Point(-200, 720) })
            {
                var receive = Field<Action<GamePoint>>(main, "actionPoint");
                typeof(MainForm).GetField("actionPoint", BindingFlags.Instance | BindingFlags.NonPublic).SetValue(main, null);
                var area = new ClientArea { Left = -600, Top = 500, Width = 501, Height = 251 };
                receive(new GamePoint(point.X, point.Y, area.Normalize(point.X, point.Y)));
            }
            Confirm(dialog);
        });
        Check(Read().Battle.ClientTopLeft.X == .02 && Read().Battle.ClientBottomRight.X == .8 && Read().Battle.RefreshHz == 120 &&
            Field<Action<GamePoint>>(main, "actionPoint") == null, "two-point capture preserves timing and clears callback");
        var defaults = new Profile();
        defaults.Macros.Add(new Macro { Key = "Q" });
        Call(main, "LoadProfile", defaults, null);
        Check(Field<Label>(main, "summary").Text.Contains("1 (Q)"), "preset collision warning");
        Open("预设按键", dialog =>
        {
            var list = Field<DataGridView>(dialog, "list");
            Check(list.Rows.Count == 23 && (string)list.Rows[0].Cells["key"].Value == "Ctrl+F9", "all defaults visible");
            SelectRole(dialog, "card_5");
            Input(dialog, "选牌到点击").Text = "0";
            Input(dialog, "点击到 Esc").Text = "0";
            Field<Button>(dialog, "resetTiming").PerformClick();
            Check(Input(dialog, "Esc 到选牌").Text == "10" && Input(dialog, "选牌到点击").Text == "7" &&
                Input(dialog, "点击到 Esc").Text == "7", "reset restores all three opening intervals");
            SelectRole(dialog, "spam_1");
            var individual = Field<CheckBox>(dialog, "individual");
            Input(dialog, "选牌到点击").Text = "0";
            Input(dialog, "点击到下一轮").Text = "0";
            individual.Checked = true;
            Check(!individual.Checked && !Field<BattleSettings>(dialog, "timing").HasOverride("spam_1"),
                "cannot hide invalid zero shared cycle behind an override");
            Input(dialog, "点击到下一轮").Text = "16";
            Field<CheckBox>(dialog, "individual").Checked = true;
            Check(individual.Checked, "repairing shared values allows individual timing");
            Input(dialog, "点击到下一轮").Text = "30";
            Snapshot(dialog, "presets");
            CheckSettingsFields(dialog, 3);
            SelectRole(dialog, "global_stop");
            Field<TextBox>(dialog, "hotkey").Text = "Ctrl+F10";
            Confirm(dialog);
            Check(dialog.DialogResult == DialogResult.None, "duplicate preset blocked");
        });
        Open("预设按键", dialog =>
        {
            var list = Field<DataGridView>(dialog, "list");
            Check(Field<TextBox>(dialog, "hotkey").Text == "Ctrl+F9", "cancelled preset discarded");
            list.CurrentCell = list.Rows[2].Cells["role"];
            Call(dialog, "BeginKeyCapture");
            Call(dialog, "Receive", 82, 4);
            Confirm(dialog);
        });
        Check(Field<PresetKeys>(main, "presets").Id("skill_1") == 0x452 &&
            !Field<Label>(main, "summary").Text.Contains("1 (Q)") && !Field<bool>(main, "dirty"),
            "preset capture frees original key without dirtying profile");
        Open("预设按键", dialog =>
        {
            var list = Field<DataGridView>(dialog, "list");
            foreach (string digit in new[] { "1", "2" })
            {
                int row = Array.IndexOf(PresetKeys.Roles, "spam_" + digit);
                list.CurrentCell = list.Rows[row].Cells["role"];
                Field<TextBox>(dialog, "hotkey").Text = digit == "1" ? "2" : "1";
            }
            Confirm(dialog);
        });
        var edited = Field<PresetKeys>(main, "presets");
        Check(edited.Id("spam_1") == 50 && edited.Id("spam_2") == 49,
            "preset dialog swaps two repeat keys in one edit");
        void SelectRole(Form dialog, string role)
        {
            var list = Field<DataGridView>(dialog, "list");
            list.CurrentCell = list.Rows[Array.IndexOf(PresetKeys.Roles, role)].Cells["role"];
        }
        Open("预设按键", dialog =>
        {
            SelectRole(dialog, "spam_1");
            Input(dialog, "点击到下一轮").Text = "0";
            Confirm(dialog);
            Check(dialog.DialogResult == DialogResult.None, "reject zero-length repeat in preset editor");
            Input(dialog, "点击到下一轮").Text = "24";
            SelectRole(dialog, "spam_2");
            Check(Input(dialog, "点击到下一轮").Text == "24", "shared timing shown in another skill");
            SelectRole(dialog, "spam_1");
            Field<CheckBox>(dialog, "individual").Checked = true;
            Input(dialog, "选牌到点击").Text = "7";
            Input(dialog, "点击到下一轮").Text = "30";
            Check(Field<Label>(dialog, "sequence").Text.Contains("37 ms"), "live combined delay");
            Snapshot(dialog, "preset-gaps");
            SelectRole(dialog, "card_3");
            Input(dialog, "点击到 Esc").Text = "19";
            Confirm(dialog);
        });
        var saved = Read().Battle;
        Check(saved.Intervals("spam_1").SequenceEqual(new[] { 7, 30 }) && saved.RepeatCycleMs == 24 &&
            saved.OpenEscMs == 19 && Field<bool>(main, "dirty"), "timing changes mark current profile dirty");
        Open("预设按键", dialog =>
        {
            SelectRole(dialog, "spam_1");
            var custom = Field<CheckBox>(dialog, "individual");
            Check(custom.Checked && Input(dialog, "选牌到点击").Text == "7", "reopen custom timing");
            custom.Checked = false;
            Check(Input(dialog, "点击到下一轮").Text == "24", "turn off override to follow group");
            Field<Button>(dialog, "resetTiming").PerformClick();
            Check(Input(dialog, "点击到下一轮").Text == "16", "reset just this timing group");
        });
        Check(Read().Battle.Intervals("spam_1")[1] == 30 && Read().Battle.RepeatCycleMs == 24,
            "cancel discards reset and override changes");
    }
}
