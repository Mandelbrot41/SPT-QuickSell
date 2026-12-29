using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using BepInEx.Unity.IL2CPP;
using EFT.InventoryLogic;

namespace QuickCashExchangeClient;

/// <summary>
/// 零编译期依赖的 UIFixes 7.0+ MultiSelect 反射桥接层。
/// 未安装 UIFixes 时保持完全静默且 IsActive 恒为 false，确保 QuickSell 独立正常运行。
/// </summary>
internal static class MultiSelectBridge
{
    private const string UiFixesGuid = "com.tyfon.uifixes";
    private const int MinimumMajorVersion = 7;

    private static bool _initialized;
    private static bool _isAvailable;
    private static bool _usePrimaryApi;
    private static bool _loggedRuntimeWarning;

    private static PropertyInfo? _activeProp;
    private static PropertyInfo? _countProp;
    private static PropertyInfo? _secondaryCountProp;
    private static PropertyInfo? _itemsProp;
    private static PropertyInfo? _secondaryItemsProp;
    private static PropertyInfo? _countingInteractionsProp;
    private static MethodInfo? _combineSecondaryMethod;
    private static MethodInfo? _clearMethod;
    private static PropertyInfo? _multiSelectItemProp;

    private static MethodInfo? _controllerGetCountMethod;
    private static MethodInfo? _controllerGetItemsMethod;

    internal static void TryInitialize()
    {
        if (_initialized)
        {
            return;
        }

        _initialized = true;

        try
        {
            if (IL2CPPChainloader.Instance?.Plugins == null ||
                !IL2CPPChainloader.Instance.Plugins.TryGetValue(UiFixesGuid, out var pluginInfo))
            {
                return;
            }

            if (pluginInfo?.Instance == null ||
                pluginInfo.Metadata?.Version == null ||
                pluginInfo.Metadata.Version.Major < MinimumMajorVersion)
            {
                return;
            }

            Assembly uiFixesAsm = pluginInfo.Instance.GetType().Assembly;
            const BindingFlags staticPublic = BindingFlags.Public | BindingFlags.Static;
            const BindingFlags instancePublic = BindingFlags.Public | BindingFlags.Instance;

            var multiSelectType = uiFixesAsm.GetType("UIFixes.MultiSelect");
            var multiSelectItemType = uiFixesAsm.GetType("UIFixes.MultiSelectItem");
            if (multiSelectType != null && multiSelectItemType != null)
            {
                _activeProp = multiSelectType.GetProperty("Active", staticPublic);
                _countProp = multiSelectType.GetProperty("Count", staticPublic);
                _secondaryCountProp = multiSelectType.GetProperty("SecondaryCount", staticPublic);
                _itemsProp = multiSelectType.GetProperty("Items", staticPublic);
                _secondaryItemsProp = multiSelectType.GetProperty("SecondaryItems", staticPublic);
                _countingInteractionsProp = multiSelectType.GetProperty("CountingInteractions", staticPublic);
                _combineSecondaryMethod = multiSelectType.GetMethod("CombineSecondary", staticPublic, null, Type.EmptyTypes, null);
                _clearMethod = multiSelectType.GetMethod("Clear", staticPublic, null, Type.EmptyTypes, null);
                _multiSelectItemProp = multiSelectItemType.GetProperty("Item", instancePublic);
            }

            var controllerType = uiFixesAsm.GetType("UIFixes.MultiSelectController");
            if (controllerType != null)
            {
                _controllerGetCountMethod = controllerType.GetMethod("GetCount", staticPublic, null, Type.EmptyTypes, null);
                _controllerGetItemsMethod = controllerType.GetMethod("GetItems", staticPublic, null, Type.EmptyTypes, null);
            }

            bool primaryReady = _itemsProp != null
                && _multiSelectItemProp != null
                && (_activeProp != null || _countProp != null);
            bool fallbackReady = _controllerGetCountMethod != null && _controllerGetItemsMethod != null;

            if (primaryReady || fallbackReady)
            {
                _usePrimaryApi = primaryReady;
                _isAvailable = true;
                Plugin.LogSource?.LogInfo(
                    $"[QuickCash] 已检测到 UIFixes {pluginInfo.Metadata.Version}，已启用多选桥接（{(primaryReady ? "MultiSelect" : "MultiSelectController")}）。");
            }
            else
            {
                Plugin.LogSource?.LogWarning(
                    $"[QuickCash] 检测到 UIFixes {pluginInfo.Metadata.Version}，但未找到预期的 MultiSelect 反射成员，已禁用多选桥接。");
            }
        }
        catch (Exception ex)
        {
            _isAvailable = false;
            Plugin.LogSource?.LogWarning($"[QuickCash] 初始化 UIFixes 多选桥接失败: {ex.Message}");
        }
    }

    private static bool EnsureInitialized()
    {
        if (!_initialized)
        {
            TryInitialize();
        }

        return _isAvailable;
    }

    public static bool IsCountingInteractions
    {
        get
        {
            if (!EnsureInitialized() || _countingInteractionsProp == null)
            {
                return false;
            }

            try
            {
                return _countingInteractionsProp.GetValue(null) is true;
            }
            catch (Exception ex)
            {
                LogRuntimeWarningOnce($"[QuickCash] 读取 MultiSelect.CountingInteractions 失败: {ex.Message}");
                return false;
            }
        }
    }

