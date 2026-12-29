using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using QuickCashExchangeServer.Models;
using SPTarkov.Common.Models.Logging;
using SPTarkov.DI.Annotations;
using SPTarkov.Server.Core.Extensions;
using SPTarkov.Server.Core.Helpers.Items;
using SPTarkov.Server.Core.Helpers.Profile;
using SPTarkov.Server.Core.Models.Common;
using SPTarkov.Server.Core.Models.Eft.Common;
using SPTarkov.Server.Core.Models.Eft.Common.Tables;
using SPTarkov.Server.Core.Models.Enums;
using SPTarkov.Server.Core.Models.Spt.Tables;
using SPTarkov.Server.Core.Servers;
using SPTarkov.Server.Core.Services.Commerce;
using SPTarkov.Server.Core.Services.Ragfair;

namespace QuickCashExchangeServer;

[Injectable(InjectionType.Singleton)]
public class QuickCashService
{
    private static readonly MongoId RubTpl = new("5449016a4bdc2d6f028b456f");
    private static readonly MongoId UsdTpl = new("5696686a4bdc2da3298b456a");
    private static readonly MongoId EurTpl = new("569668774bdc2da2298b4568");
    private static readonly TimeSpan RecentlySoldTtl = TimeSpan.FromMinutes(10);
    private const int RecentlySoldPruneThreshold = 256;
    private const double DefaultDollarRatio = 0.5;
    private const double DefaultEuroRatio = 0.5;
    private const double FleaPriceMultiplier = 1.0;
    private const double MailMaxStorageTimeDays = 30.0;
    private const int SaveDebounceMs = 1500;
    private static readonly int[] SaveRetryDelaysMs = { 250, 600, 1200 };
    private static readonly FieldInfo? SaveServerMd5Field = typeof(SaveServer).GetField("saveMd5", BindingFlags.Instance | BindingFlags.NonPublic);

    private static readonly ConcurrentDictionary<string, DateTime> _recentlySoldItemIds = new(StringComparer.OrdinalIgnoreCase);

    public static void RecordSoldItems(IEnumerable<string> itemIds)
    {
        var now = DateTime.UtcNow;
        foreach (var id in itemIds)
        {
            if (!string.IsNullOrEmpty(id))
            {
                _recentlySoldItemIds[id] = now;
            }
        }

        if (_recentlySoldItemIds.Count > RecentlySoldPruneThreshold)
        {
            PruneExpiredSoldItems(now);
        }
    }

    public static bool IsRecentlySold(string? itemId)
    {
        if (string.IsNullOrEmpty(itemId)) return false;
        if (_recentlySoldItemIds.TryGetValue(itemId, out var soldTime))
        {
            if (DateTime.UtcNow - soldTime < RecentlySoldTtl)
            {
                return true;
            }
            _recentlySoldItemIds.TryRemove(itemId, out _);
        }
        return false;
    }

    private static void PruneExpiredSoldItems(DateTime now)
    {
        foreach (var kvp in _recentlySoldItemIds)
        {
            if (now - kvp.Value >= RecentlySoldTtl)
            {
                _recentlySoldItemIds.TryRemove(kvp.Key, out _);
            }
        }
    }

    private readonly ISptLogger<QuickCashService> _logger;
    private readonly ProfileHelper _profileHelper;
    private readonly TemplateTable _templateTable;
    private readonly LocaleTable _localeTable;
    private readonly ItemHelper _itemHelper;
    private readonly MailSendService _mailSendService;
    private readonly SaveServer _saveServer;
    private readonly RagfairTaxService _ragfairTaxService;
    private readonly GlobalTable _globalTable;
    private readonly InventoryHelper _inventoryHelper;
    private readonly object _handbookCacheLock = new();
    private readonly ConcurrentDictionary<MongoId, SemaphoreSlim> _sessionProfileLocks = new();
    private readonly object _saveScheduleLock = new();
    private readonly Dictionary<MongoId, CancellationTokenSource> _pendingSaveTokens = new();
    private Dictionary<MongoId, double>? _handbookPriceCache;

    public QuickCashService(
        ISptLogger<QuickCashService> logger,
        ProfileHelper profileHelper,
        TemplateTable templateTable,
        LocaleTable localeTable,
        ItemHelper itemHelper,
        MailSendService mailSendService,
        SaveServer saveServer,
        RagfairTaxService ragfairTaxService,
        GlobalTable globalTable,
        InventoryHelper inventoryHelper)
    {
        _logger = logger;
        _profileHelper = profileHelper;
        _templateTable = templateTable;
        _localeTable = localeTable;
        _itemHelper = itemHelper;
        _mailSendService = mailSendService;
        _saveServer = saveServer;
        _ragfairTaxService = ragfairTaxService;
        _globalTable = globalTable;
        _inventoryHelper = inventoryHelper;
    }

    public double CalculateRatingGain(double totalGrossRub)
    {
        if (totalGrossRub <= 0.0) return 0.0;
        double increaseCount = _globalTable?.Configuration?.RagFair?.RatingIncreaseCount ?? 0.02;
        double sumForIncrease = _globalTable?.Configuration?.RagFair?.RatingSumForIncrease ?? 100000.0;
        if (sumForIncrease <= 0.0) return 0.0;
        return (increaseCount / sumForIncrease) * totalGrossRub;
    }

    public Task<QuickCashQuoteResponse> GetQuoteAsync(MongoId sessionId, QuickCashRequest request)
    {
        var response = new QuickCashQuoteResponse();
        var fullProfile = _profileHelper.GetFullProfile(sessionId);
        var pmcData = fullProfile?.CharacterData?.PmcData;
        if (pmcData?.Inventory?.Items == null || request?.ItemIds == null || request.ItemIds.Count == 0)
        {
            return Task.FromResult(response);
        }

        var (itemMap, childrenByParentId) = BuildInventoryIndex(pmcData.Inventory.Items);
        bool allowSellEquipped = request.AllowSellEquippedItems;
        var (sellableItems, keptItems, totalGrossRub, totalFeeRub, wholeSoldAmmoBoxIds) =
            AnalyzeItems(request.ItemIds, itemMap, childrenByParentId, pmcData, allowSellEquipped);
        double netRub = Math.Max(0.0, totalGrossRub - totalFeeRub);

        var soldIds = new HashSet<string>(sellableItems.Select(x => x.Id.ToString()), StringComparer.OrdinalIgnoreCase);
        var (stashedKeptItems, _, assemblyRoots) = PartitionKeptItems(keptItems, soldIds, itemMap);
        var displayedSellableItems = FilterDisplayedSellableItems(sellableItems, itemMap, wholeSoldAmmoBoxIds);
        var displayedStashedKept = FilterDisplayedKeptItems(stashedKeptItems, itemMap);

        response.KeptInPlaceCount = displayedStashedKept.Count;
        response.KeptMailedCount = assemblyRoots.Count;
        response.KeptItemsCount = response.KeptInPlaceCount + response.KeptMailedCount;
        response.TotalItemsProcessed = displayedSellableItems.Count + response.KeptItemsCount;
        response.SellableItemsCount = displayedSellableItems.Count;
        response.TotalRubValue = totalGrossRub;
        response.TotalFeeRub = totalFeeRub;
        response.NetRubValue = netRub;

        double ratingGain = 0.0;
        double currentRating = pmcData.RagfairInfo?.Rating ?? 0.0;
        bool shouldAddRep = request?.AddFleaReputation ?? true;
        if (shouldAddRep && totalGrossRub > 0)
        {
            ratingGain = CalculateRatingGain(totalGrossRub);
        }
        response.RatingGain = ratingGain;
        response.CurrentRating = currentRating;

        string currencyType = NormalizeCurrencyCode(request?.CurrencyType);
        var (eurPrice, usdPrice) = GetCurrencyExchangeRates();
        var (rubCount, usdCount, eurCount) = CalculateCurrencyAmounts(netRub, eurPrice, usdPrice, currencyType);

        response.RubAmount = rubCount;
        response.EurAmount = eurCount;
        response.UsdAmount = usdCount;
        response.CurrencyType = currencyType;

        string? requestedLanguage = request?.Language;
        foreach (var it in displayedStashedKept)
        {
            response.KeptItemNames.Add(GetItemDisplayName(it.Template, requestedLanguage));
        }
        foreach (var it in assemblyRoots)
        {
            response.KeptItemNames.Add(GetItemDisplayName(it.Template, requestedLanguage));
        }

        return Task.FromResult(response);
    }

