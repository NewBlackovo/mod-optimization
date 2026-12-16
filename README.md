# mod-optimization

潜渊症（Barotrauma）及其 LuaCs 和 C# 插件环境的服务端、客户端运行优化。

| 目录 | 内容 |
| --- | --- |
| `ReboundGuard/` | Runtime Accelerator 0.5.10 RC1（原 Rebound Guard / 深渊不卡，Steam 工坊 3848036735）的发布版源码。 |
| `docs/ReboundGuard-1.15适配分析.md` | 各优化点的原理、预期收益，1.15 适配改动和验证记录 |
| `docs/ReboundGuard-0.4.2实测报告.md` | 真服 A/B 实测、LuaCs 事件管线热点，以及七项建议的落实情况（原始数据在 `docs/bench-data/`） |
| `docs/ReboundGuard-0.4.4压力测试报告.md` | 大量生物、人形 AI、病症、射弹、混合场景的实机压力 A/B，高 ping 的说明，以及测过但不做的项目（原始数据在 `docs/bench-data/stress-0.4.4/`） |
| `docs/ReboundGuard-0.4.5战役加载报告.md` | 战役开局、换图、结算、读档各段加载的测试（物品、病症、实体），时间花在哪，0.4.5 做的等价优化和不做的项目（原始日志在 `docs/bench-data/campaign-load-0.4.5/`） |
| `docs/ProjectEP分析.md` | 同类模组 ProjectEP 的做法、可以借鉴的地方和要避开的缺点 |
| `tools/` | 适配检查（IL 指纹、按 LuaCs 方式编译、冒烟测试、索引对拍）；`tools/bench/` 是真服 A/B 测试、汇总和封面生成：`stress.sh` 压力测试驱动（默认用家用 CPU 的 GC 设定，可选 perf 采样），`rgstress/` 是只用于测试的场景生成模组（不随模组发布） |

0.5.10 RC1 验证环境：Barotrauma 1.15.38.1 + LuaCsForBarotrauma 1.0.124。上表的旧版测试报告仅对应各自版本。
