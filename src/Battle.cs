using System;
using System.Collections.Generic;
using System.Text.Json.Serialization;

namespace KeyHoldMacro;

[JsonConverter(typeof(JsonStringEnumConverter<Technique>))]
public enum Technique
{
    Custom, FastPlay, SkillRepeat, FixedHold, PointReturn, FrameFast, FrameSlow,
    PausePlay, HandTarget, Skill, Pause, ClickRepeat
}

public sealed class BattleSettings
{
    // BAMT Next starts with VSync at 160 Hz. The FPS setting applies when sync is off.
    public const int DefaultRefreshHz = 160;
    public const int DefaultStageMs = (1000 + DefaultRefreshHz - 1) / DefaultRefreshHz;
    public int RefreshHz { get; set; } = DefaultRefreshHz;
    public int GameFps { get; set; } = 60;
    public bool VSync { get; set; } = true;
    public bool Automatic { get; set; } = true;
    public int KeyHoldMs { get; set; } = DefaultStageMs;
    public int KeyToClickMs { get; set; } = DefaultStageMs;
    public int ClickHoldMs { get; set; } = DefaultStageMs;
    public int CycleMs { get; set; } = DefaultStageMs;

    public int FastEscMs { get; set; } = 16;
    public int SlowEscMs { get; set; } = 50;
    public int RepeatClickMs { get; set; }
    public int RepeatCycleMs { get; set; }
    public int MouseCycleMs { get; set; }

    // Early v3 profiles had one shared interval. An explicit MouseCycleMs overrides it.
    [JsonConstructor]
    public BattleSettings(int repeatCycleMs = 16)
    {
        RepeatCycleMs = MouseCycleMs = repeatCycleMs;
    }

    public int OpenKeyMs { get; set; } = 10;
    public int OpenClickMs { get; set; } = 7;
    public int OpenEscMs { get; set; } = 7;
    // Profile-local exceptions to the BAauto group intervals. The array follows
    // the action order (key/click/next or Esc/key/click/Esc), independent of rebinding.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Dictionary<string, int[]> PresetIntervals { get; set; }

    internal static bool CanOverride(string role) =>
        role.Length == 6 && role[5] is >= '1' and <= '5' &&
        (role.StartsWith("spam_", StringComparison.Ordinal) || role.StartsWith("card_", StringComparison.Ordinal));

    internal bool HasOverride(string role) => PresetIntervals?.ContainsKey(role) == true;

    internal int[] Intervals(string role)
    {
        if (HasOverride(role)) return (int[])PresetIntervals[role].Clone();
        return role switch
        {
            "frame_fast" => new[] { FastEscMs },
            "frame_slow" => new[] { SlowEscMs },
            "click_spam" => new[] { MouseCycleMs },
            _ when role.StartsWith("spam_") => new[] { RepeatClickMs, RepeatCycleMs },
            _ when role.StartsWith("card_") => new[] { OpenKeyMs, OpenClickMs, OpenEscMs },
            _ => Array.Empty<int>()
        };
    }

    internal void UseSharedIntervals(string role)
    {
        if (PresetIntervals?.Remove(role) == true && PresetIntervals.Count == 0) PresetIntervals = null;
    }

    internal void SetIntervals(string role, int[] values, bool individual)
    {
        if (individual && CanOverride(role))
        {
            (PresetIntervals ??= new())[role] = (int[])values.Clone();
            return;
        }
        switch (role)
        {
            case "frame_fast": FastEscMs = values[0]; break;
            case "frame_slow": SlowEscMs = values[0]; break;
            case "click_spam": MouseCycleMs = values[0]; break;
            default:
                if (role.StartsWith("spam_")) (RepeatClickMs, RepeatCycleMs) = (values[0], values[1]);
                else if (role.StartsWith("card_")) (OpenKeyMs, OpenClickMs, OpenEscMs) = (values[0], values[1], values[2]);
                break;
        }
    }

    internal BattleSettings ForPreset(string role)
    {
        if (!HasOverride(role)) return this;
        var result = (BattleSettings)MemberwiseClone();
        result.PresetIntervals = null;
        result.SetIntervals(role, PresetIntervals[role], false);
        return result;
    }

    public int TargetDownMs { get; set; }
    public int TargetHoldMs { get; set; } = 16;
    public int TargetReturnMs { get; set; } = 16;
    public int TargetCycleMs { get; set; } = 16;
    public int PinMs { get; set; } = 16;
    public int PointHoldMs { get; set; } = 10;
    public int PointReturnMs { get; set; } = 50;

