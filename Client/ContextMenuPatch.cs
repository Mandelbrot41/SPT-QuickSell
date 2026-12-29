using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Comfort.Common;
using EFT;
using EFT.InventoryLogic;
using EFT.UI;
using EFT.Utilities;
using HarmonyLib;
using SPTushonka.Reflection.Il2Cpp;
using SPTushonka.Reflection.Patching;
using UnityEngine;

namespace QuickCashExchangeClient;

public static class QuickCashClientValidator
{
    private static readonly HashSet<string> CurrencyTemplateIds = new(StringComparer.OrdinalIgnoreCase)
    {
        "5449016a4bdc2d6f028b456f", // 卢布
        "5696686a4bdc2da3298b456a", // 美元
        "569668774bdc2da2298b4568"  // 欧元
    };

    /// <summary>
    /// 收集以 root 为根的整棵装备/容器层级树中的所有物品
    /// </summary>
    public static IEnumerable<Item> GetAllItemsInHierarchy(Item root)
    {
        if (root == null) yield break;

        Il2CppSystem.Collections.Generic.IEnumerable<Item>? allItems = null;
        try
        {
            allItems = root.GetAllItems();
        }
        catch { }

        if (allItems != null)
        {
            var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var item in allItems.ToManagedList())
            {
                if (item != null && !string.IsNullOrEmpty(item.Id) && visited.Add(item.Id))
                {
                    yield return item;
                }
            }
            yield break;
        }

