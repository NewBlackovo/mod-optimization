# Runtime Accelerator 1.0.0 dev21 · 大服与长局

构建号 `v11541-dev-1000-21`。实验版沿用 RC3 预设，生成顺序保护回退时新增原因标记，不放宽检查。专服用 `rg net` 或 `rg network` 查看六条网络路径。输入 `rg text` 输出完整状态。客户端 F7 的完整页显示本机命中，专服数据由服务端单独读取，无需额外同步协议。

## RC3 全优化预设

新安装时默认开启与兼容检查相容的优化。沿用工坊 dev18 的物品生成同步顺序修复。构建号以启动日志为准。不要并装旧版本。服务器与客户端需要各自启用 LuaCs 才能使用对应功能。已有设置文件会覆盖默认值。

- AI 候选、物品目标规则和标签预筛、LuaCs 读锁独立回退、过期事件前缀、混装实时队列筛选及位置捷径默认开启。指纹、第三方补丁、负载与平台检查保留，开关开启不保证命中。
- 少于四个逻辑处理器且未开启详细分析时，跳过无法并行的两处物理补丁安装，仍执行原生物理。两个拆分选项仅供消融，总开关已覆盖。
- 开启客户端晚到历史保护和服务端停滞加入隔离。后者满足保护条件时可能断开阻塞同步的非房主连接。首次部署先在私有房验证加入、重连及换图。发生问题时回退，切勿在巡回中热替换。
- 未打开无条件信任网络写入、删减弹道特效、强制 GC、深度抓取与影子校验。主播模式由本机用户按 Esc 选择。
- 要恢复工坊 dev18 的相关开关，将以下内容合入进程目录的 ReboundGuardSettings.txt 并完整重启。仅恢复设置。若要恢复全部行为，停服后换回原工坊版本。

```text
LabLuaReaderFallback=false
LabSkipIneligibleConstraintHooks=false
LabCandidateLocals=false
LabItemTargetRules=false
LabItemTagScreen=false
LabPendingPrefix=false
GuardLateHistory=false
GuardStalledJoin=false
LabLiveQueuePass=false
LabPositionEarlyOut=false
LabPositionUnrecorded=false
```

## 历史版本说明（以下默认值仅指对应旧版，RC3 以上表为准）

- dev20 增加实验开关 LabLuaReaderFallback，默认关闭。启用后重启。若 LuaCs 事件指纹不匹配，仅在读写锁独立校验通过时尝试优化读锁。
- RC1 对全部 16 位实体编号按需清理位置调度记录，修复主播模式重复登记文本控件的问题。
- dev19 优化位置时间轮重建。只在同次重建中复用已清零的时间戳数组，保留原有混装检查和回退。
- dev18 分离面板统计与 CSV 输出，减少队列索引扩容和唯一元素出队查找。实验开关与联机协议不变。
- dev17 在服务端诊断 CSV 中按入队前长度统计实时筛选次数和含未来时间戳的次数，实验开关仍默认关闭。
- dev16 扩展混装位置队列实验。遇到未来时间戳时保留原版清理顺序。LabLiveQueuePass 仍默认关闭。
- dev15 联机按 Esc，右侧按钮开启主播模式。只改本机显示，输入框、语音、系统通知、管理和其他 MOD 界面可能暴露身份或原文。
- dev14 补记位置时间轮建表后、首次取用前过期导致的回退，计入 ri_late。保留原有同步与超时检查。
- dev13 恢复 Linux 1.15.40.0 专服的一种组件查找方法识别。沿用现有设置、第三方组件加载器优先权与类型顺序检查。没有放宽混装脚本和网络写入的信任边界。
- 1.15.41.0 专服可同时开启 `LabItemTargetRules=true` 和 `LabItemTagScreen=true` 后重启，实验性排除确定不匹配的物品标签。动态标签逐次重读，可能命中的规则仍走 HasTag。跟踪 `ai_tag_screen_queries_total`、`ai_tag_screen_rejected_total` 和 `ai_tag_screen_checked_total`。两个开关默认均关闭，短规则或标签密集场景可能出现额外开销。遇到自定义标签插件问题，关闭这两项后重启。

