using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using YesAlready.IPC;

namespace YesAlready.Features;
public class CustomAddonCallbacks : BaseFeature
{
    /// <remarks>
    /// 🔴 每個 addon 名只掛一個監聽器：處理常式只送「第一條相符的啟用條目」，同名掛 N 個＝同一幀送 N 次。
    /// 空白名稱不掛：Dalamud 把空白名稱的監聽器當成「所有視窗」，會讓每一條條目多送一次。
    /// 比較用 Ordinal，與 Dalamud 的 addon 名比對相同。
    /// </remarks>
    public override void Enable()
    {
        base.Enable();
        var registered = new HashSet<string>(StringComparer.Ordinal);
        foreach (var node in C.CustomRootFolder.Children.OfType<CustomEntryNode>())
        {
            if (!node.Enabled) continue;
            if (string.IsNullOrWhiteSpace(node.Addon))
            {
                PluginLog.Information("[CustomAddonCallbacks] 有一條啟用中的自訂回呼沒有填視窗名稱，略過不掛（空白名稱會套到所有視窗）。");
                continue;
            }
            if (!registered.Add(node.Addon)) continue;

            PluginLog.Debug($"Registering callback for {node.Addon}");
            Svc.AddonLifecycle.RegisterListener(AddonEvent.PostSetup, node.Addon, AddonSetup);
        }
    }

    public override void Disable()
    {
        base.Disable();
        PluginLog.Debug("Unregistering all custom bothers");
        Svc.AddonLifecycle.UnregisterListener(AddonSetup);
    }

    public static void Toggle()
    {
        P.GetFeature<CustomAddonCallbacks>()?.Disable();
        P.GetFeature<CustomAddonCallbacks>()?.Enable();
    }

    protected static unsafe void AddonSetup(AddonEvent eventType, AddonArgs addonInfo)
    {
        // 這支是 static 的，拿不到實例 ⇒ 直接用類別簡名當鍵（BaseFeature.Key 就是 GetType().Name）。
        if (!P.Active || BotherPauses.IsMuted(nameof(CustomAddonCallbacks))) return;

        if (C.CustomRootFolder.Children.OfType<CustomEntryNode>().FirstOrDefault(x => x.Addon == addonInfo.AddonName && x.Enabled) is { } node)
        {
            var callbacks = CallbackToArray(node.CallbackParams);
            Callback.Fire((AtkUnitBase*)addonInfo.Addon.Address, node.UpdateState, callbacks);
        }
    }

    public static string CallbackToString(object[] args)
    {
        var sb = new StringBuilder();
        foreach (var obj in args)
        {
            if (obj is uint)
                sb.Append('u');
            else if (obj is string str && str.Contains(' '))
                sb.Append($"\"{str}\"");
            else
                sb.Append(obj.ToString());
            sb.Append(' ');
        }
        if (sb.Length >= 2)
            sb.Length -= 2;
        return sb.ToString();
    }

    public static object[] CallbackToArray(string args)
    {
        var rawValues = args.Split(' ');
        var valueArgs = new List<object>();

        var current = "";
        var inQuotes = false;

        for (var i = 0; i < rawValues.Length; i++)
        {
            if (!inQuotes)
            {
                if (rawValues[i].StartsWith('\"'))
                {
                    inQuotes = true;
                    current = rawValues[i].TrimStart('"');
                }
                else
                {
                    if (int.TryParse(rawValues[i], out var iValue)) valueArgs.Add(iValue);
                    else if (uint.TryParse(rawValues[i].TrimEnd('U', 'u'), out var uValue)) valueArgs.Add(uValue);
                    else if (bool.TryParse(rawValues[i], out var bValue)) valueArgs.Add(bValue);
                    else valueArgs.Add(rawValues[i]);
                }
            }
            else
            {
                if (rawValues[i].EndsWith('\"'))
                {
                    inQuotes = false;
                    current += " " + rawValues[i].TrimEnd('"');
                    valueArgs.Add(current);
                    current = "";
                }
                else
                    current += " " + rawValues[i];
            }
        }
        return [.. valueArgs];
    }
}
