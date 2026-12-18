# Runtime Accelerator · 0.5.14 dev2

潜渊症（Barotrauma）及其 LuaCs 和 C# 插件环境的服务端、客户端运行优化。

本轮在本地开发分支 `research/network-0514` 接续 0.5.13 dev3，面向 Windows 版 Barotrauma 1.15.40.0 和 LuaCs 1.0.125。开发包标识 `v11540-dev-0514-2`。尚未合并主分支或发布工坊。

**本轮结果**　同一局内交替六种模式，执行物品同步时，16 个协议客户端的专服更新中位耗时从 13.53 降至 7.01 毫秒，32 端从 27.07 降至 12.44 毫秒。对照为新版内保留的旧版处理路径。主要收益来自位置索引和同艇距离分组。两个版本独立开局时有明显运行波动，容量预判未取得一致独立收益。尚无真人混装战役结论。

[0.5.14 实测报告](docs/RA-0.5.14.md) · [数据与方法](docs/bench-data/ra-0514/) · [0.5.13 记录](docs/RA-0.5.13.md) · [研发状态](PROJECT_STATUS.md) · [交接与下一步](HANDOFF.md) · [配置与回退](ReboundGuard/README.zh-CN.md)

在仓库根目录运行以下命令即可离线复算和构建本地 LuaCs 包。双端验证和独立专服复测步骤见 [工具说明](tools/README.md)。

```powershell
python -I tools/bench/check_0514.py
python -I tools/bench/network_report.py report.html
python -I release/dev_package.py dist
```

## 前期工作

[0.5.12 RC1 长历史中途加入验收](docs/long-history-0512.md) · [第 10、14 轮卡顿复盘](docs/round-spikes-10-14.md)。在核验通过的 1.15.40.0 专服上默认启用长历史修复。冻结时已超过 65,535 条的入局仍未解决。运行 `python -I tools/bench/rc_report.py report.html` 校验 0.5.12 RC1 数据并生成离线交互报告。

[0.5.12 前期实测](docs/RA-0.5.12.md) 可用 `python -I tools/bench/check_0512.py` 离线复算。

| 目录 | 内容 |
| --- | --- |
| `ReboundGuard/` | Runtime Accelerator 开发源码（原 Rebound Guard / 深渊不卡，工坊标识 3848036735）。 |
| `docs/ReboundGuard-1.15适配分析.md` | 各优化点的原理、预期收益，1.15 适配改动和验证记录 |
| `docs/ReboundGuard-0.4.2实测报告.md` | 真服 A/B 实测、LuaCs 事件管线热点，以及七项建议的落实情况（原始数据在 `docs/bench-data/`） |
| `docs/ReboundGuard-0.4.4压力测试报告.md` | 大量生物、人形 AI、病症、射弹、混合场景的实机压力 A/B，高 ping 的说明，以及测过但不做的项目（原始数据在 `docs/bench-data/stress-0.4.4/`） |
| `docs/ReboundGuard-0.4.5战役加载报告.md` | 战役开局、换图、结算、读档各段加载的测试（物品、病症、实体），时间花在哪，0.4.5 做的等价优化和不做的项目（原始日志在 `docs/bench-data/campaign-load-0.4.5/`） |
| `docs/ProjectEP分析.md` | 同类模组 ProjectEP 的做法、可以借鉴的地方和要避开的缺点 |
| `tools/` | 适配检查（IL 指纹、按 LuaCs 方式编译、冒烟测试、索引对拍）；`tools/bench/` 是真服 A/B 测试、汇总和封面生成：`stress.sh` 压力测试驱动（默认用家用 CPU 的 GC 设定，可选 perf 采样），`rgstress/` 是只用于测试的场景生成模组（不随模组发布） |

0.5.10 RC1 验证环境：Barotrauma 1.15.38.1 + LuaCsForBarotrauma 1.0.124。上表的旧版测试报告仅对应各自版本。
