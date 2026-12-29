using System;
using System.Reflection;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using BepInEx.Unity.IL2CPP;
using EFT;
using HarmonyLib;
using SPTushonka.Reflection.Patching;
using UnityEngine;

namespace QuickCashExchangeClient;

[BepInPlugin("com.mandelbrot41.quicksell", "Mandelbrot41-QuickSell", PluginVersion)]
[BepInDependency("com.sptushonka.core")]
[BepInDependency("com.bepis.bepinex.configurationmanager", BepInDependency.DependencyFlags.SoftDependency)]
[BepInDependency("com.tyfon.uifixes", BepInDependency.DependencyFlags.SoftDependency)]
public class Plugin : BasePlugin
{
    public const string PluginVersion = "1.1.0";
    private const string SectionCurrency = "1. Currency";
    private const string SectionFlea = "2. Flea Market";
    private const string SectionMode = "3. Sale Mode";
    private const string SectionScope = "4. Sale Scope";
    private const string SectionMenuPosition = "5. Menu Position";
    private const string ConfigManagerGuid = "com.bepis.bepinex.configurationmanager";

    private const string KeyCurrency = "Payout Currency";
    private const string KeyReputation = "Sync Flea Reputation";
    private const string KeySaleMode = "Sale Mode";
    private const string KeyAllowSellEquipped = "Allow Selling Equipped Items";
    private const string KeyMenuPosition = "Context Menu Position";

    public static Plugin? Instance { get; private set; }
    public static ManualLogSource? LogSource { get; private set; }

    public static ConfigEntry<string>? CurrencyTypeConfig { get; private set; }
    public static ConfigEntry<bool>? AddFleaReputationConfig { get; private set; }
    public static ConfigEntry<string>? SaleModeConfig { get; private set; }
    public static ConfigEntry<bool>? AllowSellEquippedItemsConfig { get; private set; }
    public static ConfigEntry<string>? MenuPositionConfig { get; private set; }

    private static readonly (string Canonical, string StoredValue)[] CurrencyOptions =
    {
        ("RUB", "RUB"),
        ("USD", "USD"),
        ("EUR", "EUR"),
        ("MIX", "50% USD + 50% EUR")
    };

    private static readonly (string Canonical, string StoredValue)[] SaleModeOptions =
    {
        ("Detailed", "Detailed"),
        ("Minimal", "Minimal")
    };

    private static readonly (string Canonical, string StoredValue)[] MenuPositionOptions =
    {
        ("BelowAddOffer", "BelowAddOffer"),
        ("BelowInspect", "BelowInspect"),
        ("AboveDiscard", "AboveDiscard")
    };

    private static readonly ConfigurationManagerAttributes CurrencyAttrs = new()
    {
        Order = 10,
        HideDefaultButton = true,
        CustomDrawer = DrawCurrencyDrawer
    };

    private static readonly ConfigurationManagerAttributes ReputationAttrs = new()
    {
        Order = 10,
        HideDefaultButton = true,
        CustomDrawer = DrawBoolDrawer
    };

    private static readonly ConfigurationManagerAttributes SaleModeAttrs = new()
    {
        Order = 10,
        HideDefaultButton = true,
        CustomDrawer = DrawSaleModeDrawer
    };

    private static readonly ConfigurationManagerAttributes AllowSellEquippedAttrs = new()
    {
        Order = 10,
        HideDefaultButton = true,
        CustomDrawer = DrawBoolDrawer
    };

    private static readonly ConfigurationManagerAttributes MenuPositionAttrs = new()
    {
        Order = 10,
        HideDefaultButton = true,
        CustomDrawer = DrawMenuPositionDrawer
    };

    private static object? _configManagerInstance;
    private static PropertyInfo? _displayingWindowProp;
    private static MethodInfo? _buildSettingListMethod;
    private static EventInfo? _displayingWindowChangedEvent;
    private static Delegate? _displayingWindowChangedHandler;
    private static bool _isRefreshingConfigManager;