    public async Task<QuickCashExecuteResponse> ExecuteExchangeAsync(MongoId sessionId, QuickCashRequest request)
    {
        var response = new QuickCashExecuteResponse();
        bool isChinese = IsChineseLanguage(request?.Language);
        bool shouldScheduleSave = false;

        var sessionLock = _sessionProfileLocks.GetOrAdd(sessionId, static _ => new SemaphoreSlim(1, 1));
        await sessionLock.WaitAsync().ConfigureAwait(false);
        try
        {
            var fullProfile = _profileHelper.GetFullProfile(sessionId);
            var pmcData = fullProfile?.CharacterData?.PmcData;
            if (pmcData?.Inventory?.Items == null || request?.ItemIds == null || request.ItemIds.Count == 0)
            {
                response.Success = false;
                response.Message = isChinese
                    ? "未找到可出售的物品或玩家背包数据为空。"
                    : "No sellable items found or player inventory is empty.";
                return response;
            }

            var inventoryItems = pmcData.Inventory.Items;
            var (itemMap, childrenByParentId) = BuildInventoryIndex(inventoryItems);
            bool allowSellEquipped = request.AllowSellEquippedItems;
            var (sellableItems, keptItems, totalGrossRub, totalFeeRub, wholeSoldAmmoBoxIds) =
                AnalyzeItems(request.ItemIds, itemMap, childrenByParentId, pmcData, allowSellEquipped);
            double netRub = Math.Max(0.0, totalGrossRub - totalFeeRub);

            if (sellableItems.Count == 0)
            {
                response.Success = false;
                bool allRequestedOnBody = false;
                if (!allowSellEquipped && pmcData.Inventory.Equipment is MongoId eqId)
                {
                    string eqIdStr = eqId.ToString();
                    var matchedRequested = request.ItemIds
                        .Where(id => itemMap.ContainsKey(id))
                        .Select(id => itemMap[id])
                        .ToList();
                    allRequestedOnBody = matchedRequested.Count > 0 && matchedRequested.All(it => IsUnderEquipment(it, eqIdStr, itemMap));
                }

                response.Message = allRequestedOnBody
                    ? (isChinese
                        ? "当前未开启“允许出售身上物品”选项，无法出售角色身上的装备与物品。"
                        : "Selling character items is disabled in settings.")
                    : (isChinese
                        ? "所选物品均不可在跳蚤市场出售，无法出售。"
                        : "None of the selected items can be sold on the Flea Market.");
                return response;
            }

            string currencyType = NormalizeCurrencyCode(request?.CurrencyType);
            var (eurPrice, usdPrice) = GetCurrencyExchangeRates();
            var (rubCount, usdCount, eurCount) = CalculateCurrencyAmounts(netRub, eurPrice, usdPrice, currencyType);

            var soldIds = new HashSet<string>(sellableItems.Select(x => x.Id.ToString()), StringComparer.OrdinalIgnoreCase);
            var (stashedKeptItems, evictedKeptItems, assemblyRoots) = PartitionKeptItems(keptItems, soldIds, itemMap);
            var displayedSellableItems = FilterDisplayedSellableItems(sellableItems, itemMap, wholeSoldAmmoBoxIds);
            var displayedStashedKept = FilterDisplayedKeptItems(stashedKeptItems, itemMap);

            response.KeptInPlaceCount = displayedStashedKept.Count;
            response.KeptMailedCount = assemblyRoots.Count;
            response.KeptItemsCount = response.KeptInPlaceCount + response.KeptMailedCount;
            response.TotalItemsProcessed = displayedSellableItems.Count + response.KeptItemsCount;
            response.SellableItemsCount = displayedSellableItems.Count;
            response.CurrencyType = currencyType;
            response.TotalRubValue = totalGrossRub;
            response.TotalFeeRub = totalFeeRub;
            response.NetRubValue = netRub;
            response.RubAmount = rubCount;
            response.EurAmount = eurCount;
            response.UsdAmount = usdCount;
            foreach (var it in displayedStashedKept)
            {
                response.KeptItemNamesStashed.Add(GetItemDisplayName(it.Template, request?.Language));
            }

            // 处理跳蚤信誉增长
            double ratingGain = 0.0;
            bool shouldAddRep = request?.AddFleaReputation ?? true;
            if (shouldAddRep && totalGrossRub > 0)
            {
                ratingGain = CalculateRatingGain(totalGrossRub);
                if (pmcData.RagfairInfo == null)
                {
                    pmcData.RagfairInfo = new RagfairInfo();
                }
                pmcData.RagfairInfo.Rating += ratingGain;
                pmcData.RagfairInfo.IsRatingGrowing = true;
                pmcData.RagfairInfo.SellSum = (pmcData.RagfairInfo.SellSum ?? 0.0) + totalGrossRub;
            }
            response.RatingGain = ratingGain;
            response.NewRating = pmcData.RagfairInfo?.Rating ?? 0.0;

            // 1. 从库存和投保记录中移除所有已售物品
            RemoveItemsAndInsurance(pmcData, soldIds);
            foreach (var sold in sellableItems)
            {
                response.SoldItemIds.Add(sold.Id.ToString());
            }

            // 5. 将宿主被售出的保留物品完整转入邮件附件，避免客户端网格碰撞触发 228 错误
            var mailOverflowItems = new List<Item>();
            var evictedChildrenByParentId = BuildChildrenIndex(evictedKeptItems);

            foreach (var root in assemblyRoots)
            {
                var itemTree = GetItemWithChildren(root, evictedChildrenByParentId);

                root.ParentId = null;
                root.SlotId = null;
                root.Location = null;

                var treeIds = new HashSet<string>(itemTree.Select(x => x.Id.ToString()), StringComparer.OrdinalIgnoreCase);
                RemoveItemsAndInsurance(pmcData, treeIds);

                mailOverflowItems.AddRange(itemTree);
                response.KeptItemNamesMailed.Add(GetItemDisplayName(root.Template, request?.Language));

                foreach (var it in itemTree)
                {
                    response.SoldItemIds.Add(it.Id.ToString());
                }
            }

            // 内存移除完成后立即记录已售物品防重保护，避免后续任何步骤异常导致 228 保护失效
            RecordSoldItems(response.SoldItemIds);

            // 6. 根据结算模式发放现金与发送邮件
            string payoutMode = NormalizePayoutMode(request?.PayoutMode);
            bool isMinimalMode = payoutMode == "Minimal";
            response.PayoutMode = payoutMode;
            long storageSeconds = (long)(MailMaxStorageTimeDays * 86400.0);

            if (isMinimalMode)
            {
                var overflowCashItems = DepositCashDirectlyToTopLevelStash(pmcData, rubCount, usdCount, eurCount, response);
                var mailAttachments = new List<Item>();
                mailAttachments.AddRange(overflowCashItems);
                mailAttachments.AddRange(mailOverflowItems);

                int overflowCount = overflowCashItems.Count;
                int returnedKeptCount = assemblyRoots.Count;
                response.MailedOverflowStacksCount = overflowCount;

                if (mailAttachments.Count > 0)
                {
                    string minimalMailBody = BuildMinimalMailBody(isChinese, overflowCount, returnedKeptCount);
                    _mailSendService.SendSystemMessageToPlayer(
                        sessionId,
                        minimalMailBody,
                        mailAttachments,
                        storageSeconds);
                    response.MailSent = true;
                }
                else
                {
                    response.MailSent = false;
                }

                response.Success = true;
                if (overflowCount > 0 && returnedKeptCount > 0)
                {
                    response.Message = isChinese
                        ? "出售成功！部分现金已存入仓库，未能放入的现金与不可售物品已发送至邮件。"
                        : "Sold successfully! Available cash added to stash; overflow cash and non-sellable items sent to mail.";
                }
                else if (overflowCount > 0)
                {
                    response.Message = isChinese
                        ? "出售成功！仓库空间不足，未能放入的现金已发送至邮件。"
                        : "Sold successfully! Insufficient stash space; overflow cash sent to mail.";
                }
                else if (returnedKeptCount > 0)
                {
                    response.Message = isChinese
                        ? "出售成功！现金已直接存入仓库，不可售物品已随邮件退回。"
                        : "Sold successfully! Cash added to stash; non-sellable items returned via mail.";
                }
                else
                {
                    response.Message = isChinese
                        ? "出售成功！现金已直接存入仓库。"
                        : "Sold successfully! Cash added directly to your stash.";
                }
            }
            else
            {
                var detailedMailAttachments = new List<Item>();
                AddCurrencyStacks(detailedMailAttachments, RubTpl, rubCount, defaultMaxStack: 500000);
                AddCurrencyStacks(detailedMailAttachments, UsdTpl, usdCount, defaultMaxStack: 50000);
                AddCurrencyStacks(detailedMailAttachments, EurTpl, eurCount, defaultMaxStack: 50000);
                detailedMailAttachments.AddRange(mailOverflowItems);

                var paymentParts = new List<string>();
                if (rubCount > 0) paymentParts.Add($"{rubCount:N0} ₽");
                if (usdCount > 0) paymentParts.Add($"${usdCount:N0}");
                if (eurCount > 0) paymentParts.Add($"€{eurCount:N0}");
                string separator = isChinese ? "，" : ", ";
                string paymentSummary = paymentParts.Count > 0 ? string.Join(separator, paymentParts) : "0 ₽";
                double? equivalentRub = currencyType != "RUB" && (usdCount > 0 || eurCount > 0) && netRub > 0
                    ? netRub
                    : null;

                // 7. 发送系统邮件（极简单行流水风）
                string mailBody = BuildMailBody(
                    isChinese,
                    paymentSummary,
                    displayedSellableItems.Count,
                    totalFeeRub,
                    ratingGain,
                    response.KeptItemNamesMailed.Count,
                    equivalentRub);

                _mailSendService.SendSystemMessageToPlayer(
                    sessionId,
                    mailBody,
                    detailedMailAttachments,
                    storageSeconds);
                response.MailSent = true;

                response.Success = true;
                response.Message = isChinese
                    ? "出售成功！款项已发送至邮件。"
                    : "Sold successfully! Payment sent to your mail.";
            }

            shouldScheduleSave = true;
        }
        finally
        {
            sessionLock.Release();
        }

        if (shouldScheduleSave)
        {
            ScheduleDebouncedProfileSave(sessionId);
        }

        return response;
    }