- dev12 为 1.15.41 专服增加两项独立的敌对 AI 实验，默认均关闭。在隔离服的 ReboundGuardSettings.txt 分行设置 `LabCandidateLocals=true` 和 `LabItemTargetRules=true`，重启生效。前者减少逐个目标创建的临时对象，后者以原顺序读取物品规则。保留每次目标判断、标签检查和感知距离。查看日志中的 AI candidate locals、AI item rules，以及 CSV 累计调用计数 ai_capture_scans_total、ai_item_scans_total。计数只代表进入对应路径。发生冲突时可单独设回 false 并重启。
- dev11 将 LabLiveQueuePass 实验扩展至长队列。仍默认关闭，不信任跨帧脚本写入，不改变发送预算或同步频率。采样表新增物品调度入口、采样避让、小列表、高活跃度和兼容性回退计数。
- dev10 在写入位置队列前重新检查筛选期限。混装服短队列实验 LabLiveQueuePass 默认关闭，保留脚本包审计和原始时间戳。
- dev9 修复前置 C# 模组与 MonoMod.Utils 同名特性引发的 RA 编译错误 CS0433。保留原有访问目标。其他模组之间的冲突仍需各自处理。请完整替换旧包并重启。
- dev8 新增对 Linux 1.15.40.0 两个方法变体的精确识别，恢复匹配目标的战役清单缓存与实时事件写入。未匹配或存在冲突时维持回退。
- dev8 研发版在服务端网络峰值中区分历史追赶与实时写包，记录同帧 GC 暂停增量、解压最大值与结束时间。关闭 MeasureNetworkPeaks 后重启可停用。未验证整服加速。
- dev7 支持 1.15.40.0 和 1.15.41.0。后续 1.15 系列热修复按功能检查方法指纹、指令结构和其他 MOD 补丁。依赖变化时仅相关路径交还原版。安装后请完整重启。
- dev6 默认在每个巡回开局采样 3 秒，全服收到同一行，例如 `CPU 单核 17%  内存 4%`。CPU 为专服模拟主线程占一个逻辑核的时间比例，内存为专服进程驻留内存占运行时可用内存上限的比例。两个值均由专服计算。启用 dev6 或更新的客户端时另有 5 秒原版静音滚动字幕，其他客户端可在原版聊天栏查看。专服在 ReboundGuardSettings.txt 中写入 `RoundLoadBroadcast=false` 并重启可关闭全服广播，客户端同项控制本地字幕。
- 状态包含配置关闭、安装受阻、已安装等待负载、实际生效、部分回退、验证失败停用。分母是该路径的适用机会。首窗前看当前累计值，此后看最近完整 10 秒和本次启动累计。少量回退可能来自索引预热、独立过滤条件或不支持的物品。详情见 `ReboundGuardReports` 的日志与 `effect_*` 列。
- dev5 在 1.15.40.0 的 Lidgren 专服上检查局内名单大小。装得下时沿用原包，超出预算时用游戏自带的可靠消息发送该接收者的完整名单。客户端无需安装新协议。输入 `rg net` 查看 `roster` 行，`totalSent` 是独立发送次数，`totalInline` 是随原包发送次数，`largestEnvelope` 是原生封装后峰值字节数。原生压缩和分片保持开启。
- 新增三个独立设置 `RouteLargeRosters`、`SingleTransferRead`、`ReuseCampaignMetadata`，默认开启。依次用于大名单、发送文件时跳过成功后的重复读取，以及战役设置清单校验后复用。仅在对应位置发生冲突时保留该处原有逻辑。无需改旧配置。要单独排查时将对应项设为 `false` 并重启。
- 跨轮释放物品匹配、事件快照、名单和存档清单缓存。观察 `ret_full_gc_index` 变化后的 `ret_full_used_mb`，与进程工作集分开看。重连卡顿时请保留对应的服务端 CSV 和日志，`np_w_*_max_ms` 反映整段时间内的单次调用峰值。
- dev4 增加 Linux 1.15.40.0 专服方法校验，恢复已核对的模拟和长历史网络路径。不同代码、不同指令布局、其他 MOD 冲突仍由各自的兼容检查处理。T.S.M 等前置组件加载器保留优先权。对 LuaCs 混合类型表逐次核对命中前的类型顺序，自定义类型仍由原加载器处理。沿用 dev3 配置，无需改动存档或玩家协议。
- 服务端默认在每个诊断窗口（默认 10 秒）记录耗时最高一次网络更新的分项。查 CSV 的 `np_ms`、`np_mask`、`np_over50` 和 `np_*_ms`。父子耗时包含彼此，不能相加。缺少的分项为 -1。可在 ReboundGuardSettings.txt 中设置 `MeasureNetworkPeaks=false` 并重启关闭。不会改变踢人规则。
- dev3 起默认开启 `IndexEntityIds`、`IndexPathFrontier`、`ClassifyLiveRecipients`、`ShareVerifiedRemovals` 和 `ReuseSpawnFields`。实时 XML 属性查询要求 `AccelerateItemCreation` 和 `IndexItemAttributes` 同时开启，默认均开启。混装服的实时长事件窗口保留原生起点搜索，按当前顺序逐项核对事件对象，重复范围可共享快照。CSV 的 ev_verified_views 与 ev_reused_views 分别统计核验路径使用次数与实际复用次数。混装服保留 `TrustNetworkWriters=false`，无法证明时间戳稳定时读取当前发送表。
- 跨轮收尾只释放本 MOD 缓存。内存观测用 `DetailedDiagnostics=true`。诊断局可设置 `DetailedProfiling=true`，按需开启 `ProfileItemLifecycle`、`ProfileCharacterUpdates` 或 `ProfileNetworkUpdates`。深度探针与网络双算默认关闭。