    /// <summary>
    /// Matched by class name by BepInEx.ConfigurationManager via reflection (no hard assembly dependency).
    /// </summary>
    private sealed class ConfigurationManagerAttributes
    {
        public string? Category;
        public string? DispName;
        public string? Description;
        public int Order;
        public bool HideDefaultButton;
        public Action<ConfigEntryBase>? CustomDrawer;
    }

    public override void Load()
    {
        Instance = this;
        LogSource = Log;

        CurrencyTypeConfig = Config.Bind(
            SectionCurrency,
            KeyCurrency,
            "RUB",
            new ConfigDescription(
                QuickCashLocale.GetPayoutCurrencyDescription(false),
                new AcceptableValueList<string>("RUB", "USD", "EUR", "50% USD + 50% EUR"),
                CurrencyAttrs
            )
        );

        AddFleaReputationConfig = Config.Bind(
            SectionFlea,
            KeyReputation,
            true,
            new ConfigDescription(
                QuickCashLocale.GetSyncReputationDescription(false),
                null,
                ReputationAttrs
            )
        );

        SaleModeConfig = Config.Bind(
            SectionMode,
            KeySaleMode,
            "Detailed",
            new ConfigDescription(
                QuickCashLocale.GetSaleModeDescription(false),
                new AcceptableValueList<string>("Detailed", "Minimal"),
                SaleModeAttrs
            )
        );

        AllowSellEquippedItemsConfig = Config.Bind(
            SectionScope,
            KeyAllowSellEquipped,
            false,
            new ConfigDescription(
                QuickCashLocale.GetAllowSellEquippedDescription(false),
                null,
                AllowSellEquippedAttrs
            )
        );

        MenuPositionConfig = Config.Bind(
            SectionMenuPosition,
            KeyMenuPosition,
            "BelowAddOffer",
            new ConfigDescription(
                QuickCashLocale.GetMenuPositionDescription(false),
                new AcceptableValueList<string>("BelowAddOffer", "BelowInspect", "AboveDiscard"),
                MenuPositionAttrs
            )
        );

        RefreshConfigManagerLocalization();

        try
        {
            new ContextMenuPatch.ItemUiContextGetInteractionsPatch().Enable();
            new ContextMenuPatch.CreateContextButtonPatch().Enable();
            new ContextMenuPatch.CreateDynamicContextButtonPatch().Enable();
            new ContextMenuPatch.BindButtonPatch().Enable();
            new RagfairRatingPatch.RagfairScreenShowPatch().Enable();
            new RagfairRatingPatch.AddOfferWindowShowPatch().Enable();
            new LocalizationLanguageUpdatedPatch().Enable();
            TryHookConfigurationManager();
            MultiSelectBridge.TryInitialize();

            LogSource.LogInfo("QuickCashExchangeClient loaded successfully.");
        }
        catch (Exception ex)
        {
            LogSource.LogError($"QuickCashExchangeClient failed to initialize: {ex}");
        }
    }

    public override bool Unload()
    {
        if (_configManagerInstance != null && _displayingWindowChangedEvent != null && _displayingWindowChangedHandler != null)
        {
            try
            {
                _displayingWindowChangedEvent.RemoveEventHandler(_configManagerInstance, _displayingWindowChangedHandler);
            }
            catch
            {
            }
        }

        return base.Unload();
    }

    internal static void RefreshConfigManagerLocalization(bool? isChineseOverride = null)
    {
        bool zh = isChineseOverride ?? QuickCashLocale.IsChinese;

        CurrencyAttrs.Category = QuickCashLocale.GetCurrencySection(zh);
        CurrencyAttrs.DispName = QuickCashLocale.GetPayoutCurrencyName(zh);
        CurrencyAttrs.Description = QuickCashLocale.GetPayoutCurrencyDescription(zh);

        ReputationAttrs.Category = QuickCashLocale.GetFleaSection(zh);
        ReputationAttrs.DispName = QuickCashLocale.GetSyncReputationName(zh);
        ReputationAttrs.Description = QuickCashLocale.GetSyncReputationDescription(zh);

        SaleModeAttrs.Category = QuickCashLocale.GetModeSection(zh);
        SaleModeAttrs.DispName = QuickCashLocale.GetSaleModeName(zh);
        SaleModeAttrs.Description = QuickCashLocale.GetSaleModeDescription(zh);

        AllowSellEquippedAttrs.Category = QuickCashLocale.GetScopeSection(zh);
        AllowSellEquippedAttrs.DispName = QuickCashLocale.GetAllowSellEquippedName(zh);
        AllowSellEquippedAttrs.Description = QuickCashLocale.GetAllowSellEquippedDescription(zh);

        MenuPositionAttrs.Category = QuickCashLocale.GetMenuPositionSection(zh);
        MenuPositionAttrs.DispName = QuickCashLocale.GetMenuPositionName(zh);
        MenuPositionAttrs.Description = QuickCashLocale.GetMenuPositionDescription(zh);
    }

