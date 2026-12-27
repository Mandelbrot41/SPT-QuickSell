using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using QuickCashExchangeServer.Models;
using SPTarkov.DI.Annotations;
using SPTarkov.Server.Core.DI;
using SPTarkov.Server.Core.Models.Common;
using SPTarkov.Server.Core.Models.Utils;
using SPTarkov.Server.Core.Utils;

namespace QuickCashExchangeServer;

[Injectable(InjectionType.Singleton)]
public class QuickCashRouter : StaticRouter
{
    public QuickCashRouter(
        JsonUtil jsonUtil,
        QuickCashService quickCashService)
        : base(jsonUtil, CreateRoutes(quickCashService, jsonUtil))
    {
    }

    private static List<RouteAction> CreateRoutes(QuickCashService service, JsonUtil jsonUtil)
    {
        return new List<RouteAction>
        {
            new RouteAction(
                "/quick-cash/quote",
                async (string url, IRequestData info, MongoId sessionId, string? output, CancellationToken cancellationToken) =>
                {
                    var req = (QuickCashRequest)info;
                    var result = await service.GetQuoteAsync(sessionId, req);
                    return jsonUtil.Serialize(result) ?? "{}";
                },
                typeof(QuickCashRequest)),

            new RouteAction(
                "/quick-cash/execute",
                async (string url, IRequestData info, MongoId sessionId, string? output, CancellationToken cancellationToken) =>
                {
                    var req = (QuickCashRequest)info;
                    var result = await service.ExecuteExchangeAsync(sessionId, req);
                    return jsonUtil.Serialize(result) ?? "{}";
                },
                typeof(QuickCashRequest))
        };
    }
}