只启用一份 Runtime Accelerator，避免同时加载本地版与工坊版。客户端起效需要本地安装并启用 LuaCs 的 C# 支持。专服安装后只能加速服务端工作。

更新后请完全重启游戏和专服，建议先备份战役和配置。RC1 使用游戏程序集离线验证，专服回环数据来自历史版本。实际帧率与长时间混装战役尚未验证。集中生成数千件物品时仍可能卡顿。非 Lidgren 连接、版本或补丁冲突及其他超长消息仍可能出现原版警告。

按 F7 或用 F3 输入 rg 查看安装状态。客户端前台、未暂停的对局会显示游戏提供的近 10 帧平均 FPS。它是实时参考值，不能代替长时间帧率对比。完整单人模拟统计需在游戏程序旁的 ReboundGuardSettings.txt 写入 DetailedProfiling=true 并重启，详细采样会增加开销。

| 开关 | 作用范围 |
| --- | --- |
| CacheMapGeometry | 客户端重复贴图切片、结构专用绘制层筛选和破损层排序 |
| CacheLightGeometry | 客户端光线段和固定视点阴影 |
| ShareTargetPlans | 两端的不可变标签过滤条件 |
| IndexPowerDispatch | 两端的三处供电组件遍历 |
| BatchFreeIslands | 两端连续无约束动态刚体的 SIMD 积分 |
| ShareCrewCandidates | 两端共享同艇物品、舱室、缺口、路点和结构候选。船员独立决策 |
| ScheduleActiveItems | 休眠物品密集时按原顺序检查实时状态，活跃物品多时保留原版循环 |
| IndexRemovalQueue | 批量移除时给队列查重加索引，出队和事件时序不变 |
| AccelerateItemCreation | 优化原生组件匹配与物品属性初始化，保留构造函数、属性写入和自定义默认值 |
| ReuseBatchOrder | 客户端仅在整批排序键相同时复用原版排列 |
| CompactShadowLights | 客户端批量剔除超出当前阴影设置上限的光源，不改变画质设置 |

表内项目默认启用。出现异常时可用 rg set CacheMapGeometry off 等命令单独停用，或在设置文件单独一行写 CacheMapGeometry=false。恢复时用 on 或 true。老版密集阴影复制由 LabShadowBatches 与 ReduceRenderAllocations 控制。检查到冲突后当前加载周期内停用相应路径，移除冲突后重新加载。profile=baseline 需重启，同时检查文件中是否单独开启了某项。

同一开关下的不同入口可独立回退。混装时如需定位具体情况，可在日志中查找 crew GetItems、live item dispatch、component types、item property defaults、removal queue、structure-only passes、sprite batch order、shadow light selection。installed 表示补丁已挂接，具体场景仍可能走原版。native 或 returning to native 表示对应入口已回退。无法保证所有 MOD 组合兼容。

## 安装与联机

目标为潜渊症 1.15.40.0 或 1.15.41.0、LuaCsForBarotrauma 1.0.125。包内服务端与客户端源码由 LuaCs 在启动时编译。请先备份配置，在隔离副本验证。

