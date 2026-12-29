using System;
using System.Collections.Generic;
using System.IO;
using KeyHoldMacro;

internal sealed class FakeMouse : IMouseOutput
{
    public readonly List<string> Events = new List<string>();
    public bool FailPress, FailMove, FailRelease;
    public void PressAt(int x, int y)
    { Events.Add("down:" + x + "," + y); if (FailPress) throw new Exception("press failed"); }
    public void MoveTo(int x, int y)
    { Events.Add("move:" + x + "," + y); if (FailMove) throw new Exception("move failed"); }
    public void Release()
    { Events.Add("up"); if (FailRelease) throw new Exception("release failed"); }
}

internal static class CoreTests
{
    private static int count;
    private static void Check(bool condition, string message)
    { if (!condition) throw new Exception("FAIL: " + message); count++; }
    private static void Throws(Action f, string message)
    {
        bool thrown = false; try { f(); } catch { thrown = true; }
        Check(thrown, message);
    }
    private static Profile MakeProfile(bool suppress)
    {
        Profile p = new Profile { Name = "测试配置", SuppressKeys = suppress };
        p.Macros.Add(new Macro { Key = "A", X = 100, Y = 200, Label = "第一个" });
        p.Macros.Add(new Macro { Key = "B", X = -300, Y = 400 });
        return p;
    }
    public static int Main()
    {
        try { ClientCoordinates(); BattleChecks(); Run(); return 0; }
        catch (Exception ex) { Console.WriteLine(ex.Message); return 1; }
    }
    private static void ClientCoordinates()
    {
        Throws(() => ProfileStore.Deserialize("{}"), "unrecognized JSON is not a profile");
        Throws(() => ProfileStore.Deserialize("""{"schema":"baauto-rs-keys-v2","presets":{},"timing":{}}"""), "preset JSON must not replace profile");
        var area = new ClientArea { Left = -500, Top = 100, Width = 801, Height = 401 };
        Check(area.Normalize(-500, 100).X == 0 && area.Normalize(300, 500).Y == 1, "client edge pixels");
        Throws(() => area.Normalize(301, 100), "right border rejected");
        Throws(() => area.Normalize(0, 99), "title bar rejected");
        Throws(() => default(ClientArea).Normalize(0, 0), "missing client rejected");
        Throws(() => GamePoint.Parse("45%", "30"), "cannot mix units on two axes");
        Throws(() => GamePoint.Parse("100.01%", "30%"), "percent out of range");
        Check(GamePoint.Parse("-215", "145").Client == null, "integers retain legacy pixel meaning");
        foreach (int size in new[] { 1280, 1920, 2560, 3840, 7680 })
        {
            var rect = new ClientArea { Left = -size, Top = 0, Width = size, Height = 1080 };
            for (int i = 0; i < size; i++)
            {
                var u = rect.Normalize(i - size, 0);
                int packed = ClientPoint.Pack(GamePoint.Parse(ClientPoint.Format(u.X), "0%").Client.X);
                if (((long)packed * (size - 1) + 500000) / 1000000 != i)
                    throw new Exception("Pixel changed after percent edit");
            }
            Check(true, "pixel round trip " + size);
        }
        var p = MakeProfile(true);
        p.Macros[0].BeforeActions.Add(new MacroAction { Kind = "Move", X = -100, Y = 300 });
        p.Macros[0].BeforeActions.Add(new MacroAction { Kind = "KeyTap" });
        p.Macros[0].AfterActions.Add(new MacroAction { Kind = "Move", X = 300, Y = 500 });
        p.Macros[1].Enabled = false;
        p.Battle = new BattleSettings { Left = -350, Top = 380, Right = 160, Bottom = 501 };
        Throws(() => ClientMigration.Convert(p, area), "out-of-bounds calibration aborts entire migration");
        Check(p.Macros[0].Client == null && p.Macros[0].BeforeActions[0].Client == null &&
            p.Battle.ClientTopLeft == null, "conversion failure leaves source unchanged");
        p.Battle.Bottom = 500;
        var migrated = ClientMigration.Convert(p, area);
        var loaded = ProfileStore.Deserialize(ProfileStore.Serialize(migrated));
        var m = loaded.Macros[0];
        Check(loaded.Version == 4 && m.Client.X == .75 && m.Client.Y == .25 && loaded.Macros[1].Client.X == .25,
            "v4 stores client fractions and includes disabled rows");
        Check(m.BeforeActions[0].Client.X == .5 && m.BeforeActions[1].Client == null && m.AfterActions[0].Client.Y == 1,
            "extra coordinates migrate without changing keyboard actions");
        Check(loaded.Battle.ClientTopLeft.Y == .7 && loaded.Battle.ClientBottomRight.Y == 1 &&
            loaded.Battle.Calibrated, "hand calibration survives v4 reload");
        var convertedAgain = ClientMigration.Convert(loaded, new ClientArea { Width = 1920, Height = 1080 });
        Check(convertedAgain.Macros[0].Client.X == .75 && convertedAgain.Battle.ClientTopLeft.Y == .7,
            "conversion never transforms a normalized point twice");
        Throws(() => ProfileStore.Deserialize("""{"Version":4,"Macros":[{"Key":"E","Client":{"X":0.1}}]}"""), "missing Y rejected");
        Throws(() => ProfileStore.Deserialize("""{"Version":4,"Macros":[{"Key":"E","Client":{"X":2,"Y":0.1}}]}"""), "invalid unit rejected");
        loaded.Battle.ClientBottomRight = null;
        Throws(loaded.Validate, "mixed calibration units rejected");
    }

