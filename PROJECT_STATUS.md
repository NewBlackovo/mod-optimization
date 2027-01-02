# Runtime Accelerator 研发状态 · 2027-01-02

**[1.0.0 最终维护收官总报告](docs/RA-1.0.0-MAINTENANCE-FINAL.md)**　全仓 129 文件审计 0 P0/P1，云端 32/32 离线校验与 42 项单测通过，确认进入仅维护模式。工坊正式候选主包推荐 `RC3`（[双语更新说明](release/Workshop-1.0.0-rc3.txt)），生成顺序回退诊断可选 `dev21`。≥4 人专服建议在 `ReboundGuardSettings.txt` 设 `LabPositionEarlyOut=false` 与 `LabPositionUnrecorded=false` 以启用多人位置批处理管线；2–3 核专服另建议启动前关闭三项 AI 扫描实验。

**[停滞加入双模型](docs/RA-1.0.0-dev21.md#停滞加入双模型)**　云端 Python 3.12.14 复核 dev21 归档，12 项单测通过。五种合成观察中，假设策略在第 10 秒不再选中前四种；整次漏观与正常 2 秒间隔仍不可区分。未重编 C#、未接入或启用候选；Windows 更新入口指纹仍不符，真实重连风险未定。

**[停滞加入静态核对](docs/RA-1.0.0-dev21.md#2026-12-31--停滞加入保护离线核对)**　真实 Windows 专服更新入口指纹不符，默认打开不等于安装。8192 条仅为压力检查入口，最终连续后缀须 24576–32767。离线判定发现五种边界输入仍可选中候选；没有真实断连证据，未改模组或上传工坊。

**[健康更新局部候选](docs/RA-1.0.0-dev21.md#2026-12-31--肢体选择离线候选)**　Windows 真实谓词与合成数组差分每进程 4111 例通过，三阶段逆序查找候选在两个交错微测进程均未观察到线程分配。尚未接入模组，未测 NTCS 命中或整服收益。

**[信号订阅与冲突复核](docs/RA-1.0.0-dev21.md#2026-12-31--windows-信号分派离线回归)**　Windows 1.15.41.0 离线实测默认完整安装；已有外部信号或读锁补丁则拒装。动态关闭不等同未安装。仅验证合成信号投递，未改模组、默认值或 ZIP，未推断 Linux 收益。

**[dev21 生成诊断与慢步复算](docs/RA-1.0.0-dev21.md)**　`v11541-dev-1000-21` · [未发布实验包](release/1.15.41/RuntimeAccelerator-1.0.0-dev21.zip)。九场散落各自最慢七步中，至少五步的物理 Step 低于间隔一半。旧 cpuMedA 中观测到的外层 Lua 桥接累计占 400 步间隔的 0.08048%，不代表所有 LuaCs 成本。dev21 [云端私网预检未通过](docs/bench-data/ra-100-ntcs/dev21-crew-preflight.json)，未开始下载或采样；尚无实服提速或生成回退修复结论。

**[RC3 全优化候选与工坊 dev18 对比](docs/RA-1.0.0-rc3.md)**　`v11541-rc-1000-3` · [完整候选包](release/1.15.41/RuntimeAccelerator-1.0.0-rc3.zip)。实读工坊 dev18，已恢复生成顺序保护，补充 Linux 同步指纹。候选未发布。NTCS 本体优先，下一步验证真实重连、生成同步和散落物品慢步。下列版本为历史记录。


**[dev20 专服对照和 LuaCs 读锁实验](docs/RA-1.0.0-dev20.md)**　`v11541-dev-1000-20` · [实验包](release/1.15.41/RuntimeAccelerator-1.0.0-dev20.zip)。LabLuaReaderFallback 默认关闭。[独立进程复验](docs/RA-1.0.0-dev20.md#dev20-独立进程复验)分配下降约 33%，吞吐两对均退步，保持两项 AI 实验关闭。[安装成本实验](docs/RA-1.0.0-dev20.md#ai-补丁安装成本与局部编译实验)关闭但已安装时吞吐仍低 17.79% / 21.62%，仅实验路径测试 JIT 选项。

[NTCS 本体优先](docs/RA-1.0.0-dev20.md#ntcs-本体收纳与散落交叉对照) 暂缓可选扩展。8192 件、16 AI、零连接，8 场四对 RA 主线程每步分配减少 72–73%。4096 件装箱接近 60 步/秒，散落吞吐不稳定且 P99 增加 35% / 51%。下一步按物理接触规模分层，排查散落慢步，保留 GC 和限流记录。无真人及双 PEP 结论。

**[RC1 发布说明与验证](docs/RA-1.0.0-rc1.md)**　`v11541-rc-1000-1` · [下载候选包](release/1.15.41/RuntimeAccelerator-1.0.0-rc1.zip)。覆盖全编号清理、主播模式控件复用和工坊包校验。当前验证为离线测试。

**[dev19 位置时间轮重建](docs/RA-1.0.0-dev19.md)**　`v11541-dev-1000-19` · [测试包](release/1.15.41/RuntimeAccelerator-1.0.0-dev19.zip)。离线结果。下一轮核对实服重建频率、4097 行边界和重连 P99。脚本服信任策略未变。

**[dev18 队列与统计重构](docs/RA-1.0.0-dev18.md)**　`v11541-dev-1000-18` · [测试包](release/1.15.41/RuntimeAccelerator-1.0.0-dev18.zip)。离线验证，未发布。下一步对照 16/32 端服务器总 CPU、Tick 尾延迟和分配，追踪预热超时。

**[dev17 实时位置队列诊断](docs/RA-1.0.0-dev17.md)**　`v11541-dev-1000-17` · [测试包](release/1.15.41/RuntimeAccelerator-1.0.0-dev17.zip)。新增队列长度与未来时间戳联合统计。下一轮用混装服 metrics CSV 核对实际分布及 63/64 条边界，实验仍默认关闭。

**[dev16 混装位置队列实验](docs/RA-1.0.0-dev16.md)**　`v11541-dev-1000-16` · [测试包](release/1.15.41/RuntimeAccelerator-1.0.0-dev16.zip)。实验默认关。下一步在混装专服统计未来时间戳出现率、队列深度和总 Tick，未验证真人收益。

**[Linux 队列分段诊断](docs/RA-1.0.0-dev15.md#linux-混装位置队列分段诊断)**　仅测试工具。两版共 32 次强制超时安全回退。首轮 .41 自然回退未定位。下轮重点拆分旧时间戳组筛选后的队列写入、成员检查与未来时间戳删除，保留关闭校验的对照。
**[dev15 主播模式](docs/RA-1.0.0-dev15.md)**　`v11541-dev-1000-15` · [测试包](release/1.15.41/RuntimeAccelerator-1.0.0-dev15.zip)。本地加载 RA 后联机按 Esc 切换。待实机核验，不保证所有界面匿名。

**[dev14 位置队列诊断](docs/RA-1.0.0-dev14.md)**　`v11541-dev-1000-14` · [测试包](release/1.15.41/RuntimeAccelerator-1.0.0-dev14.zip)　原生 Linux 离线复现时间轮超时漏记，修正 ri_late。无吞吐、重连或真人联机收益结论。

**[工坊 dev13](https://steamcommunity.com/sharedfiles/filedetails/?id=3848036735)**　`v11541-dev-1000-13` · [发布包](release/1.15.41/RuntimeAccelerator-1.0.0-dev13.zip) · [代码、默认设置与验证](docs/RA-1.0.0-dev13.md)。2026-12-23 回读 Steam 订阅副本，127 个文件与归档逐一匹配。客户端绘制、物品调度、大名单和长局历史同步保留原默认值。三项新 AI 实验及实时位置队列实验默认关闭。

**验证范围**　Windows 1.15.41 混装专服完成 16、32 协议端和 32 端连续两轮回环。Linux 1.15.40 / .41 测试使用目标程序集，.40 严格事件复测仍有失败记录。完整 Linux 大型混装服长局待复测。未证明全面领先 ProjectEP Dev。

## 历次研发记录

**[dev12 Linux 原生消融](docs/RA-1.0.0-dev12.md#linux-原生同局消融)**　324 角色零连接专服，两项 AI 实验同开时两轮主线程分配块内降幅中位数为 43.65% 和 41.53%。耗时改善有波动，保留实验默认关闭。未改运行包。

**[dev12 · 五轮交错与长帧分析](docs/RA-1.0.0-dev12.md)**　`v11541-dev-1000-12` · [研发包](release/1.15.41/RuntimeAccelerator-1.0.0-dev12.zip)。主对照切换到 ProjectEP Dev，现测 7777f82。dev12 两项 AI 实验在同局逐块比较中降低分配。独立进程对照的吞吐排序不稳，驻留和极端长帧仍落后。保留两项实验和位置队列默认关闭。

**[324 角色原版内容专服对照](docs/RA-324.md)**　1.15.41 + LuaCs 1.0.125，dev11 与 PEP 同机单轮，零连接。先复测前 1000 Tick 的长帧，勿按后期活跃角色不同的全程平均排名。云端隔离专服在 /dev/shm/pep，临时目录可能消失。

**[dev11 混装服队列与物品诊断](docs/RA-1.0.0-dev11.md)**　[测试包](release/1.15.41/RuntimeAccelerator-1.0.0-dev11.zip)。检测到长队列部分出队后重建索引的负优化，候选保留原索引维护。LabLiveQueuePass 默认关闭。优先核对同舟共济实际启用清单和目标专服 16/32 端实测，勿跳过脚本审计。

**[dev10 混装位置队列实验](docs/RA-1.0.0-dev10.md)**　位置筛选提交前重新检查期限。LabLiveQueuePass 默认关闭，未改变脚本信任策略。下一轮先补稀疏到期和完整出队验证。

**[dev9 编译兼容修复](docs/RA-1.0.0-dev9.md)**　[研发包](release/1.15.41/RuntimeAccelerator-1.0.0-dev9.zip)包含 dev8。双端同名特性冲突离线复测通过。

**[dev8 研发记录](docs/RA-1.0.0-dev8.md)**　Linux .40 特定方法变体恢复战役清单与实时写包路径。.40/.41 离线六组通过，6000 行局部消融已归档。混装时间轮仍按规则回退。真实 16/32 人、1.5 秒重连、跨巡回内存与原生长局仍待复测。

**版本归档**　dev9 已在工坊发布，dev10 至 dev12 的研发成果随 dev13 一起发布。

**验证范围**　.40 和 .41 共 64 组离线检查。.41 的 16 与 32 端回环只检查混装兼容性。原生 Linux 长局、高负载重连尖峰和跨轮内存仍需复测。详见[交接记录](HANDOFF.md)和[文档流程](docs/DEVELOPMENT.md)。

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

Steam 于 2026-12-21 14:47:51（UTC+8）确认更新公开条目 3848036735，内容共 1,189,727 字节。构建号和哈希见本轮报告。

**后续复测**先用 `python -I tools/bench/check_100_dev5.py` 校验发布包与数据。Linux 仍需原生进程长局。重连时看同一窗口的 `np_mask`、`np_aux_mask`、`np_w_*_max_ms`、`transfer_*` 与 `cm_*`。分开记录入场拒绝、断线和慢处理踢人。用不同的 `ret_full_gc_index` 比较 `ret_full_used_mb`，保留旧样本类型。只对隔离服采集引用链。不要依靠清空外部对象或强制回收降低数字。

## 1.0.0 dev4 · 专服兼容基线

[dev4 测试包](release/RuntimeAccelerator-1.0.0-dev4.zip) · [实测与边界](docs/RA-1.0.0-dev4.md) · [Linux 模拟](docs/dev4-linux-simulation.md) · [Linux 网络](docs/dev4-linux-network.md) · [合成测试数据](docs/bench-data/ra-100-dev4/) · [复核工具](tools/README.md)

## 1.0.0 dev3 · 开发测试包

[实测与代码导航](docs/RA-1.0.0-dev3.md) · [验收计划](docs/RA-1.0.0-dev3-plan.md) · [复核](tools/README.md) · [接手说明](HANDOFF.md)

四项改动已接入实体构造与移除、角色寻路、跨轮缓存、多人位置与实时写包。F7 / rg 增加从安装到实际命中的区分。开发分支 `research/ra-1.0`，工坊公开基线仍是 dev2。

18 轮真实大服样本来自 0.5.16 RC4。隔离重载、原始长局、离线差分是三组独立证据。最终 E 在 16 / 32 个协议端重载下的模拟与网络合计耗时为 17.72 / 19.05 ms/步。仅切换实体编号、XML 查找、寻路候选三项时，同局模拟耗时的变化中位数为 -2.13% / +0.28%，主线程分配为 -6.70% / -6.69%。对照条件和限制见实测报告。

## 历史记录 · 1.0.0 dev2 · research/ra-1.0

在 `research/ra-1.0` 的 e9d00c4 上开发，构建 `v11540-dev-1000-2`。本轮包含渲染批次与结构筛选、活动物品调度、阴影光源、生成和移除、船员查询五项。双端校验通过。[开发提交 `ff5ee66`](https://github.com/NewBlackovo/mod-optimization/commit/ff5ee664cf06b5fb3fbf1585eb5c2da01630b72d)已推送到开发分支。2026-12-19 20:49（北京时间）已更新原有[Runtime Accelerator 工坊条目](https://steamcommunity.com/sharedfiles/filedetails/?id=3848036735)，订阅下载的 106 个文件与发布包完全一致。未合并 main。

16/32 端各加 12 名 AI 的同局开关对照中，单步分配量中位下降 8.08% / 10.03%，耗时中位变化 +0.39% / −2.28%。8,000 件集中生成比 dev1 少分配约 261 MiB，耗时波动很大，仍会卡顿数秒。未启动客户端，整帧 FPS 和最终画面待验证。[报告](docs/RA-1.0.0-dev2.md) · [数据](docs/bench-data/ra-100-dev2/) · [交接](HANDOFF.md)

## 1.0.0 dev1 · GitHub 开发分支

[开发分支 `research/ra-1.0`](https://github.com/NewBlackovo/mod-optimization/tree/research/ra-1.0) 从 0.5.16 RC4 的 `4f5ca98` 分出。[提交 `303d986`](https://github.com/NewBlackovo/mod-optimization/commit/303d986e5e4dc383f0baaf6bfac9b1cfa85fd936) 包含六项优化、复核工具与[实测数据](docs/bench-data/ra-100/)，构建为 `v11540-dev-1000-1`。未合并 `main`，工坊保持 0.5.16 RC4。Windows 客户端与专服编译、离线差分和隔离专服负载记录见[本轮报告](docs/RA-1.0.0.md)。

客户端仅确认了 CPU 局部耗时与提交参数。完整单人战役、多人客户端帧率、最终画面和长局稳定性未验收。相邻 48 组开关验证中，16/32 人专服单步分配量中位下降 2.95% / 3.10%，耗时中位增加 0.58% / 0.66%。专服整体加速尚未证实。

## 0.5.16 RC4 · 2026-12-18

北京时间 19:59 已更新[现有公开工坊条目](https://steamcommunity.com/sharedfiles/filedetails/?id=3848036735)。Steam 返回 OK，版本元数据为 0.5.16，订阅回下载 94 个文件全部与 RC4 验证包逐一匹配。游戏启动后再核对加载日志。

- 开发分支 research/network-0516，从 8612eff 分出。模组源码 946886d，构建 v11540-rc-0516-4，工坊条目 3848036735。main 保持独立。0.5.15 dev5 已在本轮开发前发布，旧交接为当时状态。
- [结果与限制](docs/RA-0.5.16.md) · [原始记录](docs/bench-data/ra-0516/) · [回退开关](ReboundGuard/README.zh-CN.md)。用 python -I tools/bench/check_0516.py 复核。输出中 RC2 的一次位置差异是历史失败样本。最终 RC4 双算无差异。
- 运行 python -I release/dev_package.py dist 生成 RuntimeAccelerator-0.5.16-rc4.zip，94 个文件，SHA-256 为 1f1d573a6d7368f83134226303d2e734cd423108f17068a39bdc18ea6c4b0117。Steam 发布只更新内容、版本及更新说明。
- 后续复测 RC4 整包的多轮突发和稳定窗口，关注稳定阶段约 0.20 ms 的增量，核查跨艇、重连、实际脚本包与长战役。保留未能证明连续尾段时的准入保护，不能跳过确认或修改历史清理水位。


## 历史状态 0.5.15 dev5

GitHub 开发分支为 `research/network-0515`，压缩包源码对应 `637c0f1`，实测记录与复算工具对应 `cb6cf50`。旧包首测、反序复测、同局六模式和写包微测见 [本轮报告](docs/RA-0.5.15.md)。[跨版本档案](docs/benchmark-archive/README.md) 单独同步到 `research/benchmark-archive`。模组尚未合并主分支或发布工坊。

16 / 32 个回环协议端混合压力下，同局执行同步时的专服更新中位耗时下降 43.2% / 45.4%。稳定窗口原全表时间戳扫描降为零，仍有局部检查与回退。双算核对 74,672,982 次位置排除与 496,790 条事件编码，差异为零。独立开局的首轮旧包更快。下一步复现 8,000 件散落物开局积压、分离生成载荷与移除事件成本，并补充移动和混装长局验证。

## 0.5.14 历史状态

GitHub 开发分支为 `research/network-0514`，模组源码 `881f70c`。0.5.14 dev2 已完成双端编译、离线差分和 16、32 端 Windows 回环专服重载验证。实测数据已归档至 `aa09d4c`。尚未合并主分支或发布工坊。

| 最新结果 | 已核对 | 待解决 |
| --- | --- | --- |
| 多人位置与实时写包 | 同局六模式交替，四项全开相对保留的旧路径，执行物品同步时中位耗时降低 48.2% / 54.1% | 收益集中在位置索引与分组。独立开局受环境波动影响，容量预判未证实持续获益 |
| 重载模拟 | 相近模拟耗时的 0.5.13 复测与 dev2 相比，16 端每秒更新 52.05 → 57.97，32 端 43.74 → 53.85 | 首轮旧包两组均到 60，32 端原生玩家列表超包仍在 |
| 正确性 | dev2 双算检查 53,553,737 次位置排除、391,749 次编码，差异为零。离线 68 组整包对照及 8 份客户端历史回放 | 尚无真人公网、长战役或任意第三方写包器兼容结论 |

## 版本沿革

| 版本 | 角色 | 证据 |
| --- | --- | --- |
| 0.5.10 RC1 | GitHub main 基点 `149470b`，1.15.38.1 / LuaCs 1.0.124 | [17 轮专服长局](docs/server-session-0510.md) |
| 0.5.11 | 恢复的本机基线 `945487f`，1.15.40.0 / 1.0.125 | [兼容性和故障注入](docs/compatibility-0511.md) |
| 0.5.12 dev3 | 前一阶段包 `1bf8b00`，标识 `v11540-dev-0512-3` | [研发实测](docs/RA-0.5.12.md) · [回归](docs/bench-data/ra-0512/dev3/) |
| 0.5.12 dev4 | 前期测试包源码 `e431164`，标识 `v11540-dev-0512-4` | [位置未命中实验](docs/RA-0.5.12.md) · [回归](docs/bench-data/ra-0512/dev4/) |
| 0.5.12 dev5 | 长历史与单步诊断 `1e36225` | [边界回归](docs/bench-data/ra-0512/dev5/) |
| **0.5.12 RC1** | 发布候选包 `07dda86`，构建标识 `v11540-rc-0512-1` | [中途加入验收](docs/long-history-0512.md) · [双端回归](docs/bench-data/ra-0512/rc1/) |
| **0.5.13 dev3** | 开发包 `v11540-dev-0513-3`，源码 `ec226ad`，基于 `06d0a1e` | [网络实测](docs/RA-0.5.13.md) · [脱敏记录](docs/bench-data/ra-0513/) |
| **0.5.14 dev2** | 开发包 `v11540-dev-0514-2`，源码 `881f70c`，基于 `c677e11` | [多人实测](docs/RA-0.5.14.md) · [脱敏记录](docs/bench-data/ra-0514/) |

## 功能与限制

| 路径 | 当前结论 | 证据边界 |
| --- | --- | --- |
| StreamHistoryWrites | 已核验专服默认按序读取冻结历史快照，保留原版写包及发送清单 | 仅历史候选至少 256 条，普通实时事件保持原逻辑。动态外部写包补丁触发回退 |
| BatchItemPositions | 每位接收者按原顺序遍历物品，复用时间戳查询和时钟下界，默认开启 | 离线已检验时间戳与顺序，专服双算未完成。物品扫描次数仍随人数增长。实验 LabPositionEarlyOut 启动时优先 |
| RecipientIndex | 4 至 32 名正常接收者可按更新共享候选，分组计算保守距离 | 每人发送时间仍读取原生字典。多模组同帧改位置需补验证 |
| LiveWriter | 1.15.40.0 匹配时对普通散落物和移除事件使用模板及容量预判 | 不能从复用次数推断整服收益，容量预判保留独立开关 |
| EntityEventIndex 与 PendingEventIndex | 事件数据原位替换漏查已修复，1.15.40 恢复直接求秩 | 真实 DLL 随机差分和专服对拍。忽略 List 版本的底层改写、绕开 SetData 和副作用型 Equals 仍需独立核对 |
| EventSelection | 继承已有历史游标和复制优化，原版 ACK、重试和清理保留 | 旧游标可处理先冻结再跨半区。新增长历史路径单独验证 |
| LabLongHistory | RC1 已核验专服默认启用，丢段与并发追赶通过 | 冻结 65,063 条后增长超过 65,535 仍完成。加入前已超过 65,535 仍未解决 |
| ProfileItemLifecycle | 需配合 DetailedProfiling，默认关闭 | [大服分析](docs/round-spikes-10-14.md) 与新版合成批量生成对照。旧日志无法确认逐步调用 |
| LabPendingPrefix | 有序时间戳辅助过期清理，默认关闭 | 局部无到期时大幅减少扫描。整服收益尚不稳定 |
| LabPositionEarlyOut | 位置下界已足以跳过时省去第二次查询，默认关闭 | 两档专服配对测试有收益。与原大服命中分布有差别 |
| LabPositionUnrecorded | 无发送记录且间隔为正无穷时省去读钟。附加实验默认关闭 | 依赖 LabPositionEarlyOut。真实专服核对 1,469,893 次，两轮平均约 −6%，两轮 P99 都变差，暂不推广 |
| GuardLateHistory | 客户端限时识别已消费的末段重放，默认关闭 | [客户端离线复现](docs/client-late-history.md)，缺少实际玩家数据及副作用验证 |
| 生命周期、刚体索引、采样 | 启动失败清理、同长替换和两处计时已修复 | 故障注入或合成替代前缀通过。无证据把玩家骨骼异常归于这些问题 |
| DLC 哨站、PF、TSM | 可见一轮站内采样，缺少同存档双端对照 | 暂无全面兼容或因果结论。保留既有路径，不修改第三方 MOD |

[复测步骤](tools/README.md) · [下一轮交接](HANDOFF.md)