1. 更换版本后完全重启游戏与专服。手动安装时才将含 filelist.xml 的整个目录放进 LocalMods。按 LuaCs 要求允许 C#，只启用一份 RA。避免同时加载旧版本、工坊副本或测试包。
2. 核对启动日志中的 `v11541-dev-1000-12`。原版默认配置下，已核验的专服自动启用长历史修复。沿用旧设置时检查是否有 `profile=baseline`、`LabHistoryCursor=false` 或 `LabLongHistory=false`。
3. 若需追踪中途加入，在专服程序旁的 ReboundGuardSettings.txt 中单独写入 `DetailedDiagnostics=true` 并重启。检查 ReboundGuardReports 日志的 NetworkIntegrity。应看到 `cursor=True` 和 `longHistory=True`。追赶期间看 sweeps、passes 和 nativeProgress，再核对相同 frozen、firstLive 对应的 mid=False 与实时 ack 持续前进。计数单独增长不代表玩家已同步成功。
4. 撤销本次长历史变更可写入 `LabLongHistory=false` 并重启。完整回退需停服、禁用本包并恢复原版本与配置备份。

## 0.5.16 网络修复

- 多人位置同步从真实待发队列中排除已经排队的物品。队列、观察者或版本不符时重查，保护时间到期后重新计算候选。详细日志中 pq_skipped 是跳过的重复候选，ri_expired 是重新计算次数。
- 大批量实时事件按列表版本共享只读快照，逐人保留原版确认、重发、容量判断和发送顺序。单条事件直接走已有编码器。ev_views 和 ev_saved 分别记录快照范围使用次数与净少复制的引用数，es_single 表示绕过合包的单条尝试。
- 额外的纯数据包通过目录检查后可使用新路径。带 Lua、C#、插件、未知文件或目录不可读的包继续走兼容路径。查看 network scope 日志。请不要强开 TrustNetworkWriters。
- 已核验专服默认开启 GuardHistoryCapacity。中途加入时如历史超过 65,535 条，只有能与实时队列结尾逐条对应的连续部分才交给实时通道。无法证明时，普通中途加入者会收到下一局再加入的提示。房主和已在局内的玩家不受此准入检查影响。检查 history admission guard installed。不会清空历史、伪造确认或延长超时。
- 保留 32,769 至 65,535 条历史的原有追赶修复。单独关闭准入保护可设 GuardHistoryCapacity=false 并重启，但可能重新出现历史计数截断。ShareEventStream=false 可关闭实时快照与合包，ScheduleItemPositions=false 可关闭时间轮和待发掩码。未覆盖公网混装长战役。请保留原版和存档备份。

## 0.5.15 多人同步与实时事件

- ScheduleItemPositions 和 DistanceDeadlineMasks 控制服务端时间轮与近、中、远三档掩码，依赖 0.5.14 的批处理、位置队列与接收者索引。在支持 Vector256 的机器上，按 8 名玩家一组检查实际距离。按原版实际写入的时间戳登记，到期后原版间隔仍做最终复查。切换玩家、时间异常或检测到外部更改时重新建立索引或回退。
- ShareEventStream 和 AssembleEventRanges 控制同一次网络更新的事件记录共享与连续区间装配，依赖 TemplateSpawnEvents。只对支持的散落物品和移除事件启用。实时流保留原版容量上限、首项例外、事件顺序和逐玩家确认。
- 脚本包默认使用兼容路径。包名和目录无法保证第三方代码的写入行为，不要在未检查网络改写的环境中打开 TrustNetworkWriters。直接原位覆盖同键时间戳、反射或脚本直接改写数据可能绕过检查。
- 在专服程序旁的 ReboundGuardSettings.txt 中每行一项，写入 ScheduleItemPositions=false 和 ShareEventStream=false 后重启，可回退两条新路径。开启 DetailedDiagnostics=true 查看 pw_passes、pw_boot、pw_partial、ri_stamps、es_hits、es_records、es_direct。校验仍用 VerifyBatchItemPositions 和 VerifyNetworkWrites，检查 ri_checked、es_checked、ri_mismatch、es_mismatch，校验期间不可用来比较性能。
- Windows 1.15.40.0 与 1.15.41.0 开发包，建议先在副本中做多人测试。尚未完成公网、真实战役或大型混装服长期验收。

## 0.5.14 多人同步与实时事件

- 服务端默认开启 IndexPositionRecipients 和 UseSubmarineCells。在至少 4 名常规接收者、至少 512 件物品的局中，按每次专服更新构建有序候选集。时间戳仍按人读取，已排队的项目保留原顺序。32 人以上或条件不满足时沿用原路径。
- TemplateSpawnEvents 和 PlanEventLengths 默认开启。普通散落物生成与移除事件可复用编码并预判原版容量。角色、插件载荷、背包、身份卡、无线电、名牌、特殊标签等走原写包。中途加入历史写包由 0.5.13 路径单独处理。
- 专服程序旁的 ReboundGuardSettings.txt 每行一个设置，修改后重启。回退本版网络优化可同时写入 IndexPositionRecipients=false、TemplateSpawnEvents=false、PlanEventLengths=false。单独关闭 UseSubmarineCells 只撤销距离筛选。
- 诊断时使用 DetailedDiagnostics=true。ri_clients、ri_visits、ri_pending 和 lw_shared、lw_overflow 记录处理量。短时校验可另开 VerifyBatchItemPositions=true 和 VerifyNetworkWrites=true，检查 ri_checked、lw_checked 与各自的 mismatch。校验会重复计算，正式计时请关闭。计数为零时不能据此判断正确性。
- 尚未验证大规模混装、异地真人和长战役。需要反馈时请附版本、模组清单、场景、人数及脱敏后的性能记录。

