# Runtime Accelerator 开发交接 · 2027-01-02

**[1.0.0 最终维护收官与调优手册](docs/RA-1.0.0-MAINTENANCE-FINAL.md)**　自 `research/ra-1.0` 定版进入仅维护模式，不改 C#、`PUBLIC-PACKAGE.json`、ZIP 或 `main`。发布选型、分场景最优 `ReboundGuardSettings.txt`（含 `LabPositionEarlyOut=false` 解锁多人位置批处理与低核关闭 3 项 AI 扫描的启动期规则）、P2/P3 备忘清单及 1.15.42+ 最小维护流程均以总报告为准；工坊文案见 [`release/Workshop-1.0.0-rc3.txt`](release/Workshop-1.0.0-rc3.txt)。

**[停滞加入双模型](docs/RA-1.0.0-dev21.md#停滞加入双模型)**　从 `research/ra-1.0` 接续。按[工具说明](tools/README.md#dev21--静态加入判定回归)复跑 Python；云端已核对 288 条合成轨迹，本机未运行。下一步先审计真实目标版本的更新入口，采集匿名重连时序，区分整次未调用、已调用但离表、换链及房主变化，再验证积压处理与误选风险。不能凭模型补指纹或启用候选。

**[停滞加入风险与候选包复核](docs/RA-1.0.0-dev21.md#2026-12-31--停滞加入保护离线核对)**　Windows 1.15.41.0 Update 指纹与 RC3/dev21 停滞保护要求不符，应保守拒装。82 项静态断言和 5 项合成风险观察不代表已安装或发生误断。后续审计真实重连与观察连续性，不直接补指纹。两包已核对，未上传。

**[肢体查找候选](docs/RA-1.0.0-dev21.md#2026-12-31--肢体选择离线候选)**　仅在 tools 进行隔离差分与合成微测，未接入游戏。先查 NTCS 中实际关联肢体的病症与优先级分布；不能把空肢体种入次数当作命中数。涉及外部补丁或并发行为未经验证时仍走原路径。

**[Windows 信号分派离线回归](docs/RA-1.0.0-dev21.md#2026-12-31--windows-信号分派离线回归)**　真实 LuaCs 1.0.125，12 组配置与 10 个运行切换窗口通过。Linux 恢复后先区分未装、仅锁与完整事件路径，核对实际命中，不能只看设置值。私网权限未确认变化，未重试云端。

**[dev21 取证与复现步骤](docs/RA-1.0.0-dev21.md)**　`v11541-dev-1000-21` · [未发布实验包](release/1.15.41/RuntimeAccelerator-1.0.0-dev21.zip)。仅续接 research/ra-1.0。[云端 dfdda52 缺依赖](docs/bench-data/ra-100-ntcs/dev21-linux-blocked.json)；获准临时下载后，[d427a71 私网预检被拒](docs/bench-data/ra-100-ntcs/dev21-crew-preflight.json)，未下载，均为零场。先确认有获准的私网隔离环境，再备齐授权专服、LuaCs、锁定 NTCS 与 .NET SDK。[旧 cpuMedA 同窗复算](docs/RA-1.0.0-dev21.md#独立-cpumeda可见的-lua-桥接能解释慢步吗)不支持直接归因 Lua 回调。优先 Linux NTCS 本体散落 R/A/A/R 分段，记录构造器回退原因。四段地图探针会干扰物品分派，医疗用 crew 三段模式单独查证，另以关闭分段的独立窗口测性能；暂不恢复 NTFR。

**[RC3 全优化候选与工坊 dev18 对比](docs/RA-1.0.0-rc3.md)**　`v11541-rc-1000-3` · [完整候选包](release/1.15.41/RuntimeAccelerator-1.0.0-rc3.zip)。实读工坊 dev18，已恢复生成顺序保护，补充 Linux 同步指纹。候选未发布。NTCS 本体优先，下一步验证真实重连、生成同步和散落物品慢步。下列版本为历史记录。


**[dev20 专服对照和 LuaCs 读锁实验](docs/RA-1.0.0-dev20.md)**　`v11541-dev-1000-20` · [实验包](release/1.15.41/RuntimeAccelerator-1.0.0-dev20.zip)。LabLuaReaderFallback 默认关闭。两场 384 步配平，分配下降 3.90%，主线程 CPU 增加 2.77%。[四场分配定位](docs/RA-1.0.0-dev20.md#324-角色逐步分配定位)中两次细分测得怪物选目标占主线程分配 62.57% / 63.15%。[dev20 四组消融](docs/RA-1.0.0-dev20.md#dev20-怪物目标扫描四组消融)同开时分配中位下降 38.00% / 39.63%，第二场平均步间隔及 P99 退步。已验标签及忽略候选顺序，[独立进程复验](docs/RA-1.0.0-dev20.md#dev20-独立进程复验)分配下降约 33%，吞吐两对均退步，保持两项 AI 实验关闭。[安装成本实验](docs/RA-1.0.0-dev20.md#ai-补丁安装成本与局部编译实验)关闭但已安装时吞吐仍低 17.79% / 21.62%，仅实验路径测试 JIT 选项。

[NTCS 本体优先](docs/RA-1.0.0-dev20.md#ntcs-本体收纳与散落交叉对照) 暂缓可选扩展。8192 件、16 AI、零连接，8 场四对 RA 主线程每步分配减少 72–73%。4096 件装箱接近 60 步/秒，散落吞吐不稳定且 P99 增加 35% / 51%。下一步按物理接触规模分层，排查散落慢步，保留 GC 和限流记录。无真人及双 PEP 结论。

**[RC1 发布说明与验证](docs/RA-1.0.0-rc1.md)**　`v11541-rc-1000-1` · [下载候选包](release/1.15.41/RuntimeAccelerator-1.0.0-rc1.zip)。保持混装检查和 45 ms 超时回退。下次先测同舟共济 16/32 人重连 P99 和时间轮实际命中率。

**[dev19 位置时间轮重建](docs/RA-1.0.0-dev19.md)**　`v11541-dev-1000-19` · [测试包](release/1.15.41/RuntimeAccelerator-1.0.0-dev19.zip)。离线结果。下一轮核对实服重建频率、4097 行边界和重连 P99。脚本服信任策略未变。

**[dev18 队列与统计重构](docs/RA-1.0.0-dev18.md)**　`v11541-dev-1000-18` · [测试包](release/1.15.41/RuntimeAccelerator-1.0.0-dev18.zip)。离线验证，未发布。下一步对照 16/32 端服务器总 CPU、Tick 尾延迟和分配，追踪预热超时。

**[dev17 实时位置队列诊断](docs/RA-1.0.0-dev17.md)**　`v11541-dev-1000-17` · [测试包](release/1.15.41/RuntimeAccelerator-1.0.0-dev17.zip)。新增队列长度与未来时间戳联合统计。下一轮用混装服 metrics CSV 核对实际分布及 63/64 条边界，实验仍默认关闭。

**[dev16 混装位置队列实验](docs/RA-1.0.0-dev16.md)**　`v11541-dev-1000-16` · [测试包](release/1.15.41/RuntimeAccelerator-1.0.0-dev16.zip)。实验默认关。下一步在混装专服统计未来时间戳出现率、队列深度和总 Tick，未验证真人收益。

**[Linux 队列分段诊断](docs/RA-1.0.0-dev15.md#linux-混装位置队列分段诊断)**　仅测试工具。两版共 32 次强制超时安全回退。首轮 .41 自然回退未定位。下轮重点拆分旧时间戳组筛选后的队列写入、成员检查与未来时间戳删除，保留关闭校验的对照。
**[dev15 主播模式](docs/RA-1.0.0-dev15.md)**　`v11541-dev-1000-15` · [测试包](release/1.15.41/RuntimeAccelerator-1.0.0-dev15.zip)。本地加载 RA 后联机按 Esc 切换。待实机核验，不保证所有界面匿名。

**[dev14 位置队列诊断](docs/RA-1.0.0-dev14.md)**　`v11541-dev-1000-14` · [测试包](release/1.15.41/RuntimeAccelerator-1.0.0-dev14.zip)　复测建议。优先抓混装实时筛选 scheduled=False 的自然超时及首个 FIFO 差异。保留严格失败，不以诊断重试替代通过。

**发布基线**　从 `research/ra-1.0` 继续研发，`main` 保存已在[工坊](https://steamcommunity.com/sharedfiles/filedetails/?id=3848036735)核验的 dev13。[源码 75a5089](https://github.com/NewBlackovo/mod-optimization/commit/75a50895040e11b292b7dda86d3b0ca64849f6f0) · `v11541-dev-1000-13` · [发布包](release/1.15.41/RuntimeAccelerator-1.0.0-dev13.zip) · [验证说明和限制](docs/RA-1.0.0-dev13.md)。回读的 127 个文件与归档一致。用 `python -I -B tools/check_release_docs.py` 复核发布文档和数据。

**下一轮**　复测 Linux 1.15.40 / .41 的位置队列、临期刷新、混装换局与迟到加入，保留首次失败。默认关闭 LabItemTagScreen、LabItemTargetRules、LabCandidateLocals、LabLiveQueuePass，保留 TrustNetworkWriters=false。对照测试时，除角色数和物品数外，还需核对目标数、接触数和活动刚体数。

## 历次交接记录

**[dev12 Linux 原生消融](docs/RA-1.0.0-dev12.md#linux-原生同局消融)**　运行 `python3 -I -B tools/bench/vanilla324/linux_ai.py`。两轮完成。接续做独立进程 A/D 反序和主线程热点归因。b 的第 118–119 步主要占用 CPU。不要与 Windows c6 合并归因。

**[dev12 · ProjectEP Dev 复测](docs/RA-1.0.0-dev12.md)**　`v11541-dev-1000-12` · [研发包](release/1.15.41/RuntimeAccelerator-1.0.0-dev12.zip)。先核对 Dev、Nightly 标签、资产摘要和运行启动行。更新时分组重测。运行 `python -I -B tools/bench/check_100_dev12.py` 复算。重点追踪 c6 第 63–65 步、驻留峰值、混装中途加入和实服加载顺序，保留较差轮次。禁止用不同步数、不同启用角色数或跨系统结果排名。

**[Nightly 专服复测](docs/RA-324.md#nightly-同机复测--2026-12-23)**　已完成 7777f82、RA dev11、Release 2d3e9ea 单轮，原始数据独立保存。跨轮排名反转，后续需交错重复。未改运行时代码。

**[324 角色原版内容专服对照](docs/RA-324.md)**　1.15.41 + LuaCs 1.0.125，dev11 与 PEP 同机单轮，零连接。先复测前 1000 Tick 的长帧，勿按后期活跃角色不同的全程平均排名。云端隔离专服在 /dev/shm/pep，临时目录可能消失。

**[dev11 混装服队列与物品诊断](docs/RA-1.0.0-dev11.md)**　[测试包](release/1.15.41/RuntimeAccelerator-1.0.0-dev11.zip)。检测到长队列部分出队后重建索引的负优化，候选保留原索引维护。LabLiveQueuePass 默认关闭。优先核对同舟共济实际启用清单和目标专服 16/32 端实测，勿跳过脚本审计。

**[dev10 混装位置队列实验](docs/RA-1.0.0-dev10.md)**　位置筛选提交前重新检查期限。LabLiveQueuePass 默认关闭，未改变脚本信任策略。下一轮先补稀疏到期和完整出队验证。

**[dev9 编译兼容修复](docs/RA-1.0.0-dev9.md)**　[研发包](release/1.15.41/RuntimeAccelerator-1.0.0-dev9.zip)包含 dev8。双端同名特性冲突离线复测通过。

**[dev8 研发记录](docs/RA-1.0.0-dev8.md)**　从 fde91a5 后的 dev8 继续。Linux .40 两项指纹已精确适配，.40/.41 各三组离线检查通过。先用 python3 -I -B tools/bench/check_100_dev8.py 复算，再按报告在完整 Linux 专服采样。不要把内存接收者当成联机用户。

**版本归档**　dev9 已在工坊发布，dev10 至 dev12 的研发成果随 dev13 一起发布。

**接手顺序**　先读[分支与文档流程](docs/DEVELOPMENT.md)，再读[状态记录](PROJECT_STATUS.md)。沿用正式版开发时从远端研发分支建独立工作树。旧混装网络实验保留单独评估，禁止按同名 ZIP 判断版本。

**下一轮**　优先对齐重连处理耗时、驻留内存、容器限额和交换记录。脚本服时间轮、连续流、单条载荷按独立开关比较 16 与 32 协议端，先核对事件字节、顺序、确认和重传，再关闭双算测耗时、分配和长帧。缺少稳定净收益的实验继续隔离。

下文早期版本的其他分支名仅用于追溯历史。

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

**跨轮新证据**　32 人三轮末抽样发现一条从 LuaCs 前置补丁到 Wi-Fi 组件、旧背包与角色的持有链。检查多频道耳机的表是否在 roundEnd 之后再次写入，核对组件移除与卸载顺序。路径和限制见 [dev5 报告](docs/RA-1.0.0-dev5.md)。不要改写第三方表。

**后续复测**先用 `python -I tools/bench/check_100_dev5.py` 校验发布包与数据。Linux 仍需原生进程长局。重连时看同一窗口的 `np_mask`、`np_aux_mask`、`np_w_*_max_ms`、`transfer_*` 与 `cm_*`。分开记录入场拒绝、断线和慢处理踢人。用不同的 `ret_full_gc_index` 比较 `ret_full_used_mb`，保留旧样本类型。只对隔离服采集引用链。不要依靠清空外部对象或强制回收降低数字。

## 1.0.0 dev4 · 专服兼容基线

[dev4 测试包](release/RuntimeAccelerator-1.0.0-dev4.zip) · [实测与边界](docs/RA-1.0.0-dev4.md) · [Linux 模拟](docs/dev4-linux-simulation.md) · [Linux 网络](docs/dev4-linux-network.md) · [合成测试数据](docs/bench-data/ra-100-dev4/) · [复核工具](tools/README.md)

## 1.0.0 dev3 · 开发测试包

从 `research/ra-1.0` 的 `97b81ab` 接续，保留分支与 dev2 的全部功能。公开工坊基线是 `v11540-dev-1000-2`，研发包是 `v11540-dev-1000-3`。不要根据元数据 1.0.0 混用两包。未授权覆盖 main、上传工坊。这里只做无窗口回环专服与离线程序集检查。

1. 先查 [dev3 实测](docs/RA-1.0.0-dev3.md)、[验收计划](docs/RA-1.0.0-dev3-plan.md)、[脱敏样本](docs/bench-data/ra-100-dev3/) 和 [复测方法](tools/README.md)。原始大服 18 轮是 0.5.16 RC4，独立对照为同机 Windows 1.15.40.0 上的 dev2。
2. 实体入口见 [编号、构造与移除](docs/dev3-entities.md)。不要缓存可被前一个 setter 或脚本改写的属性。保留首个空闲 ID、构造、递归入队、回调及同一步完成。
3. [船员与寻路](docs/dev3-crew.md) 保留全局排序、同分裁决和逐角色回调。当前 12 人类 AI 的射击局未复现第 14 轮，继续查敌对 AI 与脚本。查看 [跨轮回收](docs/dev3-retention.md) 时把旧对象存活、分配速率和进程工作集分开。生产代码不强制 GC。
4. 查专服 `rg net` 的位置、时间轮、单载荷、连续流、历史与实时窗口。客户端 F7 显示本地数据。混装不默认授信，继续核对 32 人名单告警、历史进度、丢段重传和在线安装的外部补丁。指标定义与负载见实测报告。
5. [开发包](release/RuntimeAccelerator-1.0.0-dev3.zip) 对应快照 E。运行双端 verify、历史归档校验及打包清单复核。实际开发包以目录中的清单和源码为准。个人日志、游戏程序集、原始存档与配置保留在隔离目录。

最终 E 在 16 / 32 个协议端重载下的模拟与网络合计耗时为 17.72 / 19.05 ms/步。仅切换实体编号、XML 查找、寻路候选三项时，同局模拟耗时的变化中位数为 -2.13% / +0.28%，主线程分配为 -6.70% / -6.69%。对照条件和限制见实测报告。

后续先复现大服第 14 轮的持续角色压力。保持与时间序列对应的任务、敌对生物、脚本和状态效果分项。32 端名单单独超出预算的问题应与实时事件分开处理。长历史试验、重连及混装两种顺序已做，不重复把安装开关当作命中证据。

## 历史记录 · 1.0.0 dev2 · research/ra-1.0

- 当时源码基于 `research/ra-1.0` 的 e9d00c4。[开发提交 `ff5ee66`](https://github.com/NewBlackovo/mod-optimization/commit/ff5ee664cf06b5fb3fbf1585eb5c2da01630b72d)已推送到开发分支，main 保持 `149470b`。[Runtime Accelerator 工坊条目](https://steamcommunity.com/sharedfiles/filedetails/?id=3848036735)已于 2026-12-19 20:49（北京时间）从 0.5.16 RC4 更新至 1.0.0 dev2。Steam 元数据为 1.0.0，具体构建由清单和加载日志中的 `v11540-dev-1000-2` 区分。[公开测试版更新说明](release/Workshop-1.0.0-dev2.txt)随仓库保存。先看[报告](docs/RA-1.0.0-dev2.md)、[逐段数据](docs/bench-data/ra-100-dev2/)、[开关](ReboundGuard/README.zh-CN.md)和[复核工具](tools/README.md)。用户只允许无窗口后台测试，不操作桌面或启动图形客户端。
- 在仓库根目录运行 `python -I tools/bench/check_100_dev2.py` 和 `python -I release/dev_package.py dist`。公开测试包预期 106 个文件、470,399 字节，SHA-256 见报告。两端 verify 脚本自动运行 dev2check。归档中的 Full16、Full32、Loose32、Mod3、ProfileCrew 是中间版，最终数据用 Crew16、Crew32、Dense32、RepeatDense32、TsmDev2 和 LongDev2。OldDense32 和 RepeatOld32 为 dev1。
- Steam 返回 OK，重新下载订阅包后所有 106 个文件均与 Git 版本一致。原条目 ID 3848036735、可见性、标题、简介、封面、标签和 LuaCs 依赖均未变更。旧版备份保存在发布机器的 outputs 目录，文件名为 `RA-Workshop-3848036735-0.5.16-rc4-backup.zip`，内含原订阅的 94 个文件。遇到冲突先按模块回退。需要恢复旧包时先在隔离目录复核，避免同时加载多个副本。
- ItemDispatch 必须保留同一步唤醒、优先级服务和原版密集循环。ItemCreation 的属性写入与类型解析独立退出。RemovalQueue 只排除不可能命中的项。CrewCandidates 逐类处理冲突。绘制只缓存索引和排序，保留不稳定排序的同键结果和阴影优先级。不要以降低画质、延迟物品、跳过事件或放宽冲突检查换取跑分。
- 后续优先查数千次同步构造中仍存在的分配、32 人客户端名单超长警告和多人长局切换。若有授权的独立图形测试环境，再测单人与多人同存档的整帧 P50、P95、P99、1% low 和画面一致性。未测结果不能标作用户可期待的帧率增幅。

## 1.0.0 dev1 · research/ra-1.0

- [GitHub 开发分支 `research/ra-1.0`](https://github.com/NewBlackovo/mod-optimization/tree/research/ra-1.0) 基于 `4f5ca98`。[开发提交 `303d986`](https://github.com/NewBlackovo/mod-optimization/commit/303d986e5e4dc383f0baaf6bfac9b1cfa85fd936) 对应构建 `v11540-dev-1000-1`，沿用 0.5.16 的网络与中途加入策略。本次仅同步开发分支，`main` 保持 `149470b`，工坊保持 0.5.16 RC4。
- 阅读[测试报告](docs/RA-1.0.0.md)、[原始数据](docs/bench-data/ra-100/)、[开关](ReboundGuard/README.zh-CN.md)和[工具说明](tools/README.md)。在仓库根目录运行 `python -I tools/bench/check_100.py` 复算数据，运行 `python -I release/dev_package.py dist` 重建本地包。预期 101 个文件、456,532 字节，SHA-256 见报告。客户端验证只加载 DLL，无需打开游戏窗口或操作桌面。
- 核心入口为 Plugin.Initialize 与客户端 InstallClientPatch。六项各有安装标记和设置，FeatureGate 统一核验与退出。原有 rg 数字顺序保留。不要将材质重用改成跨材质合并或跨帧静态世界坐标，也不要跳过电路虚方法或角色独立判断。
- 16/32 人相邻对照的分配量均有 46/48 组下降，耗时没有改善。后续优先定位独立刚体稀少时的固定开销，增加大量活跃船员和多供电组件的真实战役场景。检查 32 人客户端列表超长警告、混合 MOD 重连和长局切换。图形实测需等用户允许显示客户端或提供独立测试环境。

## 0.5.16 RC4 · 2026-12-18

北京时间 19:59 已更新[现有公开工坊条目](https://steamcommunity.com/sharedfiles/filedetails/?id=3848036735)。Steam 返回 OK，版本元数据为 0.5.16，订阅回下载 94 个文件全部与 RC4 验证包逐一匹配。游戏启动后再核对加载日志。

- 开发分支 research/network-0516，从 8612eff 分出。模组源码 946886d，构建 v11540-rc-0516-4，工坊条目 3848036735。main 保持独立。0.5.15 dev5 已在本轮开发前发布，旧交接为当时状态。
- [结果与限制](docs/RA-0.5.16.md) · [原始记录](docs/bench-data/ra-0516/) · [回退开关](ReboundGuard/README.zh-CN.md)。用 python -I tools/bench/check_0516.py 复核。输出中 RC2 的一次位置差异是历史失败样本。最终 RC4 双算无差异。
- 运行 python -I release/dev_package.py dist 生成 RuntimeAccelerator-0.5.16-rc4.zip，94 个文件，SHA-256 为 1f1d573a6d7368f83134226303d2e734cd423108f17068a39bdc18ea6c4b0117。Steam 发布只更新内容、版本及更新说明。
- 后续复测 RC4 整包的多轮突发和稳定窗口，关注稳定阶段约 0.20 ms 的增量，核查跨艇、重连、实际脚本包与长战役。保留未能证明连续尾段时的准入保护，不能跳过确认或修改历史清理水位。


## 历史交接 0.5.15 dev5

- [历史开发提交](https://github.com/NewBlackovo/mod-optimization/tree/8612eff8ca600fefb32d368ac3bef352ddedab7e) `research/network-0515` 从 0.5.14 的 `1189e72` 分出。模组源码对应 `637c0f1`，实测数据与复算工具对应 `cb6cf50`。本分支包含开发成果、实测记录和交接文档。未合并 main，未发布工坊。
- Windows 1.15.40.0，LuaCs 1.0.125，构建标识 `v11540-dev-0515-5`。运行 `python -I release/dev_package.py dist` 生成 `RuntimeAccelerator-0.5.15-dev5.zip`，含清单共 93 个文件，SHA-256 为 `45bba531a436a6d5c9b5a07d0c0a2ac7a741d8b2153ba7cb4d237726f6ae9088`。
- 旧档案分支已归档，原提交 `0d205cc`。请从本仓库查看[离线档案与指标清单](docs/benchmark-archive/README.md)。
- [本轮报告](docs/RA-0.5.15.md) 和 [数据字典](docs/bench-data/ra-0515/) 标明各次构建。New15Mix 是早期 dev4，最终同局看 Final15Mix，独立开服看 Dev15Mix、Old15Mix 和 Repeat15Mix。运行 `python -I tools/bench/check_0515.py` 核对，再用 `python -I tools/bench/atlas.py` 重建档案。
- 先复现 New15Loose32 的首个合格慢窗。该窗 438 次回退，事件记录装入 70,640 次。分别记录调度的保护期限、观察者变化、外部写入与队列长度。轮换旧包和新包，控制模拟负载。对混合生成和移除事件测分段写入、动态字段复核及未命中成本，不能用相同移除列表的微测替代。
- 两项位置功能应联合使用，单开时间轮在 16 端混合测试明显变慢。混装先检查包范围和 Harmony 冲突，不要默认启用 TrustNetworkWriters。待补真实移动、跨艇、库存、重连和长局。回退新路径可设 ScheduleItemPositions=false、ShareEventStream=false 并重启。保留旧有 ACK 和事件顺序。

## 旧交接 · 0.5.14 dev2

| 核对项 | 当前值 |
| --- | --- |
| GitHub 开发分支 | `research/network-0514`，从 0.5.13 交接提交 `c677e11` 分出，开发包源码 `881f70c`，实测数据归档 `aa09d4c` |
| 构建 | Windows 1.15.40.0、LuaCs 1.0.125，`v11540-dev-0514-2` |
| 模组压缩包 | `RuntimeAccelerator-0.5.14-dev2.zip`，含清单 91 个文件 |
| SHA-256 | `0ba3f6c48b9a870a89e83e99c32d97745fcac68e4a61e5a46fb7f06757cf8b89` |
| 状态 | 开发分支包含源码、实测数据和交接记录。未合并 main，未动工坊和玩家安装 |

[实测报告](docs/RA-0.5.14.md) · [脱敏数据](docs/bench-data/ra-0514/) · [源包验收与复测](tools/README.md)

```powershell
git status -sb
git log -3 --oneline
python -I tools/bench/check_0514.py
python -I tools/bench/network_report.py report.html
python -I release/dev_package.py dist
```

**代码入口**　PositionBatch.TryBatch 通过条件检查后转入 RecipientIndex。索引按 GameServer.Update 限定生命期，按引用核对时间戳行号，按原顺序列举候选。LiveWriter 在 NetEntityEventManager.Write 内的临时消息创建点接管已验证的普通生成与移除事件。配置项与还原办法见 [包内说明](ReboundGuard/README.zh-CN.md)。旧版批处理保留作为回退，旧提前退出和未记录实验默认关闭。

**读数**　独立开局的 avg_net_ms 包括空发送帧，交替样本只含有物品同步的更新。32 端旧路径存在一次 770.97 毫秒尖峰，优先读中位数和逐区块剔除结果。两轮 0.5.13 的模拟耗时本身相差约一倍，独立均值只能说明当次运行的差异。双算覆盖了 Check14a 和 Check14b，计时另开专服。

**后续优先级**

1. 在真实混装、移动潜艇和跨艇观察者中启用短时双算，覆盖换局、同时上下船、替换库存和第三方写包器。复核同一发包阶段直接写字段和移动物品的情况。记录双端到达、事件内容和断线原因。
2. 追踪 32 人原生玩家列表超包，单独验证拆分及互操作性。与实体事件容量预判分开处理。加入时已超过 65,535 条历史的限制仍在。
3. 位置路径保留字典逐人扫描。优先验证安全的时间戳变更追踪，覆盖同键覆盖、删除、ID 重用、未来时间和第三方更改。写包路径优先采集未命中事件类型，只扩展已证明无接收者差异和副作用的类型。
4. 专门跟踪 GC 暂停与分配量、长局前后 CPU 频率和单帧异常。当前同局区间不能代表不同机器与真实战役之间的波动。

## 0.5.13 dev3 历史交接

| 项目 | 核对值 |
| --- | --- |
| 开发分支 | `research/network-0513`，从 `research/long-session-0512` 的 `06d0a1e` 接续 |
| 模组源码 | `ec226ad`，构建标识 `v11540-dev-0513-3`。后续文档提交会让分支头前移 |
| 目标 | Windows 1.15.40.0，LuaCs 1.0.125，.NET SDK 8.0.426 |
| 本地包 | `RuntimeAccelerator-0.5.13-dev3.zip`，89 个文件，含清单 |
| 包 SHA-256 | `da1a028919f835b2d6bacc098b4ef6229f52cb83dd9a399e0c91bdf66dbdc69d` |
| 交付范围 | 仅开发分支。主分支基点 `149470b`，未向工坊发布，未修改玩家安装 |

### 接手后先核对

```powershell
git status -sb
git log -1 --oneline
git ls-remote origin refs/heads/main refs/heads/research/network-0513
python -I tools/bench/check_0513.py
python -I release/dev_package.py dist
Get-FileHash dist/RuntimeAccelerator-0.5.13-dev3.zip -Algorithm SHA256
```

[网络报告](docs/RA-0.5.13.md) 和 [样本目录](docs/bench-data/ra-0513/) 列出了每个测试对应的构建和取样范围。源码未变时可用上述命令核对清单。更换 SDK 或 Python 压缩库时也要核对包内文件散列。

### 代码入口与回退

- [HistoryWriter.cs](ReboundGuard/CSharp/Server/HistoryWriter.cs) 和 [EventSelection.cs](ReboundGuard/CSharp/Server/EventSelection.cs) 在已核验的历史写包调用中复用快照。检查 `historyWriter=True` 和追赶期间增长的 `views`。外部序列化补丁、未匹配指纹和短尾沿用完整列表。普通实时事件仍走原路径。单独关闭本轮写包优化用 `StreamHistoryWrites=false`，保留 RC1 的长历史调度。
- [PositionBatch.cs](ReboundGuard/CSharp/Server/PositionBatch.cs) 每位接收者仍遍历物品。检查 `batch=True`、`batch_clients` 和 `batch_visited`。若未安装，核对旧实验 `LabPositionEarlyOut`、队列优化、间隔捷径及外部补丁。用 `BatchItemPositions=false` 单独回退。
- 修改目标进程旁的 `ReboundGuardSettings.txt` 后重启。全量监测见 [包内说明](ReboundGuard/README.zh-CN.md)。性能组只设 `DetailedDiagnostics=true`。双算组另设 `VerifyBatchItemPositions=true`，需同时报告 `batch_checked` 和 `batch_mismatches`。本轮计时组的双算次数为零。

### 复测优先级

1. **补 dev3 整段追赶。** 37.031 → 32.968 秒来自 RC1 与 dev2。dev3 增加外部写包补丁即时检查，完成了离线验证。用 [复测命令](tools/README.md) 的 LongFinalEdge 补齐整段证据。核对丢第 3 段、连续确认追齐、首个实时编号及后续实时进度。客户端 DLL 本轮仅覆盖三份新增记录，下一次需包含 LongNewEdge。
2. **补 16 人与独立双算。** Pair16 只留有入局进度，重新采满 640 次并核对每组顺序、访问量、P99 和断线。8 人 PairFire 是已完成的 dev3 同局对照。PosBaseA 与 PosNewA 分两局进行，不能直接把 60.9% 作为位置批处理的净收益。
3. **确认线上适用范围。** 实际战役用同一存档重复换图、迟加入和位置同步，记录插件清单与 Harmony 补丁来源。持续丢包、不同 RTT、图形客户端和 Linux 尚未验收。加入前计数已超过 65,535 时仍会截断，需单独研究协议表达。不得伪造 ACK 或改变超时与清理规则。
4. **后续优化。** 优先量化实时事件按玩家重复序列化的成本，以及每位接收者扫描全部物品的成本。复用数据前先证明接收者可见性、回调副作用和状态更新顺序不变。

## 0.5.12 历史记录

上一轮接续 `NewBlackovo/mod-optimization` 的 `research/long-session-0512`。主线基点 `149470b`，本机 0.5.11 回收点 `945487f`，dev3 模组源码 `1bf8b00`，专服半区实测与工具 `c4d74e8`。dev4 模组源码 `e431164`。交接文档会使分支头前移，接力时用 `git status -sb`、`git log -1` 和 `git ls-remote origin refs/heads/main refs/heads/research/long-session-0512` 核对本地与远端。原始用户交接书、存档与玩家日志留在仓库外。

上一版为 0.5.12 RC1，模组源码 `07dda86`，标识 `v11540-rc-0512-1`。运行 `python -I release/dev_package.py dist`，预期 Windows 本轮 RuntimeAccelerator-0.5.12-rc1.zip 的 SHA-256 为 `7d9410462ff1d072bf69f9c037f213f0e7c7df64f5548682c2510c8db7844cb7`。另核对包内清单 86 项。工坊、主分支和真实玩家配置未改。

### RC1 验收

- 先读 [长历史实测](docs/long-history-0512.md)，运行 `python -I tools/bench/long_history_check.py`。dev4 复现 ACK 0，dev5 验证丢段、两端并发与追赶中越界，RC1 已从解压包单独重测，无需打开 LabPendingPrefix。客户端 DLL 按四路 6,930 条身份与编号记录检查，实体内容替换为空。保留原生确认、超时和清理行为。
- [原始大服第 10、14 轮](docs/round-spikes-10-14.md) 的卡顿集中在地图高分配窗，但不同慢步归属不同。新增服务端按步诊断，Churn1 显示批量创建占主要耗时，也存在队列高耗时而物品构造用时很少的情况。

### 前期结果

- [状态](PROJECT_STATUS.md) 和 [数据、限制与原始路径](docs/RA-0.5.12.md) 记录实测。双端编译、服务端故障注入、事件差分、原生 DLL 客户端回放、协议重入和专服位置配对已执行。模块 0.5.11 审查见 [兼容性](docs/compatibility-0511.md)。避免把早期故障注入中的 34 个目标与最终增加 SetData 后的 35 个目标混用。
- 核心结果是实际复现关闭历史游标时卡在 ACK 238，开启时同类延迟负载完成。该能力沿用原有代码。另行修复已有事件 SetData 变更后的索引漏查。未更改全局编号规则、服务器超时、模拟与默认画质。
- [旧服复算](docs/server-session-0510.md) 聚焦地图实体短时高分配、少数物理和网络长尾、换图收尾。旧服记录没有覆盖实测半区风险。按窗位置对照存在负载混杂，后加同局相邻更新配对。事件清理局部提速未形成稳定整服结论。
- 当前可复算命令见 [工具](tools/README.md)。先运行 `python -I tools/bench/check_0512.py` 对照已提交样本。后续可执行专服复测，关闭游标组按观察者停滞判失败。保留失败证据。

### 0.5.12 当时的后续方向

1. **区分已有入场与新入场。** 不再重复 32,768 半区的基础复现。加入前计数超过 65,535 时原生字段截断，仍未解决。优先确定能否用完整同步协议表达，不能用伪造确认、强清或拒绝入局作为通过依据。已有实现下一步需测持续随机丢包、实际载荷、不同 RTT 和多次换图。
2. **捕获慢步。** 原大服复测优先收集 ItemLifecycle 同步分解。若高耗时集中在队列但构造与删除占比低，细分生成回调与网络事件创建。536 窗的网络尖峰单列。记录每个入口实际 owner 和重复调用关系。
3. **原大服位置路径有 97.32% 继续计算。** 本轮已用独立 RGStress 探针完成射弹环境分类，dev4 只优化缺少时间戳且原始返回正无穷的判断。下一步核对真实大服分类，比较未安装实验补丁的对照，重点调查网络 P99 和实战敌我同屏情况。保留可回退且默认关闭的实验。
4. **双端实战。** 使用相同战役存档在隔离服重复入站、管理界面和离站，对照 LuaCs、RA、PF、RA+PF。记录游戏、包版本和 Harmony 实际 owner。标注玩家本地、观察者和服务端的时间点，核对库存、伤害、身体、关节与显示偏移。现有客户端验证仅加载真实程序集，没有真人图形联机或玩家反馈的因果闭环。
