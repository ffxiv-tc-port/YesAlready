using Dalamud.Game.ClientState.Conditions;
using Dalamud.Plugin.Services;
using ECommons.GameHelpers;
using Lumina.Excel.Sheets;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using YesAlready.IPC;

namespace YesAlready.BaseFeatures;

public abstract class TextMatchingFeature : AddonFeature
{
    /// <summary>
    /// PostSetup 時視窗還沒準備好的話，最多再等這麼多畫格。60 畫格約 1 秒，足以涵蓋
    /// 「Setup 完成但同一幀還沒 Show」的空窗，又不會在真的永遠不顯示的視窗上纏太久。
    /// </summary>
    private const int ReadyRetryFrames = 60;

    /// <summary>
    /// 距離上一次評估超過這麼久，就當作是換了一個新的對話框，log 重新印一次。
    /// 掛在 PostUpdate 上的功能每畫格都會評估，所以只要有這麼長的空檔就一定是關掉了。
    /// </summary>
    private const long DecisionLogResetMs = 1000;

    private string? _retryAddonName;
    private int _retryFramesLeft;
    private bool _retrySubscribed;

    private string? _lastLoggedText;
    private bool _lastLoggedProceeding;
    private long _lastDecisionTick;

    protected override bool IsEnabled() => true;
    protected abstract unsafe string GetSetLastSeenText(AtkUnitBase* atk);
    protected abstract unsafe object? ShouldProceed(string text, AtkUnitBase* atk);
    protected abstract unsafe void Proceed(AtkUnitBase* atk, object? matchingNode = null);

    public override void Disable()
    {
        CancelRetry();
        base.Disable();
    }

    protected override unsafe void HandleAddonEvent(AddonEvent eventType, AddonArgs addonInfo, AtkUnitBase* atk)
    {
        if (!P.Active) return;

        if (eventType is AddonEvent.PreFinalize && addonInfo.AddonName is "SelectString" or "SelectIconString")
        {
            SetEntry();
            return;
        }

        if (!GenericHelpers.IsAddonReady(atk))
        {
            if (addonInfo.AddonName is "Talk") return; // don't bother logging this
            Log("Addon not ready");

            // PostSetup 只會來一次，而視窗在 Setup 當下可能還沒被 Show（道具交易的確認框就是這樣）：直接 return 的話
            // 這個對話框就再也不會被檢查一次——沒有錯誤、沒有訊息，症狀只是「沒有自動點」。
            // 所以掛在畫格更新上重試，並且每次都用名稱重新解析位址，絕不跨幀保存原生指標。
            if (eventType is AddonEvent.PostSetup)
                ScheduleRetry(addonInfo.AddonName);
            return;
        }

        CancelRetry();
        Process(atk);
    }

    private unsafe void Process(AtkUnitBase* atk, bool fromRetry = false)
    {
        var text = GetSetLastSeenText(atk);
        var matchingNode = ShouldProceed(text, atk);
        var proceeding = matchingNode is not null;

        if (ShouldLogDecision(text, proceeding))
        {
            Log($"text={text}");
            Log(proceeding ? "Proceeding" : "Not proceeding");
        }

        if (matchingNode is null) return;

        // 重試 tick 訂閱得晚，同一幀排在交易自動確認之後：那邊已按過這一扇就讓開。PostSetup 當幀照舊不查。
        if (fromRetry && AddonPressGuard.IsAnsweredOrFinalizing(atk))
        {
            PluginLog.Information($"[{GetType().Name}] 視窗晚就緒、要按之前發現這一扇已經被按過或正在關閉，這次不按。");
            return;
        }

        Proceed(atk, matchingNode);
    }

    /// <summary>
    /// 判斷這次的評估結果值不值得寫一行 log。Talk 這類掛在 PostUpdate 上的功能，
    /// 對話框開著就是每一畫格評估一次，逐次印會把整份 log 洗掉，而且連續幾百行的內容一模一樣。
    /// 只有「看到的文字」或「要不要動作」跟上一次不同時才印；另外距離上一次評估
    /// 超過 <see cref="DecisionLogResetMs"/> 毫秒就視為換了一個對話框，重新印一次，
    /// 這樣「同一個 NPC 再講一次話」不會被誤當成重複而整段消失。只影響 log，不影響判斷與動作。
    /// </summary>
    private bool ShouldLogDecision(string text, bool proceeding)
    {
        var now = Environment.TickCount64;
        var stale = _lastDecisionTick == 0 || now - _lastDecisionTick > DecisionLogResetMs;
        var changed = stale
            || proceeding != _lastLoggedProceeding
            || !string.Equals(text, _lastLoggedText, StringComparison.Ordinal);

        _lastDecisionTick = now;
        if (!changed) return false;

        _lastLoggedText = text;
        _lastLoggedProceeding = proceeding;
        return true;
    }