    private static void BattleChecks()
    {
        var p = MakeProfile(true);
        var b = p.Battle = new BattleSettings();
        Check(b.RefreshHz == 160 && b.GameFps == 60 && b.VSync && b.Automatic && b.RecommendedMs == 7 &&
            b.KeyHoldMs == 7 && b.KeyToClickMs == 7 && b.ClickHoldMs == 7 && b.CycleMs == 7, "BAMT startup defaults");
        Check(b.RepeatClickMs == 0 && b.RepeatCycleMs == 16 && b.MouseCycleMs == 16 &&
            b.OpenKeyMs == 10 && b.OpenClickMs == 7 && b.OpenEscMs == 7 &&
            b.TargetDownMs == 0 && b.TargetHoldMs == 16 && b.TargetReturnMs == 16 && b.TargetCycleMs == 16,
            "KeyHold defaults for loops, opening and hand targets");
        var oldOpening = ProfileStore.Deserialize("""{"Version":3,"Battle":{"OpenClickMs":0,"OpenEscMs":0}}""").Battle;
        Check(oldOpening.OpenClickMs == 0 && oldOpening.OpenEscMs == 0, "keep explicit legacy opening gaps");
        var shared = ProfileStore.Deserialize("""{"Version":3,"Battle":{"RepeatCycleMs":23}}""").Battle;
        Check(shared.RepeatCycleMs == 23 && shared.MouseCycleMs == 23, "old shared repeat interval loads for both actions");
        shared.MouseCycleMs = 8;
        Check(ProfileStore.Deserialize(ProfileStore.Serialize(new Profile { Battle = shared })).Battle.MouseCycleMs == 8 &&
            shared.RepeatCycleMs == 23, "mouse-only interval round trips independently");
        b.VSync = false;
        b.RefreshHz = 144;
        Check(b.RecommendedMs == 20, "unsynced ignores refresh rate");
        b.VSync = true; b.ApplyRecommendation();
        Check(b.RecommendedMs == 7 && b.KeyHoldMs == 7 && b.KeyToClickMs == 7 &&
            b.ClickHoldMs == 7 && b.CycleMs == 7, "synced rounds up to one refresh");
        b.Automatic = false; b.CycleMs = 10;
        b.Left = -900; b.Top = 800; b.Right = -500; b.Bottom = 1000; b.Slots = 5; b.Reverse = true;
        p.Macros[0].Technique = Technique.FastPlay; p.Macros[0].SkillKey = "5";
        p.Macros[1].Technique = Technique.HandTarget;
        string json = ProfileStore.Serialize(p);
        var copy = ProfileStore.Deserialize(json);
        Check(copy.Version == 3 && copy.Battle.Reverse && copy.Battle.Left == -900 &&
            copy.Battle.CycleMs == 10 && copy.Macros[0].SkillKey == "5" && ProfileStore.Serialize(copy) == json,
            "v3 presets, manual timing and negative coordinates round trip");
        Throws(() => new BattleSettings().CheckBinding(p.Macros[1]), "missing calibration blocks hand output");
        Throws(() => new BattleSettings { RepeatCycleMs = 0 }.Validate(), "repeat cannot spin");
        Throws(() => new BattleSettings { MouseCycleMs = 0 }.Validate(), "mouse-only loop cannot spin");
        new BattleSettings { RepeatClickMs = 12, RepeatCycleMs = 0 }.Validate();
        Throws(() => new BattleSettings { SlotKeys = null }.Validate(), "missing hand keys rejected");
        Throws(() => new BattleSettings { Left = 10, Right = 2, Bottom = 10 }.Validate(), "inverted box rejected");
        Throws(() => new BattleSettings { GameFps = 0 }.Validate(), "zero frame rate rejected");
        Throws(() => new BattleSettings { TargetHoldMs = 60001 }.Validate(), "hold upper bound");
        b.SlotKeys[0] = "F8";
        Throws(p.Validate, "reserved hand keys rejected");
        Check(copy.Battle.SlotKeys[0] == "1", "loaded slot keys are independent");
        copy.Macros[0].SkillKey = copy.Macros[0].Key;
        copy.Macros[1].Key = "2";
        var sameKey = ProfileStore.Deserialize(ProfileStore.Serialize(copy));
        sameKey.Battle.CheckBinding(sameKey.Macros[1]);
        Check(sameKey.Macros[0].SkillKey == sameKey.Macros[0].Key && sameKey.Macros[1].Key == "2",
            "fast play and hand slots accept the trigger as an output");
        var intervals = sameKey.Battle;
        intervals.SetIntervals("spam_1", new[] { 8, 24 }, true);
        var cloned = intervals.Copy();
        cloned.PresetIntervals["spam_1"][1] = 50;
        Check(intervals.Intervals("spam_1")[1] == 24, "preset interval drafts are independent");
        cloned.SetIntervals("spam_1", new[] { 0, 0 }, true);
        Throws(cloned.Validate, "per-skill zero-delay spin rejected");
        cloned.PresetIntervals["spam_1"] = new[] { 60001, 3 };
        Throws(cloned.Validate, "per-skill upper bound checked");
        cloned.PresetIntervals["spam_1"] = new[] { 5 };
        Throws(cloned.Validate, "truncated per-skill interval list rejected");
        cloned.UseSharedIntervals("spam_1");
        Check(cloned.PresetIntervals == null, "clearing custom timing restores legacy serialization");
    }

