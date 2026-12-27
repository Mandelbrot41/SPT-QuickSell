using System.Collections.Generic;
using System.Text.Json.Serialization;
using SPTarkov.Server.Core.Models.Utils;

namespace QuickCashExchangeServer.Models;

public class QuickCashRequest : IRequestData
{
    private List<string> _itemIds = new();

    [JsonPropertyName("itemIds")]
    public List<string> ItemIds
    {
        get => _itemIds;
        set => _itemIds = value ?? new();
    }

    [JsonPropertyName("currencyType")]
    public string CurrencyType { get; set; } = "RUB";

    [JsonPropertyName("addFleaReputation")]
    public bool AddFleaReputation { get; set; } = true;

    [JsonPropertyName("language")]
    public string Language { get; set; } = "en";

    [JsonPropertyName("payoutMode")]
    public string PayoutMode { get; set; } = "Detailed";

    [JsonPropertyName("allowSellEquippedItems")]
    public bool AllowSellEquippedItems { get; set; } = false;
}

public class QuickCashQuoteResponse
{
    [JsonPropertyName("totalItemsProcessed")]
    public int TotalItemsProcessed { get; set; }

    [JsonPropertyName("sellableItemsCount")]
    public int SellableItemsCount { get; set; }

    [JsonPropertyName("keptItemsCount")]
    public int KeptItemsCount { get; set; }

    [JsonPropertyName("keptInPlaceCount")]
    public int KeptInPlaceCount { get; set; }

    [JsonPropertyName("keptMailedCount")]
    public int KeptMailedCount { get; set; }

    [JsonPropertyName("totalRubValue")]
    public double TotalRubValue { get; set; }

    [JsonPropertyName("totalFeeRub")]
    public double TotalFeeRub { get; set; }

    [JsonPropertyName("netRubValue")]
    public double NetRubValue { get; set; }

    [JsonPropertyName("ratingGain")]
    public double RatingGain { get; set; }

    [JsonPropertyName("currentRating")]
    public double CurrentRating { get; set; }

    [JsonPropertyName("rubAmount")]
    public int RubAmount { get; set; }

    [JsonPropertyName("eurAmount")]
    public int EurAmount { get; set; }

    [JsonPropertyName("usdAmount")]
    public int UsdAmount { get; set; }

    [JsonPropertyName("currencyType")]
    public string CurrencyType { get; set; } = "";

    [JsonPropertyName("keptItemNames")]
    public List<string> KeptItemNames { get; set; } = new();
}

public class QuickCashExecuteResponse
{
    [JsonPropertyName("success")]
    public bool Success { get; set; }

    [JsonPropertyName("message")]
    public string Message { get; set; } = "";

    [JsonPropertyName("totalItemsProcessed")]
    public int TotalItemsProcessed { get; set; }

    [JsonPropertyName("sellableItemsCount")]
    public int SellableItemsCount { get; set; }

    [JsonPropertyName("keptItemsCount")]
    public int KeptItemsCount { get; set; }

    [JsonPropertyName("keptInPlaceCount")]
    public int KeptInPlaceCount { get; set; }

    [JsonPropertyName("keptMailedCount")]
    public int KeptMailedCount { get; set; }

    [JsonPropertyName("currencyType")]
    public string CurrencyType { get; set; } = "";

    [JsonPropertyName("totalRubValue")]
    public double TotalRubValue { get; set; }

    [JsonPropertyName("totalFeeRub")]
    public double TotalFeeRub { get; set; }

    [JsonPropertyName("netRubValue")]
    public double NetRubValue { get; set; }

    [JsonPropertyName("ratingGain")]
    public double RatingGain { get; set; }

    [JsonPropertyName("newRating")]
    public double NewRating { get; set; }

    [JsonPropertyName("rubAmount")]
    public int RubAmount { get; set; }

    [JsonPropertyName("eurAmount")]
    public int EurAmount { get; set; }

    [JsonPropertyName("usdAmount")]
    public int UsdAmount { get; set; }

    [JsonPropertyName("soldItemIds")]
    public List<string> SoldItemIds { get; set; } = new();

    [JsonPropertyName("keptItemNamesStashed")]
    public List<string> KeptItemNamesStashed { get; set; } = new();

    [JsonPropertyName("keptItemNamesMailed")]
    public List<string> KeptItemNamesMailed { get; set; } = new();

    [JsonPropertyName("payoutMode")]
    public string PayoutMode { get; set; } = "Detailed";

    [JsonPropertyName("mailSent")]
    public bool MailSent { get; set; }

    [JsonPropertyName("mailedOverflowStacksCount")]
    public int MailedOverflowStacksCount { get; set; }

    [JsonPropertyName("updatedMoneyStacks")]
    public List<MoneyStackUpdate> UpdatedMoneyStacks { get; set; } = new();

    [JsonPropertyName("addedMoneyItems")]
    public List<AddedMoneyItem> AddedMoneyItems { get; set; } = new();
}

public class MoneyStackUpdate
{
    [JsonPropertyName("id")]
    public string Id { get; set; } = "";

    [JsonPropertyName("newStackCount")]
    public int NewStackCount { get; set; }
}

public class AddedMoneyItem
{
    [JsonPropertyName("id")]
    public string Id { get; set; } = "";

    [JsonPropertyName("templateId")]
    public string TemplateId { get; set; } = "";

    [JsonPropertyName("parentId")]
    public string ParentId { get; set; } = "";

    [JsonPropertyName("slotId")]
    public string SlotId { get; set; } = "hideout";

    [JsonPropertyName("x")]
    public int X { get; set; }

    [JsonPropertyName("y")]
    public int Y { get; set; }

    [JsonPropertyName("rotation")]
    public int Rotation { get; set; }

    [JsonPropertyName("stackCount")]
    public int StackCount { get; set; }
}
