using System;
using EFT;

namespace QuickCashExchangeClient;

internal static class QuickCashLocale
{
    public static string CurrentLanguage
    {
        get
        {
            try
            {
                var culture = LocalizationManager.Instance?.Culture;
                if (!string.IsNullOrWhiteSpace(culture))
                {
                    return culture.Trim();
                }
            }
            catch
            {
            }

            return "en";
        }
    }

    public static bool IsChinese
    {
        get
        {
            var lang = CurrentLanguage;
            return lang.StartsWith("ch", StringComparison.OrdinalIgnoreCase)
                || lang.StartsWith("zh", StringComparison.OrdinalIgnoreCase);
        }
    }

    public static string ActionLabel => IsChinese ? "一键出售" : "Quick Sell";

    public static string LockedItemReason =>
        IsChinese ? "物品已锁定，无法出售。" : "Item is locked and cannot be sold.";

    public static string NoItemsSelectedReason =>
        IsChinese ? "未选中任何物品" : "No items selected.";

    public static string NoneSellableReason =>
        IsChinese ? "所选物品均不能在跳蚤市场上出售。" : "None of the selected items can be sold on the Flea Market.";

    public static string InvalidTargetReason =>
        IsChinese ? "目标物品无效" : "Invalid target item.";

    public static string AllContentsUnsellableReason =>
        IsChinese ? "该物品及其内含物品均不能在跳蚤市场上出售。" : "This item and all items inside it cannot be sold on the Flea Market.";

    public static string EquippedItemsDisabledWarning =>
        IsChinese
            ? "当前未开启“允许出售身上物品”选项，无法出售角色身上的装备与物品。"
            : "Selling character items is disabled in settings. Enable it in the F12 menu to sell items on your character.";

    public static string CannotUseInRaidWarning =>
        IsChinese ? "无法在战局中使用一键出售，请在仓库或主界面中使用。" : "Quick Sell cannot be used during a raid. Use it in your stash or main menu.";

    public static string AllLockedOrBuiltInWarning =>
        IsChinese ? "所选物品已锁定或为不可拆卸的内置部件，无法出售。" : "Selected items are locked or non-removable built-in parts and cannot be sold.";

    public static string QuoteRequestFailedWarning =>
        IsChinese ? "无法从服务端获取出售估价信息。" : "Failed to retrieve sale quote from server.";

    public static string ItemsNotFoundWarning =>
        IsChinese ? "未找到所选物品或物品已被移走。" : "Selected items were not found or have already been moved.";

    public static string SingleItemUnsellableWarning =>
        IsChinese ? "该物品不可在跳蚤市场出售，无法出售。" : "This item cannot be sold on the Flea Market.";

    public static string MultipleItemsUnsellableWarning =>
        IsChinese ? "所选物品均不可在跳蚤市场出售，无法出售。" : "None of the selected items can be sold on the Flea Market.";

    public static string ExecuteResponseEmptyWarning =>
        IsChinese ? "服务端未返回执行结果。" : "Server did not return a sale result.";

    public static string SaleFailedFallback =>
        IsChinese ? "出售失败！" : "Sale failed!";

    public static string FormatPaymentWithEquivalentRub(string paymentSummary, double? equivalentRub)
    {
        if (!equivalentRub.HasValue || equivalentRub.Value <= 0)
        {
            return paymentSummary;
        }

        double eqRub = Math.Floor(equivalentRub.Value);
        return IsChinese
            ? $"{paymentSummary}（约 {eqRub:N0} ₽）"
            : $"{paymentSummary} (~{eqRub:N0} ₽)";
    }

    private static string Plural(int count, string singular, string plural) =>
        count == 1 ? singular : plural;

