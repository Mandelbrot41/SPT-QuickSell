using System;
using System.Threading;
using System.Threading.Tasks;
using HarmonyLib;
using QuickCashExchangeServer.Patches;
using SPTarkov.Common.Models.Logging;
using SPTarkov.DI.Annotations;
using SPTarkov.Server.Core.DI;
using SPTarkov.Server.Core.Routers;

namespace QuickCashExchangeServer;

[Injectable(InjectionType.Singleton)]
public class QuickCashMod : IOnLoad
{
    private readonly ISptLogger<QuickCashMod> _logger;
    private readonly EventOutputHolder _eventOutputHolder;

    public QuickCashMod(ISptLogger<QuickCashMod> logger, EventOutputHolder eventOutputHolder)
    {
        _logger = logger;
        _eventOutputHolder = eventOutputHolder;
    }

    public Task OnLoadAsync(CancellationToken cancellationToken)
    {
        try
        {
            InventoryControllerPatches.Initialize(_eventOutputHolder);
            var harmony = new Harmony("com.mandelbrot41.quicksell.server");
            harmony.PatchAll(typeof(QuickCashMod).Assembly);
        }
        catch (Exception ex)
        {
            _logger.Error($"[QuickCashExchangeServer] Harmony 补丁装载异常: {ex}");
        }

        return Task.CompletedTask;
    }
}