## 0.5.13 专服网络

- 匹配指纹时，长历史写包默认启用 `StreamHistoryWrites=true`。要求 LabHistoryCursor 和 LabEventCopy 均启用。NetworkIntegrity 中 historyWriter=True 表示安装成功，views 和 snapshotRefs 分别表示已使用的窗口与快照复制的引用数。仅覆盖中途加入，实时事件见上节。
- 多人位置同步默认启用 `BatchItemPositions=true`。每个接收者按原顺序扫描物品，复用时间下界与时间戳查询。依赖 OptimizePositionQueue 和 ShortcutPositionIntervals，旧版 LabPositionEarlyOut 会阻止安装。检查 position interval shortcut 的 batch=True 和 batch_clients。可短时设置 VerifyBatchItemPositions=true 校验跳过决策，检查 mismatches，计时对比时关闭。
- 如需逐项回退，将对应新开关设为 false 后重启。当前版本未改变发送频率、事件序号、确认、重传策略、模拟与画质。两项默认仅用于通过指纹和补丁检查的 1.15.40.0 专服。

## 可选诊断

配置文件放在要测的 DedicatedServer.exe 或 Barotrauma.exe 旁，每行一个键值，修改后重启。短时全量记录可启用下列项目，保留已有其他配置并合并重复键。

```ini
Diagnostics=true
SaveDiagnostics=true
DetailedDiagnostics=true
DetailedProfiling=true
NetworkIntegrity=true
ProfileItemLifecycle=true
ProfileClientDraws=true
OutpostDiagnostics=true
OutpostDetailedDiagnostics=true
OutpostLuaSignalDiagnostics=true
CaptureProfiler=true
TraceCalls=true
TraceItems=true
TraceItemPrefab=
```

在控制台执行 `rg capture start 30`，结束后执行 `rg capture last`，专服另可执行 `rg network`。报告位于 ReboundGuardReports。逐调用和绘制追踪代价高，用完恢复原配置。Verify 系列属于额外双算校验。

专服短时打开 `DetailedProfiling=true` 和 `ProfileItemLifecycle=true`，每项单独一行，重启后观察 ItemLifecycle。三列依次为调用数、毫秒与当前线程分配字节。队列和构造等耗时嵌套，不要相加。完成诊断后关闭两项并重启。默认不安装这组计时钩子。

过期清理 LabPendingPrefix、位置提前跳过 LabPositionEarlyOut、无记录捷径 LabPositionUnrecorded 和客户端 GuardLateHistory 仍为独立实验，默认关闭。勿对未核验的第三方版本强行应用 Optional 补丁。分享诊断前请清除玩家信息及本机路径。

# 深渊不卡 | Rebound Guard 0.4.17

## 0.4.17 历史说明
- 默认轻量诊断覆盖模拟步分位数、分配、GC、网络和本地位置纠正。游戏根目录的 `ReboundGuardSettings.txt` 支持 `DetailedDiagnostics=true` 启用完整诊断，或设 `Diagnostics=false` 停用诊断，修改后重启。
- 主动 GC 独立配置，`GcPacingMegabytes=0` 为默认值。两项画质取舍默认关闭，已明确保存的设置继续生效。
- 使用 Barotrauma 1.15.34.1 和 LuaCs 1.0.122 验证。LuaCs 方法指纹变化时保留原逻辑并报告原因。ProjectEP 兼容判断只覆盖已知目标数组，采用新布局的 Nightly 显示“未知”。
- 客户端验证覆盖 Linux 真实程序集上的离线补丁安装和针对性测试。客户端帧率和真人联机回弹尚待图形实机对照。

以下为历史发布记录。