    public static string BuildConfirmationDescription(
        int sellableCount,
        string paymentSummary,
        double feeRub,
        double ratingGain,
        int keptInPlaceCount,
        int keptMailedCount,
        double? equivalentRub = null)
    {
        bool hasEqRub = equivalentRub.HasValue && equivalentRub.Value > 0;
        if (IsChinese)
        {
            string desc;
            if (hasEqRub)
            {
                desc = $"出售 {sellableCount} 件物品？\n\n" +
                       $"预计实得：{paymentSummary}（约 {Math.Floor(equivalentRub!.Value):N0} ₽）\n" +
                       $"手续费 {feeRub:N0} ₽";
                if (ratingGain > 0)
                {
                    desc += $"，信誉 +{ratingGain:0.##}";
                }
            }
            else
            {
                desc = $"出售 {sellableCount} 件物品？\n\n" +
                       $"预计实得：{paymentSummary}（手续费 {feeRub:N0} ₽";
                if (ratingGain > 0)
                {
                    desc += $"，信誉 +{ratingGain:0.##}";
                }
                desc += "）";
            }

            if (keptInPlaceCount > 0 && keptMailedCount > 0)
            {
                desc += $"\n\n* 有 {keptInPlaceCount} 件不可售物品将留在原处，{keptMailedCount} 件将随邮件附件退回";
            }
            else if (keptInPlaceCount > 0)
            {
                desc += $"\n\n* 有 {keptInPlaceCount} 件不可售物品将留在原处";
            }
            else if (keptMailedCount > 0)
            {
                desc += $"\n\n* 有 {keptMailedCount} 件不可售物品将随邮件附件退回";
            }
            return desc;
        }
        else
        {
            string desc;
            if (hasEqRub)
            {
                desc = $"Sell {sellableCount} {Plural(sellableCount, "item", "items")}?\n\n" +
                       $"Estimated payout: {paymentSummary} (~{Math.Floor(equivalentRub!.Value):N0} ₽)\n" +
                       $"Fee: {feeRub:N0} ₽";
                if (ratingGain > 0)
                {
                    desc += $", Rep +{ratingGain:0.##}";
                }
            }
            else
            {
                desc = $"Sell {sellableCount} {Plural(sellableCount, "item", "items")}?\n\n" +
                       $"Estimated payout: {paymentSummary} (Fee: {feeRub:N0} ₽";
                if (ratingGain > 0)
                {
                    desc += $", Rep +{ratingGain:0.##}";
                }
                desc += ")";
            }

            if (keptInPlaceCount > 0 && keptMailedCount > 0)
            {
                desc += $"\n\n* {keptInPlaceCount} non-sellable {Plural(keptInPlaceCount, "item", "items")} will stay in place; {keptMailedCount} will be returned via mail";
            }
            else if (keptInPlaceCount > 0)
            {
                desc += $"\n\n* {keptInPlaceCount} non-sellable {Plural(keptInPlaceCount, "item", "items")} will stay in place";
            }
            else if (keptMailedCount > 0)
            {
                desc += $"\n\n* {keptMailedCount} non-sellable {Plural(keptMailedCount, "item", "items")} will be returned via mail";
            }
            return desc;
        }
    }

    public static string BuildSoldNotification(
        int soldCount,
        string paymentDisplay,
        double ratingGain,
        int keptInPlaceCount,
        int keptMailedCount)
    {
        if (IsChinese)
        {
            string text = $"已出售 {soldCount} 件物品 (+{paymentDisplay}";
            if (ratingGain > 0)
            {
                text += $"，信誉 +{ratingGain:0.##}";
            }
            text += ")";
            if (keptInPlaceCount > 0 && keptMailedCount > 0)
            {
                text += $"，{keptInPlaceCount} 件留在原处，{keptMailedCount} 件随邮件附回";
            }
            else if (keptInPlaceCount > 0)
            {
                text += $"，{keptInPlaceCount} 件留在原处";
            }
            else if (keptMailedCount > 0)
            {
                text += $"，{keptMailedCount} 件随邮件附回";
            }
            return text;
        }
        else
        {
            string text = $"Sold {soldCount} {Plural(soldCount, "item", "items")} (+{paymentDisplay}";
            if (ratingGain > 0)
            {
                text += $", Rep +{ratingGain:0.##}";
            }
            text += ")";
            if (keptInPlaceCount > 0 && keptMailedCount > 0)
            {
                text += $", {keptInPlaceCount} kept in place, {keptMailedCount} returned via mail";
            }
            else if (keptInPlaceCount > 0)
            {
                text += $", {keptInPlaceCount} kept in place";
            }
            else if (keptMailedCount > 0)
            {
                text += $", {keptMailedCount} returned via mail";
            }
            return text;
        }
    }

    public static string FormatClickError(string message) =>
        IsChinese ? $"出售出错: {message}" : $"Quick Sell error: {message}";

    public static string FormatExecuteError(string message) =>
        IsChinese ? $"执行出售时发生异常: {message}" : $"Error executing Quick Sell: {message}";

    public static string FormatQueueSyncFailedWarning(string? error)
    {
        bool hasDetail = !string.IsNullOrWhiteSpace(error)
            && !string.Equals(error.Trim(), "Error", StringComparison.OrdinalIgnoreCase);

        if (IsChinese)
        {
            return hasDetail
                ? $"背包队列同步失败，已取消本次一键出售：{error}"
                : "背包队列同步失败，已取消本次一键出售。";
        }

        return hasDetail
            ? $"Inventory queue sync failed; Quick Sell aborted: {error}"
            : "Inventory queue sync failed; Quick Sell aborted.";
    }

    public static string GetCurrencySection(bool isChinese) =>
        isChinese ? "1. 货币结算" : "1. Currency";

    public static string GetFleaSection(bool isChinese) =>
        isChinese ? "2. 跳蚤市场" : "2. Flea Market";

    public static string GetModeSection(bool isChinese) =>
        isChinese ? "3. 出售模式" : "3. Sale Mode";

    public static string GetScopeSection(bool isChinese) =>
        isChinese ? "4. 出售范围" : "4. Sale Scope";