    private static void TestLanguages()
    {
        Check(L.ResolveLanguage("zh-TW", null) == "zh-CN", "Chinese OS cultures default to Chinese");
        Check(L.ResolveLanguage("en-US", null) == "en" && L.ResolveLanguage("de-DE", null) == "en", "other OS cultures default to English");
        Check(L.ResolveLanguage("zh-CN", "en") == "en" && L.ResolveLanguage("en-US", "zh-CN") == "zh-CN", "saved language overrides OS culture");
        Check(L.ResolveLanguage("zh-CN", "invalid") == "zh-CN", "invalid preference falls back to OS culture");
        string folder = Path.Combine(Path.GetTempPath(), "KeyHold-language-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        string path = Path.Combine(folder, "language.txt");
        try
        {
            L.Initialize(path, "en-US");
            Check(L.Language == "en" && new Profile().Name == "Default profile", "missing preference uses OS language and localized new-profile name");
            L.SavePreference(path, "zh-CN");
            Check(L.Language == "en", "saving language does not change a live worker's language");
            L.Initialize(path, "en-US");
            Check(L.Language == "zh-CN", "preference survives reopening");
            L.SavePreference(path, "en"); L.Initialize(path, "zh-CN");
            Check(L.Language == "en", "existing preference can be replaced repeatedly");
            File.SetAttributes(path, FileAttributes.ReadOnly);
            try
            {
                Throws(delegate { L.SavePreference(path, "zh-CN"); }, "unwritable preferences report failure instead of pretending to save");
                Check(File.ReadAllText(path) == "en" && L.Language == "en", "failed preference save preserves language and file contents");
            }
            finally { File.SetAttributes(path, FileAttributes.Normal); }
            File.WriteAllText(path, "corrupt"); L.Initialize(path, "zh-CN");
            Check(L.Language == "zh-CN", "damaged language preference does not prevent startup");
            Throws(delegate { L.SavePreference(path, "unsupported"); }, "unsupported preference is rejected before changing file");
            L.Language = "en";
            string error = null;
            try { new MacroAction { DurationMs = 0 }.Validate(); } catch (ArgumentException ex) { error = ex.Message; }
            Check(error != null && error.StartsWith("Duration must be"), "core validation errors are English");
            Check(L.F("第 {0} 行已取点：({1}, {2})", 3, -400, 900) == "Row 3 captured: (-400, 900)", "translated placeholders preserve negative coordinates and row numbers");
            Profile p = MakeProfile(true); p.Macros[0].BeforeActions.Add(new MacroAction { Kind = "KeyTap", Key = "1" });
            p.Macros[0].AfterActions.Add(new MacroAction { Kind = "Move", X = -100, Y = 200 });
            string json = ProfileStore.Serialize(p);
            string profilePath = Path.Combine(folder, "profile.json"); File.WriteAllText(profilePath, json);
            L.Language = "zh-CN"; Profile loaded = ProfileStore.Read(profilePath);
            Check(loaded.Name == "测试配置" && loaded.Macros[0].Label == "第一个", "changing UI language preserves user names and notes");
            Check(loaded.Macros[0].MouseMode == "Hold" && loaded.Macros[0].BeforeActions[0].Kind == "KeyTap" && loaded.Macros[0].AfterActions[0].Kind == "Move", "localized profiles retain stable action identifiers");
            Check(ProfileStore.Serialize(loaded) == json, "profiles round-trip identically between languages");
        }
        finally
        {
            L.Language = "zh-CN";
            foreach (string file in Directory.GetFiles(folder)) File.Delete(file);
            Directory.Delete(folder);
        }
    }
    private static void Run()
    {
        count += FeedbackTests.Run();
        TestLanguages();
        FakeMouse m = new FakeMouse(); MacroEngine e = new MacroEngine(m);
        e.Configure(MakeProfile(true)); e.Start();
        Check(e.KeyEvent(65, true), "down is intercepted");
        Check(e.MouseHeld && e.ActiveKey == 65, "press owns left button");
        for (int i = 0; i < 50; i++) e.KeyEvent(65, true);
        Check(m.Events.Count == 1, "repeat does not click again");
        Check(e.KeyEvent(65, false), "up is intercepted");
        Check(!e.MouseHeld && m.Events[1] == "up", "release immediately");
        Check(!e.KeyEvent(67, true) && !e.KeyEvent(67, false), "unbound key passes through");

        m.Events.Clear(); e.KeyEvent(65, true); e.KeyEvent(66, true);
        Check(String.Join("|", m.Events.ToArray()) == "down:100,200|move:-300,400", "new press moves while keeping the original button hold");
        e.KeyEvent(65, false);
        Check(e.ActiveKey == 66 && e.MouseHeld && m.Events.Count == 2, "old key-up does not release newer hold");
        e.KeyEvent(66, false); Check(!e.MouseHeld, "new key-up releases");

        m.Events.Clear(); e.KeyEvent(65, true); e.KeyEvent(66, true); e.KeyEvent(66, false);
        Check(!e.MouseHeld && e.ActiveKey == 0, "does not fall back to old held key");
        e.KeyEvent(65, true); Check(m.Events.Count == 3, "auto-repeat of superseded held key does not reactivate");
        e.KeyEvent(65, false); e.KeyEvent(65, true);
        Check(e.ActiveKey == 65 && m.Events.Count == 4, "release and re-press reactivates");
        e.Stop(); Check(!e.Enabled && !e.MouseHeld, "pause releases");
        Check(e.KeyEvent(65, false), "paired key-up stays intercepted after pause");
        Check(!e.KeyEvent(65, true), "new press while paused passes through");
        e.Start(); e.KeyEvent(65, true);
        Check(!e.MouseHeld, "enabling while already held does not fire");
        Check(!e.KeyEvent(65, false), "key-up of native down passes through");
        e.KeyEvent(65, true); e.Stop();
        e.Configure(MakeProfile(false));
        Check(e.KeyEvent(65, false), "reconfigure preserves old suppression pair");
        e.Start(); Check(!e.KeyEvent(65, true) && e.MouseHeld, "optional pass-through still fires macro");
        Check(!e.KeyEvent(65, false), "pass-through up");
        e.Stop(); e.MarkAlreadyDown(66); e.Start(); e.KeyEvent(66, true);
        Check(!e.MouseHeld, "physical held startup key ignored"); e.KeyEvent(66, false);

        Profile disabled = MakeProfile(true); disabled.Macros[0].Enabled = false;
        e.Configure(disabled); e.Start(); Check(!e.KeyEvent(65, true) && !e.MouseHeld, "disabled macro ignored"); e.KeyEvent(65, false); e.Stop();
        Profile empty = new Profile(); e.Configure(empty); Throws(delegate { e.Start(); }, "empty profile cannot start");
        Profile dup = MakeProfile(true); dup.Macros[1].Key = "A"; Throws(delegate { dup.Validate(); }, "duplicate key rejected");
        Profile reserved = MakeProfile(true); reserved.Macros[0].Key = "F12"; Throws(delegate { reserved.Validate(); }, "emergency key reserved");
        reserved.Macros[0].Key = "F6"; Throws(delegate { reserved.Validate(); }, "capture key reserved");
        reserved.Macros[0].Key = "F8"; Throws(delegate { reserved.Validate(); }, "toggle key reserved");
        reserved.Macros[0].Key = "LControlKey"; Throws(delegate { reserved.Validate(); }, "modifier is not a macro key");
        Profile max = new Profile();
        for (int i = 0; i < 15; i++) max.Macros.Add(new Macro { Key = ((char)('A' + i)).ToString() });
        max.Validate(); Check(max.Macros.Count == 15, "15 macros accepted");
        max.Macros.Add(new Macro { Key = "P" }); Throws(delegate { max.Validate(); }, "16 macros rejected");
        Profile badVersion = MakeProfile(true); badVersion.Version = 5; Throws(delegate { badVersion.Validate(); }, "unsupported schema rejected");
        Profile badName = MakeProfile(true); badName.Name = " "; Throws(delegate { badName.Validate(); }, "empty name rejected");

        e.Configure(MakeProfile(true)); e.Start(); m.FailPress = true;
        Throws(delegate { e.KeyEvent(65, true); }, "press error surfaced");
        Check(!e.Enabled && !e.MouseHeld && m.Events[m.Events.Count - 1] == "up", "partial press failure attempts release and disables");
        Check(e.KeyEvent(65, false), "failed press retains suppression pair");
        m.FailPress = false; e.Start(); e.KeyEvent(65, true); m.FailRelease = true;
        Throws(delegate { e.Stop(); }, "release error surfaced");
        Check(e.MouseHeld && !e.Enabled, "failed release keeps retry latch");
        Throws(delegate { e.Start(); }, "cannot restart with unresolved release");
        m.FailRelease = false; e.Stop(); Check(!e.MouseHeld, "subsequent release retry succeeds");
        e.KeyEvent(65, false);

        ContinuousHoldTests();
        SequenceTests.Run(Check, Throws);

        string dir = Path.Combine(Path.GetTempPath(), "KeyHoldMacroTests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            string path = Path.Combine(dir, "profile.json");
            Profile p = MakeProfile(true); p.Name = "中文配置 测试";
            ProfileStore.Write(path, p); Profile loaded = ProfileStore.Read(path);
            Check(loaded.Name == p.Name && loaded.Macros[0].Label == "第一个", "Unicode roundtrip");
            Check(loaded.Macros[1].X == -300 && loaded.SuppressKeys && loaded.PauseOnFocusLoss, "coordinates and options preserved");
            p.Name = "第二版"; ProfileStore.Write(path, p);
            Check(ProfileStore.Read(path).Name == "第二版", "atomic replacement saves new revision");
            Check(ProfileStore.Read(path + ".bak").Name == "中文配置 测试", "previous revision backup retained");
            File.WriteAllText(path, "{invalid"); Throws(delegate { ProfileStore.Read(path); }, "corrupt JSON rejected");
            File.WriteAllText(path, "null"); Throws(delegate { ProfileStore.Read(path); }, "null JSON rejected");
            File.WriteAllText(path, new string('x', 1024 * 1024 + 1)); Throws(delegate { ProfileStore.Read(path); }, "oversized JSON rejected");
        }
        finally { Directory.Delete(dir, true); }
        Console.WriteLine("PASS: " + count + " checks.");
    }

    private static void ContinuousHoldTests()
    {
        Profile p = new Profile();
        p.Macros.Add(new Macro { Key = "E", X = 100, Y = 200 });
        p.Macros.Add(new Macro { Key = "F", X = -300, Y = 400 });
        p.Macros.Add(new Macro { Key = "G", X = 500, Y = 600 });
        FakeMouse m = new FakeMouse(); MacroEngine e = new MacroEngine(m);
        e.Configure(p); e.Start();
        Check(e.KeyEvent(69, true) && e.KeyEvent(70, true), "E and F down are intercepted");
        for (int i = 0; i < 50; i++) { e.KeyEvent(69, true); e.KeyEvent(70, true); }
        Check(String.Join("|", m.Events.ToArray()) == "down:100,200|move:-300,400", "E to F has exactly one down and one move, including repeats");
        Check(e.KeyEvent(69, false) && e.MouseHeld && e.ActiveKey == 70 && m.Events.Count == 2, "releasing E keeps F held without output");
        Check(e.KeyEvent(70, false) && !e.MouseHeld && String.Join("|", m.Events.ToArray()) == "down:100,200|move:-300,400|up", "E down, F down, E up, F up releases only at the end");

        m.Events.Clear();
        e.KeyEvent(69, true); e.KeyEvent(70, true); e.KeyEvent(71, true);
        e.KeyEvent(70, false); e.KeyEvent(69, false);
        Check(e.ActiveKey == 71 && e.MouseHeld && m.Events.Count == 3, "three-key chain ignores superseded releases");
        e.KeyEvent(71, false);
        Check(String.Join("|", m.Events.ToArray()) == "down:100,200|move:-300,400|move:500,600|up", "three targets share a single button hold");

        m.Events.Clear();
        e.KeyEvent(69, true); e.KeyEvent(70, true); e.KeyEvent(69, false); e.KeyEvent(69, true);
        e.KeyEvent(70, false); e.KeyEvent(69, false);
        Check(String.Join("|", m.Events.ToArray()) == "down:100,200|move:-300,400|move:100,200|up", "re-pressing a superseded key moves back without an extra click");

        m.Events.Clear();
        e.KeyEvent(69, true); e.KeyEvent(70, true); e.Stop();
        Check(String.Join("|", m.Events.ToArray()) == "down:100,200|move:-300,400|up" && !e.MouseHeld, "pause releases a transferred hold");
        Check(e.KeyEvent(69, false) && e.KeyEvent(70, false), "pause retains both intercepted release pairs");

        p.SuppressKeys = false; e.Configure(p); e.Start(); m.Events.Clear();
        bool passed = !e.KeyEvent(69, true) && !e.KeyEvent(70, true) && !e.KeyEvent(69, false) && !e.KeyEvent(70, false);
        Check(passed && String.Join("|", m.Events.ToArray()) == "down:100,200|move:-300,400|up", "pass-through mode uses the same continuous hold");

        p.SuppressKeys = true; e.Configure(p); e.Start(); m.Events.Clear();
        e.KeyEvent(69, true); m.FailMove = true;
        Throws(delegate { e.KeyEvent(70, true); }, "override movement failure is surfaced");
        Check(!e.Enabled && !e.MouseHeld && e.ActiveKey == 0 && String.Join("|", m.Events.ToArray()) == "down:100,200|move:-300,400|up", "failed override releases the original hold and disables macros");
        Check(e.KeyEvent(69, false) && e.KeyEvent(70, false), "failed override preserves both intercepted release pairs");

        m.FailMove = false; e.Start(); e.KeyEvent(69, true); m.FailMove = true; m.FailRelease = true;
        Throws(delegate { e.KeyEvent(70, true); }, "override failure with release failure is surfaced");
        Check(!e.Enabled && e.MouseHeld, "failed override cleanup keeps the retry latch");
        Throws(delegate { e.Start(); }, "unresolved override cleanup prevents restart");
        m.FailMove = false; m.FailRelease = false; e.Stop();
        Check(!e.MouseHeld, "override cleanup can be retried");
        e.KeyEvent(69, false); e.KeyEvent(70, false);

        // Every supported macro key can take ownership; no E/F-specific branch.
        foreach (KeyValuePair<string, int> key in KeyCatalog.Keys)
        {
            string older = key.Key == "E" ? "F" : "E";
            Profile all = new Profile();
            all.Macros.Add(new Macro { Key = older, X = 100, Y = 200 });
            all.Macros.Add(new Macro { Key = key.Key, X = -300, Y = 400 });
            e.Configure(all); e.Start(); m.Events.Clear();
            e.KeyEvent(KeyCatalog.Keys[older], true); e.KeyEvent(key.Value, true);
            e.KeyEvent(KeyCatalog.Keys[older], false); e.KeyEvent(key.Value, false);
            Check(!e.MouseHeld && e.ActiveKey == 0 && String.Join("|", m.Events.ToArray()) == "down:100,200|move:-300,400|up", "continuous override for " + key.Key);
        }
        e.Stop();
    }
}
