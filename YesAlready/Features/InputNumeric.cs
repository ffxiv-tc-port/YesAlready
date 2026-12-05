using System;
using System.Linq;
using ValueType = FFXIVClientStructs.FFXIV.Component.GUI.ValueType;

namespace YesAlready.Features;

[AddonFeature(AddonEvent.PostSetup)]
internal class InputNumeric : TextMatchingFeature
{
    protected override unsafe string GetSetLastSeenText(AtkUnitBase* atk)
    {
        // 🔴 AtkValues 越界讀到的是堆積垃圾不是 null ⇒ 判空擋不住。這一格是**字串指標**，
        // 越界時等於拿任意 8 bytes 當 char* 解參考 → 攔不到的 AVE（corrupted-state exception）。
        // 讀不到就回空字串：下游的 EntryMatchesText 對空字串一律不匹配 ⇒ 這個對話框不自動點。
        var value = AtkValueSafety.Get(atk, 6);
        if (value == null)
        {
            PluginLog.Information($"[{nameof(InputNumeric)}] AtkValues 只有 {AtkValueSafety.CountOf(atk)} 格（需要 7），讀不到提示文字");
            Service.Watcher.LastSeenNumericsText = string.Empty;
            return string.Empty;
        }

        // 同一格只取一次共用，不要讀兩次（TOCTOU）。
        string text = value->String;
        Service.Watcher.LastSeenNumericsText = text;
        return text;
    }

    protected override unsafe object? ShouldProceed(string text, AtkUnitBase* atk)
    {
        var nodes = C.GetAllNodes().OfType<NumericsEntryNode>();
        foreach (var node in nodes)
        {
            if (!node.Enabled || string.IsNullOrEmpty(node.Text))
                continue;

            if (EntryMatchesText(node.Text, text, node.IsTextRegex))
                return node;
        }

        return null;
    }

    protected override unsafe void Proceed(AtkUnitBase* atk, object? matchingNode)
    {
        if (matchingNode is not NumericsEntryNode node) return;

        // AtkValues 的上界要驗到本區塊用到的最大索引 + 1（用到 [2] 與 [3]，所以是 4）。
        // min/max 是後面 Math.Clamp 的依據，讀到垃圾會讓夾限失效（甚至 min > max 直接丟例外），
        // 等於用一個隨機數量按下確認。讀不到就這一次不送，下一次事件再來。
        var minValue = AtkValueSafety.Get(atk, 2);
        var maxValue = AtkValueSafety.Get(atk, 3);
        if (minValue == null || maxValue == null)
        {
            PluginLog.Information($"[{nameof(InputNumeric)}] AtkValues 只有 {AtkValueSafety.CountOf(atk)} 格（需要 4），讀不到數量上下限，這次不送 callback");
            return;
        }

        // 改版後格位錯開時，讀到的不是整數或下限大於上限（Math.Clamp 會擲）：寧可這次不送，也不要送錯的數量。
        if (!TryReadBound(minValue, out var min) || !TryReadBound(maxValue, out var max) || min > max)
        {
            PluginLog.Information($"[{nameof(InputNumeric)}] 數量上下限那兩格不是預期的整數、或下限大於上限（[2] {minValue->Type}、[3] {maxValue->Type}），這次不送 callback");
            return;
        }

        Log("Selecting ok");
        var value = Math.Clamp(node.IsPercent ? (uint)Math.Ceiling(max * (node.Percentage / 100f)) : (uint)node.Quantity, min, max);
        Callback.Fire(atk, true, (int)value);
    }

    /// <summary>數量上下限那一格：只收 UInt 與非負的 Int，其餘型別回 <see langword="false"/>。</summary>
    internal static unsafe bool TryReadBound(AtkValue* v, out uint value)
    {
        switch (v->Type)
        {
            case ValueType.UInt:
                value = v->UInt;
                return true;
            case ValueType.Int when v->Int >= 0:
                value = (uint)v->Int;
                return true;
            default:
                value = 0;
                return false;
        }
    }
}