    private void ScheduleRetry(string addonName)
    {
        _retryAddonName = addonName;
        _retryFramesLeft = ReadyRetryFrames;
        if (_retrySubscribed) return;
        Svc.Framework.Update += OnRetryTick;
        _retrySubscribed = true;
    }

    private void CancelRetry()
    {
        _retryAddonName = null;
        if (!_retrySubscribed) return;
        Svc.Framework.Update -= OnRetryTick;
        _retrySubscribed = false;
    }

    private unsafe void OnRetryTick(IFramework framework)
    {
        // 重試是掛在畫格更新上的，不經過 OnAddonEvent 的閘門 ⇒ 暫停要在這裡自己判一次，
        // 否則暫停之前排下的那次重試會在暫停期間把窗按掉。
        if (_retryAddonName is not { } addonName || !P.Active || BotherPauses.IsMuted(Key))
        {
            CancelRetry();
            return;
        }

        if (--_retryFramesLeft < 0)
        {
            Log($"Gave up waiting for {addonName} to become ready");
            CancelRetry();
            return;
        }

        if (!GenericHelpers.TryGetAddonByName<AtkUnitBase>(addonName, out var atk) || atk == null) return;
        if (!GenericHelpers.IsAddonReady(atk)) return;

        Log($"Addon became ready after {ReadyRetryFrames - _retryFramesLeft} frame(s)");
        CancelRetry();
        Process(atk, fromRetry: true);
    }

    private static readonly ConditionalWeakTable<string, string> RegexBodies = new();

    // 規則字串是設定裡長駐的同一個實例：每幀評估的 Talk 不必每次 Trim 出新字串。
    private static string RegexBody(string foldedPattern)
        => RegexBodies.GetValue(foldedPattern, static p => p.Trim('/'));

    protected bool EntryMatchesText(string pattern, string text, bool isRegex)
    {
        if (string.IsNullOrEmpty(pattern)) return false;
        // 兩邊都折成 U+30FB 再比（見 MiddleDot）；log 照舊印使用者原文與遊戲原文。
        var foldedPattern = MiddleDot.FoldRule(pattern);
        var foldedText = MiddleDot.Fold(text);
        if (isRegex)
        {
            try
            {
                var regex = RegexExtensions.TryCreateRegex(RegexBody(foldedPattern), RegexOptions.Compiled | RegexOptions.IgnoreCase);
                if (regex is null)
                {
                    LogError($"Invalid regex pattern {pattern}");
                    return false;
                }

                if (regex.IsMatch(foldedText))
                {
                    if (VerboseRecorded) LogVerbose($"Matched on regex {pattern} ({text})");
                    return true;
                }
            }
            catch (Exception ex)
            {
                LogError($"Invalid regex pattern {pattern}: {ex.Message}");
                return false;
            }
        }
        else if (foldedText.Contains(foldedPattern))
        {
            if (VerboseRecorded) LogVerbose($"Matched on text {pattern} ({text})");
            return true;
        }
        if (VerboseRecorded) LogVerbose($"No match on {pattern} ({text})");
        return false;
    }

    protected int? GetMatchingIndex(string pattern, string text, bool isRegex)
    {
        // 折疊是一對一換字，回傳的位置在原文上一樣成立。
        var foldedPattern = MiddleDot.FoldRule(pattern);
        var foldedText = MiddleDot.Fold(text);
        if (isRegex)
        {
            try
            {
                var regex = RegexExtensions.TryCreateRegex(RegexBody(foldedPattern), RegexOptions.Compiled | RegexOptions.IgnoreCase);
                if (regex is null)
                {
                    LogError($"Invalid regex pattern {pattern}");
                    return null;
                }

                var match = regex.Match(foldedText);
                if (match.Success)
                {
                    if (VerboseRecorded) LogVerbose($"Matched on regex {pattern} ({text})");
                    return match.Index;
                }
            }
            catch (Exception ex)
            {
                LogError($"Invalid regex pattern {pattern}: {ex.Message}");
                return null;
            }
        }
        else
        {
            var index = foldedText.IndexOf(foldedPattern, StringComparison.OrdinalIgnoreCase);
            if (index != -1)
            {
                if (VerboseRecorded) LogVerbose($"Matched on text {pattern} ({text})");
                return index;
            }
        }
        if (VerboseRecorded) LogVerbose($"No match on {pattern} ({text})");
        return null;
    }