    public static string GetMenuPositionSection(bool isChinese) =>
        isChinese ? "5. 菜单位置" : "5. Menu Position";

    public static string GetPayoutCurrencyName(bool isChinese) =>
        isChinese ? "出售现金种类" : "Payout Currency";

    public static string GetPayoutCurrencyDescription(bool isChinese) =>
        isChinese
            ? "一键出售物品后获得的现金币种。"
            : "Payout currency received when using Quick Sell.";

    public static string GetSyncReputationName(bool isChinese) =>
        isChinese ? "同步增加跳蚤信誉" : "Sync Flea Reputation";

    public static string GetSyncReputationDescription(bool isChinese) =>
        isChinese
            ? "出售物品后，按原版跳蚤市场规则同步增加信誉分。"
            : "Add Flea Market reputation according to vanilla rules after selling.";

    public static string GetSaleModeName(bool isChinese) =>
        isChinese ? "结算模式" : "Sale Mode";

    public static string GetSaleModeDescription(bool isChinese) =>
        isChinese
            ? "详细模式：弹出确认弹窗与右下角结算通知，现金与结算明细通过系统邮件发放。\n极简模式：点击后直接出售，不弹确认弹窗与结算通知；现金自动合并并放入仓库顶层，仅在仓库空间不足或有不可售拆出物品时发送简短附件邮件。"
            : "Detailed: Shows confirmation popup and bottom-right settlement notification; sends cash and breakdown via system mail.\nMinimal: Sells immediately with no popup or settlement notification; merges and places cash directly into top-level stash and sends a short mail only for overflow cash or returned non-sellable items.";

    public static string GetSaleModeOptionLabel(string canonicalMode, bool? isChineseOverride = null)
    {
        bool zh = isChineseOverride ?? IsChinese;
        return canonicalMode == "Minimal"
            ? (zh ? "极简模式" : "Minimal")
            : (zh ? "详细模式" : "Detailed");
    }

    public static string GetAllowSellEquippedName(bool isChinese) =>
        isChinese ? "允许出售身上物品" : "Allow Selling Character Items";

    public static string GetAllowSellEquippedDescription(bool isChinese) =>
        isChinese
            ? "开启后，角色身上的装备、口袋、弹挂、背包及安全箱中的物品均会显示“一键出售”按钮并可直接出售。\n关闭时（默认），仅仓库与分拣台中的物品显示按钮并可出售，防止误卖身上装备与战利品。"
            : "When enabled, items on your character (equipped gear, pockets, rig, backpack, secure container, etc.) show the Quick Sell button and can be sold.\nWhen disabled (default), only items in your stash and sorting table show the button and can be sold.";

    public static string GetMenuPositionName(bool isChinese) =>
        isChinese ? "一键出售按钮位置" : "Quick Sell Button Position";

    public static string GetMenuPositionDescription(bool isChinese) =>
        isChinese
            ? "设置“一键出售”按钮在物品右键菜单中的显示位置。\n新增报价下方（默认）：紧挨跳蚤“新增报价”下方，语义统一且远离丢弃按钮。\n查看下方：位于菜单顶部“查看”下方，鼠标移动距离最短。\n丢弃上方：位于菜单底部“丢弃”上方，避免置于丢弃下方误触。"
            : "Sets where the Quick Sell button appears in the item context menu.\nBelow Add Offer (default): Placed right below 'Add Offer' in the Flea Market group, away from Discard.\nBelow Inspect: Placed right below 'Inspect' near the top for minimal mouse travel.\nAbove Discard: Placed near the bottom right above 'Discard' instead of below it.";

    public static string GetMenuPositionOptionLabel(string canonicalPos, bool? isChineseOverride = null)
    {
        bool zh = isChineseOverride ?? IsChinese;
        return canonicalPos switch
        {
            "BelowInspect" => zh ? "查看下方" : "Below Inspect",
            "AboveDiscard" => zh ? "丢弃上方" : "Above Discard",
            _ => zh ? "新增报价下方" : "Below Add Offer"
        };
    }

    public static string GetBoolLabel(bool enabled, bool? isChineseOverride = null)
    {
        bool zh = isChineseOverride ?? IsChinese;
        return zh ? (enabled ? "已开启" : "已关闭") : (enabled ? "Enabled" : "Disabled");
    }

    public static string GetResetLabel(bool? isChineseOverride = null)
    {
        bool zh = isChineseOverride ?? IsChinese;
        return zh ? "重置" : "Reset";
    }

    public static string GetCurrencyOptionLabel(string canonicalCode, bool? isChineseOverride = null)
    {
        bool zh = isChineseOverride ?? IsChinese;
        return canonicalCode switch
        {
            "USD" => zh ? "美元" : "USD",
            "EUR" => zh ? "欧元" : "EUR",
            "MIX" => zh ? "50%美元+50%欧元" : "50% USD + 50% EUR",
            _ => zh ? "卢布" : "RUB"
        };
    }
}