    public int Left { get; set; }
    public int Top { get; set; }
    public int Right { get; set; }
    public int Bottom { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public ClientPoint ClientTopLeft { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public ClientPoint ClientBottomRight { get; set; }
    public int Slots { get; set; } = 3;
    public bool Reverse { get; set; }
    public string[] SlotKeys { get; set; } = new[] { "1", "2", "3", "4", "5" };

    [JsonIgnore] public int EffectiveRate => VSync ? RefreshHz : GameFps;
    [JsonIgnore] public int RecommendedMs => ((VSync ? 1000 : 1200) + EffectiveRate - 1) / EffectiveRate;
    [JsonIgnore] public bool Calibrated => ClientTopLeft != null
        ? ClientBottomRight != null && ClientBottomRight.X > ClientTopLeft.X && ClientBottomRight.Y > ClientTopLeft.Y
        : Right - Left >= Slots && Bottom > Top;

    public void ApplyRecommendation() =>
        KeyHoldMs = KeyToClickMs = ClickHoldMs = CycleMs = RecommendedMs;

    public BattleSettings Copy()
    {
        var b = (BattleSettings)MemberwiseClone();
        b.SlotKeys = (string[])SlotKeys.Clone();
        if (PresetIntervals != null)
        {
            b.PresetIntervals = new();
            foreach (var pair in PresetIntervals) b.PresetIntervals.Add(pair.Key, (int[])pair.Value.Clone());
        }
        return b;
    }

    public static BattleSettings Resolve(BattleSettings settings)
    {
        var b = settings?.Copy() ?? new BattleSettings();
        if (b.Automatic) b.ApplyRecommendation();
        return b;
    }

    public static bool UsesSkill(Technique mode) =>
        mode is Technique.FastPlay or Technique.SkillRepeat or Technique.PausePlay or Technique.Skill;

    public void Validate()
    {
        if (RefreshHz is < 30 or > 1000 || GameFps is < 30 or > 1000)
            throw new ArgumentException(L.T("刷新率和帧率须为 30～1000。"));
        foreach (int ms in new[] { KeyHoldMs, ClickHoldMs, MouseCycleMs, TargetHoldMs, PinMs, PointHoldMs })
            if (ms is < 1 or > 60000) throw new ArgumentException(L.T("按住时长和重复周期须为 1～60000 ms。"));
        foreach (int ms in new[] { KeyToClickMs, CycleMs, FastEscMs, SlowEscMs, RepeatClickMs, RepeatCycleMs,
            OpenKeyMs, OpenClickMs, OpenEscMs, TargetDownMs, TargetReturnMs, TargetCycleMs, PointReturnMs })
            if (ms is < 0 or > 60000) throw new ArgumentException(L.T("动作间隔须为 0～60000 ms。"));
        if (RepeatClickMs == 0 && RepeatCycleMs == 0)
            throw new ArgumentException(L.T("技能连点的两段间隔不能同时为 0。"));
        if (PresetIntervals != null)
            foreach (var pair in PresetIntervals)
            {
                int[] gaps = pair.Value;
                bool spam = pair.Key.StartsWith("spam_");
                if (!CanOverride(pair.Key) || gaps == null || gaps.Length != (spam ? 2 : 3) ||
                    Array.Exists(gaps, gap => gap is < 0 or > 60000))
                    throw new ArgumentException(L.F("无效的预设时序：{0}", pair.Key));
                if (spam && gaps[0] == 0 && gaps[1] == 0)
                    throw new ArgumentException(L.T("技能连点的两段间隔不能同时为 0。"));
            }
        if (Slots is not (3 or 5) || SlotKeys == null || SlotKeys.Length != 5 ||
            Array.Exists(SlotKeys, key => !KeyCatalog.TryGet(key, out _)) ||
            new HashSet<string>(new ArraySegment<string>(SlotKeys, 0, Slots)).Count != Slots)
            throw new ArgumentException(L.T("请选择 3 或 5 格手牌，每格按键须有效且互不重复。"));
        foreach (int pixel in new[] { Left, Top, Right, Bottom })
            if (pixel is < -100000 or > 100000) throw new ArgumentException(L.T("坐标超出支持范围。"));
        ClientTopLeft?.Validate();
        ClientBottomRight?.Validate();
        if ((ClientTopLeft == null) != (ClientBottomRight == null) || (ClientTopLeft != null && !Calibrated))
            throw new ArgumentException(L.T("请按左上、右下的顺序校准整个手牌区。"));
        if (!Calibrated && (Left != 0 || Top != 0 || Right != 0 || Bottom != 0))
            throw new ArgumentException(L.T("请按左上、右下的顺序校准整个手牌区。"));
    }

    public void CheckBinding(Macro macro)
    {
        if (macro.Technique == Technique.HandTarget && !Calibrated)
            throw new ArgumentException(L.T("启用手牌定点前，请先校准手牌区。"));
        if (macro.Key == "Escape" && macro.Technique is Technique.Pause or Technique.PausePlay or Technique.FrameFast or Technique.FrameSlow)
            throw new ArgumentException(L.T("暂停动作的触发键不能是 Escape。"));
    }
}