        yield return root;
    }

    private static bool IsItemOrAncestorLocked(Item item, Item rootItem)
    {
        var current = item;
        var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        while (current != null && !string.IsNullOrEmpty(current.Id) && visited.Add(current.Id))
        {
            if (current.PinLockState == EItemPinLockState.Locked)
            {
                return true;
            }
            if (current.Id == rootItem.Id)
            {
                break;
            }
            current = current.CurrentAddress?.Container?.ParentItem;
        }
        return false;
    }

    /// <summary>
    /// 判定目标物品（单品或复合装备）在“方案 B（配件/插板全额剥离变现）”下是否存在至少一个可在跳蚤变现的部件
    /// </summary>
    public static bool HasAnySellableComponent(Item? rootItem, out string disabledReason)
    {
        disabledReason = string.Empty;
        if (rootItem == null) return false;

        if (ContextMenuPatch.IsUnsellableComponent(rootItem))
        {
            disabledReason = rootItem.PinLockState == EItemPinLockState.Locked
                ? QuickCashLocale.LockedItemReason
                : "ragfair/This item cannot be placed at ragfair";
            return false;
        }

        // 1. 如果物品尚未被检查 (Unexamined)
        try
        {
            var profile = ItemUiContext.Instance?.Session?.Profile;
            if (profile != null && !profile.Examined(rootItem))
            {
                disabledReason = "ragfair/Item is not examined";
                return false;
            }
        }
        catch { }

        bool hasSellablePart = false;
        int totalValidSubItems = 0;

        foreach (var subItem in GetAllItemsInHierarchy(rootItem))
        {
            // 排除锁定子树、内置软质内衬与不可单独拆卸构件
            if (IsItemOrAncestorLocked(subItem, rootItem) || ContextMenuPatch.IsUnsellableComponent(subItem))
            {
                continue;
            }

            totalValidSubItems++;

            // 排除货币与任务专用物品
            if (CurrencyTemplateIds.Contains(subItem.StringTemplateId) || subItem.QuestItem)
            {
                continue;
            }

            // 针对子弹包 (AmmoBox) 的多态检测
            if (subItem is AmmoBox ammoBox)
            {
                // 情况 A：盒子自身在跳蚤市场允许整盒出售，且内部有子弹
                if (ammoBox.Template.CanSellOnRagfair && ammoBox.Cartridges != null && ammoBox.Cartridges.Count > 0)
                {
                    hasSellablePart = true;
                    break;
                }
                // 情况 B：盒子禁售，但内部散弹可在跳蚤市场出售
                if (ammoBox.Cartridges?.Items != null)
                {
                    bool anyCartridgeSellable = false;
                    foreach (var c in ammoBox.Cartridges.Items.ToManagedList())
                    {
                        if (c != null
                            && c.PinLockState != EItemPinLockState.Locked
                            && c.Template != null
                            && c.Template.CanSellOnRagfair
                            && !c.QuestItem
                            && !CurrencyTemplateIds.Contains(c.StringTemplateId))
                        {
                            anyCartridgeSellable = true;
                            break;
                        }
                    }

                    if (anyCartridgeSellable)
                    {
                        hasSellablePart = true;
                        break;
                    }
                }
                continue;
            }

            // 必须使用 Template.CanSellOnRagfair，避免 CompoundItem 因含禁售子物品而被连带判定不可售
            if (subItem.Template.CanSellOnRagfair)
            {
                hasSellablePart = true;
                break;
            }
        }

        if (hasSellablePart)
        {
            return true;
        }

        disabledReason = totalValidSubItems > 1
            ? QuickCashLocale.AllContentsUnsellableReason
            : "ragfair/This item cannot be placed at ragfair";

        return false;
    }

    /// <summary>
    /// 评估右键当前选中的目标（支持单选与 UIFixes 7.0+ MultiSelect 多选）
    /// </summary>
    public static IResult EvaluateInteractionState(ItemContext itemContext)
    {
        return EvaluateInteractionState(itemContext, out _);
    }

    /// <summary>
    /// 评估右键当前选中的目标并返回可售根物品数量
    /// </summary>
    public static IResult EvaluateInteractionState(ItemContext itemContext, out int sellableSelectedCount)
    {
        sellableSelectedCount = 0;
        bool allowSellEquipped = Plugin.AllowSellEquippedItemsConfig?.Value ?? false;

        try
        {
            if (MultiSelectBridge.IsActive)
            {
                var selectedItems = MultiSelectBridge.GetSelectedItemsNonMutating();
                if (selectedItems.Count > 0)
                {
                    var eligibleItems = allowSellEquipped
                        ? selectedItems
                        : selectedItems.Where(it => !ContextMenuPatch.IsItemOnCharacterBody(it)).ToList();

                    if (eligibleItems.Count == 0)
                    {
                        return new FailedResult(QuickCashLocale.EquippedItemsDisabledWarning);
                    }

                    if (eligibleItems.Count == 1)
                    {
                        if (HasAnySellableComponent(eligibleItems[0], out string singleReason))
                        {
                            sellableSelectedCount = 1;
                            return SuccessfulResult.New;
                        }

                        return new FailedResult(singleReason);
                    }

                    sellableSelectedCount = eligibleItems.Count(it => HasAnySellableComponent(it, out _));
                    if (sellableSelectedCount > 0)
                    {
                        return SuccessfulResult.New;
                    }

                    return new FailedResult(QuickCashLocale.NoneSellableReason);
                }
            }
        }
        catch (Exception ex)
        {
            Plugin.LogSource?.LogWarning($"[QuickCash] MultiSelect 评估异常: {ex.Message}");
        }

        var targetItem = itemContext?.Item;
        if (targetItem == null)
        {
            return new FailedResult(QuickCashLocale.InvalidTargetReason);
        }

        if (!allowSellEquipped && ContextMenuPatch.IsItemOnCharacterBody(targetItem))
        {
            return new FailedResult(QuickCashLocale.EquippedItemsDisabledWarning);
        }

        if (!HasAnySellableComponent(targetItem, out string reason))
        {
            return new FailedResult(reason);
        }

        sellableSelectedCount = 1;
        return SuccessfulResult.New;
    }
}

public static class ContextMenuPatch
{
    public const string ActionKey = "一键出售";
    public const string ActionId = "QuickCashExchange";

    private static readonly HashSet<EItemViewType> AllowedViewTypes = new()
    {
        EItemViewType.Inventory,
        EItemViewType.InventoryWithoutDiscard,
        EItemViewType.InventoryDuringMatching,
        EItemViewType.Search,
        EItemViewType.SearchMinimal
    };