    public static bool IsActive
    {
        get
        {
            if (!EnsureInitialized())
            {
                return false;
            }

            try
            {
                if (_usePrimaryApi)
                {
                    if (_activeProp?.GetValue(null) is true)
                    {
                        return true;
                    }

                    if (_countProp?.GetValue(null) is int count && count > 0)
                    {
                        return true;
                    }

                    if (_secondaryCountProp?.GetValue(null) is int secondaryCount && secondaryCount > 0)
                    {
                        return true;
                    }

                    return false;
                }

                return _controllerGetCountMethod?.Invoke(null, null) is int fallbackCount && fallbackCount > 0;
            }
            catch (Exception ex)
            {
                LogRuntimeWarningOnce($"[QuickCash] 读取 MultiSelect 激活状态失败: {ex.Message}");
                return false;
            }
        }
    }

    public static List<Item> GetSelectedItemsNonMutating()
    {
        if (!EnsureInitialized())
        {
            return new List<Item>();
        }

        try
        {
            return DeduplicateAndPruneNested(ReadRawSelectedItems());
        }
        catch (Exception ex)
        {
            LogRuntimeWarningOnce($"[QuickCash] 读取 MultiSelect 选中物品失败: {ex.Message}");
            return new List<Item>();
        }
    }

    public static List<Item> CombineAndGetSelectedItems()
    {
        if (!EnsureInitialized())
        {
            return new List<Item>();
        }

        try
        {
            if (_usePrimaryApi && _combineSecondaryMethod != null && GetSecondaryCountSafe() > 0)
            {
                _combineSecondaryMethod.Invoke(null, null);
            }

            return DeduplicateAndPruneNested(ReadRawSelectedItems());
        }
        catch (Exception ex)
        {
            LogRuntimeWarningOnce($"[QuickCash] 合并并读取 MultiSelect 选中物品失败: {ex.Message}");
            return new List<Item>();
        }
    }

    public static void Clear()
    {
        if (!IsActive || !_usePrimaryApi)
        {
            return;
        }

        try
        {
            if (_combineSecondaryMethod != null && GetSecondaryCountSafe() > 0)
            {
                _combineSecondaryMethod.Invoke(null, null);
            }

            _clearMethod?.Invoke(null, null);
        }
        catch (Exception ex)
        {
            LogRuntimeWarningOnce($"[QuickCash] 清空 MultiSelect 选中状态失败: {ex.Message}");
        }
    }

    internal static List<Item> DeduplicateAndPruneNested(IEnumerable<Item?> rawItems)
    {
        var unique = new List<Item>();
        var seenIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var item in rawItems)
        {
            if (item == null || string.IsNullOrEmpty(item.Id))
            {
                continue;
            }

            if (seenIds.Add(item.Id))
            {
                unique.Add(item);
            }
        }

        if (unique.Count <= 1)
        {
            return unique;
        }

        var result = new List<Item>(unique.Count);
        foreach (var item in unique)
        {
            if (!HasSelectedAncestor(item, seenIds))
            {
                result.Add(item);
            }
        }

        return result;
    }

    private static int GetSecondaryCountSafe()
    {
        if (_secondaryCountProp == null)
        {
            return 0;
        }

        return _secondaryCountProp.GetValue(null) is int secondaryCount ? secondaryCount : 0;
    }

    private static IEnumerable<Item?> ReadRawSelectedItems()
    {
        if (_usePrimaryApi)
        {
            if (_itemsProp?.GetValue(null) is IEnumerable primaryEnumerable)
            {
                foreach (var entry in primaryEnumerable)
                {
                    if (entry != null && _multiSelectItemProp?.GetValue(entry) is Item item)
                    {
                        yield return item;
                    }
                }
            }

            if (_secondaryItemsProp?.GetValue(null) is IEnumerable secondaryEnumerable)
            {
                foreach (var entry in secondaryEnumerable)
                {
                    if (entry != null && _multiSelectItemProp?.GetValue(entry) is Item item)
                    {
                        yield return item;
                    }
                }
            }

            yield break;
        }

        if (_controllerGetItemsMethod?.Invoke(null, null) is IEnumerable fallbackEnumerable)
        {
            foreach (var entry in fallbackEnumerable)
            {
                if (entry is Item item)
                {
                    yield return item;
                }
            }
        }
    }

    private static bool HasSelectedAncestor(Item item, HashSet<string> selectedIds)
    {
        var visited = new HashSet<IntPtr>();
        var current = item.CurrentAddress;
        int guard = 0;

        while (current != null && guard++ < 32)
        {
            if (!visited.Add(current.Pointer) || current is OwnerItself)
            {
                return false;
            }

            var parentItem = current.Container?.ParentItem;
            if (parentItem == null || !visited.Add(parentItem.Pointer))
            {
                return false;
            }

            if (!string.IsNullOrEmpty(parentItem.Id) &&
                !string.Equals(parentItem.Id, item.Id, StringComparison.OrdinalIgnoreCase) &&
                selectedIds.Contains(parentItem.Id))
            {
                return true;
            }

            current = parentItem.CurrentAddress;
        }

        return false;
    }

    private static void LogRuntimeWarningOnce(string message)
    {
        if (_loggedRuntimeWarning)
        {
            return;
        }

        _loggedRuntimeWarning = true;
        Plugin.LogSource?.LogWarning(message);
    }
}
