# Quick Sell (一键出售) — SPT 5.0

> **This mod was developed by Gemini.**

Right-click stash items to quick-sell them at live Flea Market prices, with vanilla commission calculation, Flea reputation sync, and automatic stripping of sellable attachments and armor plates.

## F12 Settings

1. **Payout Currency**: `RUB` (default), `USD`, `EUR`, or `50% USD + 50% EUR`.
2. **Sync Flea Reputation**: Enabled by default (`true`).
3. **Sale Mode**: `Detailed` (confirmation popup, notification, detailed mail) or `Minimal` (instant sell directly into top-level stash cash stacks).
4. **Allow Selling Character Items**: Disabled by default (`false`).
5. **Quick Sell Button Position**: `Below Add Offer` (default), `Below Inspect`, or `Above Discard`.

## Installation

1. Download `QuickSell-1.1.0.zip` from the latest [Releases](https://github.com/Mandelbrot41/SPT-QuickSell/releases) page (or via the Forge mod page).
2. Extract it directly into your **SPT root directory** (merging `BepInEx/` and `SPT_Runtime/`).

## Notes

- **UI Fixes (7.0+)** multi-select is supported optionally (no hard dependency required—Quick Sell also works standalone without UI Fixes).

## Build from Source

Requirements: **.NET 10 SDK** (uses the included `nuget.config`).

```powershell
pwsh -File build.ps1
```

## License

Released under the [MIT License](LICENSE).

---

> **本模组由 Gemini 开发。**

在仓库中右键物品即可按跳蚤市场实时价格“一键出售”，支持原版真实手续费、跳蚤信誉实时同步，以及自动拆解出售可售配件与防弹插板。

## F12 配置选项

1. **出售现金种类**：`卢布`（默认）、`美元`、`欧元`、`50%美元+50%欧元`。
2. **同步增加跳蚤信誉**：默认开启。
3. **结算模式**：`详细模式`（弹出确认弹窗、右下角通知与系统邮件）或`极简模式`（免确认秒卖，现金直接存入仓库顶层）。
4. **允许出售身上物品**：默认关闭。
5. **一键出售按钮位置**：`新增报价下方`（默认）、`查看下方`或`丢弃上方`。

## 安装步骤

1. 在 [Releases](https://github.com/Mandelbrot41/SPT-QuickSell/releases) 页面（或 Forge 模组页）下载 `QuickSell-1.1.0.zip`。
2. 将压缩包直接解压到你的 **SPT 根目录**（合并 `BepInEx/` 与 `SPT_Runtime/` 文件夹即可）。

## 说明

- 可选支持 **UI Fixes（7.0+）** 多选批量出售（零硬依赖，未安装 UI Fixes 时也可独立正常运行）。

## 从源码编译

需要 **.NET 10 SDK**（仓库已自带 `nuget.config`）。

```powershell
pwsh -File build.ps1
```

## 许可证

采用 [MIT License](LICENSE) 开源。