## 0.4.11：物品多、人多、网络差的服务器
- **位置同步间隔捷径**（服务端）：服务器每秒 20 次、对每个玩家逐件检查物品要不要同步位置。静止且还没到发送间隔的物品，结果必然是跳过，现在不再为它们计算到玩家的距离。验证模式下约 2,800 万次比对，0 次不一致。实测一万一千刚体 + 8 名玩家：模拟速度从 0.89（0.80~0.99 波动）稳定到 0.97，每帧网络耗时 −13%。
- **属性事件列表缓存**（服务端和客户端）：有玩家卡住、网络差，确认不了事件时，服务器会反复重发；原版每重发一次，每条物品属性事件都要重建整件物品的属性列表。实测 16 人中 1 人卡住：内存分配 −37%，GC 暂停 −37%，网络耗时 −23%。验证模式下约 2.5 万次比对，0 次不一致。
- **修正**：几项新优化原来每次调用都要检查“有没有别的模组打补丁”，在每秒上百万次的调用路径上，这个检查本身比省下的还贵。现在检查结果缓存 1 秒。肢体穿戴物视图（0.4.10）也一并修正了。

## 0.4.10：客户端渲染第一项优化
- **肢体穿戴物遍历复用**（客户端）：原版每画一个角色肢体，都要新建 5~6 个 LINQ 迭代器，用来筛选“生效中的穿戴物”。画皮这类没有穿戴物的怪物也照样会新建。现在改为复用每个肢体的惰性视图：筛选时机、顺序，以及列表被修改时抛出的异常，都和原版相同。随机对拍 5.5 万组，0 次不一致。这项的实际收益还要等玩家电脑上的 A/B 测试确认。
- **Linux 客户端**的开局升级检查加速补上了指纹（之前 Linux 客户端一直走原版代码）。

## 0.4.9：客户端渲染诊断
- 客户端性能剖析（`DetailedProfiling=true`）再细拆一层：关卡背景/前景、水体、高亮。新增 `ProfileClientDraws=true`，可以统计每个物品、结构、角色、肢体、光源的绘制耗时和内存分配，只用于诊断，会拖慢帧率，不能用来做 A/B 对比。
- 物理并行功能在约束数量达不到门槛时提前返回，不再查计划表。计算结果不变。
- 优化功能与 0.4.7 相同。

## 0.4.8：客户端性能剖析
- 优化功能与 0.4.7 相同。
- 在 `ReboundGuardSettings.txt` 写 `DetailedProfiling=true` 后，客户端日志会多出每帧的更新/渲染耗时，以及光照、粒子、地图绘制、界面、声音等子系统的耗时拆分，用来定位客户端帧率瓶颈。只做统计，默认关闭。客户端 A/B 测试方法见 `docs/客户端AB测试指引.md`。

## 0.4.7 新增：多人联机实测与修正
- **人多的服务器**：新写的协议级假客户端可以真实连上服务器，32 人走动实测（原版和本模组交替各 2 轮）：内存分配 −28%，GC 暂停 −23%，网络更新耗时持平。
- **修正自家负优化**：玩家多、待发送队列短时，0.4.x 的“位置同步队列索引”反而让网络更新慢约 7%。现在短队列直接用原版操作，长队列（64 项以上）才用索引；随机对拍 320 万次，0 次不一致。
- **网络枚举范围缓存**（新）：网络包每写一个枚举字段，原版都要用反射重新算一遍取值范围。改为按类型缓存后，这部分开销从主线程的 1.8% 降到 0.3%，写出的字节完全相同。
- **物理关节计时器跳过**（新）：物理引擎每个关节每次迭代都要启停一次调试计时器，测出的值没有任何地方读取。去掉后这部分开销从 1.6% 降到 0，物理结果完全不变。客户端和服务端通用。
- **新指标**：F7 窗口和 CSV 里新增服务端网络收发耗时（`avg_net_ms` 等）。以前的 tick 只统计游戏逻辑，看不到网络这部分。
- **用户反馈复现**（55 只画皮 + 4 名玩家）：原版掉到 0.94 倍速，本模组保持 1.00 倍速，网络耗时 −67%，内存分配 −64%。详见 `docs/ReboundGuard-0.4.7多人联机报告.md`。

## 0.4.6 历史记录：旧版 ProjectEP 适配
- 和 ProjectEP（PEP，替换服务端程序的多线程优化）可以同时使用。本模组的全部功能在 PEP 服务端上都能正常装载（已在 PEP Linux 服务端实测）。
- 本模组不修改 PEP 水体并行依赖的 50 个方法，不会让 PEP 的并行失效；启动时会自检并写进日志。
- 检测到 PEP 时，F7 状态窗口和日志会显示 PEP 的舱室/缝隙水体并行有没有被补丁阻止、是哪个模组的补丁。实测：LuaCs 自己给 `Gap.UpdateOxygen` 打了补丁，所以装了 LuaCs 的 PEP 服务器上，缝隙并行始终不会开启。
- 只做检测和提示，不改动 PEP 或其他模组的任何东西。

