# Quick Sell (一键出售) — SPT 5.0

Right-click stash items in **SPT 5.0** to quick-sell them at live Flea Market prices, with vanilla Flea Market commission calculation, Flea reputation sync, automatic stripping of sellable attachments/plates, and full bilingual (English / Chinese) UI.

在 **SPT 5.0** 仓库中右键物品即可按跳蚤市场实时价格“一键出售”，完整还原原版跳蚤市场手续费、信誉分同步、可售配件/插板自动拆解变现，并支持中英文双语自适应。

---

## Features / 核心功能

- **Live Flea Market Pricing & Real Tax / 实时跳蚤价与真实手续费**: Accounts for durability, remaining uses/resources, and Intelligence Center fee discounts using SPT's native `RagfairTaxService`.
- **Attachment & Plate Stripping / 配件与插板自动剥离变现**: Even when a parent weapon/armor is flea-banned, sellable attachments, magazines, ammo, and removable armor plates are sold automatically. Non-removable `BuiltInInserts` (soft armor / sewn liners) are always protected.
- **Smart Ammo Box Handling / 子弹包智能出售**: Supports selling whole sellable ammo boxes (scaled by fill ratio), unpacking boxes whose cartridges are sellable, and silently keeping unsellable boxes.
- **Vanilla Context Menu Integration / 原版右键菜单体验**: Disables with tooltip when nothing inside is sellable, hides outside safe stash/inventory screens, and supports custom menu positioning.
- **Flea Reputation Sync / 跳蚤信誉实时同步**: Updates reputation immediately in-game using vanilla Flea Market formulas.
- **Exact Outcome Messaging / 精准去向与等价卢布提示**: Reports whether non-sellable items stay in place or return via mail (preventing Error 228). Non-RUB settlements in Detailed mode also show equivalent RUB.
- **Two Sale Modes / 双结算模式**: Supports Detailed mode (confirmation popup, notification, detailed mail) and Minimal mode (instant sell directly into top-level stash cash stacks).

---

## F12 Settings / F12 配置选项

Press **F12** in-game (BepInEx Configuration Manager) to configure:

1. **Payout Currency / 出售现金种类**: `RUB` (default) / `USD` / `EUR` / `50% USD + 50% EUR`.
2. **Sync Flea Reputation / 同步增加跳蚤信誉**: Enabled by default (`true`).
3. **Sale Mode / 结算模式**: `Detailed` (default) or `Minimal`.
4. **Allow Selling Character Items / 允许出售身上物品**: Disabled by default (`false`) to prevent accidentally selling equipped/carried gear.
5. **Quick Sell Button Position / 一键出售按钮位置**: `Below Add Offer` (default) / `Below Inspect` / `Above Discard`.

---

## Installation / 安装步骤

1. Download `QuickSell-2.1.2.zip` from [GitHub Releases](https://github.com/Mandelbrot41/SPT-QuickSell/releases).
2. Extract the archive directly into your **SPT 5.0 root directory** (merging `BepInEx/` and `SPT_Runtime/`).
   - Client plugin: `BepInEx/plugins/QuickCashExchange/QuickCashExchangeClient.dll`
   - Server mod: `SPT_Runtime/user/mods/QuickCashExchange/QuickCashExchangeServer.dll`

---

## Build from Source / 从源码编译

Requirements: **.NET 10 SDK** (uses the included `nuget.config` pointing to NuGet.org and SP-Tushonka NuGet feed).

```powershell
pwsh -File build.ps1
```

Or build each project directly:

```bash
dotnet build Server/QuickCashExchangeServer.csproj -c Release
dotnet build Client/QuickCashExchangeClient.csproj -c Release
```

---

## License & Credits / 许可证与致谢

- Released under the [MIT License](LICENSE).
- Credits: Co-developed with Gemini / 本模组由作者与 Gemini 协助开发。
