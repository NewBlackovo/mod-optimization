# Runtime Accelerator · 1.0.0 最终维护收官与研究分支

**[1.0.0 最终维护收官、全量审计与最优调优总报告](docs/RA-1.0.0-MAINTENANCE-FINAL.md)**　进入仅维护模式。含全仓 121 个 C# 模块安全审计（0 P0/P1）、`RC3` / `dev21` 双包选型、**分场景最优 `ReboundGuardSettings.txt` 调优手册**、全版本实测台账与 [RC3 工坊双语更新说明](release/Workshop-1.0.0-rc3.txt)。

**[生成顺序回退诊断与 NTCS 慢步分段](docs/RA-1.0.0-dev21.md)**　`v11541-dev-1000-21` · [未发布实验包](release/1.15.41/RuntimeAccelerator-1.0.0-dev21.zip)。不改变 RC3 兼容检查和预设，不代表提速或发布。

**[RC3 全优化候选与工坊 dev18 对比](docs/RA-1.0.0-rc3.md)**　`v11541-rc-1000-3` · [完整候选包](release/1.15.41/RuntimeAccelerator-1.0.0-rc3.zip)。实读工坊 dev18，已恢复生成顺序保护，补充 Linux 同步指纹。候选未发布。NTCS 本体优先，下一步验证真实重连、生成同步和散落物品慢步。下列版本为历史记录。


**[dev20 专服对照和 LuaCs 读锁实验](docs/RA-1.0.0-dev20.md)**　`v11541-dev-1000-20` · [实验包](release/1.15.41/RuntimeAccelerator-1.0.0-dev20.zip)。LabLuaReaderFallback 默认关闭。下一轮优先核实长尾和混装实服收益。

**[RC1 发布说明与验证](docs/RA-1.0.0-rc1.md)**　`v11541-rc-1000-1` · [下载候选包](release/1.15.41/RuntimeAccelerator-1.0.0-rc1.zip)。研发候选，工坊归档仍为 dev13。

**[dev19 位置时间轮重建](docs/RA-1.0.0-dev19.md)**　`v11541-dev-1000-19` · [测试包](release/1.15.41/RuntimeAccelerator-1.0.0-dev19.zip)。离线结果。下一轮核对实服重建频率、4097 行边界和重连 P99。脚本服信任策略未变。

**[dev18 队列与统计重构](docs/RA-1.0.0-dev18.md)**　`v11541-dev-1000-18` · [测试包](release/1.15.41/RuntimeAccelerator-1.0.0-dev18.zip)。离线验证，未发布。下一步对照 16/32 端服务器总 CPU、Tick 尾延迟和分配，追踪预热超时。

**[dev17 实时位置队列诊断](docs/RA-1.0.0-dev17.md)**　`v11541-dev-1000-17` · [测试包](release/1.15.41/RuntimeAccelerator-1.0.0-dev17.zip)。新增队列长度与未来时间戳联合统计。下一轮用混装服 metrics CSV 核对实际分布及 63/64 条边界，实验仍默认关闭。

**[dev16 混装位置队列实验](docs/RA-1.0.0-dev16.md)**　`v11541-dev-1000-16` · [测试包](release/1.15.41/RuntimeAccelerator-1.0.0-dev16.zip)。实验默认关。下一步在混装专服统计未来时间戳出现率、队列深度和总 Tick，未验证真人收益。

**[dev15 主播模式](docs/RA-1.0.0-dev15.md)**　`v11541-dev-1000-15` · [测试包](release/1.15.41/RuntimeAccelerator-1.0.0-dev15.zip)。本地加载 RA 后联机按 Esc 切换。待实机核验，不保证所有界面匿名。

**[dev14 位置队列诊断](docs/RA-1.0.0-dev14.md)**　`v11541-dev-1000-14` · [测试包](release/1.15.41/RuntimeAccelerator-1.0.0-dev14.zip)　研发候选，工坊仍为 dev13。补记时间轮超时，不调整默认设置。

