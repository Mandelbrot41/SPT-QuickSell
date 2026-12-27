using System.Collections.Generic;
using HarmonyLib;
using SPTarkov.Server.Core.Controllers;
using SPTarkov.Server.Core.Models.Common;
using SPTarkov.Server.Core.Models.Eft.Common;
using SPTarkov.Server.Core.Models.Eft.Inventory;
using SPTarkov.Server.Core.Models.Eft.ItemEvent;
using SPTarkov.Server.Core.Routers;

namespace QuickCashExchangeServer.Patches;

/// <summary>
/// 针对 SPT 服务端 InventoryController 的安全防御补丁。
/// 当客户端在变现前后因操作队列延迟，发送已售出物品的 Move / Discard / Swap 等指令时，
/// 拦截并阻止触发 228 (inventory-edit_trader_item) 错误。
/// </summary>
public static class InventoryControllerPatches
{
    private static EventOutputHolder? _eventOutputHolder;

    public static void Initialize(EventOutputHolder eventOutputHolder)
    {
        _eventOutputHolder = eventOutputHolder;
    }

    internal static bool IsAnyRecentlySold(params string?[] itemIds)
    {
        foreach (var id in itemIds)
        {
            if (QuickCashService.IsRecentlySold(id))
            {
                return true;
            }
        }
        return false;
    }

    internal static ItemEventRouterResponse CreateSafeOutput(MongoId sessionId)
    {
        return _eventOutputHolder?.GetOutput(sessionId) ?? new ItemEventRouterResponse
        {
            ProfileChanges = new Dictionary<MongoId, ProfileChange>(),
            Warnings = new List<Warning>()
        };
    }

    [HarmonyPatch(typeof(InventoryController), nameof(InventoryController.MoveItem))]
    public static class MoveItemPatch
    {
        [HarmonyPrefix]
        public static bool Prefix(InventoryMoveRequestData moveRequest)
        {
            return !IsAnyRecentlySold(moveRequest?.Item?.ToString(), moveRequest?.To?.Id);
        }
    }

    [HarmonyPatch(typeof(InventoryController), nameof(InventoryController.DiscardItem))]
    public static class DiscardItemPatch
    {
        [HarmonyPrefix]
        public static bool Prefix(InventoryRemoveRequestData request)
        {
            return !IsAnyRecentlySold(request?.Item.ToString());
        }
    }

    [HarmonyPatch(typeof(InventoryController), nameof(InventoryController.SwapItem))]
    public static class SwapItemPatch
    {
        [HarmonyPrefix]
        public static bool Prefix(
            InventorySwapRequestData request,
            MongoId sessionId,
            ref ItemEventRouterResponse __result)
        {
            if (!IsAnyRecentlySold(
                    request?.Item?.ToString(),
                    request?.Item2?.ToString(),
                    request?.To?.Id,
                    request?.To2?.Id))
            {
                return true;
            }

            __result = CreateSafeOutput(sessionId);
            return false;
        }
    }

    [HarmonyPatch(typeof(InventoryController), nameof(InventoryController.SplitItem))]
    public static class SplitItemPatch
    {
        [HarmonyPrefix]
        public static bool Prefix(InventorySplitRequestData request)
        {
            return !IsAnyRecentlySold(request?.SplitItem?.ToString(), request?.Container?.Id);
        }
    }

    [HarmonyPatch(typeof(InventoryController), nameof(InventoryController.MergeItem))]
    public static class MergeItemPatch
    {
        [HarmonyPrefix]
        public static bool Prefix(InventoryMergeRequestData request)
        {
            return !IsAnyRecentlySold(request?.Item.ToString(), request?.With?.ToString());
        }
    }

    [HarmonyPatch(typeof(InventoryController), nameof(InventoryController.TransferItem))]
    public static class TransferItemPatch
    {
        [HarmonyPrefix]
        public static bool Prefix(InventoryTransferRequestData request)
        {
            return !IsAnyRecentlySold(request?.Item.ToString(), request?.With?.ToString());
        }
    }

    [HarmonyPatch(typeof(InventoryController), nameof(InventoryController.FoldItem))]
    public static class FoldItemPatch
    {
        [HarmonyPrefix]
        public static bool Prefix(
            InventoryFoldRequestData request,
            MongoId sessionId,
            ref ItemEventRouterResponse __result)
        {
            if (!IsAnyRecentlySold(request?.Item?.ToString())) return true;
            __result = CreateSafeOutput(sessionId);
            return false;
        }
    }

    [HarmonyPatch(typeof(InventoryController), nameof(InventoryController.ToggleItem))]
    public static class ToggleItemPatch
    {
        [HarmonyPrefix]
        public static bool Prefix(
            InventoryToggleRequestData request,
            MongoId sessionId,
            ref ItemEventRouterResponse __result)
        {
            if (!IsAnyRecentlySold(request?.Item?.ToString())) return true;
            __result = CreateSafeOutput(sessionId);
            return false;
        }
    }

    [HarmonyPatch(typeof(InventoryController), nameof(InventoryController.TagItem))]
    public static class TagItemPatch
    {
        [HarmonyPrefix]
        public static bool Prefix(
            InventoryTagRequestData request,
            MongoId sessionId,
            ref ItemEventRouterResponse __result)
        {
            if (!IsAnyRecentlySold(request?.Item?.ToString())) return true;
            __result = CreateSafeOutput(sessionId);
            return false;
        }
    }

    [HarmonyPatch(typeof(InventoryController), nameof(InventoryController.BindItem))]
    public static class BindItemPatch
    {
        [HarmonyPrefix]
        public static bool Prefix(InventoryBindRequestData bindRequest)
        {
            return !IsAnyRecentlySold(bindRequest?.Item.ToString());
        }
    }

    [HarmonyPatch(typeof(InventoryController), nameof(InventoryController.PinOrLock))]
    public static class PinOrLockPatch
    {
        [HarmonyPrefix]
        public static bool Prefix(PinOrLockItemRequest request)
        {
            return !IsAnyRecentlySold(request?.Item?.ToString());
        }
    }
}