## 0.4.5 新增：战役加载更快
战役进行得越久，船上攒的物品越多，“开局到船上出生”和“对接到站点出生”这两段加载就越慢。实测（服务端，8,000 件额外物品加怪物、NPC 和病症，原版和本模组交替各 2 轮）：
- 加载进巡回（读档开局）：23.8 s → 17.9 s（-25%）
- 新战役开局：10.5 s → 8.0 s（-24%）
- 离开前哨 → 船上出生：21.7 s → 18.1 s（-17%）
- 对接 → 站点：25.7 s → 23.6 s（-8%，受随机地图影响较大）

做法（全部行为等价）：
- **开局升级检查加速**（服务端和客户端）：原版每次开局会把潜艇上每件物品和每种升级逐一核对，每次都拼字符串、查战役数据（8,000 件物品时约 3.5 s）。现在同一种物品只算一次，结果和原版逐件计算完全相同（验证 778 万次，0 次不一致），耗时降到约 0.2 s。
- **站点物资放置加速**（服务端）：原版为了判断“哪些容器能放物品”，要把所有物品种类两两比较一遍。现在先汇总再查表，分类结果和随机数使用都与原版相同，每次从约 1.5 s 降到约 0.16 s。
- **可清理物品索引**：物品构造或进出容器时，不再线性扫描整张可清理物品表。
- **修复**：LuaCs 偶尔会把本模组加载两次，第二次失败时会把第一次装好的补丁全部移除，导致模组悄无声息地失效。现在只保留一个活动实例。
- 删除了可选的 Mudraptor 适配。


## 0.4.4 新增（实机压力测试驱动）
- **网络事件去重索引（服务端）**：原版服务器每产生一个网络事件（刷出物品、删除物品、射弹、开门……），都要和本局所有历史唯一事件逐个比对。这个列表整局只增不减，所以对局越长、刷的东西越多，服务器越慢。现在改为按实体建索引：每次只比较同一实体的事件，只按引用比较的事件直接 O(1) 查找。结果与原版完全相同（真服对拍 0 次不一致），原版列表本身不动。
- **GC 节奏回收**：.NET 按 CPU 缓存大小决定垃圾回收的节奏。大缓存 CPU（云服务器、EPYC/Xeon、X3D）上，每隔几十秒才回收一次，每次冻结 0.6~0.9 秒，所有人一起回弹。现在只要分配了 32 MB 还没回收，就主动做一次小回收（实测约 5~16 ms）。普通 PC 上自然回收总是先发生，这个功能不会触发。它不改任何游戏逻辑。`GcPacingMegabytes=0` 可以关闭。
- **容器效果目标表跳过**：容器里的物品效果，如果类型在本 tick 根本不会触发（OnUse、OnBroken 等），不再每 tick 重建目标列表。
- **状态窗口独立**：按 **F7** 循环切换"精简悬浮框 → 完整报告 → 关闭"，不用开 F3 控制台；按住标题栏可以拖动。快捷键可以用 `StatusWindowKey=F8` 之类的设置修改。`rg` 命令保留。
- **修复越权问题**：旧版本声明了一个公开的 `IgnoresAccessChecksToAttribute`，导致排在本模组后面的其他 C# 模组（例如 T.S.M MISSIONS 的 C# 部分）编译失败。现已删除这个声明。

## 0.4.3 新增
- **中文状态窗口**：按 F3 打开控制台，输入 `rg` 打开或关闭窗口，每秒刷新一次。窗口里能看到最近 10 秒的性能数据（每 tick 平均、P50、P95、P99、最慢耗时，内存分配，GC 次数和暂停，场景规模）、优化成果（最近 10 秒和本次运行累计：跳过了多少无订阅事件、少检查了多少物品、跳过了多少次碰撞体重复更新……），以及每项功能是“已启用”“已关闭”还是“回退原版”。`rg text` 会把同样的内容输出到控制台；服务端控制台输入 `rg` 也能看到。
- **客户端不用再等哈希**：新增与编译无关的“语义指纹”，客户端的指纹已经用 LuaCs 自带的客户端程序集离线审计过。现在附近物品索引、容器快速路径、活动刚体表、电压零分配、接触约束并行在客户端上也会直接启用。
- **两项功能改为默认开启**：
  - 回弹投影修正（`ApplyExperimentalCorrection`）：本地角色被服务器拉回 0.5 到 2 个单位时，保留确认之后的那段移动，只在同一个舱室内生效。注意，它会改变修正的呈现方式（服务器的判定不变）。不想要的话，设成 `ApplyExperimentalCorrection=false`。
  - 速度约束有序并行求解（`ParallelConstraintSolver`）：按依赖关系分批，每个刚体的计算顺序和原版一致，只在大物理岛时触发。