[Steam 创意工坊](https://steamcommunity.com/sharedfiles/filedetails/?id=3848036735&l=schinese) · [Workshop in English](https://steamcommunity.com/sharedfiles/filedetails/?id=3848036735&l=english) · [下载 dev13](release/1.15.41/RuntimeAccelerator-1.0.0-dev13.zip) · [双语更新日志](release/Workshop-1.0.0-dev13.txt) · [设置与使用](ReboundGuard/README.zh-CN.md)

面向潜渊症 1.15.40 / 1.15.41 的单人战役、多人联机和专用服务器。安装 [LuaCsForBarotrauma](https://steamcommunity.com/sharedfiles/filedetails/?id=2559634234)，允许 C#，启用一份 RA 后完整重启。客户端按 `F7` 看状态，专服输入 `rg net` 查同步。启动日志中的构建号为 `v11541-dev-1000-13`。

**从工坊 dev9 升级**　位置更新入队前会复查时限，物品调度统计能区分多种回退原因。Linux 1.15.40 专服新增一种组件查找方法识别。已有开关的默认值不变，新增的三项 AI 实验和一项位置队列实验默认关闭。[发布核对、默认设置与测试数据](docs/RA-1.0.0-dev13.md)

[研发状态](PROJECT_STATUS.md) · [交接记录](HANDOFF.md) · [文档与发布核对](docs/DEVELOPMENT.md)

## 研发历程

**[dev12 AI 扫描和 ProjectEP Dev 对照](docs/RA-1.0.0-dev12.md)**　`v11541-dev-1000-12` · [研发包](release/1.15.41/RuntimeAccelerator-1.0.0-dev12.zip)。两项专服实验默认关闭。Windows 324 角色五轮对照中，实验配置每步主线程分配中位数低 39.1%，吞吐量中位数低 0.57%，超过 150 ms 的步数更多。尚未全面领先。

**[dev11 混装服队列与物品诊断](docs/RA-1.0.0-dev11.md)**　[测试包](release/1.15.41/RuntimeAccelerator-1.0.0-dev11.zip)。检测到长队列部分出队后重建索引的负优化，候选保留原索引维护。LabLiveQueuePass 默认关闭。优先核对同舟共济实际启用清单和目标专服 16/32 端实测，勿跳过脚本审计。

**[dev10 混装位置队列实验](docs/RA-1.0.0-dev10.md)**　位置筛选提交前重新检查期限。LabLiveQueuePass 默认关闭，未改变脚本信任策略。下一轮先补稀疏到期和完整出队验证。

**[dev9 编译兼容修复](docs/RA-1.0.0-dev9.md)**　[研发包](release/1.15.41/RuntimeAccelerator-1.0.0-dev9.zip)包含 dev8。双端同名特性冲突离线复测通过。

**[dev8 研发记录](docs/RA-1.0.0-dev8.md)**　研发构建 `v11541-dev-1000-8` 增补 Linux .40 方法识别和最慢网络帧诊断。

## dev7 · 1.15.41.0 兼容更新

[下载 dev7](release/1.15.41/RuntimeAccelerator-1.0.0-dev7.zip) · [工坊更新日志](release/Workshop-1.0.0-dev7.txt) · [改动与验证](docs/RA-1.0.0-dev7.md) · [测试数据](docs/bench-data/ra-100-dev7-compat/)

构建 `v11541-dev-1000-7` 从 dev6 `0a37bce` 延续。1.15.40 起的同系列热修复按功能检查代码。Windows 客户端、专服和 Linux 专服目标均验证 .40 与 .41。已在 .41 混装专服核对 16 与 32 个协议端的完整名单和开局广播。脚本服的写入信任保持关闭。未合入旧实验包 `v11540-dev-1000-7`，同名实验 ZIP 请按构建号区分。

## dev6 双端开发版

[dev6 下载](release/RuntimeAccelerator-1.0.0-dev6.zip) · [工坊更新日志](release/Workshop-1.0.0-dev6.txt) · [实现与回归记录](docs/RA-1.0.0-dev6.md) · [匿名实测数据](docs/bench-data/ra-100-dev6/)

从 dev5 `6b34b7a` 继续。开局 3 秒后，专服把模拟主线程单核占用和专服进程内存占比发给当轮在线玩家。dev6 客户端用原版字幕显示 5 秒，其他客户端保留聊天提示。默认开启，设置 `RoundLoadBroadcast=false` 并重启可关闭。该版 ZIP 构建号为 `v11540-dev-1000-6`。

## dev5 大服与长局

[dev5 下载](release/RuntimeAccelerator-1.0.0-dev5.zip) · [代码与实测](docs/RA-1.0.0-dev5.md) · [跨轮内存](docs/dev5-retention.md) · [存档与重连](docs/dev5-rejoin.md) · [原始数据](docs/bench-data/ra-100-dev5/) · [复核工具](tools/README.md)

**dev5 基线**为研发分支 `research/ra-1.0` 的 dev4 `d31ec2a`。dev5 构建号 `v11540-dev-1000-5`，游戏 1.15.40.0。大名单单独可靠发送，发送文件成功后跳过多余读取，战役清单按文件内容复用，跨轮解除旧引用。保留原版确认、保护、AI、物理和画质。28 人混装回环五轮中，名单超包警告从 1,331 次降为 0。通过 Windows 专服、客户端 DLL 和 Linux 目标程序集检查。

[原工坊条目](https://steamcommunity.com/sharedfiles/filedetails/?id=3848036735) · [双语更新说明](release/Workshop-1.0.0-dev5.txt)。使用一份 RA，更新后完整重启专服和客户端。服主输入 `rg net` 查名单路由，`rg text` 查其他路径。

## 历史版本与资料

[dev4 测试包](release/RuntimeAccelerator-1.0.0-dev4.zip) · [实测与边界](docs/RA-1.0.0-dev4.md) · [Linux 模拟](docs/dev4-linux-simulation.md) · [Linux 网络](docs/dev4-linux-network.md) · [合成测试数据](docs/bench-data/ra-100-dev4/) · [复核工具](tools/README.md)

[下载 dev3 测试包](release/RuntimeAccelerator-1.0.0-dev3.zip) · [dev3 进展与实测](docs/RA-1.0.0-dev3.md) · [原始数据](docs/bench-data/ra-100-dev3/) · [研发计划](docs/RA-1.0.0-dev3-plan.md)。本轮聚焦大服突发生成、角色更新、跨轮内存和网络写包，支持专服 `rg net` 检查实际命中。

当时的 dev2 面向潜渊症 Windows 1.15.40.0 和 LuaCsForBarotrauma 1.0.125。[工坊条目](https://steamcommunity.com/sharedfiles/filedetails/?id=3848036735) · [dev2 更新说明](release/Workshop-1.0.0-dev2.txt) · [0.5.16 RC4 记录](docs/RA-0.5.16.md)。

2026-12-19 已更新原工坊条目，订阅副本的全部 106 个文件与开发分支的发布包一致。dev2 调整地图绘制、阴影光源筛选、物品调度、生成与移除、船员候选查询。客户端只做后台 DLL 差分与 CPU 计时，尚未验收 GPU、最终画面和游戏帧率。

[dev2 实测与边界](docs/RA-1.0.0-dev2.md) · [数据](docs/bench-data/ra-100-dev2/) · [dev1 记录](docs/RA-1.0.0.md) · [配置与回退](ReboundGuard/README.zh-CN.md) · [复核工具](tools/README.md) · [研发状态](PROJECT_STATUS.md) · [交接](HANDOFF.md) · [前期测试档案](docs/benchmark-archive/README.md)

## 前期工作

[0.5.12 RC1 长历史中途加入验收](docs/long-history-0512.md) · [第 10、14 轮卡顿复盘](docs/round-spikes-10-14.md)。在核验通过的 1.15.40.0 专服上默认启用长历史修复。超过 65,535 条的现行策略见 0.5.16 实测报告。运行 `python -I tools/bench/rc_report.py report.html` 校验 0.5.12 RC1 数据并生成离线交互报告。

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