    private void ScheduleDebouncedProfileSave(MongoId sessionId)
    {
        CancellationTokenSource? previousCts;
        var cts = new CancellationTokenSource();

        lock (_saveScheduleLock)
        {
            _pendingSaveTokens.TryGetValue(sessionId, out previousCts);
            _pendingSaveTokens[sessionId] = cts;
        }

        if (previousCts != null)
        {
            try
            {
                previousCts.Cancel();
            }
            catch (ObjectDisposedException)
            {
            }
        }

        _ = RunDebouncedProfileSaveAsync(sessionId, cts);
    }

    private async Task RunDebouncedProfileSaveAsync(MongoId sessionId, CancellationTokenSource cts)
    {
        try
        {
            await Task.Delay(SaveDebounceMs, cts.Token).ConfigureAwait(false);
            await SaveProfileWithRetryAsync(sessionId, cts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // Superseded by a newer sale for the same session.
        }
        catch (Exception ex)
        {
            _logger.Warning($"[QuickCashExchangeServer] 后台存档异常（将由 SPT 定时存档兜底）: {ex.Message}");
        }
        finally
        {
            lock (_saveScheduleLock)
            {
                if (_pendingSaveTokens.TryGetValue(sessionId, out var current) && ReferenceEquals(current, cts))
                {
                    _pendingSaveTokens.Remove(sessionId);
                }
            }

            cts.Dispose();
        }
    }

    private async Task SaveProfileWithRetryAsync(MongoId sessionId, CancellationToken cancellationToken)
    {
        var sessionLock = _sessionProfileLocks.GetOrAdd(sessionId, static _ => new SemaphoreSlim(1, 1));

        for (int attempt = 0; attempt <= SaveRetryDelaysMs.Length; attempt++)
        {
            if (cancellationToken.IsCancellationRequested)
            {
                return;
            }

            bool shouldRetry = false;
            int delayMs = 0;

            await sessionLock.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                if (cancellationToken.IsCancellationRequested)
                {
                    return;
                }

                await _saveServer.SaveProfileAsync(sessionId, CancellationToken.None).ConfigureAwait(false);
                return;
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
            {
                InvalidateSaveServerMd5(sessionId);
                if (attempt >= SaveRetryDelaysMs.Length)
                {
                    _logger.Warning($"[QuickCashExchangeServer] 存档写入重试 {SaveRetryDelaysMs.Length + 1} 次后仍被占用（将由 SPT 定时存档兜底）: {ex.Message}");
                    return;
                }

                shouldRetry = true;
                delayMs = SaveRetryDelaysMs[attempt];
            }
            finally
            {
                sessionLock.Release();
            }

            if (shouldRetry)
            {
                await Task.Delay(delayMs, cancellationToken).ConfigureAwait(false);
            }
        }
    }

    private void InvalidateSaveServerMd5(MongoId sessionId)
    {
        try
        {
            if (SaveServerMd5Field?.GetValue(_saveServer) is ConcurrentDictionary<MongoId, string> md5Map)
            {
                md5Map.TryRemove(sessionId, out _);
            }
        }
        catch
        {
        }
    }

    private static (Dictionary<string, Item> itemMap, Dictionary<string, List<Item>> childrenByParentId)
        BuildInventoryIndex(IEnumerable<Item> items)
    {
        var itemMap = new Dictionary<string, Item>(StringComparer.OrdinalIgnoreCase);
        var childrenByParentId = new Dictionary<string, List<Item>>(StringComparer.OrdinalIgnoreCase);

        foreach (var item in items)
        {
            if (item == null) continue;
            var idStr = item.Id.ToString();
            itemMap[idStr] = item;

            if (!string.IsNullOrEmpty(item.ParentId))
            {
                if (!childrenByParentId.TryGetValue(item.ParentId, out var list))
                {
                    list = new List<Item>();
                    childrenByParentId[item.ParentId] = list;
                }
                list.Add(item);
            }
        }

        return (itemMap, childrenByParentId);
    }

    private static Dictionary<string, List<Item>> BuildChildrenIndex(IEnumerable<Item> items)
    {
        var childrenByParentId = new Dictionary<string, List<Item>>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in items)
        {
            if (item == null || string.IsNullOrEmpty(item.ParentId)) continue;
            if (!childrenByParentId.TryGetValue(item.ParentId, out var list))
            {
                list = new List<Item>();
                childrenByParentId[item.ParentId] = list;
            }
            list.Add(item);
        }
        return childrenByParentId;
    }

