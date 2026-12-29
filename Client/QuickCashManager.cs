using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using System.Threading.Tasks;
using Comfort.Common;
using EFT;
using EFT.Communications;
using EFT.InventoryLogic;
using EFT.InventoryLogic.Operations;
using EFT.UI;
using SPTushonka.Common.Http;
using SPTushonka.Reflection.Il2Cpp;
using TMPro;
using UnityEngine;

namespace QuickCashExchangeClient;

public static class QuickCashManager
{
    private static bool _isBusy;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true
    };

    private static readonly ConcurrentDictionary<Type, Func<object, string?>?> _fallbackCommandItemReaders = new();

    private static ClientBackendSession? GetClientBackendSession()
    {
        var uiContext = ItemUiContext.Instance;
        return uiContext?.ClientSession as ClientBackendSession
            ?? uiContext?.Session as ClientBackendSession;
    }

    public static async void OnQuickCashClicked(Item? singleItem = null)
    {
        if (_isBusy)
        {
            Plugin.LogSource?.LogDebug("[QuickCash] 已有出售流程正在进行中，忽略重复点击");
            return;
        }

        _isBusy = true;
        try
        {
            // 严禁战局中使用
            if (ContextMenuPatch.IsInRaid())
            {
                NotificationManager.DisplayWarningNotification(QuickCashLocale.CannotUseInRaidWarning, ENotificationDurationType.Default);
                return;
            }

            // 在异步排空队列前同步捕获多选快照，防止等待期间选区被 UI 事件清空或修改
            List<Item> items;
            if (MultiSelectBridge.IsActive)
            {
                items = MultiSelectBridge.CombineAndGetSelectedItems();
                if (items.Count == 0)
                {
                    var fallbackItem = singleItem ?? ItemUiContext.Instance?.CurrentItemContext?.Item;
                    if (fallbackItem != null)
                    {
                        items = new List<Item> { fallbackItem };
                    }
                }
            }
            else if (singleItem != null)
            {
                items = new List<Item> { singleItem };
            }
            else
            {
                var cur = ItemUiContext.Instance?.CurrentItemContext?.Item;
                if (cur != null) items = new List<Item> { cur };
                else items = new List<Item>();
            }

            if (items.Count == 0)
            {
                Plugin.LogSource?.LogWarning("[QuickCash] 未找到可出售的目标物品，取消操作");
                return;
            }

            // 预检排空操作队列：确保玩家此前的拖拽、卸载等网格动作已全部同步到服务端
            var clientSession = GetClientBackendSession();
            if (clientSession != null)
            {
                try
                {
                    Plugin.LogSource?.LogDebug("[QuickCash] 估价前预检: 等待客户端操作队列排空与服务端同步...");
                    IResult flushResult = await clientSession.FlushOperationQueue().AsManaged();
                    if (flushResult != null && flushResult.Failed)
                    {
                        Plugin.LogSource?.LogWarning($"[QuickCash] FlushOperationQueue 预检返回失败，已中止本次一键出售: {flushResult.Error}");
                        NotificationManager.DisplayWarningNotification(
                            QuickCashLocale.FormatQueueSyncFailedWarning(flushResult.Error),
                            ENotificationDurationType.Default);
                        return;
                    }
                }
                catch (Exception ex)
                {
                    Plugin.LogSource?.LogWarning($"[QuickCash] FlushOperationQueue 预检异常，已中止本次一键出售: {ex.Message}");
                    NotificationManager.DisplayWarningNotification(
                        QuickCashLocale.FormatQueueSyncFailedWarning(ex.Message),
                        ENotificationDurationType.Default);
                    return;
                }
            }

            items = MultiSelectBridge.DeduplicateAndPruneNested(
                items.Where(x => x != null && !string.IsNullOrEmpty(x.Id) && x.CurrentAddress != null));
            if (items.Count == 0)
            {
                NotificationManager.DisplayWarningNotification(QuickCashLocale.ItemsNotFoundWarning, ENotificationDurationType.Default);
                return;
            }

            if (items.All(ContextMenuPatch.IsUnsellableComponent))
            {
                NotificationManager.DisplayWarningNotification(QuickCashLocale.AllLockedOrBuiltInWarning, ENotificationDurationType.Default);
                return;
            }

            items.RemoveAll(ContextMenuPatch.IsUnsellableComponent);
            if (items.Count == 0) return;

            bool allowSellEquipped = Plugin.AllowSellEquippedItemsConfig?.Value ?? false;
            if (!allowSellEquipped)
            {
                items.RemoveAll(ContextMenuPatch.IsItemOnCharacterBody);
                if (items.Count == 0)
                {
                    NotificationManager.DisplayWarningNotification(QuickCashLocale.EquippedItemsDisabledWarning, ENotificationDurationType.Default);
                    return;
                }
            }

            var itemIds = items.Select(x => x.Id).ToList();
            string currencyCode = Plugin.GetCanonicalCurrencyCode(Plugin.CurrencyTypeConfig?.Value);
            bool addReputation = Plugin.AddFleaReputationConfig?.Value ?? true;
            string saleMode = Plugin.GetCanonicalSaleMode(Plugin.SaleModeConfig?.Value);
            bool isMinimalMode = saleMode == "Minimal";

            var req = new QuickCashRequest
            {
                ItemIds = itemIds,
                CurrencyType = currencyCode,
                AddFleaReputation = addReputation,
                Language = QuickCashLocale.CurrentLanguage,
                PayoutMode = saleMode,
                AllowSellEquippedItems = allowSellEquipped
            };
            string reqJson = JsonSerializer.Serialize(req, JsonOptions);

            if (isMinimalMode)
            {
                Plugin.LogSource?.LogDebug("[QuickCash] 极简模式已启用，跳过确认弹窗直接出售并直发仓库...");
                await ExecuteExchangeAsync(reqJson, items, isMinimalMode: true);
                return;
            }

            Plugin.LogSource?.LogDebug($"[QuickCash] 发送异步估价请求: 包含 {items.Count} 件目标根物品 (IDs: {string.Join(", ", itemIds)}), 结算币种: {currencyCode}");
            string quoteJson = await RequestHandler.PostJsonAsync("/quick-cash/quote", reqJson);
            Plugin.LogSource?.LogDebug($"[QuickCash] 服务端估价响应: {quoteJson}");

            if (string.IsNullOrWhiteSpace(quoteJson))
            {
                NotificationManager.DisplayWarningNotification(QuickCashLocale.QuoteRequestFailedWarning, ENotificationDurationType.Default);
                return;
            }

            var quote = JsonSerializer.Deserialize<QuickCashQuoteResponse>(quoteJson, JsonOptions);
            if (quote == null || quote.TotalItemsProcessed == 0)
            {
                NotificationManager.DisplayWarningNotification(QuickCashLocale.ItemsNotFoundWarning, ENotificationDurationType.Default);
                return;
            }

            if (quote.SellableItemsCount == 0)
            {
                string msg = quote.TotalItemsProcessed <= 1
                    ? QuickCashLocale.SingleItemUnsellableWarning
                    : QuickCashLocale.MultipleItemsUnsellableWarning;
                NotificationManager.DisplayWarningNotification(msg, ENotificationDurationType.Default);
                return;
            }

            string paymentSummary = FormatPaymentSummary(quote.RubAmount, quote.UsdAmount, quote.EurAmount);
            double? quoteEquivalentRub = !string.Equals(quote.CurrencyType, "RUB", StringComparison.OrdinalIgnoreCase)
                && (quote.UsdAmount > 0 || quote.EurAmount > 0)
                && quote.NetRubValue > 0
                ? quote.NetRubValue
                : null;
            Plugin.LogSource?.LogDebug($"[QuickCash] 估价解析成功: 解析 {quote.TotalItemsProcessed} 件物品 (可售 {quote.SellableItemsCount}, 原处保留 {quote.KeptInPlaceCount}, 随邮件附回 {quote.KeptMailedCount}), 总值 {quote.TotalRubValue:N0} ₽, 手续费 {quote.TotalFeeRub:N0} ₽, 净所得 {quote.NetRubValue:N0} ₽, 预计获得: {paymentSummary}");

            string caption = QuickCashLocale.ActionLabel;
            string desc = QuickCashLocale.BuildConfirmationDescription(
                quote.SellableItemsCount,
                paymentSummary,
                quote.TotalFeeRub,
                quote.RatingGain,
                quote.KeptInPlaceCount,
                quote.KeptMailedCount,
                quoteEquivalentRub);

            bool confirmed = await ShowConfirmationAsync(caption, desc);
            if (confirmed)
            {
                await ExecuteExchangeAsync(reqJson, items, isMinimalMode: false);
            }
        }
        catch (Exception ex)
        {
            Plugin.LogSource?.LogError($"[QuickCash] OnQuickCashClicked 异常: {ex}");
            NotificationManager.DisplayWarningNotification(QuickCashLocale.FormatClickError(ex.Message), ENotificationDurationType.Default);
        }
        finally
        {
            _isBusy = false;
        }
    }

    private static Task<bool> ShowConfirmationAsync(string caption, string desc)
    {
        var uiContext = ItemUiContext.Instance;
        if (uiContext == null)
        {
            return Task.FromResult(false);
        }

        var tcs = new TaskCompletionSource<bool>();
        var windowCtx = uiContext.ShowMessageWindow(
            desc,
            new Action(() => tcs.TrySetResult(true)),
            new Action(() => tcs.TrySetResult(false)),
            caption,
            0f,
            true,
            TextAlignmentOptions.Center,
            true,
            false);

        if (windowCtx != null)
        {
            windowCtx.OnClose += new Action(() => tcs.TrySetResult(false));
        }
        else
        {
            tcs.TrySetResult(false);
        }

        return tcs.Task;
    }

    private static string FormatPaymentSummary(int rubAmount, int usdAmount, int eurAmount)
    {
        var parts = new List<string>();
        if (rubAmount > 0) parts.Add($"{rubAmount:N0} ₽");
        if (usdAmount > 0) parts.Add($"${usdAmount:N0}");
        if (eurAmount > 0) parts.Add($"€{eurAmount:N0}");
        string separator = QuickCashLocale.IsChinese ? "，" : ", ";
        return parts.Count > 0 ? string.Join(separator, parts) : "0 ₽";
    }

    private static Item? FindItemInPlayerInventory(InventoryController? controller, List<Item>? originalSelectedItems, string itemId)
    {
        // 1. 优先从用户本次选中的根物品中查找
        if (originalSelectedItems != null)
        {
            var match = originalSelectedItems.FirstOrDefault(x => x?.Id == itemId);
            if (match != null) return match;
        }

        if (controller?.Inventory == null) return null;

        // 2. 从 Stash 仓库中查找（包含仓库所有网格及嵌套子容器/背包/弹挂内部）
        if (controller.Inventory.Stash != null && controller.Inventory.Stash.TryFindItem(itemId, out var stashItem) && stashItem != null)
        {
            return stashItem;
        }

        // 3. 从 Equipment 身上装备中查找（包含身上背包、弹挂、口袋等）
        if (controller.Inventory.Equipment != null && controller.Inventory.Equipment.TryFindItem(itemId, out var equipItem) && equipItem != null)
        {
            return equipItem;
        }

        // 4. 从 SortingTable 分拣台中查找
        if (controller.Inventory.SortingTable != null && controller.Inventory.SortingTable.TryFindItem(itemId, out var sortingItem) && sortingItem != null)
        {
            return sortingItem;
        }

        // 5. 兜底：从 controller.RootItem 查找
        if (controller.TryFindItem(itemId, out var rootItem) && rootItem != null)
        {
            return rootItem;
        }

        return null;
    }

    private static async Task ExecuteExchangeAsync(string reqJson, List<Item> originalSelectedItems, bool isMinimalMode)
    {
        try
        {
            Plugin.LogSource?.LogDebug("[QuickCash] 向服务端发送异步出售执行请求...");
            string respJson = await RequestHandler.PostJsonAsync("/quick-cash/execute", reqJson);
            Plugin.LogSource?.LogDebug($"[QuickCash] 服务端出售执行响应: {respJson}");

            if (string.IsNullOrWhiteSpace(respJson))
            {
                NotificationManager.DisplayWarningNotification(QuickCashLocale.ExecuteResponseEmptyWarning, ENotificationDurationType.Default);
                return;
            }

            var result = JsonSerializer.Deserialize<QuickCashExecuteResponse>(respJson, JsonOptions);
            if (result == null || !result.Success)
            {
                NotificationManager.DisplayWarningNotification(result?.Message ?? QuickCashLocale.SaleFailedFallback, ENotificationDurationType.Default);
                return;
            }

            // 在服务端发信变现成功后的第一时间清空多选状态（UIFixes 预留桥接）
            MultiSelectBridge.Clear();

            var soldSet = new HashSet<string>(result.SoldItemIds ?? new List<string>(), StringComparer.OrdinalIgnoreCase);

            // 1. 直接访问 IL2CPP interop 公开属性获取玩家的 InventoryController
            var uiContext = ItemUiContext.Instance;
            var inventoryController = uiContext?._inventoryController
                                      ?? originalSelectedItems.FirstOrDefault()?.Owner as InventoryController
                                      ?? uiContext?.PlayerStash?.FirstOrDefault()?.Owner as InventoryController;

            Plugin.LogSource?.LogDebug($"[QuickCash] 开始处理已售物品移除，服务端返回已售ID数量: {soldSet.Count}，inventoryController存在={(inventoryController != null)}");

            // 2. 仅提取顶层已售/已迁移根节点执行 UI 解绑，避免重复解绑会随外层容器自动销毁的子物品或 BuiltInInserts
            var localItemDict = BuildLocalItemIndex(originalSelectedItems);
            if (inventoryController != null && result.SoldItemIds != null && result.SoldItemIds.Count > 0)
            {
                var topLevelRoots = new List<Item>();
                foreach (var id in soldSet)
                {
                    if (!localItemDict.TryGetValue(id, out var item))
                    {
                        item = FindItemInPlayerInventory(inventoryController, originalSelectedItems, id);
                    }

                    if (item == null || item.CurrentAddress == null) continue;
                    if (!HasAncestorInSet(item, soldSet))
                    {
                        topLevelRoots.Add(item);
                    }
                }

                topLevelRoots = topLevelRoots.OrderByDescending(GetItemDepth).ToList();
                Plugin.LogSource?.LogDebug($"[QuickCash] 筛选顶层待移除节点 {topLevelRoots.Count} 个（已合并同树嵌套子部件），开始原生解绑");

                int discardedCount = 0;
                foreach (var item in topLevelRoots)
                {
                    try
                    {
                        if (item.CurrentAddress == null) continue;

                        var discardResult = ItemManipulator.DiscardWithoutRestrictions(item, inventoryController);
                        if (discardResult.Succeeded)
                        {
                            discardResult.Value.RaiseEvents(inventoryController, CommandStatus.Begin);
                            discardResult.Value.RaiseEvents(inventoryController, CommandStatus.Succeed);
                            discardedCount++;
                        }
                        else
                        {
                            Plugin.LogSource?.LogWarning($"[QuickCash] DiscardWithoutRestrictions 返回失败: {item.Id}, 原因: {discardResult.Error}");
                            item.CurrentAddress?.RemoveWithoutRestrictions(item);
                        }
                    }
                    catch (Exception ex)
                    {
                        Plugin.LogSource?.LogError($"[QuickCash] 移除物品 {item.Id} 异常: {ex.Message}");
                        try { item.CurrentAddress?.RemoveWithoutRestrictions(item); } catch { }
                    }
                }

                Plugin.LogSource?.LogDebug($"[QuickCash] 完成已售物品原生解绑，成功移除顶层节点: {discardedCount} 件");
            }
            else if (originalSelectedItems != null)
            {
                foreach (var item in originalSelectedItems)
                {
                    if (item?.Id != null && soldSet.Contains(item.Id))
                    {
                        try { item.CurrentAddress?.RemoveWithoutRestrictions(item); } catch { }
                    }
                }
            }

            // 3. 兜底清理残留的 GridView ItemView（直接访问 interop 公开属性）
            CleanupResidualGridViews(soldSet);

            // 4. 清除客户端会话队列中所有引用已售物品（或容器/目标）的未发送指令
            PurgePendingCommandsForItems(GetClientBackendSession(), soldSet);

            // 5. 同步极简模式下直发仓库顶层的钞票堆叠与新增钞票
            ApplyStashMoneyUpdates(inventoryController, result);

            // 6. 全链路即时同步客户端跳蚤信誉分
            if (result.RatingGain > 0)
            {
                SyncRagfairRating((float)result.NewRating);
            }

            // 7. 根据模式处理反馈通知与音效
            if (isMinimalMode || string.Equals(result.PayoutMode, "Minimal", StringComparison.OrdinalIgnoreCase))
            {
                PlayTraderCompleteSoundSafe();
            }
            else
            {
                string notificationSummary = FormatPaymentSummary(result.RubAmount, result.UsdAmount, result.EurAmount);
                string resolvedCurrency = string.IsNullOrWhiteSpace(result.CurrencyType)
                    ? Plugin.GetCanonicalCurrencyCode(Plugin.CurrencyTypeConfig?.Value)
                    : result.CurrencyType;
                double? resultEquivalentRub = !string.Equals(resolvedCurrency, "RUB", StringComparison.OrdinalIgnoreCase)
                    && (result.UsdAmount > 0 || result.EurAmount > 0)
                    && result.NetRubValue > 0
                    ? result.NetRubValue
                    : null;
                string paymentDisplay = QuickCashLocale.FormatPaymentWithEquivalentRub(notificationSummary, resultEquivalentRub);
                int soldCount = result.SellableItemsCount > 0 ? result.SellableItemsCount : (result.SoldItemIds?.Count ?? 0);
                string notificationText = QuickCashLocale.BuildSoldNotification(
                    soldCount,
                    paymentDisplay,
                    result.RatingGain,
                    result.KeptInPlaceCount,
                    result.KeptMailedCount);

                NotificationManager.DisplayMessageNotification(
                    notificationText,
                    ENotificationDurationType.Default,
                    ENotificationIconType.Mail,
                    null,
                    false);
            }
        }
        catch (Exception ex)
        {
            Plugin.LogSource?.LogError($"[QuickCash] ExecuteExchange 异常: {ex}");
            NotificationManager.DisplayWarningNotification(QuickCashLocale.FormatExecuteError(ex.Message), ENotificationDurationType.Default);
        }
    }

    private static Dictionary<string, Item> BuildLocalItemIndex(List<Item>? rootItems)
    {
        var dict = new Dictionary<string, Item>(StringComparer.OrdinalIgnoreCase);
        if (rootItems == null) return dict;

        foreach (var root in rootItems)
        {
            if (root == null) continue;
            foreach (var sub in QuickCashClientValidator.GetAllItemsInHierarchy(root))
            {
                if (sub != null && !string.IsNullOrEmpty(sub.Id))
                {
                    dict[sub.Id] = sub;
                }
            }
        }

        return dict;
    }

    private static IEnumerable<Item> EnumerateAncestorItems(Item item)
    {
        var curr = item.CurrentAddress;
        var visited = new HashSet<IntPtr>();
        int guard = 0;
        while (curr != null && guard++ < 30)
        {
            if (!visited.Add(curr.Pointer) || curr is OwnerItself) yield break;

            var parentItem = curr.Container?.ParentItem;
            if (parentItem == null || parentItem.Id == item.Id || !visited.Add(parentItem.Pointer)) yield break;

            yield return parentItem;
            curr = parentItem.CurrentAddress;
        }
    }

    private static bool HasAncestorInSet(Item item, HashSet<string> targetIds)
    {
        foreach (var ancestor in EnumerateAncestorItems(item))
        {
            if (!string.IsNullOrEmpty(ancestor.Id) && targetIds.Contains(ancestor.Id))
            {
                return true;
            }
        }
        return false;
    }

    private static int GetItemDepth(Item it)
    {
        return EnumerateAncestorItems(it).Count();
    }

    private static void CleanupResidualGridViews(HashSet<string> soldSet)
    {
        if (soldSet.Count == 0) return;

        try
        {
            var gridViews = UnityEngine.Object.FindObjectsByType<EFT.UI.DragAndDrop.GridView>(FindObjectsInactive.Exclude, FindObjectsSortMode.None);
            if (gridViews == null) return;

            foreach (var gv in gridViews)
            {
                if (gv == null) continue;
                var ivDict = gv.ItemViews;
                if (ivDict == null || ivDict.Count == 0) continue;

                foreach (var soldId in soldSet)
                {
                    if (ivDict.TryGetValue(soldId, out var iv))
                    {
                        ivDict.Remove(soldId);
                        iv?.Kill();
                    }
                }
            }
        }
        catch { }
    }

    private static void ApplyStashMoneyUpdates(InventoryController? inventoryController, QuickCashExecuteResponse result)
    {
        if (inventoryController?.Inventory?.Stash == null)
        {
            return;
        }

        var stash = inventoryController.Inventory.Stash;

        if (result.UpdatedMoneyStacks != null)
        {
            foreach (var stackUpdate in result.UpdatedMoneyStacks)
            {
                if (string.IsNullOrEmpty(stackUpdate.Id)) continue;
                try
                {
                    if (stash.TryFindItem(stackUpdate.Id, out var existingItem) && existingItem != null)
                    {
                        existingItem.StackObjectsCount = stackUpdate.NewStackCount;
                        existingItem.RaiseRefreshEvent(true, true);
                    }
                    else
                    {
                        Plugin.LogSource?.LogWarning($"[QuickCash] 同步合并钞票失败：未在仓库找到物品 {stackUpdate.Id}");
                    }
                }
                catch (Exception ex)
                {
                    Plugin.LogSource?.LogError($"[QuickCash] 更新钞票堆叠 {stackUpdate.Id} 异常: {ex.Message}");
                }
            }
        }

        if (result.AddedMoneyItems != null && result.AddedMoneyItems.Count > 0)
        {
            var stashGrid = stash.Grid;
            var itemFactory = Singleton<ItemFactory>.Instantiated ? Singleton<ItemFactory>.Instance : null;
            if (stashGrid == null || itemFactory == null)
            {
                Plugin.LogSource?.LogWarning("[QuickCash] 无法向客户端仓库放置新增钞票：stashGrid 或 ItemFactory 不可用");
                return;
            }

            foreach (var added in result.AddedMoneyItems)
            {
                if (string.IsNullOrEmpty(added.Id) || string.IsNullOrEmpty(added.TemplateId)) continue;
                try
                {
                    var newItem = itemFactory.CreateItem(added.Id, added.TemplateId, null);
                    if (newItem == null)
                    {
                        Plugin.LogSource?.LogWarning($"[QuickCash] ItemFactory.CreateItem 返回 null: {added.Id} ({added.TemplateId})");
                        continue;
                    }

                    newItem.StackObjectsCount = added.StackCount;
                    var rotation = added.Rotation == 1 ? ItemRotation.Vertical : ItemRotation.Horizontal;
                    var address = stashGrid.CreateItemAddress(new LocationInGrid(added.X, added.Y, rotation));
                    var addResult = ItemManipulator.AddWithoutRestrictions(newItem, address, inventoryController);
                    if (addResult.Succeeded)
                    {
                        addResult.Value.RaiseEvents(inventoryController, CommandStatus.Begin);
                        addResult.Value.RaiseEvents(inventoryController, CommandStatus.Succeed);
                    }
                    else
                    {
                        Plugin.LogSource?.LogWarning($"[QuickCash] AddWithoutRestrictions 放置钞票 {added.Id} 失败: {addResult.Error}");
                    }
                }
                catch (Exception ex)
                {
                    Plugin.LogSource?.LogError($"[QuickCash] 添加新增钞票 {added.Id} 异常: {ex.Message}");
                }
            }
        }
    }

    private static void PlayTraderCompleteSoundSafe()
    {
        try
        {
            if (Singleton<GUISounds>.Instantiated && Singleton<GUISounds>.Instance != null)
            {
                Singleton<GUISounds>.Instance.PlayUISound(EUISoundType.TradeOperationComplete);
                Plugin.LogSource?.LogDebug("[QuickCash] 已播放商人交易完成音效 (TradeOperationComplete)");
            }
        }
        catch (Exception ex)
        {
            Plugin.LogSource?.LogWarning($"[QuickCash] PlayTraderCompleteSound 异常: {ex.Message}");
        }
    }

    internal static void PurgePendingCommandsForItems(ClientBackendSession? session, HashSet<string> soldItemIds)
    {
        if (session == null || soldItemIds == null || soldItemIds.Count == 0) return;
        PurgePendingCommandsList(session._unsentCommands, soldItemIds);
    }

    internal static void PurgePendingCommandsList(Il2CppSystem.Collections.Generic.List<Il2CppSystem.Object>? unsent, HashSet<string> soldItemIds)
    {
        if (unsent == null || soldItemIds == null || soldItemIds.Count == 0) return;

        try
        {
            for (int i = unsent.Count - 1; i >= 0; i--)
            {
                var cmd = unsent[i];
                if (cmd != null && CommandReferencesAnyItem(cmd, soldItemIds, out var matchedId))
                {
                    Plugin.LogSource?.LogDebug($"[QuickCash] 发现未发送指令 {cmd.GetIl2CppType().Name} 包含已售物品 {matchedId}，主动将其移出队列");
                    unsent.RemoveAt(i);
                }
            }
        }
        catch (Exception ex)
        {
            Plugin.LogSource?.LogWarning($"[QuickCash] PurgePendingCommandsForItems 异常: {ex.Message}");
        }
    }

    internal static bool CommandReferencesAnyItem(Il2CppSystem.Object cmd, HashSet<string> soldItemIds, out string matchedId)
    {
        switch (cmd)
        {
            case MoveOperation.MoveCommand mv:
                return MatchAny(soldItemIds, out matchedId, mv.Item, mv.To?.parentItem);
            case SwapOperation.SwapCommand sw:
                return MatchAny(soldItemIds, out matchedId, sw.Item, sw.Item2, sw.To?.parentItem, sw.To2?.parentItem);
            case SplitOperation.SplitCommand sp:
                return MatchAny(soldItemIds, out matchedId, sp.Item, sp.NewItem, sp.Container?.parentItem);
            case MergeOperation.MergeCommand mg:
                return MatchAny(soldItemIds, out matchedId, mg.Item, mg.With);
            case TransferOperation.TransferCommand tr:
                return MatchAny(soldItemIds, out matchedId, tr.Item, tr.With);
            case FoldOperation.FoldCommand fl:
                return MatchAny(soldItemIds, out matchedId, fl.Item);
            case ToggleOperation.ToggleCommand tg:
                return MatchAny(soldItemIds, out matchedId, tg.Item);
            case TagOperation.TagCommand tag:
                return MatchAny(soldItemIds, out matchedId, tag.Item);
            case BindItemOperation.BindCommand bd:
                return MatchAny(soldItemIds, out matchedId, bd.Item);
            case UnbindItemOperation.UnbindCommand ubd:
                return MatchAny(soldItemIds, out matchedId, ubd.Item);
            case RemoveOperation.RemoveCommand rm:
                return MatchAny(soldItemIds, out matchedId, rm.Item);
            case ExamineOperation.ExamineCommand ex:
                return MatchAny(soldItemIds, out matchedId, ex.Item);
            case ApplyKeyOperation.ApplyCommand ap:
                return MatchAny(soldItemIds, out matchedId, ap.Item, ap.Target);
            case EatOperation.EatCommand eat:
                return MatchAny(soldItemIds, out matchedId, eat.Item);
            case HealOperation.HealCommand heal:
                return MatchAny(soldItemIds, out matchedId, heal.Item);
            case RecodeOperation.RecodeCommand rec:
                return MatchAny(soldItemIds, out matchedId, rec.Item);
            case CreateMapMarkerOperation.CreateMapMarkerCommand cmm:
                return MatchAny(soldItemIds, out matchedId, cmm.Item);
            case EditMapMarkerOperation.EditMapMarkerCommand emm:
                return MatchAny(soldItemIds, out matchedId, emm.Item);
            case DeleteMapMarkerOperation.DeleteMapMarkerCommand dmm:
                return MatchAny(soldItemIds, out matchedId, dmm.Item);
            case SetPinLockOperation.SetPinLockCommand pin:
                return MatchAny(soldItemIds, out matchedId, pin.ItemId?.ToString());
        }

        // Fallback for any unknown / mod-added inventory command types (cached per Type; properties first for IL2CPP interop)
        var reader = _fallbackCommandItemReaders.GetOrAdd(cmd.GetType(), BuildFallbackCommandReader);
        if (reader != null)
        {
            return MatchAny(soldItemIds, out matchedId, reader(cmd));
        }

        matchedId = string.Empty;
        return false;
    }

    private static bool MatchAny(HashSet<string> targetIds, out string matchedId, params string?[] candidates)
    {
        foreach (var c in candidates)
        {
            if (!string.IsNullOrEmpty(c) && targetIds.Contains(c))
            {
                matchedId = c!;
                return true;
            }
        }
        matchedId = string.Empty;
        return false;
    }

    private static Func<object, string?>? BuildFallbackCommandReader(Type cmdType)
    {
        const BindingFlags flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;
        var prop = cmdType.GetProperty("Item", flags)
                   ?? cmdType.GetProperty("item", flags)
                   ?? cmdType.GetProperty("ItemId", flags);
        if (prop != null && prop.CanRead)
        {
            return obj => prop.GetValue(obj)?.ToString();
        }

        var field = cmdType.GetField("Item", flags)
                    ?? cmdType.GetField("item", flags)
                    ?? cmdType.GetField("ItemId", flags);
        if (field != null)
        {
            return obj => field.GetValue(obj)?.ToString();
        }

        return null;
    }

    public static void SyncRagfairRating(float newRating)
    {
        try
        {
            Plugin.LogSource?.LogDebug($"[QuickCash] 开始全链路即时同步跳蚤信誉: 目标分值 {newRating:0.##}");

            var eftSession = ItemUiContext.Instance?.Session;
            var clientSession = GetClientBackendSession();
            var profile = clientSession?.Profile ?? eftSession?.Profile;

            // 1. 同步 Profile.RagfairInfo
            if (profile?.RagfairInfo != null)
            {
                profile.RagfairInfo.Rating = newRating;
                profile.RagfairInfo.IsRatingGrowing = true;
                Plugin.LogSource?.LogDebug($"[QuickCash] 已更新 Profile.RagfairInfo: {profile.RagfairInfo.Rating:0.##}");
            }

            // 2. 同步 Session.RagFair (跳蚤全局核心控制器)
            if (eftSession?.RagFair != null)
            {
                eftSession.RagFair.IsRatingGrowing = true;
                eftSession.RagFair.MyRating = newRating;
                Plugin.LogSource?.LogDebug($"[QuickCash] 已更新 Session.RagFair.MyRating: {eftSession.RagFair.MyRating:0.##}");
            }

            // 3. 派发 EFT 原生静默信誉更新通知（触发游戏内监听链）
            try
            {
                if (Singleton<NotificationManager>.Instantiated)
                {
                    var ratingNotif = new NotificationRagfairNewRating
                    {
                        Rating = newRating,
                        IsRatingGrowing = true
                    };
                    Singleton<NotificationManager>.Instance.AddNotification(ratingNotif);
                    Plugin.LogSource?.LogDebug($"[QuickCash] 已派发 NotificationRagfairNewRating 原生通知");
                }
            }
            catch (Exception ex)
            {
                Plugin.LogSource?.LogWarning($"[QuickCash] 派发 NotificationRagfairNewRating 异常: {ex.Message}");
            }

            // 4. 即时刷新当前场景中已存在的全部跳蚤市场页面元素
            try
            {
                var ragfairScreens = UnityEngine.Object.FindObjectsByType<EFT.UI.Ragfair.RagfairScreen>(FindObjectsInactive.Exclude, FindObjectsSortMode.None);
                if (ragfairScreens != null)
                {
                    foreach (var screen in ragfairScreens)
                    {
                        try
                        {
                            screen.UpdateRagfairRating(newRating, true);
                            Plugin.LogSource?.LogDebug($"[QuickCash] 已直接刷新活动中的 RagfairScreen");
                        }
                        catch { }
                    }
                }

                var repPanels = UnityEngine.Object.FindObjectsByType<EFT.UI.RagfairReputationPanel>(FindObjectsInactive.Exclude, FindObjectsSortMode.None);
                if (repPanels != null)
                {
                    foreach (var panel in repPanels)
                    {
                        try
                        {
                            panel.UpdateRagfairRating(newRating, true, eftSession?.RagFair);
                            Plugin.LogSource?.LogDebug($"[QuickCash] 已直接刷新活动中的 RagfairReputationPanel");
                        }
                        catch { }
                    }
                }
            }
            catch (Exception ex)
            {
                Plugin.LogSource?.LogWarning($"[QuickCash] 刷新界面元素异常: {ex.Message}");
            }
        }
        catch (Exception ex)
        {
            Plugin.LogSource?.LogError($"[QuickCash] SyncRagfairRating 异常: {ex}");
        }
    }
}
