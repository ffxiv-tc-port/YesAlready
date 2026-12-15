using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace YesAlready.IPC;

/// <summary>壓制租約的可攜形式（跨重載交接用）；<see cref="ExpiresAt"/> 是 <see cref="Environment.TickCount64"/> 座標。</summary>
internal readonly record struct LeaseRecord(Guid Id, string Owner, long ExpiresAt, int DurationMs, bool Legacy);

/// <summary>
/// 重載（含自動更新）時，把別的插件登記的壓制租約、bother 暫停與阻擋清單的自補型標記交給下一次載入。
/// </summary>
/// <remarks>
/// 🔑 放在 Dalamud 共享資料（行程內、不落地）：卸載時寫、載入時讀完立刻清空。遊戲重開就沒了是刻意的——
/// 到期時刻是 <see cref="Environment.TickCount64"/> 座標，持有者也不跨行程。
/// 🔴 還原必須排在 IPC 註冊之前：先註冊的話，消費端在還原前續約會拿到 false、改取新租約，舊的那把就沒人交回、壓到逾時。
/// 📌 <c>SetBotherEnabled(false)</c> 刻意不交接：它的既有契約是「直到重新開啟或 YesAlready 重新載入」。
/// </remarks>
internal static class ReloadCarryOver
{
    internal const string Tag = "YesAlready.ReloadCarryOver";
    private const string Version = "v1";

    /// <summary>載入時解出、等 <see cref="BlockListHandler"/> 建構時取走的自補型名字。</summary>
    private static string[]? pendingSelfRenewing;

    internal sealed class Decoded
    {
        public readonly List<LeaseRecord> Leases = [];
        public readonly List<(string Key, long Until)> Pauses = [];
        public readonly List<string> SelfRenewing = [];

        /// <summary>沒還原的項目與原因（給 log）。</summary>
        public readonly List<string> Dropped = [];
        public int Malformed;
    }

    /// <summary>編碼成一列一筆的字串（名字放最後一欄，含定位字元也不會錯欄）。</summary>
    internal static List<string> Encode(IEnumerable<LeaseRecord> leases, IEnumerable<(string Key, long Until)> pauses, IEnumerable<string> selfRenewing)
    {
        var lines = new List<string>();
        foreach (var l in leases)
            lines.Add(string.Join('\t', Version, "L", l.Id.ToString("N"), l.ExpiresAt.ToString(CultureInfo.InvariantCulture),
                l.DurationMs.ToString(CultureInfo.InvariantCulture), l.Legacy ? "1" : "0", l.Owner));
        foreach (var (key, until) in pauses)
            lines.Add(string.Join('\t', Version, "P", until.ToString(CultureInfo.InvariantCulture), key));
        foreach (var name in selfRenewing)
            lines.Add(string.Join('\t', Version, "S", name));
        return lines;
    }

