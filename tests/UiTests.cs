using System;
using System.Drawing;
using System.Linq;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using MethodInvoker = System.Windows.Forms.MethodInvoker;
using KeyHoldMacro;

internal static partial class UiTests
{
    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)]
    private struct ComboInfo
    { public int Size; public NativeRect Item, Button; public int State; public IntPtr Combo, Edit, List; }
    [DllImport("user32.dll")]
    private static extern bool GetComboBoxInfo(IntPtr window, ref ComboInfo info);
    [DllImport("uxtheme.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr OpenThemeData(IntPtr window, string classes);
    [DllImport("uxtheme.dll")]
    private static extern int CloseThemeData(IntPtr theme);
    [DllImport("uxtheme.dll")]
    private static extern int DrawThemeBackground(IntPtr theme, IntPtr dc, int part, int state, ref NativeRect bounds, IntPtr clip);
    [DllImport("user32.dll")]
    private static extern IntPtr SendMessage(IntPtr window, int message, IntPtr wp, IntPtr lp);
    [DllImport("user32.dll")]
    private static extern bool GetUpdateRect(IntPtr window, IntPtr rect, bool erase);
    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern bool PostMessageW(IntPtr window, int message, IntPtr wp, IntPtr lp);
    private static int checks;
    private static void Check(bool value, string message)
    { if (!value) throw new Exception("FAIL: " + message); checks++; }
    private static T Field<T>(object target, string name)
    { return (T)target.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic).GetValue(target); }
    private static void Call(object target, string name, params object[] args)
    { target.GetType().GetMethod(name, BindingFlags.Instance | BindingFlags.NonPublic).Invoke(target, args); }
    private static void Render(Form form, string path)
    {
        form.ShowInTaskbar = false; form.StartPosition = FormStartPosition.Manual; form.Location = new Point(-3000, -3000);
        form.Show(); Application.DoEvents(); form.Refresh();
        using (Bitmap bitmap = new Bitmap(form.Width, form.Height))
        { form.DrawToBitmap(bitmap, new Rectangle(Point.Empty, form.Size)); bitmap.Save(path, System.Drawing.Imaging.ImageFormat.Png); }
    }

    private static void CheckHeadings(Control root)
    {
        foreach (Control child in root.Controls)
        {
            if (child is Label && child.Font.Size >= 20)
            {
                Check(child.Height >= child.PreferredSize.Height, "heading fits actual font/DPI: " + child.Text);
                Font original = child.Font;
                using (Font larger = new Font(original.FontFamily, original.Size * 1.2F, original.Style))
                {
                    child.Font = larger; child.Parent.PerformLayout(); root.PerformLayout();
                    Check(child.Height >= child.PreferredSize.Height, "heading grows when font metrics increase: " + child.Text);
                    child.Font = original;
                }
            }
            CheckHeadings(child);
        }
    }
    private static void CheckCommands(Control root)
    {
        foreach (Control child in root.Controls)
        {
            if (!child.Visible) continue;
            if (child is FluentButton)
            {
                Check(child.Width >= TextRenderer.MeasureText(child.Text, child.Font).Width,
                    "command text fits in " + L.Language + ": " + child.Text);
                Check(child.Right <= child.Parent.ClientSize.Width && child.Bottom <= child.Parent.ClientSize.Height,
                    "command stays inside its toolbar: " + child.Text);
            }
            CheckCommands(child);
        }
    }
    private static void CheckMinimumCommands(Form form)
    {
        CheckCommands(form);
        MainForm main = form as MainForm;
        if (main != null) CheckLanguageBounds(main);
        Size size = form.Size; form.Size = form.MinimumSize; Application.DoEvents();
        CheckCommands(form);
        if (main != null)
        {
            CheckLanguageBounds(main);
            var grid = Field<DataGridView>(main, "grid");
            Check(grid.DisplayedRowCount(false) >= 2, "mapping rows stay visible at minimum size");
        }
        form.Size = size; Application.DoEvents();
    }
    private static void CheckLanguageBounds(MainForm form)
    {
        foreach (string field in new string[] { "suppress", "sound" })
        {
            CheckBox toggle = Field<CheckBox>(form, field);
            Check(toggle.Width >= TextRenderer.MeasureText(toggle.Text, toggle.Font).Width + (int)(52 * toggle.DeviceDpi / 96F)
                && toggle.Parent.ClientRectangle.Contains(toggle.Bounds), "all settings toggle captions fit at minimum size: " + field);
        }
        Label gameLock = Field<Label>(form, "gameLock");
        Check(gameLock.Text.Contains("BlueArchive.exe") && gameLock.Parent.ClientRectangle.Contains(gameLock.Bounds),
            "fixed foreground restriction fits at minimum size");
        ComboBox picker = Field<ComboBox>(form, "language");
        Font original = picker.Font;
        using (Font larger = new Font(original.FontFamily, original.Size * 1.25F, original.Style))
        {
            foreach (Font font in new Font[] { original, larger })
            {
                picker.Font = font; form.PerformLayout(); Application.DoEvents();
                Rectangle bounds = picker.RectangleToScreen(picker.ClientRectangle);
                bool fits = true; string clipped = "";
                for (Control parent = picker.Parent; parent != null; parent = parent.Parent)
                {
                    bool contains = parent.RectangleToScreen(parent.ClientRectangle).Contains(bounds);
                    fits &= contains;
                    if (!contains) clipped += parent.GetType().Name + " " + parent.ClientRectangle + " / picker " + parent.RectangleToClient(bounds) + "; ";
                }
                Check(fits, "language picker fits all ancestor bounds at font " + font.Size + ": " + clipped);
            }
        }
        picker.Font = original; form.PerformLayout(); Application.DoEvents();
    }

    private static void ShowPreview(Form form)
    {
        form.ShowInTaskbar = false; form.StartPosition = FormStartPosition.Manual;
        form.Location = new Point(-3000, -3000); form.Show(); Application.DoEvents();
    }

    private static void CheckPixel(Control control, Point point, Color expected, string message)
    {
        using (Bitmap bitmap = new Bitmap(control.Width, control.Height))
        {
            control.DrawToBitmap(bitmap, control.ClientRectangle);
            Check(bitmap.GetPixel(point.X, point.Y).ToArgb() == expected.ToArgb(), message);
        }
    }

    private static void CheckThemes(MainForm main, DataGridView grid)
    {
        foreach (bool dark in new bool[] { true, false })
        {
            main.PreviewTheme(dark); main.Refresh(); Application.DoEvents();
            CheckButtonBackground(main);
            Rectangle cell = grid.GetCellDisplayRectangle(grid.Columns["enabled"].Index, 0, false);
            Point center = new Point(cell.Left + cell.Width / 2, cell.Top + cell.Height / 2);
            grid.Rows[0].Cells["enabled"].Value = false;
            CheckPixel(grid, center, main.Palette.Subtle, "unchecked macro box uses current theme rather than white");
            grid.Rows[0].Cells["enabled"].Value = true;
            CheckPixel(grid, new Point(center.X - 5, center.Y - 5), main.Palette.Accent, "enabled macro box uses current accent");
            foreach (Control child in grid.Controls)
                if (child is ScrollBar)
                {
                    CheckNativeScrollbar(child.Handle, dark, child is HScrollBar);
                    if (dark)
                    {
                        typeof(Control).GetMethod("RecreateHandle", BindingFlags.Instance | BindingFlags.NonPublic).Invoke(child, null);
                        CheckNativeScrollbar(child.Handle, dark, child is HScrollBar);
                    }
                }
            grid.CurrentCell = grid.Rows[0].Cells["key"]; grid.BeginEdit(true);
            ComboBox combo = (ComboBox)grid.EditingControl;
            Check(combo.DrawMode == DrawMode.OwnerDrawFixed, "actual grid dropdown editor uses themed item painting");
            CheckPixel(combo, new Point(combo.Width / 2, 4), main.Palette.Surface, "actual grid dropdown face follows theme");
            combo.DroppedDown = true; Application.DoEvents();
            ComboInfo info = new ComboInfo(); info.Size = Marshal.SizeOf(typeof(ComboInfo));
            Check(GetComboBoxInfo(combo.Handle, ref info) && info.List != IntPtr.Zero, "actual dropdown exposes its native list");
            CheckNativeScrollbar(info.List, dark, false);
            main.PreviewTheme(!dark);
            CheckNativeScrollbar(info.List, !dark, false);
            main.PreviewTheme(dark); combo.DroppedDown = false;
            combo.SelectedItem = "F"; grid.CommitEdit(DataGridViewDataErrorContexts.Commit); grid.EndEdit();
            Check(Convert.ToString(grid.Rows[0].Cells["key"].Value) == "F", "themed dropdown retains native selection and commit behavior");
            grid.FirstDisplayedScrollingRowIndex = grid.Rows.Count - 1;
            Check(grid.FirstDisplayedScrollingRowIndex > 0 && grid.Rows[grid.Rows.Count - 1].Displayed,
                "themed scrollbar reaches the last mapping row");
            grid.FirstDisplayedScrollingRowIndex = 0;
        }
    }

    private static void CheckRestorePainting(MainForm main, DataGridView grid)
    {
        Label cursor = Field<Label>(main, "cursor"); int changes = 0;
        cursor.TextChanged += delegate { changes++; };
        Rectangle desktop = new Rectangle(-1920, 0, 3840, 1080);
        Call(main, "UpdateCursor", -20, 100, desktop);
        Call(main, "UpdateCursor", -20, 100, desktop);
        Check(changes == 1, "unchanged cursor coordinates do not update the label");
        Call(main, "UpdateCursor", -20, 100, new Rectangle(-1920, 0, 4480, 1440));
        Check(changes == 2, "desktop changes update the label even when the cursor is stationary");
        foreach (bool dark in new bool[] { true, false })
        {
            main.PreviewTheme(dark);
            grid.CurrentCell = grid.Rows[0].Cells["key"]; grid.BeginEdit(true);
            ComboBox editor = (ComboBox)grid.EditingControl;
            editor.SelectedItem = "X"; grid.CommitEdit(DataGridViewDataErrorContexts.Commit); grid.EndEdit();
            Call(main, "SetRunning", true); main.WindowState = FormWindowState.Minimized;
            Application.DoEvents();
            main.WindowState = FormWindowState.Normal; Call(main, "SetRunning", false);
            Application.DoEvents();
            Check(Convert.ToString(grid.Rows[0].Cells["key"].Value) == "X", "key selection survives running and window restoration");
            ComboBox combo = Field<ComboBox>(main, "language");
            using (Bitmap bitmap = new Bitmap(combo.Width, combo.Height))
            using (Graphics g = Graphics.FromImage(bitmap))
            {
                g.Clear(Color.Magenta);
                IntPtr dc = g.GetHdc();
                try { SendMessage(combo.Handle, 0x14, dc, IntPtr.Zero); }
                finally { g.ReleaseHdc(dc); }
                Check(bitmap.GetPixel(combo.Width / 2, combo.Height / 2).ToArgb() == Color.Magenta.ToArgb(),
                    "combo erase never exposes an intermediate native background");
            }
            combo.Invalidate(); combo.Update();
            Check(!GetUpdateRect(combo.Handle, IntPtr.Zero, false), "combo paint validates the update region after restore");
            CheckPixel(combo, new Point(combo.Width / 2, 4), main.Palette.Surface, "restored combo face retains its theme");
            Button button = Field<Button>(main, "start");
            for (int i = 0; i < 4; i++)
            {
                Call(button, "OnMouseEnter", EventArgs.Empty); button.Update();
                Call(button, "OnMouseLeave", EventArgs.Empty); button.Update();
            }
            CheckPixel(button, new Point(button.Width - 1, 0), main.Palette.Background,
                "repeated restored-button hover leaves no stale corner pixels");
        }
    }

    private static void CheckNativeScrollbar(IntPtr handle, bool dark, bool horizontal)
    {
        // Ask the underlying Windows renderer directly. A WM_PRINT snapshot of
        // our overlay hid the light native renderer and missed hover animations.
        IntPtr theme = OpenThemeData(handle, "ScrollBar");
        Check(theme != IntPtr.Zero, "native scrollbar has a visual style");
        try
        {
            foreach (int state in new int[] { 1, 2, 3, 5 }) // normal, hot, pressed, hover
            using (Bitmap bitmap = new Bitmap(20, 60))
            using (Graphics g = Graphics.FromImage(bitmap))
            {
                NativeRect bounds = new NativeRect { Right = 20, Bottom = 60 };
                IntPtr dc = g.GetHdc(); int result;
                try { result = DrawThemeBackground(theme, dc, horizontal ? 4 : 6, state, ref bounds, IntPtr.Zero); }
                finally { g.ReleaseHdc(dc); }
                Check(result == 0, "Windows renders scrollbar state " + state);
                Color pixel = bitmap.GetPixel(1, 30);
                Check(dark ? pixel.R < 100 && pixel.G < 100 && pixel.B < 100 : pixel.R > 180 && pixel.G > 180 && pixel.B > 180,
                    "underlying native scrollbar state follows theme: " + state);
            }
        }
        finally { CloseThemeData(theme); }
    }

    private static void CheckNumberThemes(MacroEditor editor)
    {
        NumericUpDown number = Field<NumericUpDown>(editor, "mainDuration");
        Check(number.Parent is FluentTextField && number.BorderStyle == BorderStyle.None,
            "numeric input uses the themed field border");
        foreach (bool dark in new bool[] { true, false })
        {
            editor.PreviewTheme(dark); editor.Refresh(); Application.DoEvents();
            foreach (Control child in number.Controls)
                if (!(child is TextBox))
                    CheckPixel(child, new Point(1, 1), editor.Palette.Subtle, "numeric arrows follow the current theme");
        }
        decimal original = number.Value; number.UpButton();
        Check(number.Value == original + 1, "themed numeric arrows retain native increment behavior");
        number.Value = original;
    }

    private static void CheckButtonBackground(FluentWindow form)
    {
        using (FluentButton button = new FluentButton { Size = new Size(170, 36), Tone = FluentButtonTone.Danger })
        {
            form.Controls.Add(button);
            using (Bitmap bitmap = new Bitmap(button.Width, button.Height))
            using (Graphics g = Graphics.FromImage(bitmap))
            {
                // Windows may reuse a buffer containing pixels from the preceding
                // primary button. Opaque Button painting must cover its corners too.
                g.Clear(Color.Cyan);
                typeof(FluentButton).GetMethod("OnPaint", BindingFlags.Instance | BindingFlags.NonPublic)
                    .Invoke(button, new object[] { new PaintEventArgs(g, button.ClientRectangle) });
                Check(bitmap.GetPixel(button.Width - 1, 0).ToArgb() == form.Palette.Background.ToArgb(),
                    "rounded button corners overwrite pixels left by another control");
            }
            form.Controls.Remove(button);
        }
    }

    [STAThread]
    public static int Main(string[] args)
    {
        try
        {
            Application.EnableVisualStyles(); Application.SetCompatibleTextRenderingDefault(false);
            TestWorkerBridge();
            TestWorkerNotifications();
            L.Language = "zh-CN"; Run(args);
            L.Language = "en"; Run(args.Length > 0 ? new string[] { System.IO.Path.ChangeExtension(args[0], ".english.png") } : args);
            TestSoundControls();
            TestWindowReplacement();
            L.Language = "zh-CN"; Console.WriteLine("PASS: " + checks + " editor checks (no input injection)."); return 0;
        }
        catch (Exception ex) { Console.WriteLine(ex.GetBaseException().Message); return 1; }
    }
    private static void TestPresets()
    {
        var keys = PresetKeys.Defaults();
        keys.Validate();
        Check(keys.Presets.Count == 23 && keys.Presets.Values.All(x => x.Enabled), "all KeyHold defaults enabled");
        Check(keys.DefaultTiming() == null, "embedded timing matches the runtime and reset defaults");
        Check(keys.Id("global_stop") == 0x178 && keys.Id("record") == 0x179, "global defaults");
        var profile = new Profile();
        var snapshot = new WorkerSnapshot(profile, keys);
        Check(snapshot.Bindings.Length == 21, "presets work without custom macros");
        WorkerStep[] Plan(int id)
        {
            var binding = snapshot.Bindings.Single(b => b.Key == id);
            return snapshot.Steps.Skip(binding.First).Take(binding.Count).ToArray();
        }
        for (int i = 0; i < 5; i++)
        {
            var skill = Plan("QWETY"[i]).Single();
            Check(skill.Kind == 10 && skill.Key == 49 + i, "skill taps " + i);
            var spam = Plan("12356"[i]);
            Check(spam.Select(s => s.Kind).SequenceEqual(new[] { 10, 11, 8 }) && spam[0].Key == 49 + i &&
                spam[0].Gap == 0 && spam[1].Gap == 16, "repeat " + i);
            var card = Plan("ASDFG"[i]);
            Check(card.Select(s => s.Kind).SequenceEqual(new[] { 10, 10, 11, 10 }) &&
                card.Select(s => s.Key).SequenceEqual(new[] { 27, 49 + i, 0, 27 }) &&
                card.Select(s => s.Gap).SequenceEqual(new[] { 10, 7, 7, 0 }), "card " + i);
        }
        Check(Plan(32).Single().Key == 27 && Plan(40)[0].Gap == 16 && Plan(38)[0].Gap == 50, "pause presets");
        Check(Plan(5).Single().Key == 65 && Plan(6).Single().Key == 83 && Plan(2)[0].Kind == 11 &&
            Plan(2)[0].Gap == 16 && Plan(2)[1].Kind == 8, "mouse defaults");
        var timing = new BattleSettings();
        timing.SetIntervals("spam_1", new[] { 5, 22 }, true);
        timing.SetIntervals("spam_2", new[] { 4, 12 }, false);
        timing.SetIntervals("card_1", new[] { 45, 6, 7 }, true);
        timing.SetIntervals("frame_fast", new[] { 13 }, false);
        timing.SetIntervals("frame_slow", new[] { 37 }, false);
        timing.SetIntervals("click_spam", new[] { 30 }, false);
        var persisted = ProfileStore.Deserialize(ProfileStore.Serialize(new Profile { Battle = timing }));
        snapshot = new WorkerSnapshot(persisted, keys);
        Check(Plan(49)[0].Gap == 5 && Plan(49)[1].Gap == 22 && Plan(50)[0].Gap == 4 && Plan(54)[1].Gap == 12,
            "individual and shared repeat gaps compiled after profile round trip");
        Check(Plan(65).Select(s => s.Gap).SequenceEqual(new[] { 45, 6, 7, 0 }) && Plan(83)[0].Gap == 10,
            "independent opening gaps");
        Check(Plan(2)[0].Gap == 30 && Plan(40)[0].Gap == 13 && Plan(38)[0].Gap == 37,
            "mouse and frame timings");
        profile.Macros.Add(new Macro { Key = "E", Technique = Technique.HandTarget });
        Check(new WorkerSnapshot(profile, keys).Bindings.Length == 21, "conflicting row skipped before calibration");
        keys.Presets["skill_3"].Enabled = false;
        profile.Macros[0].Technique = Technique.Custom;
        snapshot = new WorkerSnapshot(profile, keys);
        Check(Plan(69)[0].Kind == 4, "disabling preset restores custom row");
        profile.DisablePresets = true;
        Check(new WorkerSnapshot(ProfileStore.Deserialize(ProfileStore.Serialize(profile)), keys).Bindings.Length == 1,
            "per-profile switch persists");
        profile = new Profile();
        foreach (char key in "BCHIJKLMNOPRUVX") profile.Macros.Add(new Macro { Key = key.ToString() });
        keys = PresetKeys.Defaults();
        Check(new WorkerSnapshot(profile, keys).Bindings.Length == 36, "all custom rows and presets fit");
        foreach (var key in new[] { "=Ctrl+Shift+q", "Alt+Win+XButton2", "PgDn", "MButton", "VKBA" })
            Check(PresetChord.Format(PresetChord.Parse(key)) == key, "roundtrip " + key);
        Check(PresetChord.Overlaps(0x141, 0x241) && !PresetChord.Overlaps(0x1141, 0x241), "exact and subset modifiers");
        void Invalid(string role, string hotkey)
        {
            var invalid = keys.Copy();
            invalid.Presets[role].Hotkey = hotkey;
            try { invalid.Validate(); }
            catch (ArgumentException) { Check(true, "invalid " + hotkey); return; }
            throw new Exception("Accepted invalid preset " + hotkey);
        }
        Invalid("skill_1", "Ctrl+e");
        Invalid("skill_1", "VK01");
        Invalid("skill_1", "F12");
        Invalid("skill_1", "Ctrl+Ctrl+b");
        Invalid("skill_1", "2");
        Invalid("pause", "Esc");
        Invalid("record", "MButton");
        Invalid("global_stop", null);
        string path = Path.Combine(AppContext.BaseDirectory, "test-keys.json");
        try
        {
            keys.Presets["auto"].Hotkey = "=Ctrl+XButton1";
            keys.Presets["spam_1"].Hotkey = "4";
            keys.Save(path);
            keys.Save(path, new BattleSettings { FastEscMs = 19, MouseCycleMs = 57, RepeatCycleMs = 25 });
            var read = PresetKeys.Read(path);
            var moved = new WorkerSnapshot(persisted, read);
            Check(moved.Steps[moved.Bindings.Single(b => b.Key == 52).First].Gap == 5,
                "custom timing follows the preset when rebound");
            snapshot = new WorkerSnapshot(new Profile(), read);
            Check(read.Id("spam_2") == 50 && read.Id("spam_3") == 51 &&
                Plan(50)[0].Key == 50 && Plan(51)[0].Key == 51,
                "same-key skill repeats save, reload and compile to the requested digits");
            var b = read.ReadTiming(new BattleSettings { KeyHoldMs = 88, Left = 100, Right = 200, Bottom = 50 });
            Check(read.Id("auto") == 0x1105 && b.FastEscMs == 19 && b.MouseCycleMs == 57 && b.RepeatCycleMs == 25 &&
                b.Left == 100 && b.KeyHoldMs == 88, "preset overwrite and independent timing import");
            var json = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(path));
            var timingJson = json["timing"];
            timingJson["frame_fast"]["esc_gap_ms"] = System.Text.Json.Nodes.JsonNode.Parse("16.0");
            timingJson["point_card"].AsObject().Remove("up_to_return_ms");
            File.WriteAllText(path, json.ToJsonString());
            var legacy = PresetKeys.Read(path);
            var normalized = legacy.ReadTiming(null);
            Check(normalized.FastEscMs == 16 && normalized.TargetReturnMs == 0,
                "accept BAauto decimal notation and older point-card timing");
            legacy.Save(path, normalized);
            Check(PresetKeys.Read(path).ReadTiming(null).TargetReturnMs == 0, "legacy preset re-export");
            foreach (string bad in new[] { "16.5", "-1.0", "60001.0", "null", "\"16\"" })
            {
                timingJson["frame_fast"]["esc_gap_ms"] = System.Text.Json.Nodes.JsonNode.Parse(bad);
                File.WriteAllText(path, json.ToJsonString());
                try { PresetKeys.Read(path); throw new Exception("Accepted invalid timing " + bad); }
                catch (ArgumentException ex)
                {
                    Check(ex.Message.Contains("frame_fast.esc_gap_ms"), "identify invalid timing " + bad);
                }
            }
        }
        finally { if (File.Exists(path)) File.Delete(path); }
    }

    private static void TestWorkerBridge()
    {
        TestPresets();
        var focus = KeyboardWorker.Decode(new WorkerNativeEvent { Kind = 9, Window = new IntPtr(42), Ticket = 17 });
        Check(focus.Kind == "gameFocused" && focus.StartVersion == 17 && focus.Window == new IntPtr(42),
            "game foreground notification keeps window and ticket");
        Type api = typeof(KeyboardWorker).GetNestedType("Api", BindingFlags.NonPublic);
        Check((uint)api.GetMethod("kh_abi_version").Invoke(null, null) == 9u,
            "actual Rust DLL loads without starting a hook");
        var handleType = typeof(KeyboardWorker).GetNestedType("WorkerHandle", BindingFlags.NonPublic);
        using (var empty = (IDisposable)Activator.CreateInstance(handleType, IntPtr.Zero))
        {
            var diagnostics = api.GetMethod("kh_diagnostics");
            Check((int)diagnostics.Invoke(null, new object[] { empty, 1, null, 0 }) == -1 &&
                (int)diagnostics.Invoke(null, new object[] { empty, 3, new DiagnosticEntry[4096], 4096 }) == -1,
                "native diagnostics accepts managed control and snapshot layouts, rejects a missing worker");
        }
        bool besideRunner = false;
        using (System.Diagnostics.Process process = System.Diagnostics.Process.GetCurrentProcess())
            foreach (System.Diagnostics.ProcessModule module in process.Modules)
                if (String.Equals(module.FileName, System.IO.Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "keyhold_worker.dll"),
                    StringComparison.OrdinalIgnoreCase)) { besideRunner = true; break; }
        Check(besideRunner, "native component is resolved next to the test executable rather than the working directory");
        Check(Marshal.SizeOf(typeof(WorkerHand)) == 40 && Marshal.SizeOf(typeof(WorkerBinding)) == 12 && Marshal.SizeOf(typeof(WorkerStep)) == 28 &&
            Marshal.SizeOf(typeof(WorkerNativeEvent)) == 64, "managed layout matches the Rust x64 ABI");
        Profile profile = new Profile { SuppressKeys = false, PauseOnFocusLoss = false };
        Macro macro = new Macro { Key = "E", X = -100, Y = 250, MainDurationMs = 45, AfterMainDelayMs = 11 };
        macro.BeforeActions.Add(new MacroAction { Key = "1", DurationMs = 40, DelayAfterMs = 10 });
        macro.AfterActions.Add(new MacroAction { Kind = "Move", X = -10, Y = 80, DelayAfterMs = 0 });
        profile.Macros.Add(macro);
        profile.Macros.Add(new Macro { Key = "F", Enabled = false });
        WorkerSnapshot snapshot = new WorkerSnapshot(profile);
        Check(snapshot.Bindings.Length == 1 && snapshot.Bindings[0].Key == 69 && snapshot.Bindings[0].First == 0 &&
            snapshot.Bindings[0].Count == 3 && snapshot.Suppress == 0,
            "bridge copies enabled bindings and the interception option");
        Check(snapshot.Steps[0].Kind == 1 && snapshot.Steps[0].Key == 49 && snapshot.Steps[0].Gap == 10 &&
            snapshot.Steps[1].Kind == 4 && snapshot.Steps[1].X == -100 && snapshot.Steps[1].Duration == 45 &&
            snapshot.Steps[1].Gap == 11 && snapshot.Steps[2].Kind == 3 && snapshot.Steps[2].X == -10,
            "bridge preserves prefix, main and postfix coordinates and timing");
        var captured = KeyboardWorker.Decode(new WorkerNativeEvent { Kind = 5, X = -200, Y = 250,
            Client = new ClientArea { Left = -400, Top = 150, Width = 801, Height = 201 } });
        Check(captured.Position.ToString() == "(25%, 50%)", "F6 uses the sampled client origin and dimensions");
        macro.Position = captured.Position;
        var mixed = new WorkerSnapshot(profile);
        Check(mixed.Steps[0].Relative == 0 && mixed.Steps[1].Relative == 1 &&
            mixed.Steps[1].X == 250000 && mixed.Steps[1].Y == 500000 &&
            mixed.Steps[2].Relative == 0 && mixed.Steps[2].X == -10, "mixed client and legacy action plan");
        macro.AfterActions[0].Position = GamePoint.Parse("50%", "100%");
        Check(new WorkerSnapshot(profile).Steps[2].Y == 1000000, "normalized extra move");
        macro.Position = new GamePoint(-100, 250);
        macro.AfterActions.Clear();
        Check(new WorkerSnapshot(profile).Steps[1].Gap == 0 && snapshot.Steps.Length == 3,
            "main action has no trailing gap without postfix; snapshots are independent");
        Profile example = ProfileStore.Read(System.IO.Path.Combine(AppContext.BaseDirectory, "battle.json"));
        Check(example.Version == 3 && example.Macros.Count == 15 && new WorkerSnapshot(example).Bindings.Length == 12,
            "battle example compiles with all three uncalibrated target bindings disabled");
        var b = new BattleSettings { RefreshHz = 144, VSync = true, Left = 10, Top = 20,
            Right = 310, Bottom = 120, Reverse = true };
        profile.Battle = b;
        macro.Technique = Technique.FastPlay; macro.SkillKey = "3";
        WorkerStep[] steps = new WorkerSnapshot(profile).Steps;
        Check(steps.Length == 3 && steps[0].Key == 51 && steps[0].Duration == 7 && steps[0].Gap == 7 &&
            steps[1].Kind == 5 && steps[1].Duration == 7 && steps[1].Gap == 7 && steps[2].Kind == 8,
            "fast play replaces custom delays with all four recommended phases");
        b.Automatic = false; b.KeyHoldMs = 11; b.KeyToClickMs = 12; b.ClickHoldMs = 13; b.CycleMs = 14;
        steps = new WorkerSnapshot(profile).Steps;
        Check(steps[0].Duration == 11 && steps[0].Gap == 12 && steps[1].Duration == 13 && steps[1].Gap == 14,
            "manual phases survive compilation");
        macro.Technique = Technique.HandTarget;
        snapshot = new WorkerSnapshot(profile);
        Check(snapshot.Hand.Count == 3 && snapshot.Hand.Key1 == 51 && snapshot.Hand.Key3 == 49 &&
            snapshot.Steps[0].Kind == 9 && snapshot.Steps[1].X == -100 && snapshot.Steps[1].Gap == 16 &&
            snapshot.Steps[2].Kind == 7 && snapshot.Steps[3].Kind == 8, "hand selection and target return plan");
        b.ClientTopLeft = GamePoint.Parse("10%", "70%").Client;
        b.ClientBottomRight = GamePoint.Parse("40%", "90%").Client;
        mixed = new WorkerSnapshot(profile);
        Check(mixed.Hand.Left == 100000 && mixed.Hand.Bottom == 900000 && mixed.Steps[0].Relative == 1 &&
            mixed.Steps[1].Relative == 0, "hand and target units are independent");
        macro.Position = GamePoint.Parse("25%", "75%");
        foreach (var mode in new[] { Technique.HandTarget, Technique.FixedHold, Technique.PointReturn })
        {
            macro.Technique = mode;
            var targets = new WorkerSnapshot(profile).Steps.Where(s => s.Kind is 2 or 4 or 6 or 13).ToArray();
            Check(targets.Length == (mode == Technique.PointReturn ? 2 : 1) &&
                targets.All(s => s.Relative == 1 && s.X == 250000 && s.Y == 750000), "client target " + mode);
        }
        macro.Technique = Technique.HandTarget;
        macro.Position = new GamePoint(-100, 250);
        b.ClientTopLeft = b.ClientBottomRight = null;
        b.Slots = 5;
        Check(new WorkerSnapshot(profile).Hand.Key1 == 53, "reverse five-slot layout");
        macro.Technique = Technique.PausePlay;
        steps = new WorkerSnapshot(profile).Steps;
        Check(steps.Length == 4 && steps[0].Key == 27 && steps[0].Gap == 10 && steps[1].Key == 51 &&
            steps[2].Kind == 11 && steps[3].Key == 27, "pause play ends with Escape and never loops");
        macro.Technique = Technique.FrameSlow;
        Check(new WorkerSnapshot(profile).Steps[0].Gap == 50, "slow frame gap");
        macro.Technique = Technique.FrameFast;
        Check(new WorkerSnapshot(profile).Steps[0].Gap == 16, "fast frame gap");
        macro.Technique = Technique.SkillRepeat;
        steps = new WorkerSnapshot(profile).Steps;
        Check(steps.Length == 3 && steps[0].Kind == 10 && steps[1].Kind == 11 && steps[1].Gap == 16 &&
            steps[2].Kind == 8, "skill repeat uses immediate taps");
        b.RepeatClickMs = 5; b.RepeatCycleMs = 0; b.MouseCycleMs = 23;
        steps = new WorkerSnapshot(profile).Steps;
        Check(steps[0].Gap == 5 && steps[1].Gap == 0, "skill repeat can wait only between key and click");
        macro.Technique = Technique.ClickRepeat;
        steps = new WorkerSnapshot(profile).Steps;
        Check(steps.Length == 2 && steps[0].Kind == 11 && steps[0].Gap == 23 && steps[1].Kind == 8,
            "mouse repeat uses its own interval");
        macro.Technique = Technique.FixedHold;
        steps = new WorkerSnapshot(profile).Steps;
        Check(steps.Length == 2 && steps[0].Kind == 4 && steps[0].Gap == 16 && steps[1].Kind == 8,
            "fixed hold repeats the move without repeated presses");
        macro.Technique = Technique.PointReturn;
        steps = new WorkerSnapshot(profile).Steps;
        Check(steps.Length == 4 && steps[0].Kind == 13 && steps[0].Gap == 1 &&
            steps[1].Kind == 2 && steps[1].Duration == 10 && steps[2].Kind == 12 &&
            steps[2].Gap == 50 && steps[3].Kind == 7, "point return settles before clicking and waits for key up");
        L.Language = "en";
        WorkerEvent stopped = KeyboardWorker.Decode(new WorkerNativeEvent { Kind = 3, Reason = 11, Cue = 3, Ticket = 23 });
        Check(stopped.Reason == WorkerReason.F12 && stopped.Cue == FeedbackCue.Emergency && stopped.StartVersion == 23 &&
            stopped.Text == "F12 emergency stop. Inputs released. Press F8 in game to resume.", "typed emergency event preserves localized UI feedback and ticket");
        L.Language = "zh-CN";
    }
    private static void TestWorkerNotifications()
    {
        int received = 0;
        using (MainForm form = new MainForm(true))
        using (WorkerNotifications notifications = new WorkerNotifications(delegate { received++; }))
        {
            ShowPreview(form);
            IntPtr receiver = notifications.Handle;
            typeof(Control).GetMethod("RecreateHandle", BindingFlags.Instance | BindingFlags.NonPublic).Invoke(form, null);
            form.Hide();
            Check(notifications.Handle == receiver && PostMessageW(receiver, WorkerNotifications.EventsReady, IntPtr.Zero, IntPtr.Zero),
                "worker receiver survives recreation of the form handle");
            Check(received == 0, "posted worker notification is asynchronous");
            Application.DoEvents();
            Check(!form.Visible && received == 1, "hidden configuration still dispatches worker notifications");
            Check(!Field<Timer>(form, "cursorTimer").Enabled && !Field<Timer>(form, "countdownTimer").Enabled,
                "preview has no active input or countdown timers");
        }
    }
    private static void TestWindowReplacement()
    {
        string original = L.Language;
        int opened = 0; bool timeout = false;
        using (KeyHoldContext context = new KeyHoldContext(delegate
        {
            MainForm form = new MainForm(true);
            form.ShowInTaskbar = false; form.StartPosition = FormStartPosition.Manual; form.Location = new Point(-3000, -3000);
            form.Shown += delegate
            {
                int ordinal = ++opened;
                Check(Field<KeyboardWorker>(form, "worker") == null && Field<Label>(form, "runState").Text == L.T("●  已暂停"),
                    "replacement window starts paused without input hooks in preview");
                form.BeginInvoke((MethodInvoker)delegate
                {
                    if (ordinal < 3)
                    {
                        Field<ComboBox>(form, "language").SelectedIndex = L.Language == "en" ? 0 : 1;
                        form.BeginInvoke((MethodInvoker)delegate { form.Close(); });
                    }
                    else form.Close();
                });
            };
            return form;
        }))
        using (Timer watchdog = new Timer { Interval = 5000 })
        {
            watchdog.Tick += delegate { timeout = true; context.ExitThread(); };
            watchdog.Start(); Application.Run(context); watchdog.Stop();
        }
        Check(!timeout && opened == 3 && L.Language == original, "one application context replaces both languages and exits normally");
    }
    private static void TestSoundControls()
    {
        foreach (string language in new string[] { "zh-CN", "en" })
        {
            L.Language = language;
            System.Collections.Generic.List<FeedbackCue> cues = new System.Collections.Generic.List<FeedbackCue>();
            using (MainForm form = new MainForm(true, delegate(FeedbackCue cue) { cues.Add(cue); return true; }))
            {
                ShowPreview(form);
                Check(cues.Count == 0 && Field<CheckBox>(form, "sound").Checked && !Field<bool>(form, "dirty"), "sound defaults on without startup audio or a dirty profile");
                for (int i = 0; i < 4; i++) Field<Button>(form, "testSound").PerformClick();
                Check(String.Join(",", cues) == "Enabled,Paused,Emergency,Error", "sound audition cycles distinct cues through a fake output");
                Check(Field<Label>(form, "runState").Text == L.T("●  已暂停") && !Field<bool>(form, "dirty"), "audition never enables macros or edits profiles");
                Field<CheckBox>(form, "sound").Checked = false;
                Call(form, "PlayFeedback", FeedbackCue.Enabled, false);
                Check(cues.Count == 4 && !Field<bool>(form, "dirty"), "muting suppresses automatic sound without changing profile data");
                Field<Button>(form, "testSound").PerformClick();
                Check(cues.Count == 5 && cues[4] == FeedbackCue.Enabled, "explicit audition still works when automatic sounds are muted");
                Field<CheckBox>(form, "sound").Checked = true;
                Call(form, "PlayFeedback", FeedbackCue.Paused, false);
                Check(cues.Count == 6 && cues[5] == FeedbackCue.Paused, "unmuting restores automatic state sounds");
                Call(form, "SetRunning", true);
                Check(!Field<Button>(form, "testSound").Enabled && cues.Count == 6, "running UI blocks audition and does not invent worker confirmations");
            }
            using (MainForm failure = new MainForm(true, delegate(FeedbackCue cue) { return false; }))
            {
                ShowPreview(failure); Call(failure, "SetRunning", true);
                Call(failure, "PlayFeedback", FeedbackCue.Enabled, false);
                Check(Field<Label>(failure, "status").Text == L.T("提示音无法播放，请检查 Windows 音量和输出设备。") && !Field<TableLayoutPanel>(failure, "settings").Enabled,
                    "audio output failure is reported without changing macro running state");
            }
        }
    }
    private static void CheckDiagnosticsAndStartGuards()
    {
        Check(Marshal.SizeOf(typeof(DiagnosticEntry)) == 48, "trace entries match the native ABI");
        string trace = DiagnosticEntry.Format(new[] {
            new DiagnosticEntry { Serial = 4, Sequence = 2, ElapsedUs = 51, Step = 1, Code = 22, A = 27, B = 1, C = 2, D = 5 },
            new DiagnosticEntry { Serial = 5, Code = 8, A = 10, B = (int)WorkerReason.OutsideGame },
            new DiagnosticEntry { Serial = 6, Code = 5, A = 10, B = 27, D = 100 },
            new DiagnosticEntry { Serial = 7, Code = 11, A = 1 },
            new DiagnosticEntry { Serial = 8, Code = 11, A = 0 }
        });
        Check(trace.Contains("overwritten=3") && trace.Contains("4\t51\t2\t1\t22\tSendInput KeyPulse key=Esc sent=1/2 win32=5")
            && trace.Contains("AutoStartError reason=OutsideGame") && trace.Contains("Action Pulse key=Esc gap_ms=0 due_us~0 late_us=100"),
            "export explains incomplete pulses, errors, timing and overwritten events");
        using var main = new MainForm(true);
        Check(trace.Contains("MouseHook attached") && trace.Contains("MouseHook detached"),
            "diagnostics distinguish hook activation and retirement");
        var button = Field<Button>(main, "diagnosticButton");
        var menu = Field<ContextMenuStrip>(main, "diagnosticMenu");
        Check(button.Text == L.T("输入诊断 ▾") && button.Enabled, "diagnostics off by default");
        foreach (bool enabled in new[] { false, true, false })
        {
            Call(main, "PrepareDiagnosticMenu", enabled);
            Check(menu.Items.Count == 5 && menu.Items[3].Enabled == enabled && menu.Items[4].Enabled == enabled,
                "snapshot and clear require tracing");
        }
        Call(main, "SetRunning", true);
        Check(!button.Enabled, "diagnostic operations disabled when running");
        foreach (var input in new[] {
            new WorkerNativeEvent { Kind = 10, Reason = (int)WorkerReason.Empty, Cue = 4 },
            new WorkerNativeEvent { Kind = 4, Reason = (int)WorkerReason.OutsideGame, Cue = 4 } })
        {
            var batch = new FeedbackBatch();
            var e = KeyboardWorker.Decode(input);
            object[] args = { e, batch, null };
            Call(main, "HandleWorkerEvent", args);
            Check(args[2] == null && Field<Label>(main, "status").Text == e.Text &&
                batch.Take(0) == FeedbackCue.Error && button.Enabled, "nonmodal errors preserve feedback and pause UI");
            if (input.Kind == 10)
            {
                Call(main, "HandleWorkerEvent", args);
                Check(batch.Take(0) == FeedbackCue.None, "identical unresolved auto-start error stays quiet");
            }
        }
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
        string folder = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "missing-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            typeof(MainForm).GetField("folder", flags).SetValue(main, folder);
            Call(main, "TryLoadLast");
            Check(!Field<bool>(main, "profileUnavailable"), "first run has no broken profile");
            string marker = Path.Combine(folder, "last-profile.txt");
            File.WriteAllText(marker, "missing.json");
            Call(main, "TryLoadLast");
            void CheckGuard(string text)
            {
                try { Call(main, "GetStartProfile"); Check(false, "expected a blocked start"); }
                catch (TargetInvocationException ex) { Check(ex.InnerException.Message == L.T(text), "no fallback activation"); }
            }
            CheckGuard("上次配置未恢复。请读取、导入、新建或确认保存配置后再启用。");
            Call(main, "LoadProfile", new Profile(), null);
            Check(!Field<bool>(main, "profileUnavailable"), "explicit profile recovers failed restore");
            using (File.Open(marker, FileMode.Open, FileAccess.Read, FileShare.None))
                Call(main, "TryLoadLast");
            CheckGuard("上次配置未恢复。请读取、导入、新建或确认保存配置后再启用。");
            File.WriteAllText(Path.Combine(folder, "missing.json"), "{");
            Call(main, "TryLoadLast");
            CheckGuard("上次配置未恢复。请读取、导入、新建或确认保存配置后再启用。");
            Call(main, "LoadProfile", new Profile(), null);
            string presetPath = Path.Combine(folder, "presets.json");
            File.WriteAllText(presetPath, ProfileStore.Serialize(new Profile()));
            Call(main, "LoadPresetFile", presetPath);
            Check(File.ReadAllText(presetPath) == ProfileStore.Serialize(new Profile()), "wrong file not overwritten");
            CheckGuard("预设加载失败。请打开“预设按键”，核对并确认应用后再启用。");
        }
        finally
        {
            File.Delete(Path.Combine(folder, "missing.json"));
            File.Delete(Path.Combine(folder, "presets.json"));
            File.Delete(Path.Combine(folder, "last-profile.txt"));
            Directory.Delete(folder);
        }
    }

    private static void Run(string[] args)
    {
        CheckDiagnosticsAndStartGuards();
        var timing = new BattleSettings { Automatic = false, KeyHoldMs = 8, KeyToClickMs = 9, ClickHoldMs = 11, CycleMs = 13, PinMs = 17 };
        using (var custom = new MacroEditor(new Macro { Key = "X" }, _ => { }, () => { }, timing))
        {
            var grid = Field<DataGridView>(custom, "before");
            Call(custom, "Add", grid, L.T("按键点按"));
            Call(custom, "Add", grid, L.T("点击坐标"));
            Call(custom, "Add", grid, L.T("移动坐标"));
            int Value(int row, string field) => Convert.ToInt32(grid.Rows[row].Cells[field].Value);
            Check(Value(0, "duration") == 8 && Value(0, "gap") == 9 && Value(1, "duration") == 11 &&
                Value(1, "gap") == 13 && Value(2, "gap") == 17, "new actions take type-specific timing from the profile");
        }
        Macro source = new Macro { Key = "X", X = 800, Y = 600 };
        source.BeforeActions.Add(new MacroAction { Key = "1" });
        Action<GamePoint> point = null;
        using (MacroEditor dialog = new MacroEditor(source, delegate(Action<GamePoint> receive) { point = receive; }, delegate { point = null; }))
        {
            ShowPreview(dialog); CheckHeadings(dialog); CheckNumberThemes(dialog); CheckMinimumCommands(dialog);
            DataGridView before = Field<DataGridView>(dialog, "before"), after = Field<DataGridView>(dialog, "after");
            ComboBox mode = Field<ComboBox>(dialog, "mode");
            Check(before.Rows.Count == 1 && after.Rows.Count == 0 && mode.SelectedIndex == 0, "editor loads per-key actions and hold mode");
            Check(Field<NumericUpDown>(dialog, "mainDuration").Enabled, "hold mode allows setting the deferred short-tap click duration");
            Check(Field<Label>(dialog, "durationCaption").Text == L.T("短按点击时长 ms"), "hold mode names the duration for deferred short taps");
            Field<NumericUpDown>(dialog, "mainDuration").Value = 25;
            before.Rows[0].Cells["duration"].Value = 12; before.Rows[0].Cells["gap"].Value = 10;
            Check(source.BeforeActions[0].DurationMs == 7 && source.BeforeActions[0].DelayAfterMs == 7, "unsaved dialog edits do not mutate profile data");
            mode.SelectedIndex = 1;
            Check(Field<NumericUpDown>(dialog, "mainDuration").Enabled, "click mode enables main click duration");
            Check(Field<Label>(dialog, "durationCaption").Text == L.T("点击时长 ms"), "click mode names its ordinary click duration");
            Call(dialog, "Add", after, L.T("点击坐标"));
            Check(Convert.ToInt32(after.Rows[0].Cells["duration"].Value) == 7 && Convert.ToInt32(after.Rows[0].Cells["gap"].Value) == 7,
                "new clicks start with BAMT stage defaults");
            Check(String.IsNullOrEmpty(Convert.ToString(after.Rows[0].Cells["key"].Value)) && after.Rows[0].Cells["key"].ReadOnly,
                "new coordinate click does not display a keyboard binding");
            after.Rows[0].Cells["kind"].Value = L.T("按键点按");
            after.Rows[0].Cells["key"].Value = "Q";
            after.Rows[0].Cells["kind"].Value = L.T("点击坐标");
            Check(Convert.ToString(after.Rows[0].Cells["key"].Value) == "" &&
                ((DataGridViewComboBoxCell)after.Rows[0].Cells["key"]).DisplayStyle == DataGridViewComboBoxDisplayStyle.Nothing,
                "changing a keyboard action to a click removes its key text and dropdown");
            after.Rows[0].Cells["kind"].Value = L.T("按键点按");
            Check(Convert.ToString(after.Rows[0].Cells["key"].Value) == "Q", "changing back to a keyboard action restores its previous key");
            after.Rows[0].Cells["kind"].Value = L.T("点击坐标");
            after.CurrentCell = after.Rows[0].Cells["kind"];
            Call(dialog, "PrepareCapture", after);
            Check(point != null, "coordinate action can request non-focusing F6 capture");
            point(GamePoint.Parse("23.4567%", "78%"));
            Check((string)after.Rows[0].Cells["x"].Value == "23.4567%", "normalized action capture retains precision");
            point(new GamePoint(-555, 666));
            Check(Convert.ToInt32(after.Rows[0].Cells["x"].Value) == -555 && Convert.ToInt32(after.Rows[0].Cells["y"].Value) == 666, "F6 receiver fills the selected action coordinates");
            FluentTabs tabs = Field<FluentTabs>(dialog, "tabs");
            tabs.SelectedIndex = 1;
            Check(point == null, "switching action pages cancels stale coordinate capture");
            Message keyMessage = new Message();
            object[] keyArgs = new object[] { keyMessage, Keys.Control | Keys.Tab };
            bool handled = (bool)typeof(FluentTabs).GetMethod("ProcessCmdKey", BindingFlags.Instance | BindingFlags.NonPublic).Invoke(tabs, keyArgs);
            Check(handled && tabs.SelectedIndex == 0, "Fluent action navigation supports Ctrl+Tab without injecting keyboard input");
            keyArgs[1] = Keys.Control | Keys.Shift | Keys.Tab;
            typeof(FluentTabs).GetMethod("ProcessCmdKey", BindingFlags.Instance | BindingFlags.NonPublic).Invoke(tabs, keyArgs);
            Check(tabs.SelectedIndex == 1, "Fluent action navigation supports reverse keyboard switching");
            Call(dialog, "Add", after, L.T("移动坐标"));
            Check(Convert.ToString(after.Rows[1].Cells["key"].Value) == "" && after.Rows[1].Cells["key"].ReadOnly, "move action also has no displayed keyboard binding");
            after.Rows[1].Cells["x"].Value = 321; after.Rows[1].Cells["y"].Value = 123;
            Call(dialog, "Swap", after, -1);
            Check(Convert.ToString(after.Rows[0].Cells["kind"].Value) == L.T("移动坐标"), "action reorder preserves selected action values");
            Check(point == null, "reorder cancels stale coordinate receiver");
            if (args.Length > 0)
            {
                dialog.PreviewTheme(false); Render(dialog, args[0]);
                mode.SelectedIndex = 0; Application.DoEvents(); dialog.Refresh();
                Render(dialog, System.IO.Path.ChangeExtension(args[0], ".hold.png"));
                mode.SelectedIndex = 1;
                Field<FluentTabs>(dialog, "tabs").SelectedIndex = 1; Application.DoEvents(); dialog.Refresh();
                Render(dialog, System.IO.Path.ChangeExtension(args[0], ".coordinates.png"));
                dialog.PreviewTheme(true); Render(dialog, System.IO.Path.ChangeExtension(args[0], ".dark.png"));
                dialog.Size = dialog.MinimumSize; Render(dialog, System.IO.Path.ChangeExtension(args[0], ".minimum.png"));
                dialog.Hide();
            }
            Call(dialog, "Apply");
            Check(dialog.Result != null && dialog.Result.MouseMode == "Click" && dialog.Result.MainDurationMs == 25, "apply returns updated macro settings and click duration");
            Check(dialog.Result.BeforeActions[0].DurationMs == 12 && dialog.Result.BeforeActions[0].DelayAfterMs == 10, "custom tap duration and gap are retained");
            Check(dialog.Result.AfterActions.Count == 2 && dialog.Result.AfterActions[0].Kind == "Move" && dialog.Result.AfterActions[1].X == -555, "ordered extra coordinates are retained");
            Check(dialog.Result.AfterActions.TrueForAll(a => a.Key == ""), "saved coordinate actions contain no irrelevant keyboard binding");
        }
        using (MacroEditor plain = new MacroEditor(new Macro { Key = "X" }, delegate(Action<GamePoint> receive) { }, delegate { }))
        {
            ComboBox mode = Field<ComboBox>(plain, "mode");
            NumericUpDown duration = Field<NumericUpDown>(plain, "mainDuration");
            DataGridView before = Field<DataGridView>(plain, "before");
            Check(!duration.Enabled, "plain continuous hold disables the unused short-tap duration");
            mode.SelectedIndex = 1;
            Check(duration.Enabled, "single-click duration is editable without prefix actions");
            mode.SelectedIndex = 0;
            Call(plain, "Add", before, L.T("移动坐标"));
            Check(duration.Enabled, "delayed prefix move enables short-tap click duration");
            before.Rows[0].Cells["gap"].Value = 0;
            Check(!duration.Enabled, "instantaneous prefix move does not enable an irrelevant duration");
            Call(plain, "Add", before, L.T("按键点按"));
            Check(duration.Enabled, "prefix key tap enables short-tap duration immediately");
            before.Rows.RemoveAt(1);
            Check(!duration.Enabled, "removing the last deferred prefix disables the unused duration");
        }
        Macro legacy = new Macro { Key = "X", MouseMode = "Click" };
        legacy.AfterActions.Add(new MacroAction { Kind = "Click", Key = "Q" });
        using (MacroEditor loaded = new MacroEditor(legacy, delegate(Action<GamePoint> receive) { }, delegate { }))
        {
            DataGridView after = Field<DataGridView>(loaded, "after");
            Check(Convert.ToString(after.Rows[0].Cells["key"].Value) == "", "loaded legacy coordinate action hides stale key values");
            Check(legacy.AfterActions[0].Key == "Q", "loading the editor does not mutate existing profile data");
        }
        using (MacroEditor cancel = new MacroEditor(source, delegate(Action<GamePoint> receive) { }, delegate { }))
        {
            DataGridView before = Field<DataGridView>(cancel, "before");
            before.Rows[0].Cells["key"].Value = "Q";
            Call(cancel, "Add", before, L.T("点击坐标"));
            Call(cancel, "Swap", before, -1);
            Check(Convert.ToString(before.Rows[0].Cells["key"].Value) == "" && Convert.ToString(before.Rows[1].Cells["key"].Value) == "Q",
                "reordering mixed actions preserves the actual keyboard binding and hides coordinate key text");
            Call(cancel, "Swap", before, 1);
            Check(Convert.ToString(before.Rows[0].Cells["key"].Value) == "Q" && Convert.ToString(before.Rows[1].Cells["key"].Value) == "",
                "reordering mixed actions back does not leak cached keyboard text into coordinate rows");
            Call(cancel, "Add", Field<DataGridView>(cancel, "before"), L.T("按键点按"));
            cancel.Close();
            Check(cancel.Result == null && source.BeforeActions.Count == 1, "cancel leaves existing personalization untouched");
        }
        using (MainForm main = new MainForm(true))
        {
            ShowPreview(main);
            CheckHeadings(main);
            CheckMinimumCommands(main);
            Check(Field<ComboBox>(main, "language").SelectedIndex == (L.Language == "en" ? 1 : 0), "language picker reflects the current UI language");
            DataGridView grid = Field<DataGridView>(main, "grid");
            CheckThemes(main, grid);
            CheckRestorePainting(main, grid);
            Check(grid.Rows.Count == 15 && Field<KeyboardWorker>(main, "worker") == null, "main-window preview has 15 rows without installing an input hook");
            Check(Field<Button>(main, "start").Enabled && Field<Label>(main, "status").Text == L.T("已暂停。切到 BlueArchive.exe 游戏窗口后自动启用。"), "redesigned main view starts paused with configuration available");
            TestBattleWindows(main, args);
            Profile p = new Profile { Name = "我的工作配置" };
            Macro first = new Macro { Key = "X", X = 800, Y = 600, Label = "先点按 1，再执行原坐标", AfterMainDelayMs = 15 };
            first.BeforeActions.Add(new MacroAction { Key = "1", DelayAfterMs = 10 }); p.Macros.Add(first);
            Macro second = new Macro { Key = "C", X = 1024, Y = 720, MouseMode = "Click", Label = "两个独立坐标点击" };
            second.AfterActions.Add(new MacroAction { Kind = "Click", X = 1200, Y = 760 }); p.Macros.Add(second);
            p.Macros.Add(new Macro { Key = "E", X = 680, Y = 480, Label = "连续按住与新键接管" });
            Call(main, "LoadProfile", p, null);
            Profile read = (Profile)typeof(MainForm).GetMethod("GetProfile", BindingFlags.Instance | BindingFlags.NonPublic).Invoke(main, null);
            Check(read.Macros.Count == 3 && read.Macros[0].BeforeActions[0].Key == "1" && read.Macros[1].AfterActions[0].X == 1200, "new main layout preserves per-row customization through profile load and readback");
            Call(main, "ApplyConversion", ClientMigration.Convert(read, new ClientArea { Width = 1601, Height = 1201 }));
            var converted = (Profile)typeof(MainForm).GetMethod("GetProfile", BindingFlags.Instance | BindingFlags.NonPublic).Invoke(main, null);
            Check(converted.Macros[0].Client.X == .5 && converted.Macros[1].AfterActions[0].Client.X == .75 &&
                Field<bool>(main, "dirty"), "bulk conversion updates both grid and hidden action data without saving");
            Call(main, "LoadProfile", converted, null);
            Check((string)grid.Rows[0].Cells["x"].Value == "50%", "normalized main coordinate survives grid reload");
            Call(main, "LoadProfile", p, null);
            grid.Rows[3].Cells["key"].Value = "Q";
            read = (Profile)typeof(MainForm).GetMethod("GetProfile", BindingFlags.Instance | BindingFlags.NonPublic).Invoke(main, null);
            Check(read.Macros[3].MainDurationMs == 7 && read.Macros[3].AfterMainDelayMs == 7 &&
                read.Macros[0].AfterMainDelayMs == 15 && read.Macros[0].BeforeActions[0].DelayAfterMs == 10,
                "new bindings use a 7 ms gap and loaded actions retain their configured gap");
            Call(main, "LoadProfile", p, null);
            main.PreviewTheme(true);
            Check(!Field<Button>(main, "start").IsDisposed && !Field<bool>(main, "dirty"), "theme changes do not alter configuration or dirty state");
            Call(main, "SetRunning", true);
            Check(!Field<TableLayoutPanel>(main, "settings").Enabled && !Field<Button>(main, "start").Enabled && Field<Label>(main, "runState").Text == L.T("●  运行中"), "running state disables configuration while exposing its status");
            Call(main, "SetRunning", false);
            Check(Field<TableLayoutPanel>(main, "settings").Enabled && Field<Button>(main, "start").Enabled, "pause restores configuration in the new main layout");
            ComboBox language = Field<ComboBox>(main, "language");
            language.SelectedIndex = L.Language == "en" ? 0 : 1;
            Check(main.NextLanguage == null, "language selection returns before requesting window replacement");
            Application.DoEvents();
            Check(main.NextLanguage == (L.Language == "en" ? "zh-CN" : "en") && !main.IsDisposed,
                "language request is deferred to the UI queue; preview performs no IO or worker work");
            language.SelectedIndex = L.Language == "en" ? 1 : 0; Application.DoEvents();
            if (args.Length > 0)
            {
                converted.Macros[2].Position = GamePoint.Parse("99.9999%", "88.8888%");
                Call(main, "LoadProfile", converted, null);
                main.PreviewTheme(false); Render(main, System.IO.Path.ChangeExtension(args[0], ".main.png"));
                main.PreviewTheme(true); Render(main, System.IO.Path.ChangeExtension(args[0], ".main-dark.png"));
                main.Size = main.MinimumSize; Render(main, System.IO.Path.ChangeExtension(args[0], ".main-minimum.png"));
                main.Hide();
                Console.WriteLine("Native frame: corners=" + main.NativeCornersApplied + ", backdrop=" + main.NativeBackdropApplied);
            }
        }
    }
}