    private static void TryHookConfigurationManager()
    {
        try
        {
            if (!IL2CPPChainloader.Instance.Plugins.TryGetValue(ConfigManagerGuid, out var cmPlugin) || cmPlugin?.Instance == null)
            {
                return;
            }

            _configManagerInstance = cmPlugin.Instance;
            var cmType = _configManagerInstance.GetType();
            _displayingWindowProp = cmType.GetProperty("DisplayingWindow", BindingFlags.Instance | BindingFlags.Public);
            _buildSettingListMethod = cmType.GetMethod("BuildSettingList", BindingFlags.Instance | BindingFlags.Public, null, Type.EmptyTypes, null);
            _displayingWindowChangedEvent = cmType.GetEvent("DisplayingWindowChanged", BindingFlags.Instance | BindingFlags.Public);

            if (_displayingWindowChangedEvent?.EventHandlerType != null)
            {
                var invokeMethod = _displayingWindowChangedEvent.EventHandlerType.GetMethod("Invoke");
                var eventArgsType = invokeMethod?.GetParameters() is { Length: 2 } ps ? ps[1].ParameterType : null;
                if (eventArgsType != null)
                {
                    var handlerMethod = typeof(Plugin)
                        .GetMethod(nameof(OnDisplayingWindowChangedGeneric), BindingFlags.Static | BindingFlags.NonPublic)!
                        .MakeGenericMethod(eventArgsType);
                    _displayingWindowChangedHandler = Delegate.CreateDelegate(_displayingWindowChangedEvent.EventHandlerType, handlerMethod);
                    _displayingWindowChangedEvent.AddEventHandler(_configManagerInstance, _displayingWindowChangedHandler);
                }
            }
        }
        catch (Exception ex)
        {
            LogSource?.LogWarning($"Failed to hook ConfigurationManager: {ex.Message}");
        }
    }

    private static void OnDisplayingWindowChangedGeneric<TEventArgs>(object? sender, TEventArgs e)
    {
        try
        {
            var newValueProp = e?.GetType().GetProperty("NewValue", BindingFlags.Instance | BindingFlags.Public);
            if (newValueProp?.GetValue(e) is true)
            {
                RefreshConfigManagerLocalization();
                InvokeBuildSettingListSafe();
            }
        }
        catch (Exception ex)
        {
            LogSource?.LogWarning($"Failed to refresh ConfigurationManager localization on open: {ex.Message}");
        }
    }

    private static void InvokeBuildSettingListSafe()
    {
        if (_isRefreshingConfigManager || _configManagerInstance == null || _buildSettingListMethod == null)
        {
            return;
        }

        _isRefreshingConfigManager = true;
        try
        {
            _buildSettingListMethod.Invoke(_configManagerInstance, null);
        }
        finally
        {
            _isRefreshingConfigManager = false;
        }
    }

    internal static void OnApplicationLanguageUpdated()
    {
        RefreshConfigManagerLocalization();

        try
        {
            if (_configManagerInstance == null || _displayingWindowProp == null)
            {
                return;
            }

            if (_displayingWindowProp.GetValue(_configManagerInstance) is true)
            {
                InvokeBuildSettingListSafe();
            }
        }
        catch (Exception ex)
        {
            LogSource?.LogWarning($"Failed to refresh open ConfigurationManager window: {ex.Message}");
        }
    }