    private static Sprite? _cachedAddOfferIcon;

    internal static IResult? LastSellResult;

    private static readonly HashSet<string> TrackedAnchorKeys = new(StringComparer.OrdinalIgnoreCase)
    {
        nameof(EItemInfoButton.Inspect),
        nameof(EItemInfoButton.AddOffer),
        nameof(EItemInfoButton.FilterSearch),
        nameof(EItemInfoButton.LinkedSearch),
        nameof(EItemInfoButton.NeededSearch),
        nameof(EItemInfoButton.Discard)
    };

    private static readonly Dictionary<IntPtr, Dictionary<string, Transform>> ContainerAnchors = new();

    [ThreadStatic]
    private static IResult? _pendingDisabledResult;

    [ThreadStatic]
    private static bool _isCreatingQuickCashButton;

    public static bool IsInRaid()
    {
        try
        {
            if (Singleton<AbstractGame>.Instantiated)
            {
                var game = Singleton<AbstractGame>.Instance;
                if (game != null && game.InRaid)
                {
                    return true;
                }
            }
        }
        catch { }

        return false;
    }

    /// <summary>
    /// 判断物品是否属于不可单独拆卸、已锁定或不可出售的受限构件
    /// </summary>
    public static bool IsUnsellableComponent(Item? item)
    {
        if (item == null || item.Template == null) return true;

        if (item.PinLockState == EItemPinLockState.Locked)
        {
            return true;
        }

        if (item is BuiltInInserts)
        {
            return true;
        }

        if (item.IsUnremovable)
        {
            return true;
        }

        if (item.QuestItem)
        {
            return true;
        }

        if (item.CurrentAddress?.Container is Slot slot && slot.Locked)
        {
            return true;
        }

        return false;
    }