    /// <summary>
    /// 解碼並過濾：到期的不還原；具名租約的持有者對得上一個<b>已安裝但沒載入</b>的插件時不還原
    /// （<paramref name="ownerLoaded"/> 回 <see langword="null"/>＝認不得這個名字，照到期時刻處理）。
    /// </summary>
    internal static Decoded Decode(IEnumerable<string> lines, long now, Func<string, bool?> ownerLoaded)
    {
        var d = new Decoded();
        foreach (var line in lines)
        {
            var f = line?.Split('\t', 7) ?? [];
            if (f.Length < 3 || f[0] != Version)
            {
                d.Malformed++;
                continue;
            }

            switch (f[1])
            {
                case "L" when f.Length == 7 && Guid.TryParseExact(f[2], "N", out var id)
                              && long.TryParse(f[3], NumberStyles.Integer, CultureInfo.InvariantCulture, out var expires)
                              && int.TryParse(f[4], NumberStyles.Integer, CultureInfo.InvariantCulture, out var duration):
                    var legacy = f[5] == "1";
                    var owner = f[6];
                    if (expires <= now)
                        d.Dropped.Add($"{owner} 的壓制租約（已到期）");
                    else if (!legacy && ownerLoaded(owner) == false)
                        d.Dropped.Add($"{owner} 的壓制租約（持有它的插件沒有載入）");
                    else
                        d.Leases.Add(new LeaseRecord(id, owner, Math.Min(expires, now + SuppressionLeases.MaxLeaseMilliseconds), duration, legacy));
                    break;

                case "P" when f.Length == 4 && long.TryParse(f[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out var until):
                    if (until <= now)
                        d.Dropped.Add($"「{f[3]}」的暫停（已到期）");
                    else
                        d.Pauses.Add((f[3], Math.Min(until, now + SuppressionLeases.MaxLeaseMilliseconds)));
                    break;

                case "S" when f.Length == 3:
                    d.SelfRenewing.Add(f[2]);
                    break;

                default:
                    d.Malformed++;
                    break;
            }
        }

        return d;
    }

    /// <summary>卸載時呼叫：IPC 已註銷之後、丟掉租約與暫停之前。</summary>
    internal static void Stash()
    {
        try
        {
            var leases = SuppressionLeases.ExportLive();
            var pauses = BotherPauses.ExportLive();
            var selfRenewing = Service.BlockListHandler?.SelfRenewingNames() ?? [];
            var lines = Encode(leases, pauses, selfRenewing);

            var shared = Svc.PluginInterface.GetOrCreateData<List<string>>(Tag, () => []);
            shared.Clear();
            shared.AddRange(lines);

            if (lines.Count != 0)
                PluginLog.Information($"[Reload] 卸載：{leases.Length} 把壓制租約、{pauses.Length} 筆 bother 暫停、{selfRenewing.Length} 個阻擋清單自補型標記交給下一次載入（同一場遊戲內重新載入時還原未到期的）。");
        }
        catch (Exception ex)
        {
            PluginLog.Warning($"[Reload] 卸載時保存壓制租約與暫停失敗，重新載入後它們不會還原：{ex.Message}");
        }
    }

    /// <summary>載入時呼叫：<c>ECommonsMain.Init</c> 之後、IPC 註冊（<c>SingletonServiceManager.Initialize</c>）之前。</summary>
    internal static void Restore()
    {
        try
        {
            if (!Svc.PluginInterface.TryGetData<List<string>>(Tag, out var shared) || shared.Count == 0)
                return;

            var lines = shared.ToArray();
            shared.Clear();

            var plugins = Svc.PluginInterface.InstalledPlugins.Select(p => (p.InternalName, p.Name, p.IsLoaded)).ToArray();
            var d = Decode(lines, Environment.TickCount64, owner =>
            {
                var known = plugins.Where(p => p.InternalName == owner || p.Name == owner).ToArray();
                return known.Length == 0 ? null : known.Any(p => p.IsLoaded);
            });

            SuppressionLeases.Import(d.Leases);
            BotherPauses.Import(d.Pauses);
            pendingSelfRenewing = [.. d.SelfRenewing];

            PluginLog.Information($"[Reload] 載入：還原 {d.Leases.Count} 把壓制租約"
                + (d.Leases.Count == 0 ? "" : $"（{string.Join("、", d.Leases.Select(l => l.Owner).Distinct(StringComparer.Ordinal))}）")
                + $"、{d.Pauses.Count} 筆 bother 暫停"
                + (d.Pauses.Count == 0 ? "" : $"（{string.Join("、", d.Pauses.Select(p => p.Key))}）")
                + $"、{d.SelfRenewing.Count} 個阻擋清單自補型標記"
                + (d.Dropped.Count == 0 ? "" : $"；沒還原：{string.Join("、", d.Dropped)}")
                + (d.Malformed == 0 ? "" : $"；{d.Malformed} 筆格式不認得（略過）")
                + "。");
        }
        catch (Exception ex)
        {
            PluginLog.Warning($"[Reload] 載入時還原壓制租約與暫停失敗，別的插件在重新載入前登記的暫停不會生效：{ex.Message}");
        }
    }

    /// <summary><see cref="BlockListHandler"/> 建構時取走（只取一次）。</summary>
    internal static string[] TakeSelfRenewing()
    {
        var names = pendingSelfRenewing ?? [];
        pendingSelfRenewing = null;
        return names;
    }
}
