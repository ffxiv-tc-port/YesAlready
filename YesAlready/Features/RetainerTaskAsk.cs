namespace YesAlready.Features;

[AddonFeature(AddonEvent.PostSetup)]
internal class RetainerTaskAsk : AddonFeature
{
    protected override bool IsEnabled() => C.RetainerTaskAskEnabled;

    protected override unsafe void HandleAddonEvent(AddonEvent eventType, AddonArgs addonInfo, AtkUnitBase* atk)
    {
        if (GenericHelpers.TryGetAddonMaster<AddonMaster.RetainerTaskAsk>(out var am))
        {
            // must be throttled, there's a little delay after setup before this is enabled.
            // 🔴🔴 這兩筆最快也是下一幀才跑,所以絕對不能把 am 捕獲進去:AddonMaster 的 Addon 在建構的當下就凍結、永不重解析,
            // 捕獲它等於跨幀保存原生指標;視窗在這之間被拆掉的話就是攔不到的 AccessViolationException。
            // 正解＝排入佇列時只留「要做什麼」,執行的當下才重新解析視窗。
            // 📌 重解是照型別名稱查 index 1:這扇關掉、30 秒內開了下一扇時會解到新的那扇 ⇒ 排入時記位址,每一步比對。
            var chain = new PressChain { Addon = (nint)am.Base };
            Service.TaskManager.Enqueue(() => IsAssignEnabled(chain), nameof(IsAssignEnabled));
            Service.TaskManager.Enqueue(() => Assign(chain), nameof(Assign));
        }
    }

    /// <summary>執行的當下重新解析視窗,再判派遣鈕能不能按。</summary>
    /// <remarks>
    /// 視窗不在、或按鈕(含它的 <c>OwnerNode</c>)還沒好時回 <see langword="false"/>,讓 TaskManager
    /// 照既有的等待/重試邏輯繼續等(收不了場時由它自己的 30 秒逾時清掉整條佇列),
    /// 而不是變成無法攔截的 <c>AccessViolationException</c>。
    /// </remarks>
    private unsafe bool IsAssignEnabled(PressChain chain)
        => !ChainStillOwned(chain, nameof(IsAssignEnabled))
           || GenericHelpers.TryGetAddonMaster<AddonMaster.RetainerTaskAsk>(out var am)
              && (!ChainOnSameWindow(chain, (nint)am.Base, nameof(IsAssignEnabled)) || GenericHelpers.IsComponentEnabled(am.AssignButton));

    /// <summary>執行的當下重新解析視窗再按下去;視窗不在就這一發不送。</summary>
    /// <remarks>維持 <c>Action</c> 型任務(一次性、跑完就算完成)。🔴 同位址重建的新窗會被舊鏈按到：守衛讓同一扇窗只按一次，新窗自己那一串就不會再按。</remarks>
    private unsafe void Assign(PressChain chain)
    {
        if (!ChainStillOwned(chain, nameof(Assign))) return;
        if (GenericHelpers.TryGetAddonMaster<AddonMaster.RetainerTaskAsk>(out var am)
            && ChainOnSameWindow(chain, (nint)am.Base, nameof(Assign))
            && AddonPressGuard.TryBeginPress("RetainerTaskAsk", am.Base))
            am.Assign();
    }
}