    /// <summary>
    /// 判断物品是否位于角色身上（装备槽位、口袋、弹挂、背包、安全箱及其所有嵌套内容物/配件）
    /// </summary>
    public static bool IsItemOnCharacterBody(Item? item)
    {
        if (item == null) return false;

        try
        {
            var uiContext = ItemUiContext.Instance;
            var controller = uiContext?._inventoryController
                             ?? item.Owner as InventoryController
                             ?? uiContext?.PlayerStash?.FirstOrDefault()?.Owner as InventoryController;

            var equipment = controller?.Inventory?.Equipment;
            IntPtr equipmentPtr = equipment != null ? equipment.Pointer : IntPtr.Zero;
            string? equipmentId = equipment?.Id;

            var current = item;
            var visited = new HashSet<IntPtr>();
            int guard = 0;
            while (current != null && guard++ < 32)
            {
                if (!visited.Add(current.Pointer)) break;

                if (equipmentPtr != IntPtr.Zero && current.Pointer == equipmentPtr)
                {
                    return true;
                }

                if (!string.IsNullOrEmpty(equipmentId) &&
                    string.Equals(current.Id, equipmentId, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }

                if (equipment == null && current is InventoryEquipment)
                {
                    return true;
                }

                var addr = current.CurrentAddress;
                if (addr == null || addr is OwnerItself) break;

                current = addr.Container?.ParentItem;
            }
        }
        catch (Exception ex)
        {
            Plugin.LogSource?.LogWarning($"[QuickCash] IsItemOnCharacterBody 检测异常: {ex.Message}");
        }

        return false;
    }

    private static Sprite? GetAddOfferIcon()
    {
        if (_cachedAddOfferIcon == null)
        {
            try
            {
                _cachedAddOfferIcon = ResourcesCache.Pop<Sprite>("Characteristics/Icons/AddOffer");
            }
            catch (Exception ex)
            {
                Plugin.LogSource?.LogWarning($"[QuickCash] 获取 AddOffer 图标失败: {ex.Message}");
            }
        }
        return _cachedAddOfferIcon;
    }

    internal sealed class ItemUiContextGetInteractionsPatch : ModulePatch
    {
        protected override MethodBase GetTargetMethod()
        {
            return AccessTools.Method(
                typeof(ItemUiContext),
                nameof(ItemUiContext.GetItemContextInteractions),
                new[] { typeof(ItemContext) })
                ?? throw new MissingMethodException(typeof(ItemUiContext).FullName, nameof(ItemUiContext.GetItemContextInteractions));
        }

        [PatchPostfix]
        public static void Postfix(ItemContext itemContext, ContextInteractions<EItemInfoButton> __result)
        {
            try
            {
                if (__result == null || __result._dynamicInteractions == null || itemContext == null || itemContext.Item == null) return;

                if (IsInRaid()) return;
                if (MultiSelectBridge.IsCountingInteractions) return;

                // 仅允许常规玩家仓库/搜索界面交互，排除改装、图鉴、商人、跳蚤等衍生界面
                if (__result is not BaseInventoryItemContextInteractions) return;
                if (!AllowedViewTypes.Contains(itemContext.ViewType)) return;

                // 单选时若目标是锁定/内置/任务等受限物品，不显示按钮；多选时允许菜单生成并通过预检判定整批是否可卖
                bool multiSelectActive = MultiSelectBridge.IsActive;
                List<Item>? selectedItems = null;
                if (multiSelectActive)
                {
                    selectedItems = MultiSelectBridge.GetSelectedItemsNonMutating();
                    if (selectedItems.Count == 0)
                    {
                        multiSelectActive = false;
                    }
                }

                bool allowSellEquipped = Plugin.AllowSellEquippedItemsConfig?.Value ?? false;
                if (!multiSelectActive)
                {
                    if (IsUnsellableComponent(itemContext.Item))
                    {
                        return;
                    }

                    if (!allowSellEquipped && IsItemOnCharacterBody(itemContext.Item))
                    {
                        return;
                    }
                }
                else if (!allowSellEquipped && selectedItems!.All(IsItemOnCharacterBody))
                {
                    return;
                }

                IResult sellResult = QuickCashClientValidator.EvaluateInteractionState(itemContext, out int sellableSelectedCount);
                LastSellResult = sellResult;
                Sprite? icon = GetAddOfferIcon();
                Item targetItem = itemContext.Item;
                string actionLabel = multiSelectActive && sellableSelectedCount > 0
                    ? $"{QuickCashLocale.ActionLabel} (x{sellableSelectedCount})"
                    : QuickCashLocale.ActionLabel;

                var dynamicAction = new DynamicContextInteraction(
                    ActionId,
                    actionLabel,
                    new Action(() =>
                    {
                        if (sellResult.Failed) return;

                        Plugin.LogSource?.LogInfo("[QuickCash] 菜单按钮被点击，开始执行清算预检！");
                        QuickCashManager.OnQuickCashClicked(targetItem);
                    }),
                    icon,
                    null,
                    sellResult.Failed ? sellResult.Error : null
                );

                __result._dynamicInteractions[ActionId] = dynamicAction;
            }
            catch (Exception ex)
            {
                Plugin.LogSource?.LogError($"[QuickCash] GetItemContextInteractions Postfix 异常: {ex}");
            }
        }
    }

    internal sealed class CreateContextButtonPatch : ModulePatch
    {
        protected override MethodBase GetTargetMethod()
        {
            return AccessTools.Method(
                typeof(InteractionButtonsContainer),
                nameof(InteractionButtonsContainer.CreateContextButton),
                new[]
                {
                    typeof(string),
                    typeof(string),
                    typeof(SimpleContextMenuButton),
                    typeof(RectTransform),
                    typeof(Sprite),
                    typeof(Il2CppSystem.Action),
                    typeof(Il2CppSystem.Action),
                    typeof(bool),
                    typeof(bool)
                })
                ?? throw new MissingMethodException(
                    typeof(InteractionButtonsContainer).FullName,
                    nameof(InteractionButtonsContainer.CreateContextButton));
        }

        [PatchPostfix]
        public static void Postfix(
            InteractionButtonsContainer __instance,
            string key,
            SimpleContextMenuButton __result)
        {
            try
            {
                if (__instance == null || __result == null) return;
                var btnTransform = __result.Transform;
                if (btnTransform == null) return;

                IntPtr containerPtr = __instance.Pointer;
                if (ContainerAnchors.Count > 16)
                {
                    PruneStaleContainers();
                }

                if (!ContainerAnchors.TryGetValue(containerPtr, out var anchors))
                {
                    anchors = new Dictionary<string, Transform>(StringComparer.OrdinalIgnoreCase);
                    ContainerAnchors[containerPtr] = anchors;
                }

                // 清理指向同一复用按钮实例的旧锚点键
                IntPtr btnPtr = btnTransform.Pointer;
                List<string>? staleKeys = null;
                foreach (var kvp in anchors)
                {
                    if (kvp.Value == null || kvp.Value.Pointer == btnPtr)
                    {
                        staleKeys ??= new List<string>();
                        staleKeys.Add(kvp.Key);
                    }
                }
                if (staleKeys != null)
                {
                    foreach (var staleKey in staleKeys)
                    {
                        anchors.Remove(staleKey);
                    }
                }

                if (!string.IsNullOrEmpty(key) && TrackedAnchorKeys.Contains(key))
                {
                    anchors[key] = btnTransform;
                }
            }
            catch (Exception ex)
            {
                Plugin.LogSource?.LogWarning($"[QuickCash] 记录右键菜单锚点异常: {ex.Message}");
            }
        }
    }

    internal sealed class CreateDynamicContextButtonPatch : ModulePatch
    {
        protected override MethodBase GetTargetMethod()
        {
            return AccessTools.Method(
                typeof(InteractionButtonsContainer),
                nameof(InteractionButtonsContainer.CreateDynamicContextButton),
                new[] { typeof(DynamicContextInteraction) })
                ?? throw new MissingMethodException(typeof(InteractionButtonsContainer).FullName, nameof(InteractionButtonsContainer.CreateDynamicContextButton));
        }

        [PatchPrefix]
        public static void Prefix(DynamicContextInteraction interaction)
        {
            if (interaction != null && interaction.Id == ActionId)
            {
                _isCreatingQuickCashButton = true;
                if (interaction.State != null && interaction.State.Failed)
                {
                    _pendingDisabledResult = interaction.State;
                }
                else
                {
                    _pendingDisabledResult = LastSellResult;
                }
            }
            else
            {
                _isCreatingQuickCashButton = false;
                _pendingDisabledResult = null;
            }
        }

        [PatchFinalizer]
        public static void Finalizer()
        {
            _isCreatingQuickCashButton = false;
            _pendingDisabledResult = null;
        }
    }

    internal sealed class BindButtonPatch : ModulePatch
    {
        protected override MethodBase GetTargetMethod()
        {
            return AccessTools.Method(
                typeof(InteractionButtonsContainer),
                nameof(InteractionButtonsContainer.BindButton),
                new[] { typeof(SimpleContextMenuButton) })
                ?? throw new MissingMethodException(typeof(InteractionButtonsContainer).FullName, nameof(InteractionButtonsContainer.BindButton));
        }

        [PatchPrefix]
        public static void Prefix(InteractionButtonsContainer __instance, SimpleContextMenuButton button)
        {
            bool isQuickCash = _isCreatingQuickCashButton;
            _isCreatingQuickCashButton = false;

            var pending = _pendingDisabledResult;
            _pendingDisabledResult = null;

            if (!isQuickCash || button == null) return;

            if (pending != null && pending.Failed)
            {
                button.SetButtonInteraction(pending);
            }

            if (__instance != null)
            {
                PositionQuickCashButton(__instance, button);
            }
        }
    }

    private static void PositionQuickCashButton(InteractionButtonsContainer container, SimpleContextMenuButton button)
    {
        try
        {
            Transform? quickTransform = button.Transform;
            Transform? parent = quickTransform?.parent;
            if (quickTransform == null || parent == null) return;

            string mode = Plugin.GetCanonicalMenuPosition(Plugin.MenuPositionConfig?.Value);
            ContainerAnchors.TryGetValue(container.Pointer, out var anchors);

            bool TryGetAnchor(string key, out Transform anchor)
            {
                anchor = null!;
                if (anchors == null || !anchors.TryGetValue(key, out var raw) || raw == null || !raw.gameObject.activeSelf)
                {
                    return false;
                }

                var resolved = ResolveChildOfParent(raw, parent);
                if (resolved == null)
                {
                    return false;
                }

                anchor = resolved;
                return true;
            }

            switch (mode)
            {
                case "BelowInspect":
                    if (TryGetAnchor(nameof(EItemInfoButton.Inspect), out var inspect))
                    {
                        MoveSiblingAfter(quickTransform, inspect);
                    }
                    else
                    {
                        quickTransform.SetSiblingIndex(0);
                    }
                    break;

                case "AboveDiscard":
                    if (TryGetAnchor(nameof(EItemInfoButton.Discard), out var discardOnly))
                    {
                        MoveSiblingBefore(quickTransform, discardOnly);
                    }
                    break;

                default: // BelowAddOffer
                    if (TryGetAnchor(nameof(EItemInfoButton.AddOffer), out var addOffer))
                    {
                        MoveSiblingAfter(quickTransform, addOffer);
                    }
                    else if (TryGetAnchor(nameof(EItemInfoButton.FilterSearch), out var filterSearch))
                    {
                        MoveSiblingBefore(quickTransform, filterSearch);
                    }
                    else if (TryGetAnchor(nameof(EItemInfoButton.LinkedSearch), out var linkedSearch))
                    {
                        MoveSiblingBefore(quickTransform, linkedSearch);
                    }
                    else if (TryGetAnchor(nameof(EItemInfoButton.NeededSearch), out var neededSearch))
                    {
                        MoveSiblingBefore(quickTransform, neededSearch);
                    }
                    else if (TryGetAnchor(nameof(EItemInfoButton.Discard), out var discardFallback))
                    {
                        MoveSiblingBefore(quickTransform, discardFallback);
                    }
                    break;
            }
        }
        catch (Exception ex)
        {
            Plugin.LogSource?.LogWarning($"[QuickCash] 调整右键菜单按钮位置异常: {ex.Message}");
        }
    }

    private static Transform? ResolveChildOfParent(Transform transform, Transform parent)
    {
        var current = transform;
        int guard = 0;
        while (current != null && guard++ < 8)
        {
            if (current.parent == parent)
            {
                return current;
            }
            current = current.parent;
        }
        return null;
    }

    private static void MoveSiblingAfter(Transform target, Transform anchor)
    {
        int targetIdx = target.GetSiblingIndex();
        int anchorIdx = anchor.GetSiblingIndex();
        int desiredIdx = targetIdx > anchorIdx ? anchorIdx + 1 : anchorIdx;
        target.SetSiblingIndex(desiredIdx);
    }

    private static void MoveSiblingBefore(Transform target, Transform anchor)
    {
        int targetIdx = target.GetSiblingIndex();
        int anchorIdx = anchor.GetSiblingIndex();
        int desiredIdx = targetIdx > anchorIdx ? anchorIdx : Math.Max(0, anchorIdx - 1);
        target.SetSiblingIndex(desiredIdx);
    }

    private static void PruneStaleContainers()
    {
        List<IntPtr>? stale = null;
        foreach (var kvp in ContainerAnchors)
        {
            bool anyActive = false;
            foreach (var v in kvp.Value.Values)
            {
                if (v != null && v.gameObject.activeInHierarchy)
                {
                    anyActive = true;
                    break;
                }
            }
            if (!anyActive)
            {
                stale ??= new List<IntPtr>();
                stale.Add(kvp.Key);
            }
        }
        if (stale != null)
        {
            foreach (var key in stale)
            {
                ContainerAnchors.Remove(key);
            }
        }
    }
}