    private static void RemoveItemsAndInsurance(PmcData pmcData, HashSet<string> itemIds)
    {
        if (itemIds.Count == 0) return;
        pmcData.Inventory?.Items?.RemoveAll(x => itemIds.Contains(x.Id.ToString()));
        pmcData.InsuredItems?.RemoveAll(x => x.ItemId.HasValue && itemIds.Contains(x.ItemId.Value.ToString()));
    }

    private int GetCurrencyMaxStackSize(MongoId currencyTpl, int defaultMaxStack)
    {
        if (_templateTable.Items.TryGetValue(currencyTpl, out var tplItem) && tplItem.Properties?.StackMaxSize > 0)
        {
            return (int)tplItem.Properties.StackMaxSize;
        }
        return defaultMaxStack;
    }

    private void AddCurrencyStacks(List<Item> target, MongoId currencyTpl, int totalAmount, int defaultMaxStack)
    {
        int maxStack = GetCurrencyMaxStackSize(currencyTpl, defaultMaxStack);

        int remaining = totalAmount;
        while (remaining > 0)
        {
            int stack = Math.Min(remaining, maxStack);
            target.Add(new Item
            {
                Id = new MongoId(),
                Template = currencyTpl,
                Upd = new Upd { StackObjectsCount = stack }
            });
            remaining -= stack;
        }
    }

    private List<Item> DepositCashDirectlyToTopLevelStash(
        PmcData pmcData,
        int rubCount,
        int usdCount,
        int eurCount,
        QuickCashExecuteResponse response)
    {
        var overflowCashItems = new List<Item>();
        var stashMongoId = pmcData.Inventory?.Stash;
        var inventoryItems = pmcData.Inventory?.Items;

        if (!stashMongoId.HasValue || inventoryItems == null)
        {
            AddCurrencyStacks(overflowCashItems, RubTpl, rubCount, 500000);
            AddCurrencyStacks(overflowCashItems, UsdTpl, usdCount, 50000);
            AddCurrencyStacks(overflowCashItems, EurTpl, eurCount, 50000);
            return overflowCashItems;
        }

        string stashIdStr = stashMongoId.Value.ToString();
        var payouts = new (MongoId Tpl, int Amount, int DefaultMaxStack)[]
        {
            (RubTpl, rubCount, 500000),
            (UsdTpl, usdCount, 50000),
            (EurTpl, eurCount, 50000)
        };

        var remainingPayouts = new List<(MongoId Tpl, int Remaining, int MaxStack)>();

        // 1. 仅向仓库顶层的未锁定、未满堆同币种钞票合并堆叠
        foreach (var (tpl, amount, defaultMaxStack) in payouts)
        {
            if (amount <= 0) continue;

            int maxStack = GetCurrencyMaxStackSize(tpl, defaultMaxStack);
            int remaining = amount;

            var topLevelStacks = inventoryItems
                .Where(item =>
                    item.Template == tpl &&
                    string.Equals(item.ParentId, stashIdStr, StringComparison.OrdinalIgnoreCase) &&
                    (string.IsNullOrEmpty(item.SlotId) || string.Equals(item.SlotId, "hideout", StringComparison.OrdinalIgnoreCase)) &&
                    (item.Upd?.PinLockState ?? PinLockState.Free) != PinLockState.Locked)
                .Select(item => new { Item = item, Loc = item.GetParsedLocation() })
                .OrderBy(entry => entry.Loc?.Y ?? int.MaxValue)
                .ThenBy(entry => entry.Loc?.X ?? int.MaxValue)
                .Select(entry => entry.Item)
                .ToList();

            foreach (var stackItem in topLevelStacks)
            {
                if (remaining <= 0) break;

                int currentCount = Math.Max(0, (int)Math.Floor(stackItem.Upd?.StackObjectsCount ?? 1.0));
                if (currentCount >= maxStack) continue;

                int add = Math.Min(remaining, maxStack - currentCount);
                int newCount = currentCount + add;

                stackItem.Upd ??= new Upd();
                stackItem.Upd.StackObjectsCount = newCount;
                remaining -= add;

                response.UpdatedMoneyStacks.Add(new MoneyStackUpdate
                {
                    Id = stackItem.Id.ToString(),
                    NewStackCount = newCount
                });
            }

            if (remaining > 0)
            {
                remainingPayouts.Add((tpl, remaining, maxStack));
            }
        }

        if (remainingPayouts.Count == 0)
        {
            return overflowCashItems;
        }

        // 2. 构建仓库顶层 2D 网格占用图并尝试塞入剩余新钞票
        int[,]? stashSlotMap = BuildTopLevelStashSlotMap(pmcData, stashMongoId.Value, inventoryItems);
        foreach (var (tpl, remainingAmount, maxStack) in remainingPayouts)
        {
            int remaining = remainingAmount;
            if (stashSlotMap == null)
            {
                AddCurrencyStacks(overflowCashItems, tpl, remaining, maxStack);
                continue;
            }

            while (remaining > 0)
            {
                int stackCount = Math.Min(remaining, maxStack);
                var slot = stashSlotMap.FindSlotForItem(1, 1);
                if (slot.Success != true || !slot.X.HasValue || !slot.Y.HasValue)
                {
                    AddCurrencyStacks(overflowCashItems, tpl, remaining, maxStack);
                    break;
                }

                int x = slot.X.Value;
                int y = slot.Y.Value;
                stashSlotMap.TryFillContainerMapWithItem(x, y, 1, 1, slot.Rotation ?? false, out _);

                var newItemId = new MongoId();
                var newCashItem = new Item
                {
                    Id = newItemId,
                    Template = tpl,
                    ParentId = stashIdStr,
                    SlotId = "hideout",
                    Location = new ItemLocationOrIndex(new ItemLocation
                    {
                        X = x,
                        Y = y,
                        R = ItemRotation.Horizontal,
                        Rotation = false
                    }),
                    Upd = new Upd { StackObjectsCount = stackCount }
                };

                inventoryItems.Add(newCashItem);
                response.AddedMoneyItems.Add(new AddedMoneyItem
                {
                    Id = newItemId.ToString(),
                    TemplateId = tpl.ToString(),
                    ParentId = stashIdStr,
                    SlotId = "hideout",
                    X = x,
                    Y = y,
                    Rotation = 0,
                    StackCount = stackCount
                });

                remaining -= stackCount;
            }
        }

        return overflowCashItems;
    }

    private int[,]? BuildTopLevelStashSlotMap(PmcData pmcData, MongoId stashId, List<Item> inventoryItems)
    {
        var stashItem = inventoryItems.FirstOrDefault(x => x.Id == stashId);
        if (stashItem == null || !_templateTable.Items.TryGetValue(stashItem.Template, out var stashTpl))
        {
            return null;
        }

        var grid = stashTpl?.Properties?.Grids?.FirstOrDefault();
        int width = grid?.Properties?.CellsH ?? 10;
        int height = grid?.Properties?.CellsV ?? 66;
        if (width <= 0) width = 10;
        if (height <= 0) height = 66;

        var stashRowBonus = pmcData.Bonuses?.FirstOrDefault(b => b.Type == BonusType.StashRows);
        if (stashRowBonus?.Value is > 0)
        {
            height += (int)stashRowBonus.Value.Value;
        }

        return _inventoryHelper.GetContainerMap(width, height, inventoryItems, stashId);
    }