    private static void DrawCurrencyDrawer(ConfigEntryBase entry)
    {
        DrawVerticalOptionDrawer(
            entry,
            CurrencyOptions,
            GetCanonicalCurrencyCode(entry.BoxedValue as string),
            code => QuickCashLocale.GetCurrencyOptionLabel(code));
    }

    private static void DrawSaleModeDrawer(ConfigEntryBase entry)
    {
        DrawVerticalOptionDrawer(
            entry,
            SaleModeOptions,
            GetCanonicalSaleMode(entry.BoxedValue as string),
            mode => QuickCashLocale.GetSaleModeOptionLabel(mode));
    }

    private static void DrawMenuPositionDrawer(ConfigEntryBase entry)
    {
        DrawVerticalOptionDrawer(
            entry,
            MenuPositionOptions,
            GetCanonicalMenuPosition(entry.BoxedValue as string),
            pos => QuickCashLocale.GetMenuPositionOptionLabel(pos));
    }

    private static void DrawVerticalOptionDrawer(
        ConfigEntryBase entry,
        (string Canonical, string StoredValue)[] options,
        string currentCanonical,
        Func<string, string> labelSelector)
    {
        GUILayout.BeginVertical(GUILayout.ExpandWidth(true));
        Color prevBg = GUI.backgroundColor;

        foreach (var (canonical, storedValue) in options)
        {
            bool selected = canonical == currentCanonical;

            GUI.backgroundColor = selected ? new Color(0.42f, 0.84f, 0.52f, 1f) : prevBg;
            string label = labelSelector(canonical);
            bool clicked = GUILayout.Toggle(selected, label, GUI.skin.button, GUILayout.ExpandWidth(true));
            if (clicked && !selected)
            {
                entry.BoxedValue = storedValue;
            }
        }

        GUI.backgroundColor = prevBg;
        GUILayout.EndVertical();

        DrawLocalizedResetButton(entry);
    }

    private static void DrawBoolDrawer(ConfigEntryBase entry)
    {
        bool current = entry.BoxedValue is bool value && value;
        bool next = GUILayout.Toggle(current, QuickCashLocale.GetBoolLabel(current), GUILayout.ExpandWidth(true));
        if (next != current)
        {
            entry.BoxedValue = next;
        }

        DrawLocalizedResetButton(entry);
    }

    private static void DrawLocalizedResetButton(ConfigEntryBase entry)
    {
        GUILayout.Space(5f);
        if (GUILayout.Button(QuickCashLocale.GetResetLabel(), GUILayout.ExpandWidth(false)))
        {
            entry.BoxedValue = entry.DefaultValue;
        }
    }

    public static string GetCanonicalCurrencyCode(string? configuredValue)
    {
        return configuredValue?.Trim() switch
        {
            "USD" => "USD",
            "EUR" => "EUR",
            "50% USD + 50% EUR" or "MIX" => "MIX",
            _ => "RUB"
        };
    }

    public static string GetCanonicalSaleMode(string? configuredValue)
    {
        return string.Equals(configuredValue?.Trim(), "Minimal", StringComparison.OrdinalIgnoreCase)
            ? "Minimal"
            : "Detailed";
    }

    public static string GetCanonicalMenuPosition(string? configuredValue)
    {
        return configuredValue?.Trim() switch
        {
            "BelowInspect" => "BelowInspect",
            "AboveDiscard" => "AboveDiscard",
            _ => "BelowAddOffer"
        };
    }

    private sealed class LocalizationLanguageUpdatedPatch : ModulePatch
    {
        protected override MethodBase GetTargetMethod()
        {
            return AccessTools.Method(typeof(LocalizationManager), nameof(LocalizationManager.UpdateApplicationLanguage), Type.EmptyTypes)
                ?? throw new MissingMethodException(typeof(LocalizationManager).FullName, nameof(LocalizationManager.UpdateApplicationLanguage));
        }

        [PatchPostfix]
        public static void Postfix()
        {
            OnApplicationLanguageUpdated();
        }
    }
}
