using System.Collections.Generic;
using EFT.InventoryLogic;

namespace QuickCashExchangeClient;

/// <summary>
/// UIFixes 5.0 尚未发布；保留零依赖空实现以确保 QuickCashExchange 独立运行。
/// 待 UIFixes 适配 SPT 5.0 (IL2CPP) 后，仅需在此文件内重新接入 MultiSelect API。
/// </summary>
internal static class MultiSelectBridge
{
    public static bool IsActive => false;

    public static List<Item> GetSelectedItemsNonMutating() => new();

    public static List<Item> CombineAndGetSelectedItems() => new();

    public static void Clear() { }
}