    private (List<Item> sellable, List<Item> kept, double totalGrossRub, double totalFeeRub, HashSet<string> wholeSoldAmmoBoxIds) AnalyzeItems(
        List<string> rootItemIds,
        Dictionary<string, Item> itemMap,
        Dictionary<string, List<Item>> childrenByParentId,
        PmcData? pmcData,
        bool allowSellEquippedItems)
    {
        var sellable = new List<Item>();
        var kept = new List<Item>();
        var wholeSoldAmmoBoxIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        double totalGrossRub = 0.0;
        double totalFeeRub = 0.0;

        var protectedRootIds = GetProtectedRootIds(pmcData);
        string? equipmentIdStr = !allowSellEquippedItems && pmcData?.Inventory?.Equipment is MongoId eqId
            ? eqId.ToString()
            : null;
        var processedIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        // itemDecision 记录每个物品的售出决策：true 为售出 (sold)，false 为保留 (kept)
        var itemDecision = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);

        var eligibleRootIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var rootId in rootItemIds)
        {
            if (itemMap.TryGetValue(rootId, out var rootItem)
                && !IsUnderEquipment(rootItem, equipmentIdStr, itemMap))
            {
                eligibleRootIds.Add(rootItem.Id.ToString());
            }
        }

        var queue = new Queue<Item>();
        foreach (var rootId in rootItemIds)
        {
            if (itemMap.TryGetValue(rootId, out var rootItem)
                && !IsUnderEquipment(rootItem, equipmentIdStr, itemMap)
                && !HasSoldAncestor(rootItem, eligibleRootIds, itemMap)
                && processedIds.Add(rootItem.Id.ToString()))
            {
                queue.Enqueue(rootItem);
            }
        }

        // BFS 广度优先遍历，保证所有父节点先于子节点决策
        while (queue.Count > 0)
        {
            var item = queue.Dequeue();
            var idStr = item.Id.ToString();

            // 0. 用户显式锁定 / Lockable 锁定的物品及其整个子树（配件/弹药盒/容器内容）一律完整保留
            if (IsUserOrContainerLocked(item) || protectedRootIds.Contains(idStr) || IsUnderEquipment(item, equipmentIdStr, itemMap))
            {
                MarkSubtreeKept(item, childrenByParentId, processedIds, itemDecision, kept);
                continue;
            }

            if (!_templateTable.Items.TryGetValue(item.Template, out var tpl))
            {
                MarkKeptAndEnqueueChildren(item, idStr, childrenByParentId, queue, processedIds, itemDecision, kept);
                continue;
            }

            // 1. 永久性内置结构 / 不可拆卸部件 / 所在父插槽已锁定
            if (IsPermanentAttachedChild(item, tpl, itemMap))
            {
                bool hasSoldParent = !string.IsNullOrEmpty(item.ParentId)
                    && itemDecision.TryGetValue(item.ParentId, out bool parentSold)
                    && parentSold;

                if (hasSoldParent)
                {
                    // 宿主已售出：内置不可拆卸部件随宿主销毁，不单独计价
                    itemDecision[idStr] = true;
                    sellable.Add(item);
                    EnqueueChildren(idStr, childrenByParentId, queue, processedIds);
                }
                else
                {
                    // 宿主被保留或无已售父节点：绝不从母体剥离
                    MarkKeptAndEnqueueChildren(item, idStr, childrenByParentId, queue, processedIds, itemDecision, kept);
                }
                continue;
            }

            // 2. 子弹包/弹药盒 (AmmoBox)
            if (IsAmmoBox(tpl))
            {
                var cartridges = GetDirectChildren(idStr, childrenByParentId);
                if (cartridges.Any(IsUserOrContainerLocked))
                {
                    MarkSubtreeKept(item, childrenByParentId, processedIds, itemDecision, kept);
                    continue;
                }

                int actualCartCount = 0;
                foreach (var cart in cartridges)
                {
                    actualCartCount += (int)(cart.Upd?.StackObjectsCount ?? 1);
                }

                int maxBoxCount = 0;
                var firstSlot = tpl.Properties?.StackSlots?.FirstOrDefault();
                if (firstSlot?.MaxCount is double maxCnt && maxCnt > 0)
                {
                    maxBoxCount = (int)maxCnt;
                }
                if (maxBoxCount <= 0)
                {
                    maxBoxCount = Math.Max(1, actualCartCount);
                }

                // 方案 A：整盒出售（按装填比例缩放身价与税额，避免未满盒遭 Log4 惩罚税）
                bool canSellAsBox = false;
                double boxPrice = 0.0;
                double boxFee = 0.0;
                double boxNet = 0.0;
                if (CanItemSellOnFlea(item, tpl) && actualCartCount > 0)
                {
                    double boxFullPrice = CalculateItemFleaPrice(item, tpl);
                    if (boxFullPrice > 0)
                    {
                        double boxRatio = Math.Clamp((double)actualCartCount / maxBoxCount, 0.0, 1.0);
                        boxPrice = Math.Round(boxFullPrice * boxRatio);
                        double fullBoxFee = CalculateItemTax(item, tpl, boxFullPrice, pmcData);
                        boxFee = Math.Round(fullBoxFee * boxRatio);
                        boxNet = Math.Max(0.0, boxPrice - boxFee);
                        canSellAsBox = boxPrice > 0;
                    }
                }

                // 方案 B：拆包按散弹出售
                bool canSellCartridges = false;
                double unpackGross = 0.0;
                double unpackFee = 0.0;
                foreach (var cart in cartridges)
                {
                    if (_templateTable.Items.TryGetValue(cart.Template, out var cartTpl) && CanItemSellOnFlea(cart, cartTpl))
                    {
                        double cartPrice = CalculateItemFleaPrice(cart, cartTpl);
                        if (cartPrice > 0)
                        {
                            double cartFee = CalculateItemTax(cart, cartTpl, cartPrice, pmcData);
                            unpackGross += cartPrice;
                            unpackFee += cartFee;
                            canSellCartridges = true;
                        }
                    }
                }
                double unpackNet = Math.Max(0.0, unpackGross - unpackFee);

                // 静默比较整盒净收益与拆包散弹净收益，自动择优
                if (canSellAsBox && (!canSellCartridges || boxNet >= unpackNet))
                {
                    totalGrossRub += boxPrice;
                    totalFeeRub += boxFee;

                    itemDecision[idStr] = true;
                    sellable.Add(item);
                    wholeSoldAmmoBoxIds.Add(idStr);

                    foreach (var cart in cartridges)
                    {
                        var cartIdStr = cart.Id.ToString();
                        processedIds.Add(cartIdStr);
                        itemDecision[cartIdStr] = true;
                        sellable.Add(cart);
                    }
                    continue;
                }

                if (canSellCartridges)
                {
                    itemDecision[idStr] = true;
                    sellable.Add(item);
                    EnqueueChildren(idStr, childrenByParentId, queue, processedIds);
                }
                else
                {
                    MarkKeptAndEnqueueChildren(item, idStr, childrenByParentId, queue, processedIds, itemDecision, kept);
                }
                continue;
            }

            // 3. 普通装备配件、武器模块、防弹插板、容器内物品
            if (CanItemSellOnFlea(item, tpl))
            {
                double itemPrice = CalculateItemFleaPrice(item, tpl);
                if (itemPrice > 0)
                {
                    double itemFee = CalculateItemTax(item, tpl, itemPrice, pmcData);
                    totalGrossRub += itemPrice;
                    totalFeeRub += itemFee;
                    sellable.Add(item);
                    itemDecision[idStr] = true;
                    EnqueueChildren(idStr, childrenByParentId, queue, processedIds);
                    continue;
                }
            }

            MarkKeptAndEnqueueChildren(item, idStr, childrenByParentId, queue, processedIds, itemDecision, kept);
        }

        return (sellable, kept, totalGrossRub, totalFeeRub, wholeSoldAmmoBoxIds);
    }

    private static HashSet<string> GetProtectedRootIds(PmcData? pmcData)
    {
        var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var inv = pmcData?.Inventory;
        if (inv == null) return ids;

        if (inv.Stash.HasValue) ids.Add(inv.Stash.Value.ToString());
        if (inv.Equipment.HasValue) ids.Add(inv.Equipment.Value.ToString());
        if (inv.SortingTable.HasValue) ids.Add(inv.SortingTable.Value.ToString());
        if (inv.QuestRaidItems.HasValue) ids.Add(inv.QuestRaidItems.Value.ToString());
        if (inv.QuestStashItems.HasValue) ids.Add(inv.QuestStashItems.Value.ToString());
        if (inv.HideoutCustomizationStashId.HasValue) ids.Add(inv.HideoutCustomizationStashId.Value.ToString());
        if (inv.HideoutAreaStashes != null)
        {
            foreach (var areaStashId in inv.HideoutAreaStashes.Values)
            {
                ids.Add(areaStashId.ToString());
            }
        }
        return ids;
    }

    private static bool IsUnderEquipment(Item item, string? equipmentIdStr, Dictionary<string, Item> itemMap)
    {
        if (string.IsNullOrEmpty(equipmentIdStr)) return false;

        var current = item;
        var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        int guard = 0;
        while (current != null && guard++ < 64)
        {
            string curId = current.Id.ToString();
            if (!visited.Add(curId)) break;

            if (string.Equals(curId, equipmentIdStr, StringComparison.OrdinalIgnoreCase)
                || string.Equals(current.ParentId, equipmentIdStr, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            if (string.IsNullOrEmpty(current.ParentId) || !itemMap.TryGetValue(current.ParentId, out var parent))
            {
                break;
            }

            current = parent;
        }

        return false;
    }

    private static bool IsUserOrContainerLocked(Item item)
    {
        return item.Upd?.PinLockState == PinLockState.Locked
            || item.Upd?.Lockable?.Locked == true;
    }

    private bool CanItemSellOnFlea(Item item, TemplateItem tpl)
    {
        if (item.Template == RubTpl || item.Template == UsdTpl || item.Template == EurTpl) return false;
        if (tpl.Properties?.QuestItem == true) return false;
        if (IsUserOrContainerLocked(item)) return false;
        return tpl.Properties?.CanSellOnRagfair ?? false;
    }

    private bool CanCartridgeSell(Item cart)
    {
        return _templateTable.Items.TryGetValue(cart.Template, out var cartTpl)
            && CanItemSellOnFlea(cart, cartTpl)
            && CalculateItemFleaPrice(cart, cartTpl) > 0;
    }

    private static void MarkKeptAndEnqueueChildren(
        Item item,
        string idStr,
        Dictionary<string, List<Item>> childrenByParentId,
        Queue<Item> queue,
        HashSet<string> processedIds,
        Dictionary<string, bool> itemDecision,
        List<Item> kept)
    {
        itemDecision[idStr] = false;
        kept.Add(item);
        EnqueueChildren(idStr, childrenByParentId, queue, processedIds);
    }

    private static void MarkSubtreeKept(
        Item root,
        Dictionary<string, List<Item>> childrenByParentId,
        HashSet<string> processedIds,
        Dictionary<string, bool> itemDecision,
        List<Item> kept)
    {
        var subtreeQueue = new Queue<Item>();
        subtreeQueue.Enqueue(root);

        while (subtreeQueue.Count > 0)
        {
            var cur = subtreeQueue.Dequeue();
            var curId = cur.Id.ToString();
            itemDecision[curId] = false;
            kept.Add(cur);

            if (!childrenByParentId.TryGetValue(curId, out var children)) continue;
            foreach (var child in children)
            {
                if (processedIds.Add(child.Id.ToString()))
                {
                    subtreeQueue.Enqueue(child);
                }
            }
        }
    }

    private static List<Item> GetDirectChildren(string parentId, Dictionary<string, List<Item>> childrenByParentId)
    {
        return childrenByParentId.TryGetValue(parentId, out var children)
            ? children
            : new List<Item>();
    }

    private static void EnqueueChildren(
        string parentIdStr,
        Dictionary<string, List<Item>> childrenByParentId,
        Queue<Item> queue,
        HashSet<string> processedIds)
    {
        if (!childrenByParentId.TryGetValue(parentIdStr, out var children)) return;
        foreach (var child in children)
        {
            if (processedIds.Add(child.Id.ToString()))
            {
                queue.Enqueue(child);
            }
        }
    }

    private double CalculateItemTax(Item item, TemplateItem tpl, double itemPrice, PmcData? pmcData)
    {
        if (itemPrice <= 0 || pmcData == null) return 0.0;

        try
        {
            // 构造不含子配件的独立副本，避免 CalculateTax 将子配件身价重复纳入税基
            var standaloneItem = new Item
            {
                Id = new MongoId(),
                Template = item.Template,
                ParentId = item.ParentId,
                SlotId = item.SlotId,
                Upd = item.Upd ?? new Upd()
            };

            int stackCount = Math.Max(1, (int)(item.Upd?.StackObjectsCount ?? 1));
            double tax = _ragfairTaxService.CalculateTax(
                standaloneItem,
                pmcData,
                requirementsValue: itemPrice,
                offerItemCount: stackCount,
                sellInOnePiece: true
            );

            return double.IsNaN(tax) || double.IsInfinity(tax) ? Math.Round(itemPrice * 0.06) : Math.Max(0.0, tax);
        }
        catch (Exception ex)
        {
            _logger.Warning($"[QuickCashExchangeServer] 计算跳蚤手续费失败 ({item.Template})，回退 6%: {ex.Message}");
            return Math.Round(itemPrice * 0.06);
        }
    }

    private bool IsPermanentAttachedChild(Item item, TemplateItem tpl, Dictionary<string, Item> itemMap)
    {
        if (IsBuiltInArmorInsert(item, tpl, itemMap)) return true;
        if (tpl.Properties?.IsUnRemovable == true) return true;
        return IsParentSlotLocked(item, itemMap);
    }

    private bool IsParentSlotLocked(Item item, Dictionary<string, Item> itemMap)
    {
        if (string.IsNullOrEmpty(item.ParentId) || string.IsNullOrEmpty(item.SlotId)) return false;
        if (!itemMap.TryGetValue(item.ParentId, out var parentItem)) return false;
        if (!_templateTable.Items.TryGetValue(parentItem.Template, out var parentTpl) || parentTpl.Properties?.Slots == null) return false;

        var slot = parentTpl.Properties.Slots.FirstOrDefault(s => string.Equals(s.Name, item.SlotId, StringComparison.OrdinalIgnoreCase));
        return slot?.Properties?.Filters?.Any(f => f?.Locked == true) == true;
    }

    private bool IsBuiltInArmorInsert(Item item, TemplateItem tpl, Dictionary<string, Item> itemMap)
    {
        if (tpl == null) return false;

        if (_itemHelper.IsOfBaseclass(tpl.Id, BaseClasses.BUILT_IN_INSERTS))
        {
            return true;
        }

        if (tpl.Name != null && (tpl.Name.Contains("soft_armor", StringComparison.OrdinalIgnoreCase) ||
                                 tpl.Name.Contains("helmet_all_exeptNeck", StringComparison.OrdinalIgnoreCase)))
        {
            return true;
        }

        if (!string.IsNullOrEmpty(item.ParentId) && itemMap.TryGetValue(item.ParentId, out var parentItem))
        {
            if (_templateTable.Items.TryGetValue(parentItem.Template, out var parentTpl) && parentTpl.Properties?.Slots != null)
            {
                var slot = parentTpl.Properties.Slots.FirstOrDefault(s => string.Equals(s.Name, item.SlotId, StringComparison.OrdinalIgnoreCase));
                if (slot?.Required == true && (parentTpl.Properties.ArmorClass != null || parentTpl.Properties.ArmorType != null))
                {
                    return true;
                }
            }
        }

        return false;
    }

    private bool IsAmmoBox(TemplateItem tpl)
    {
        return tpl != null && _itemHelper.IsOfBaseclass(tpl.Id, BaseClasses.AMMO_BOX);
    }

    private static (List<Item> stashedKeptItems, List<Item> evictedKeptItems, List<Item> assemblyRoots) PartitionKeptItems(
        List<Item> keptItems,
        HashSet<string> soldIds,
        Dictionary<string, Item> itemMap)
    {
        var stashedKeptItems = new List<Item>();
        var evictedKeptItems = new List<Item>();
        foreach (var kept in keptItems)
        {
            if (HasSoldAncestor(kept, soldIds, itemMap))
            {
                evictedKeptItems.Add(kept);
            }
            else
            {
                stashedKeptItems.Add(kept);
            }
        }

        var evictedIds = new HashSet<string>(evictedKeptItems.Select(x => x.Id.ToString()), StringComparer.OrdinalIgnoreCase);
        var assemblyRoots = evictedKeptItems
            .Where(x => string.IsNullOrEmpty(x.ParentId) || !evictedIds.Contains(x.ParentId))
            .ToList();

        return (stashedKeptItems, evictedKeptItems, assemblyRoots);
    }

    private List<Item> FilterDisplayedSellableItems(
        List<Item> sellableItems,
        Dictionary<string, Item> itemMap,
        HashSet<string> wholeSoldAmmoBoxIds)
    {
        return sellableItems.Where(s =>
        {
            if (_templateTable.Items.TryGetValue(s.Template, out var tpl))
            {
                if (IsPermanentAttachedChild(s, tpl, itemMap)) return false;

                if (!string.IsNullOrEmpty(s.ParentId) && itemMap.TryGetValue(s.ParentId, out var parentItem))
                {
                    if (_templateTable.Items.TryGetValue(parentItem.Template, out var parentTpl) && IsAmmoBox(parentTpl))
                    {
                        if (wholeSoldAmmoBoxIds.Contains(parentItem.Id.ToString()))
                        {
                            return false;
                        }
                    }
                }

                if (IsAmmoBox(tpl) && !wholeSoldAmmoBoxIds.Contains(s.Id.ToString()))
                {
                    return false;
                }
            }
            return true;
        }).ToList();
    }

    private List<Item> FilterDisplayedKeptItems(List<Item> keptItems, Dictionary<string, Item> itemMap)
    {
        return keptItems.Where(k =>
        {
            if (_templateTable.Items.TryGetValue(k.Template, out var tpl))
            {
                if (IsPermanentAttachedChild(k, tpl, itemMap)) return false;

                if (!string.IsNullOrEmpty(k.ParentId) && itemMap.TryGetValue(k.ParentId, out var parentItem))
                {
                    if (_templateTable.Items.TryGetValue(parentItem.Template, out var parentTpl) && IsAmmoBox(parentTpl))
                    {
                        return false;
                    }
                }
            }
            return true;
        }).ToList();
    }

    private static List<Item> GetItemWithChildren(Item root, Dictionary<string, List<Item>> childrenByParentId)
    {
        var result = new List<Item> { root };
        var queue = new Queue<Item>();
        var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { root.Id.ToString() };
        queue.Enqueue(root);

        while (queue.Count > 0)
        {
            var current = queue.Dequeue();
            if (!childrenByParentId.TryGetValue(current.Id.ToString(), out var children)) continue;

            foreach (var child in children)
            {
                if (visited.Add(child.Id.ToString()))
                {
                    result.Add(child);
                    queue.Enqueue(child);
                }
            }
        }

        return result;
    }

    private static bool HasSoldAncestor(Item item, HashSet<string> soldIds, Dictionary<string, Item> itemMap)
    {
        var current = item;
        var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        while (current != null && !string.IsNullOrEmpty(current.ParentId))
        {
            if (!visited.Add(current.Id.ToString()))
            {
                break;
            }

            if (soldIds.Contains(current.ParentId))
            {
                return true;
            }

            if (!itemMap.TryGetValue(current.ParentId, out current))
            {
                break;
            }
        }

        return false;
    }

    private double GetHandbookPrice(MongoId tpl)
    {
        var cache = Volatile.Read(ref _handbookPriceCache);
        if (cache == null)
        {
            lock (_handbookCacheLock)
            {
                cache = _handbookPriceCache;
                if (cache == null)
                {
                    var map = new Dictionary<MongoId, double>();
                    if (_templateTable.Handbook?.Items != null)
                    {
                        foreach (var hb in _templateTable.Handbook.Items)
                        {
                            if (hb != null && hb.Price is double hbPrice && hbPrice > 0)
                            {
                                map[hb.Id] = hbPrice;
                            }
                        }
                    }
                    cache = map;
                    Volatile.Write(ref _handbookPriceCache, cache);
                }
            }
        }

        return cache.TryGetValue(tpl, out var price) ? price : 0.0;
    }

    private double CalculateItemFleaPrice(Item item, TemplateItem tpl)
    {
        double basePrice = 0.0;

        if (_templateTable.Prices != null && _templateTable.Prices.TryGetValue(item.Template, out var ragfairPrice) && ragfairPrice > 0)
        {
            basePrice = ragfairPrice;
        }

        if (basePrice <= 0)
        {
            basePrice = GetHandbookPrice(item.Template);
        }

        if (basePrice <= 0)
        {
            return 0.0;
        }

        // 耐久度/使用次数/剩余资源折损（与 SPT RagfairTaxService.CalculateItemWorth 对齐）
        double durabilityFactor = 1.0;

        if (item.Upd?.Repairable != null)
        {
            double maxDur = tpl.Properties?.MaxDurability ?? tpl.Properties?.Durability ?? 100.0;
            if (maxDur > 0)
            {
                double curDur = item.Upd.Repairable.Durability ?? maxDur;
                durabilityFactor = Math.Clamp(curDur / maxDur, 0.05, 1.0);
            }
        }
        else if (item.Upd?.Key != null)
        {
            int maxUses = tpl.Properties?.MaximumNumberOfUsage ?? 1;
            if (maxUses > 0)
            {
                int numUses = item.Upd.Key.NumberOfUsages ?? 0;
                int usagesLeft = Math.Max(0, maxUses - numUses);
                durabilityFactor = Math.Clamp((double)usagesLeft / maxUses, 0.05, 1.0);
            }
        }
        else if (item.Upd?.MedKit != null)
        {
            double maxHp = tpl.Properties?.MaxHpResource ?? 100.0;
            if (maxHp > 0)
            {
                double curHp = item.Upd.MedKit.HpResource ?? maxHp;
                durabilityFactor = Math.Clamp(curHp / maxHp, 0.05, 1.0);
            }
        }
        else if (item.Upd?.Resource != null)
        {
            double maxRes = tpl.Properties?.MaxResource ?? 0.0;
            if (maxRes > 0)
            {
                double curUnits = item.Upd.Resource.Value ?? maxRes;
                double ratio = Math.Clamp(curUnits / maxRes, 0.0, 1.0);
                durabilityFactor = 0.1 + 0.9 * ratio;
            }
        }
        else if (item.Upd?.SideEffect != null)
        {
            double maxRes = tpl.Properties?.MaxResource ?? 0.0;
            if (maxRes > 0)
            {
                double curUnits = item.Upd.SideEffect.Value ?? maxRes;
                double ratio = Math.Clamp(curUnits / maxRes, 0.0, 1.0);
                durabilityFactor = 0.1 + 0.9 * ratio;
            }
        }
        else if (item.Upd?.FoodDrink != null)
        {
            double maxFood = tpl.Properties?.MaxResource ?? 100.0;
            if (maxFood > 0)
            {
                double curFood = item.Upd.FoodDrink.HpPercent ?? maxFood;
                durabilityFactor = Math.Clamp(curFood / maxFood, 0.05, 1.0);
            }
        }

        int stackCount = Math.Max(1, (int)(item.Upd?.StackObjectsCount ?? 1));
        double finalPrice = basePrice * durabilityFactor * stackCount * FleaPriceMultiplier;
        return finalPrice > 0 ? Math.Max(1.0, finalPrice) : 0.0;
    }

    private (double eurPrice, double usdPrice) GetCurrencyExchangeRates()
    {
        double eurPrice = 158.0;
        double usdPrice = 145.0;

        if (_templateTable.Prices != null)
        {
            if (_templateTable.Prices.TryGetValue(EurTpl, out var ep) && ep > 0) eurPrice = ep;
            if (_templateTable.Prices.TryGetValue(UsdTpl, out var up) && up > 0) usdPrice = up;
        }

        return (eurPrice, usdPrice);
    }

    public static string NormalizeCurrencyCode(string? currencyType)
    {
        return currencyType?.Trim() switch
        {
            "USD" or "usd" => "USD",
            "EUR" or "eur" => "EUR",
            "50% USD + 50% EUR" or "MIX" or "mix" => "MIX",
            _ => "RUB"
        };
    }

    private (int rubCount, int usdCount, int eurCount) CalculateCurrencyAmounts(double totalRub, double eurPrice, double usdPrice, string? currencyType)
    {
        int rubCount = 0;
        int usdCount = 0;
        int eurCount = 0;

        switch (NormalizeCurrencyCode(currencyType))
        {
            case "USD":
                usdCount = usdPrice > 0 ? (int)Math.Floor(totalRub / usdPrice) : 0;
                break;

            case "EUR":
                eurCount = eurPrice > 0 ? (int)Math.Floor(totalRub / eurPrice) : 0;
                break;

            case "MIX":
                double totalWeight = DefaultDollarRatio + DefaultEuroRatio;
                double dollarRatio = DefaultDollarRatio / totalWeight;
                double euroRatio = DefaultEuroRatio / totalWeight;
                usdCount = usdPrice > 0 ? (int)Math.Floor((totalRub * dollarRatio) / usdPrice) : 0;
                eurCount = eurPrice > 0 ? (int)Math.Floor((totalRub * euroRatio) / eurPrice) : 0;
                break;

            case "RUB":
            default:
                rubCount = (int)Math.Floor(totalRub);
                break;
        }

        return (rubCount, usdCount, eurCount);
    }

    public static string NormalizePayoutMode(string? payoutMode)
    {
        return string.Equals(payoutMode?.Trim(), "Minimal", StringComparison.OrdinalIgnoreCase)
            ? "Minimal"
            : "Detailed";
    }

    private static string Plural(int count, string singular, string plural) =>
        count == 1 ? singular : plural;

    private static string BuildMinimalMailBody(bool isChinese, int overflowCashStackCount, int returnedKeptRootCount)
    {
        if (overflowCashStackCount > 0 && returnedKeptRootCount > 0)
        {
            return isChinese
                ? $"仓库空间不足且存在不可售物品，共有 {overflowCashStackCount} 堆现金与 {returnedKeptRootCount} 件不可售物品随附件发放。"
                : $"Insufficient stash space and detached non-sellable items: {overflowCashStackCount} cash {Plural(overflowCashStackCount, "stack", "stacks")} and {returnedKeptRootCount} non-sellable {Plural(returnedKeptRootCount, "item", "items")} attached.";
        }

        if (overflowCashStackCount > 0)
        {
            return isChinese
                ? $"仓库空间不足，{overflowCashStackCount} 堆未能放入的现金随附件发放。"
                : $"Insufficient stash space: {overflowCashStackCount} overflow cash {Plural(overflowCashStackCount, "stack", "stacks")} attached.";
        }

        return isChinese
            ? $"有 {returnedKeptRootCount} 件不可售物品随邮件附件退回。"
            : $"{returnedKeptRootCount} non-sellable {Plural(returnedKeptRootCount, "item", "items")} returned via mail.";
    }

    private static bool IsChineseLanguage(string? language)
    {
        return !string.IsNullOrWhiteSpace(language) &&
               (language.StartsWith("ch", StringComparison.OrdinalIgnoreCase) ||
                language.StartsWith("zh", StringComparison.OrdinalIgnoreCase));
    }

    private static string BuildMailBody(
        bool isChinese,
        string paymentSummary,
        int sellableCount,
        double totalFeeRub,
        double ratingGain,
        int mailedKeptCount,
        double? equivalentRub = null)
    {
        bool hasEqRub = equivalentRub.HasValue && equivalentRub.Value > 0;
        if (isChinese)
        {
            string body;
            if (hasEqRub)
            {
                body = $"跳蚤市场变现结算：{paymentSummary}（约 {Math.Floor(equivalentRub!.Value):N0} ₽）| 售出 {sellableCount} 件";
                if (totalFeeRub > 0)
                {
                    body += $" | 手续费 {totalFeeRub:N0} ₽";
                }
                if (ratingGain > 0)
                {
                    body += $" | 信誉 +{ratingGain:0.##}";
                }
            }
            else
            {
                body = $"跳蚤市场变现结算：{paymentSummary}（售出 {sellableCount} 件";
                if (totalFeeRub > 0)
                {
                    body += $" | 手续费 {totalFeeRub:N0} ₽";
                }
                if (ratingGain > 0)
                {
                    body += $" | 信誉 +{ratingGain:0.##}";
                }
                body += "）";
            }
            if (mailedKeptCount > 0)
            {
                body += $"\n* 随附件退回 {mailedKeptCount} 件不可售物品";
            }
            return body;
        }
        else
        {
            string body;
            if (hasEqRub)
            {
                body = $"Flea Market Settlement: {paymentSummary} (~{Math.Floor(equivalentRub!.Value):N0} ₽) | {sellableCount} {Plural(sellableCount, "item", "items")} sold";
                if (totalFeeRub > 0)
                {
                    body += $" | Fee {totalFeeRub:N0} ₽";
                }
                if (ratingGain > 0)
                {
                    body += $" | Rep +{ratingGain:0.##}";
                }
            }
            else
            {
                body = $"Flea Market Settlement: {paymentSummary} ({sellableCount} {Plural(sellableCount, "item", "items")} sold";
                if (totalFeeRub > 0)
                {
                    body += $" | Fee {totalFeeRub:N0} ₽";
                }
                if (ratingGain > 0)
                {
                    body += $" | Rep +{ratingGain:0.##}";
                }
                body += ")";
            }
            if (mailedKeptCount > 0)
            {
                body += $"\n* {mailedKeptCount} non-sellable {Plural(mailedKeptCount, "item", "items")} returned via attachment";
            }
            return body;
        }
    }

    private string GetItemDisplayName(MongoId tpl, string? preferredLanguage = null)
    {
        string tplStr = tpl.ToString();
        if (_localeTable?.Global != null)
        {
            var candidates = new List<string>(3);
            if (!string.IsNullOrWhiteSpace(preferredLanguage))
            {
                candidates.Add(preferredLanguage.Trim().ToLowerInvariant());
            }
            if (!candidates.Contains("en"))
            {
                candidates.Add("en");
            }
            if (!candidates.Contains("ch"))
            {
                candidates.Add("ch");
            }

            foreach (var lang in candidates)
            {
                if (_localeTable.Global.TryGetValue(lang, out var lazyLocale) &&
                    lazyLocale?.Value != null &&
                    lazyLocale.Value.TryGetValue(tplStr + " Name", out var localizedName) &&
                    !string.IsNullOrWhiteSpace(localizedName))
                {
                    return localizedName;
                }
            }
        }
        if (_templateTable.Items.TryGetValue(tpl, out var it) && !string.IsNullOrWhiteSpace(it.Name))
        {
            return it.Name;
        }
        return tplStr;
    }
}