适用于 Barotrauma 1.15.30 及以上版本（已实测 1.15.33.2）和 LuaCsForBarotrauma 插件版（已实测 1.0.121）。客户端和服务端都要加载。

## 安装
1. 订阅 LuaCsForBarotrauma（工坊 2559634234），在 LuaCs 设置里允许 C#。
2. 启用本模组，排在 LuaCs 下面；停用任何旧版 Rebound Guard，然后完整重启游戏。
3. 服务器也要同时安装 LuaCs 和本模组。只装在客户端上，不会让服务器生效。
4. 按 F3 打开控制台，应能看到 `[ReboundGuard] loaded; version=0.4.11`。按 F7 打开状态窗口，或在控制台输入 `rg`。

## 它做了什么（除“回弹投影修正”外全部行为等价，不降低任何频率或精度）
- LuaCs 事件管线：读锁零分配；没有订阅者时跳过信号、状态效果、Update、缝隙、病症事件的查询；判空不加锁。有订阅者的 Lua 回调照常触发。
- 附近物品标签索引（包括同时以角色和物品为目标的混合查询）、跳过无效的容器附近搜索。
- 服务端位置队列成员索引、网络事件去重索引、O(1) 活动刚体表、零分配的 `Powered.Voltage`、接触约束初始化并行。
- GC 节奏回收（只在大缓存 CPU 上触发）。
- 修复：1.15 原版角色碰撞体每 tick 更新两次的问题（它会让位置修正更突兀）、LuaCs 加载器的计数泄漏。

实测（原版专用服务端 1.15.33.2 + LuaCs + T.S.M MISSIONS，同种子，原版和本模组交替运行，GC 按家用 CPU 设定）：
- 压力场景（60 只怪物、40 个人形 AI、大量病症、每秒 40 发射弹、混合）：所有场景合计，出现过 ≥100 ms 卡顿帧的 10 秒窗口从 3 个降到 0 个；托管内存分配各场景平均 -26%；射弹场景平均每 tick -13%、P95 -20%；人形 AI 场景平均 -6%、P99 -10%。怪物、病症和混合场景的平均每 tick 基本不变（±1%），那部分时间主要花在原版物理和 AI 上。
- 长局射弹（连续 8 分钟）：原版每 tick 从 10 ms 一路涨到约 22~24 ms，本模组一直保持在 8~11 ms，平均 -36%，P95 -48%。
- 空闲潜艇（0.4.2）：分配 -70%，GC 暂停 -61%。
完整报告见 GitHub 上的 `docs/ReboundGuard-0.4.4压力测试报告.md`。

## 安全回退
每项功能在启用前都会校验目标方法的代码指纹（原始 IL 哈希或语义指纹），并检查是否有其他模组的补丁。遇到未知版本或冲突时，只关闭那一项，回到原版逻辑，状态窗口里会显示“回退原版”。

## 设置和对照
在游戏根目录新建 `ReboundGuardSettings.txt`，每行写一项：
```
profile=baseline          # 一键关闭全部优化和修复，用于 A/B 对照
UseNearbyItemIndex=false  # 单项开关，名称见 CSharp/Shared/Settings.cs
DetailedProfiling=true    # 打开子系统计时（自身约有 6% 开销）
```
改完后完整重启。

## 报告
报告写在对应进程目录下的 `ReboundGuardReports`：`*.log` 是文字报告，`*_metrics.csv` 每 10 秒一行性能指标，只保存在本地，不会自动上传。`Collect-Reports.ps1 -GameDir '你的游戏目录'` 可以把近期的报告打包成 ZIP，公开前请检查里面有没有本地路径之类的个人信息。

## 可选项
`Optional` 目录里是 TSM 部分规则的原生移植，需要手动执行，普通使用不需要。（Mudraptor 的移植已在 0.4.4 删除。）

源码随包提供，不包含任何游戏 DLL。源码、进展和测试数据：https://github.com/NewBlackovo/mod-optimization
