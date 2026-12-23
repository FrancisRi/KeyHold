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
        void Send(int kind, WorkerReason reason = WorkerReason.None, int x = 0, int y = 0, int key = 0, int ticket = 0)
        {
            var e = KeyboardWorker.Decode(new WorkerNativeEvent {
                Kind = kind, Reason = (int)reason, X = x, Y = y, Key = key, Ticket = ticket
            });
            Call(main, "HandleWorkerEvent", e, new FeedbackBatch(), null);
        }
        void Record(int x, int y, int request = 0)
        {
            Send(3, WorkerReason.RecordReady);
            Check(Field<Label>(main, "runState").Text == L.T("●  录制中"), "ready state visible");
            Send(3, WorkerReason.Point);
            Send(8, x: x, y: y, ticket: request);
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
        Bind(81);
        var row = grid.Rows[0];
        Check((string)row.Cells["key"].Value == "Q" && (bool)row.Cells["enabled"].Value &&
            (int)row.Cells["x"].Value == -135 && (int)row.Cells["y"].Value == 220 && points.Items.Count == 1,
            "staged candidate and a free key commit together");
        grid.CurrentCell = grid.Rows[1].Cells["number"];
        Bind(81);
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
        Point? action = null;
        typeof(MainForm).GetField("actionPoint", BindingFlags.Instance | BindingFlags.NonPublic)
            .SetValue(main, new Action<int, int>((x,y) => action = new Point(x,y)));
        Send(3, WorkerReason.Point);
        Send(5, x: 33, y: 44);
        Check(action == new Point(33,44) && points.Items.Count == 0, "explicit action capture bypasses candidates");
        grid.CurrentCell = grid.Rows[0].Cells["number"];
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
            form.DrawToBitmap(bitmap, new Rectangle(Point.Empty, form.Size));
            bitmap.Save(Path.ChangeExtension(args[0], suffix + ".png"), System.Drawing.Imaging.ImageFormat.Png);
        }
        Snapshot(main, "battle");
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
            Check(int.Parse(Input(dialog, "右 X").Text) > int.Parse(Input(dialog, "左 X").Text), "monitor estimate");
            Snapshot(dialog, "calibration");
        });
        Check(!Read().Battle.Calibrated, "cancelled calibration discarded");
        Open("手牌校准", dialog =>
        {
            Children(dialog).OfType<Button>().Single(b => b.Text == L.T("连续取两角 · F6")).PerformClick();
            foreach (var point in new[] { new Point(-590, 610), new Point(-200, 720) })
            {
                var receive = Field<Action<int,int>>(main, "actionPoint");
                typeof(MainForm).GetField("actionPoint", BindingFlags.Instance | BindingFlags.NonPublic).SetValue(main, null);
                receive(point.X, point.Y);
            }
            Confirm(dialog);
        });
        Check(Read().Battle.Left == -590 && Read().Battle.Right == -200 && Read().Battle.RefreshHz == 120 &&
            Field<Action<int,int>>(main, "actionPoint") == null, "two-point capture preserves timing and clears callback");
        var defaults = new Profile();
        defaults.Macros.Add(new Macro { Key = "W" });
        Call(main, "LoadProfile", defaults, null);
        Check(Field<Label>(main, "summary").Text.Contains("1 (W)"), "preset collision warning");
        Open("预设按键", dialog =>
        {
            var list = Field<DataGridView>(dialog, "list");
            Check(list.Rows.Count == 23 && (string)list.Rows[0].Cells["key"].Value == "Ctrl+F9", "all defaults visible");
            Snapshot(dialog, "presets");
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
            Call(dialog, "Receive", 81, 4);
            Confirm(dialog);
        });
        Check(Field<PresetKeys>(main, "presets").Id("skill_1") == 0x451 &&
            !Field<Label>(main, "summary").Text.Contains("1 (W)") && !Field<bool>(main, "dirty"),
            "preset capture frees original key without dirtying profile");
    }
}