    protected int? GetMatchingIndex(string[] entries, string pattern, bool isRegex)
    {
        for (var i = 0; i < entries.Length; i++)
        {
            if (EntryMatchesText(pattern, entries[i], isRegex))
                return i;
        }
        return null;
    }

    private void SetEntry()
    {
        try
        {
            Service.Watcher.LastSeenListSelection = Service.Watcher.LastSeenListIndex < Service.Watcher.LastSeenListEntries.Length ? Service.Watcher.LastSeenListEntries?[Service.Watcher.LastSeenListIndex].Text ?? string.Empty : string.Empty;
            Service.Watcher.LastSeenListTarget = Service.Watcher.LastSeenListTarget = Svc.Targets.Target != null ? Svc.Targets.Target.Name.GetText() ?? string.Empty : string.Empty;
        }
        catch { }
    }

    protected class LastEntry
    {
        public uint TargetDataId { get; set; }
        public string EntryText { get; set; } = string.Empty;
    }

    protected bool CheckRestrictions(ITextNode node)
    {
        if (node is IZoneRestrictedNode { ZoneRestricted: true } zoneNode)
        {
            var territory = Player.Territory;
            var row = GenericHelpers.GetRow<TerritoryType>(territory);
            var name = row is { } r ? CurrentZone.PlaceName(r) : null;
            var nameMatched = name is not null && EntryMatchesText(zoneNode.ZoneText, name, zoneNode.ZoneIsRegex);
            var codeMatched = !nameMatched
                              && ZoneTextRules.IsLegacyCodeMatch(zoneNode.ZoneText, zoneNode.ZoneIsRegex, P.TerritoryCodes.GetValueOrDefault(territory));
            if (!ZoneTextRules.IsRestrictionMet(row is not null, nameMatched, codeMatched))
            {
                Log(row is null
                    ? $"Zone restriction not met: current zone {territory} has no TerritoryType row (title / character select)"
                    : name is null
                        ? $"Zone restriction not met: zone {territory} has no place name and its internal code does not match {zoneNode.ZoneText}"
                        : $"Zone restriction not met: {name} does not match {zoneNode.ZoneText}");
                return false;
            }
        }

        if (node is ITargetRestrictedNode { TargetRestricted: true } targetNode)
        {
            if (Svc.Targets.Target is { Name: var name })
            {
                if (!EntryMatchesText(targetNode.TargetText, name.ToString(), targetNode.TargetIsRegex))
                {
                    Log($"Target restriction not met: {name} does not match {targetNode.TargetText}");
                    return false;
                }
            }
            else
            {
                Log($"Target restriction not met: No target selected");
                return false;
            }
        }

        if (node is IPlayerConditionRestrictedNode { RequiresPlayerConditions: true } playerConditionNode)
        {
            var conditions = playerConditionNode.PlayerConditions.Replace(" ", "").Split(',');
            Log($"[{nameof(IPlayerConditionRestrictedNode)}] Conditions: {string.Join(", ", conditions)}");
            if (!conditions.All(condition => Enum.TryParse<ConditionFlag>(condition.StartsWith('!') ? condition[1..] : condition, out var flag) && (condition.StartsWith('!') ? !Svc.Condition[flag] : Svc.Condition[flag])))
            {
                Log($"Matched on {node.Name}, but not all conditions were met");
                return false;
            }
        }

        if (node is INumberRestrictedNode { IsConditional: true } numberNode)
        {
            if (numberNode.ConditionalNumberRegex?.IsMatch(node.Name) ?? false)
            {
                PluginLog.Debug("AddonSelectYesNo: Is conditional matches");
                if (numberNode.ConditionalNumberRegex?.Match(node.Name) is { Success: true, Value: var result } && int.TryParse(result, out var value))
                {
                    PluginLog.Debug($"AddonSelectYesNo: Is conditional - {value}");
                    return numberNode.ComparisonType switch
                    {
                        ComparisonType.LessThan => value < numberNode.ConditionalNumber,
                        ComparisonType.GreaterThan => value > numberNode.ConditionalNumber,
                        ComparisonType.LessThanOrEqual => value <= numberNode.ConditionalNumber,
                        ComparisonType.GreaterThanOrEqual => value >= numberNode.ConditionalNumber,
                        ComparisonType.Equal => value == numberNode.ConditionalNumber,
                        _ => throw new Exception("Uncaught enum"),
                    };
                }
            }

            return false;
        }

        return true;
    }
}
