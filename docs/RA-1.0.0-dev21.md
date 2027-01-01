# Runtime Accelerator dev21 · NTCS 本体慢步与生成回退诊断

`v11541-dev-1000-21` · [未发布开发包](../release/1.15.41/RuntimeAccelerator-1.0.0-dev21.zip) · [RC3 与原始实验条件](RA-1.0.0-rc3.md) · [原始数据](bench-data/ra-100-ntcs/)。129 文件，ZIP SHA-256 `b40164b5586f6f2f4a052596dafe8bca9eb814ff9cf7e38f20598eb4f82370c9`，游戏 expectedhash `C72BB432CBD1D9D6AF667D4C82C920CC`。保留原 RC3 包，未更新工坊或 main。没有改变模拟、协议、默认设置、兼容条件或任何生成事件处理顺序。

## 2026-12-31 · 工坊候选包复核

[工坊候选 RC3](../release/1.15.41/RuntimeAccelerator-1.0.0-rc3.zip) `v11541-rc-1000-3`，542148 字节，SHA-256 `55b4290cabbedcc22d1e54207fd3d4df183d8731790dca168d2929dddc71e33a`。本页开头的 dev21 实验包为 542859 字节。两包均通过 ZIP 完整性、128 项清单逐文件 SHA-256、129 个文件总数、121 个 C# 文件、插件构建号、工坊 ID 3848036735 和游戏 expectedhash 校验。未包含新建离线工具、NTCS 探针、测试数据、私人日志或游戏 DLL。`release/dev_package.py` 在独立目录重建当前 dev21，ZIP 摘要及每个文件均与仓库实验包一致。只做本地核验，未发布；不把 dev21 改名为 RC4。

相对[此前实际工坊 dev18 回读](RA-1.0.0-rc3.md#实际差异)，RC3 调整位置轮、队列、统计、AI 及低核物理安装策略，启用读锁降级和多项兼容门控，补充生成顺序 Linux 指纹与晚到历史保护。不是本次重新下载工坊。RC3 与 dev21 内容只有四个文件不同：ItemSpawnEventOrder.cs 增加回退原因，Plugin.cs 更换构建号，另有包内说明和清单。两包的 JoinSafety.cs 相同，以下兼容风险均须注意。今日的肢体候选、信号和停滞回归都不在包内。

## 2026-12-31 · 停滞加入保护离线核对

**默认开启不表示安装成功。** [匿名输出](bench-data/ra-100-ntcs/dev21-join-offline.txt)及[离线夹具](../tools/eventtest/JoinGuardRegression.cs)。Windows 1.15.41.0 真实专服程序集上，独立 semfp 和 dev21 自身 SemanticFingerprint 都给出 `ServerEntityEventManager.Update(List<Client>)` 为 `S27E1EFE4815395FCEED87D3A7A04A2831C16FBBEA6B33E23F1CD3EB4E0CF5E9B`，不符 [JoinSafety.Install](../ReboundGuard/CSharp/Server/JoinSafety.cs#L32-L64) 要求的 `S58EE9DBD2F5F6E20BA953E86D29DF1D9A98CBB16D14DC39C332492D87B533A9E`。初始化入口 `SDE3…` 匹配并不足以通过整组检查。这一程序集按现有门控应拒装停滞隔离，不能凭设置宣称已生效。此结论不是在运行中服务器观察安装日志，不适用于其他平台，也不意味着历史容量准入路径失败。没有改指纹、开关或守卫。

**判定范围。** `RA_TEST_JOIN_GUARD=1` 在独立进程只复演静态判定，使用合成客户端、连接、时刻和连续事件，不安装补丁，不运行 CheckPressure、Evaluate 或 DisconnectClient，不发网络消息、改超时或推进游戏清理水位。82 项断言含 2 项未安装状态、39 项 Stalled、14 项 Moving、16 项 Pinned 及 11 项 Blocker。普通 eventtest 和生成回归另行通过。另有 5 项 `observation` 是特征记录，不列为通过项。

- **入口与最终门槛不同。** 按源码须已安装、已开局、至少两个客户端、实时队列 ≥8192 且兼容检查通过才进入压力检测；未开局只作源码核查，不在 Stalled 内。最终 Pinned 还要求队列 24576–65535，实际对象连续后缀 24576–32767，水位等于首 ID−1（16 位回绕），健康端位于后缀且落后 ≤256。覆盖回绕、空条目、断号、负起点、半圈和 65536 边界。
- **进度与连续性。** Stalled 要求游戏中、仍需历史、未收数量非零、确认未达末尾、尚未到原截止时刻。截止、首编号、末尾或确认变化、倒时与观察间隔 >2 秒会重计；恰好 2 秒仍延续，到 10 秒才成立。Moving 仅以 16 位增量 1–32767 刷新进度；之前进展至多保留 2 秒，回退不刷新。正常实时过渡、非 InGame 或更换新 Client 的对照均未选择阻塞者。
- **五种合成观察。** 以 24576 条连续回绕事件、另一端有进展且落后 256 为前提。0–10 秒逐秒观察，分别在第 9 秒短暂成为房主、短暂无连接、同一 Client 更换连接、两客户端共用连接（全程）、或缺一次观察。第 10 秒均选中候选。当前仍为房主时不会被选中。前两项被提前跳过而未清行；按 Client 记时不绑定连接；健康条件不比对两端连接；漏观一次的 2 秒间隔本就在容限内。仅表示这些输入下的返回值，不证明合法重连中会发生或实际断开任何人。
- **真实可达性。** Windows 原生 IL 显示 OnInitializationComplete 创建新 Client、InitClientSync 清状态、赋连接并加入列表；OnClientDisconnect 调用 DisconnectClient，后者设非游戏并移出列表。GameServer.Update 把 connectedClients 传给事件管理器。ClientReadIngame 在已开局、尚未 InGame 且特定消息位下调用 InitClientMidRoundSync；初始化可走无需历史或重设同步数量、首编号和截止时刻两支，EndGame 会退出 InGame。现有普通接入路径不支持断言重连复用同一 Client；未证明同对象在同一时间窗内 true→false→true 且元组不变、临时离表复入、共享连接或房主瞬间切换可达。第三方 MOD 及跨轮行为未知。

**后续。** 先复核该入口完整语义及版本差异，采集匿名真实重连生命周期，再考虑换连接或确认不合格时重置观察，健康端至少要求不同连接。是否排除健康房主须评估仅剩房主与加入者的两端场景，过度重置也可能使长期积压得不到处理。不得以补白名单代替安全审计。需独立验证真实多人重连、长局、积压和误断率。

## 停滞加入双模型

**2027-01-01 · 仅离线假设。** 基于 `research/ra-1.0` 的 `b85b67b`，在 Codex Cloud（Linux x86_64、Python 3.12.14）运行下列两个脚本。本机无 Python，未在本机运行。未编译或执行 C#，不是 Linux 专服验证，未安装守卫或调用断开路径。候选及其变体均未接入、未启用，不改变模组、指纹、默认值、协议、ACK、超时、清理水位或 ZIP。上节的 Windows 指纹不匹配结论不变。

- [模型](../tools/eventtest/join_model.py) SHA-256 `686c70f3fd706d7ebd49b03dcc53e36d5850615015e7fcac513f046513ccec30`；[单测](../tools/eventtest/test_join_model.py) SHA-256 `f886616fb0b7f817eb2efc21f6488d1e925f1bd845bdc4df2157b9c80e085621`。哈希对应云端实跑的 LF 源文件。
- **基线。** 手工转写 [JoinSafety 的四个判定](../ReboundGuard/CSharp/Server/JoinSafety.cs#L99-L175)及[合成夹具](../tools/eventtest/JoinGuardRegression.cs#L64-L189)，独立计算 39 / 14 / 16 / 11 共 80 项逻辑结果，与 [Windows 归档](bench-data/ra-100-ntcs/dev21-join-offline.txt)逐名逐值一致；另 2 项未安装标记只核档。5 条 `observation` 是合成返回值，不计为通过或误断。有限输入一致不证明 Python 与真实程序集等价。
- **候选。** 基线按 Client 共用一行，取最后一个合格健康端，找到首名阻塞者即返回。候选先处理整份快照，按 Client、连接及角色跟踪；换链、空链、离局、加入者成为房主或已调用时不在名单均丢弃旧状态。允许异连接健康房主，以任一合格异连接见证求候选集合，不指定断开顺序。原五例中，短房主、短空链、换链和全程同链在第 10 秒均不选中。
- **未解决的漏观。** `absent` 是第 9 秒整次未调用，与正常 8→10 秒采样不可区分，两模型第 10 秒仍选中。若合法重连完全落在空档且没有可见变化，就可能沿用旧计时；真实可达性未知。相反，空档 **超过** 2 秒会重计，使判定偏晚，不是提前误选。`missing_from_clients` 则实际调用且缺人，另有无进展占位端维持至少两人；候选可据此清行。未调整 2 秒间隔或 10 秒门槛。
- **策略代价。** 分别只改一项：允许同链互证会选中全程同链样例；排除健康房主会让仅有房主和加入者的两人局失去唯一见证；共享即清行则在持续共享时即使存在第三个异链健康端也无法积累进度。后两例观察至第 21 秒，不据此推断真实拓扑或发生率。
- **覆盖范围。** 8 种扰动 × 第 1–9 秒 × 健康端房主条件两种 × 名单正反序，共 288 条，逐秒至第 21 秒。6300 次可见快照逐次比对候选与 `lookback`，并核对首次选中及后续时刻。回看从历史逆查，和候选共享首尾编号、水位等常量，是仅限固定 24576 条连续事件矩阵的半独立判据。另测三人两种布局各 6 种排列；多加入者时基线首选随顺序变化，候选集合不变。穷举从 `0xFFFF` 起的 65536 个增量，不是所有编号对或时序。
- **反例校验。** 逐行删除、重复、反转 82+5 条结果，共 261 次拒收，另核错误头、指纹和名称。5 个定向方法变异分别去掉倒时重置、改变 10 秒及 2 秒等号边界、去掉 16 位回绕和跨阶段重置，测试均能识别。未验证真实重连、第三方行为、误断率或性能；仍需独立采集匿名生命周期证据。

### 云端原始输出

`python3 -I -B tools/eventtest/test_join_model.py -v`，退出码 0，stdout 为空，stderr：

```text
test_all_261_record_mutations (__main__.Archive.test_all_261_record_mutations) ... ok
test_metadata_and_names (__main__.Archive.test_metadata_and_names) ... ok
test_original (__main__.Archive.test_original) ... ok
test_kill_transition_mutants (__main__.Mutations.test_kill_transition_mutants) ... ok
test_eligibility_and_rearm (__main__.Transitions.test_eligibility_and_rearm) ... ok
test_filtered_live_row_and_fresh_progress (__main__.Transitions.test_filtered_live_row_and_fresh_progress) ... ok
test_gate_gap_vs_seen_absence (__main__.Transitions.test_gate_gap_vs_seen_absence) ... ok
test_integer_history_and_timing (__main__.Transitions.test_integer_history_and_timing) ... ok
test_live_history_live_same_row (__main__.Transitions.test_live_history_live_same_row) ... ok
test_matrix_and_witness_variants (__main__.Transitions.test_matrix_and_witness_variants) ... ok
test_short_circuit (__main__.Transitions.test_short_circuit) ... ok
test_wrap_and_bounds (__main__.Transitions.test_wrap_and_bounds) ... ok

----------------------------------------------------------------------
Ran 12 tests in 0.483s

OK
```

`python3 -I -B tools/eventtest/join_model.py`，退出码 0，stderr 为空，stdout：

```text
dev21 Windows archive: 80 modeled checks (39/14/16/11); 2 uninstalled markers archive-only
Baseline observations (not passes): {'shortOwner': True, 'shortNoLink': True, 'newLink': True, 'sameConnection': True, 'absent': True}
Hypothetical selections at t=10: {'shortOwner': False, 'shortNoLink': False, 'newLink': False, 'sameConnection': False, 'absent': True}
Unresolved: absent t=9 and a legitimate 8->10 interval are indistinguishable.
Default vs variant, final selection (same link t=10; owner / shared+third t=21): {'allow_same_connection=True': (False, True), 'allow_owner_witness=False': (True, False), 'clear_on_shared_connection=True': (True, False)}
Matrix: 288 traces, 6300 observed frames; t=0..21, change=1..9, owner x order, modes=('shortOwner', 'shortNoLink', 'newLink', 'linkBack', 'sameConnection', 'healthySwitch', 'missing_from_clients', 'absent')
Three-client permutations (2 layouts x 6): 12 ; baseline first varies, sets invariant
Moving deltas from 0xffff (0..65535): 65536
Synthetic Python only; no C# execution, installation, real reconnect or disconnect evidence.
```

## 已有九场逐步取证

运行 `python -I -B tools/bench/ntcs/physics_tail.py`。校验构建、补货、布局、病症汇总、物理统计与间隔；按 600 步间隔降序，各取前 7 / 31 步（包括 P99 / P95 本身；同长先取较早的步）。不剔除 GC，不合并不同进程。Step 占比为这些步的主世界 Step 墙钟总和除以间隔总和；末列看扩至 31 步后有多少步 Step 仍不足间隔一半。

|场次|前七步接触数范围|Step 占比|不足半步 / 7|前七步 GC ms|不足半步 / 31|
|---|---:|---:|---:|---:|---:|
|contact1A|48–51|22.67%|6|409.095|28|
|contact1R|46–56|11.31%|6|1155.260|26|
|contact2R|44–53|30.24%|6|0|27|
|contact2A|50–56|18.79%|6|418.036|29|
|loose6W|48–56|15.98%|6|450.366|29|
|loose6C|45–56|21.30%|6|659.274|28|
|loose7C|48–51|20.97%|5|499.719|26|
|loose8W|47–53|17.83%|5|652.643|26|
|loose8C|49–54|16.64%|6|0|26|

每场最慢七步均记录 9653 个刚体，接触数为 Step 入口读数，不能代表所有物理工作。loose8C 的七步是 26、356、59、22、240、99、128，只有 99 的 Step 达半步。七步平均间隔 157.015 ms，扣除 Step 墙钟后的余段均值 130.894 ms，平均分配 307762 B，明显高于全窗每步 193987 B，但未测到 GC 暂停。余段包括调度、其他模拟、间隔边界开销等，不是 NTCS 或任何函数的独占耗时。进程 GC 也可能与 Step 重叠，不能再从余段相减。线程 CPU 计时边界不同，不用单步差推算等待时间。

A 为无 RA，contact 系列 R 为 dev20；6C、7C 是 RC2 初稿。仅 8W / 8C 对应实际工坊 dev18 / RC3，顺序固定、补货前库存不同。上表支持下一轮先查物理以外的阶段，不支持将慢步归因给 NTCS 或量化 dev21 收益。

## 独立 cpuMedA：可见的 Lua 桥接能解释慢步吗？

不能据现有数据将慢步归给 Lua 回调。仅使用 [cpuMedA 无 RA 本体场](RA-1.0.0-dev20.md#主线程-cpu-采样)第 101–500 步；不是上表九场或 dev21 新跑分。`python -I -B tools/bench/ntcs/core_overlap.py` 固定四份原始文件的 LF 规范化 SHA-256，核对构建、步号、时基、窗口和回调摘要。见[匿名复算](bench-data/ra-100-ntcs/dev21-core-overlap.json)。`python -I -B tools/bench/ntcs/test_core_overlap.py` 验证空集、全重合、不可能交集、丢事件和跨场错配等反例。

- [主线程栈](bench-data/ra-100-ntcs/cpuMedA.cpu.json)：6820 个托管样本，另有 906 个外部样本。`CoreCpu.cs` 同栈去重，Item.Update 与 World.Step 同栈数为 2858 + 2401 − 5259 = 0，只说这一窗口可解析样本。1317 个 LuaCs 栈中，997 含 Item.Update，947 含 Item.SendSignal，三者同栈下界 max(0,997+947−1317)=627，上界 min(997,947)=947。另有 1861 个 Item.Update 栈未匹配 LuaCs。没有逐栈联合标记或栈顺序，不能给出精确三重交集，更不能按同栈数分摊耗时。6 个间隔对齐误差超 1 ms，CPU 仅用整窗，不做逐步映射。
- [主线程回调](bench-data/ra-100-ntcs/cpuMedA.callbacks.csv) 与[同场间隔](bench-data/ra-100-ntcs/cpuMedA.csv)：400 步 13530.568249 ms，24 步出现 31 次可观测最外层 `CallFunctionSafe(object,object[])`，共 10.889458 ms（间隔的 0.08048%），111152 B。降序最慢 5 步为 439、455、126、334、129；扩至最慢 21 步也仅第 126 步有调用，3 次共 0.200804 ms，占这 21 步的 0.012101%。按 CSV 同号对齐，计时边界略有错位。不是全进程、其他入口、所有 Lua 代码、异步工作或 LuaCs C# 事件分派的上限；不能替某个包归属这些调用。
- 后续在同机同布局独立窗口，先取物品更新、信号、LuaCs 事件转发、健康更新和 NTCS 的逐栈联合计数，按原有订阅决策后的空/非空分桶记录调用、耗时、分配和实际回调数，不额外访问订阅表。若热点为无订阅分派，先核实现有 `LuaEventFastPath` 的安装及命中，再单因素交错对照。若物品自身占主导，改按组件类别观察；不得跳过事件、调整读锁或以任务数替代下游调用顺序和病症等价性检查。

## 2026-12-31 · 肢体选择离线候选

**尚未接入游戏。** 旧 cpuMedA 的 6820 个托管样本有 265 个含 CharacterHealth.Update（约 3.9%，含子调用），没有此查找分支的命中数。尤其本体实验的种病调用以空肢体传参，不能把 128 个额外病症当成 128 次肢体查找。以下只证明一个局部候选值得进一步验证，不是 NTCS 或整服提速。

### 审计与差分

- [healthcheck](../tools/healthcheck/Program.cs) 在新进程加载 Windows 1.15.41.0 的真实 DedicatedServer，核对 CharacterHealth.Update、三个捕获谓词、Ragdoll 的 Limbs/MainLimb 和八个肢体属性 getter 共 14 个语义指纹，若有未知方法或 Harmony 补丁则中止。未安装任何测试补丁。只在关联 LimbHealth 非空时原版才在 IndexOf 前创建捕获对象；每个按需尝试的优先级再构造一个委托。目标条件为健康索引相等、未断肢、未隐藏，依次优先可截肢、存活可切离、任意有效肢体；各级取最后匹配者，未命中取 MainLimb。临时查找结束后才调用 Affliction.Update，候选没有触及这些调用。
- 真实 Limbs 返回数组，已移除时可能记录错误并返回空数组；MainLimb 也有独立选择和报错逻辑。不能缓存两者、合并三次访问或提前计算后备值。测试只用可控数组提供者和主肢体哨兵替代这两处边界，不执行真实控制器或 IndexOf。实际肢体 getter 读取参数与字段，Hidden 还检查参数隐藏及假肢替换。B 用三次按需重新取数组的逆序循环，沿用原 getter 和短路顺序，不建列表、闭包或委托；没有跨步缓存。A 是捕获索引的同构 LastOrDefault 镜像，不是原游戏更新函数。
- 以从实际程序集绑定的三支谓词配合 .NET 8 LastOrDefault 为独立参考，只在计时外比对。每进程 4096 组固定种子输入加 15 个边界，共 4111 例。数组 1–24 个元素；四种选择结果按上述优先级和回退计为 1672、419、279、1726。边界含空、重复对象、断肢、隐藏、假肢替换、索引未命中、空主肢体、各阶段替换数组以及前一阶段成功时不触碰无效元素。11 例正常、4 例预期异常。A/B 与参考的返回对象身份、数组读取次数、回退次数、异常类型一致。未逐个插桩 getter，不声称异常栈、并发中途写入或其他 MOD 有副作用时等价。

### 合成窗口

Windows x64，Ryzen 7 7840H，8 核 16 线程，SDK 10.0.403，Release net8.0，运行时 8.0.18。每个进程按表中顺序重复两遍预热、再重复两遍测量。每窗 4096×32=131072 次选择；同一数组序列、含校验和计算和发生的 GC。每相邻两窗配对，降幅为 `100 × (1 − B/A)`，不合并进程。数据为逐窗均摊而非单次尾延迟。

|独立进程顺序及原始数据|A ns/次 最小 / 中位 / 最大|B ns/次 最小 / 中位 / 最大|8 对降幅 最小 / 中位 / 最大|
|---|---|---|---|
|[ABBABAAB](bench-data/ra-100-ntcs/dev21-limb-ABBABAAB.json)|137.249 / 144.073 / 157.625|25.186 / 31.316 / 36.250|74.20 / 78.45 / 82.39%|
|[BAABABBA](bench-data/ra-100-ntcs/dev21-limb-BAABABBA.json)|142.142 / 152.369 / 158.403|23.384 / 30.017 / 41.212|73.05 / 79.68 / 83.82%|

两进程各自 A 每窗当前线程分配 20604928 B（157.203125 B/次），B 为 0 B。每进程 A 窗内累计观察 19 次 Gen0，B 窗内 0 次，均无 Gen1/2；进程级 GC 并不能归给某一次调用。之前[试跑](bench-data/ra-100-ntcs/dev21-limb-pilot.json)仅 4 个预热窗，首 A、B 分别为 75.5225、35.982 ms，后续明显下降，故加长预热另做正反序，未并入正式窗口。试跑的 counts 混合 4096 输入和 8 个非异常边界，另有 2 个预期异常；正式版分列 counts 与 edgeCounts。

**接入前提。** 先在真实 NTCS 负载单独计查找次数、匹配级别、病症/角色逐步结果及分配。当前没有验证 Linux、NTCS 或 Lua 动态替换 Limb 状态。若以后进入运行时，需逐平台核对原始 IL、谓词、数组遍历语义及外部补丁；遇非数组、未审计 getter、冲突、并发或可重入变更保留原路径。既有 CrewTimings 和 PhaseProbe 可以挂 CharacterHealth.Update，必须隔离诊断窗口，不能据本实验直接启用。微测没有测补丁安装、守卫、实际健康处理或同步开销。

## 2026-12-31 · Windows 信号分派离线回归

[测试源码](../tools/signalcheck/Program.cs) · [复现步骤](../tools/README.md#dev21--windows-信号分派) · [匿名逐例输出](bench-data/ra-100-ntcs/dev21-signal-offline.txt)。此次只新增独立测试和文档，模组、默认值、包和 SHA-256 未变。旧 cpuMedA 的同栈现象只是选择验证目标的线索，不能与本次离线回放合并。

**测量边界。** Windows 1.15.41.0 专服、LuaCs 1.0.125 的真实程序集和 dev21 编译结果。新进程中用实际 `LuaEventFastPath.Install`，检查 Harmony 对 `AcquireReaderLock` 及 `Connection_SendSignal_Post` 的前缀登记、内部安装状态和命中计数；通过实际 LuaCs 信号后置入口回放。Wire、接收端及 typed/legacy 监听器为合成对象，日志与补丁服务为测试替身，EventService 的订阅字典、锁和发布逻辑为真实实现。没有运行完整布线物理、Lua 脚本、NTCS、多人或 Linux 专服。

|配置或安装条件|真实结果（每例 10 次逐接收者分派）|
|---|---|
|三个开关全关且 LiveToggles=false|两个前缀均未装，原生参考路径。|
|LiveToggles=true，OptimizeLuaEvents=false；其余两个开关四种组合|两处均安装，快速读锁、信号转发/跳过及名称缓存计数均为零，监听器仍执行。|
|OptimizeLuaEvents=true，LabSignalDispatch=false，LabLuaReaderFallback 两种取值|两处均安装，快速读锁 18，转发 7、跳过 3，新名称缓存计数 0；仍走 RA 旧版 ForwardBaseline，不是原生路径。|
|三开关全开或只关 LabLuaReaderFallback|两处均安装，快速读锁 18，转发 7、跳过 3，名称命中 6、未命中 4。|
|全开，信号入口或读锁各预置一个合成外部补丁|两例均拒装两处前缀，回退原因非空，原生调用未丢。移除外部补丁后重装恢复全开结果。|

**计数如何核对。** 12 例各 9 次顶层发送加 1 次 typed 回调内嵌发送。原生参考与每个配置都按预设顺序核对信号值和收件对象；其中 3 次无接收者订阅、7 次有订阅，typed 和 legacy 各收到 5 次。`signalsForwarded` 按有任一种订阅的接收者分派计，不是回调总次；`signalsSkipped` 不表示丢弃游戏电信号。以两件不同标识但落入同一 256 槽缓存位置的预制件复核，首个 A 未命中，递归 B、回到 A、再切 B 各重建一次，其余 6 次命中。typed 回调内注册、注销 legacy，当前次后续调用立即反映变化。快速读锁 18 含订阅变更和分派，不能解释为 18 条信号。另在恢复后的同一安装中连接子服务，有/无本地监听器各切换 5 个运行窗口，原生参考分别收到 2/0 次，逐窗同序，并核对两前缀未卸载和运行计数变化。

**与旧结论的关系。** `Settings.Wanted` 按功能开关或 LiveToggles 判定是否尝试安装；运行关闭时留前缀是预期设计。`LabLuaReaderFallback` 是事件代码指纹未核准时另行审核读锁的许可，不是强制仅读锁，也不豁免已有外部补丁。本次 `reader_only` 始终为 False，未制造未知指纹。此前 [dev20 Linux 仅读锁记录](bench-data/ra-100-pep41/checks.txt) 与本次 Windows 完整安装不是同一模式。dev20 配平 24 对里仅读锁 CPU 降幅中位数 −2.77%、分配降幅 +3.90%，RC3 默认允许回退并不证明吞吐改善。现有 Windows 证据不支持更改默认值；Linux 恢复后先区分未装、仅锁和完整事件三种状态，记录实际命中，再单独交错测试，勿用 Windows 结果为仅锁路径背书。

**失败与复核。** 早期夹具误用抽象电路盒对象、空依赖导致释放报错、直接调用运行时非公开信号构造器失败，最终使用 Wire、服务替身和公开值字段。net8 首次缺少游戏 Immutable 9；显式引用游戏 Immutable/Metadata，恢复本机离线引用包缓存后通过。SDK 10.0.403 编译工具，.NET 8.0.18 正式复验；只把工具副本目标切到 net10.0 交叉检查，输出逐行相同。每例卸载本测试的补丁并检查无残留。未验证运行中新增第三方补丁、真实 Lua 处理器、并发或全局事件等价，不是提速测试。

## 改动、复验与限制

- `ReboundGuard/CSharp/Server/ItemSpawnEventOrder.cs` 在原有六个入口逐个核验，第一处不通过仍立即返回。原共用回退日志新增 `reason=missing`、`unreadable`、`fingerprint actual=S…` 或 `foreign_patch`。只记录第一个失败条件，不输出外部 owner 或路径。仅当指纹正确才查补丁；不自动接纳新指纹。Linux 索引 3 仍须在 1.15.41.0 真实进程查证，不能从 Windows 或 LuaCs 自带的 1.15.40.0 Linux 引用推断。
- Windows 隔离目录：使用 SDK 10.0.403 构建测试工具副本（仅工具改为 net10.0），LuaCs 1.0.125 公共引用、Windows 1.15.41.0 真实专服程序集。服务端 103 棵语法树零错误；`RA_TEST_SPAWN_ORDER=1` 覆盖缺方法、错误指纹、合成外部补丁、卸载恢复、拒绝及接纳生成、对象身份、连续 ID、FIFO 和单次释放。普通 eventtest 覆盖混装 16/32 接收者、32×1025 队列、回绕、重发及序列化，均为离线。首次校验未将工具输出临时目录绑定到测试目录，找不到已编译 DLL；重设进程 TEMP/TMP 后重跑。非真人或实服验收。
- `tools/bench/ntcs/PhaseProbe.cs` 在私有实验进程计 Character.UpdateAll、MapEntity.UpdateAll、CharacterHealth.Update、StatusEffect.UpdateAll 的调用次数与含子调用墙钟。使用优先前缀和末位终结器；不修改参数、返回值或异常。四段可能互相嵌套，严禁求和。探针本身可能改变补丁环境和时序，不打进模组，不用作性能对比。Windows 合成入口 600 步仅验证挂钩和计数，不用其时钟值。`python -I -B tools/bench/ntcs/test_report.py` 15 项测试通过，含错配、缺行、零活动、非法计数与时长、构建隔离。`report.py` 强制分段标记与数据配对，仅导出固定列数字。

### 观察者效应审计

`ReboundGuard/CSharp/Shared/ItemDispatch.cs` 的 `Compatible` 会拒绝非本模组、非核准 LuaCs 优先服务的地图更新前缀及外部终结器。因此 `RA_NT_PHASES=1` 四段诊断本身就可能产生 `live item dispatch: native (competing map update)`，不能将这一回退直接归因于 NTCS。`dfdda52` 之后的工具另支持 `RA_NT_PHASES=crew`：只挂角色、医疗和状态效果，不挂地图。Windows 合成入口各 600 步，用 Harmony.GetPatchInfo 确认只在四段模式观察到地图补丁，每步医疗计数 16。没有改变 RA、游戏或第三方检查。不同模式不得混作一组；三段诊断也不是无探针跑分。

[匿名离线输出](bench-data/ra-100-ntcs/dev21-phase-offline.txt)：再以 Windows 真实 1.15.41.0 DedicatedServer.dll 做独立进程审计。将 PhaseProbe.cs 加入隔离 eventtest 工具副本；在 `Run` 取得模组程序集后用 `PhaseProbe.Install(n => typeof(ServerEntityEvent).Assembly.GetType("Barotrauma." + n, true), 600, "loose")` 挂实际签名。只将 `ItemDispatch.loop` 绑定到 `MapEntity.UpdateAll(float, Camera)`，反射调用原 `Compatible()` 后立即退出。三段为 True、四段为 False。未运行模拟、未加载 NTCS 或其他运行时补丁，这只验证有无该探针对门控的影响，不证明生产环境可安装或命中。

`report.py` 校验 `crew-v1` 与 `inclusive-v1` 标记和列，R 分段要求关联同场诊断日志。dev21 的 `guard_evidence` 只导出生成安装状态、回退索引及原因分类，另列物品分派安装、地图冲突、撤销次数。缺少生成标记记为 `unobserved`，不能视作成功。分派安装次数不代表每步命中。测试覆盖非法原因、混合构建和模式错配；模组包与 SHA-256 不变。

## 隔离 Linux 续测

沿用 [dev20 方案](RA-1.0.0-dev20.md)，只加载 1.15.41.0、LuaCs 1.0.125、NTCS 3744761298 2.1.2（启动横幅 2.1.1，以锁定载荷为准），R 另加 dev21。每场独立目录与进程，先用 `verify.py ROOT --core A或R --template TEMPLATE --out CONFIG` 生成清单。私网零连接，Berilia 16 AI、128 个病症、8192 件物品、4096 散落；稳定和预热各 120 步，采 600 步。相同环境 R/A/A/R，保留限流和异常记录。

仅在带 `.ra-isolated-lab` 的隔离副本设置 `RA_NT_PRIVATE=1 RA_NT_SUPPLIES=8192 RA_NT_MEDICAL=1 RA_NT_LAYOUT=loose RA_NT_PHYSICS=1 RA_NT_PHASES=crew`，不设置回调探针。此处选三段；另测四段时必须独立记录物品调度回退，不混用。用 .NET 8 构建 NtLab 并由 DOTNET_STARTUP_HOOKS 加载。逐场导出 `python -I -B tools/bench/ntcs/report.py LOG nt.csv OUT --arm medical-R --layout loose --build v11541-dev-1000-21 --ra-log DIAGNOSTIC`，A 改 `medical-A` 并去掉构建和诊断参数。保存 JSON、CSV、physics.csv、phases.csv 和匿名回退原因。若有外部补丁导致 RA 热路径退出，单列记录，不作等负载跑分。另关分段探针独立复验，病症端点相同不代表逐角色逐步等价。

## 2026-12-30 交接阻塞

本机缺 NTCS 本体，首次云端 CLI 读 stdin 停在提交前，终止且无任务号。dev21 本地提交 `06e3b03` 正常推送研究分支时，Git 配置的 GitHub 凭据助手不可用，非交互进程无法读取用户名。公开分支回读仍为 `edb4ed9`。执行者未更改凭据或重试写入。随后协调者使用已授权的 Git Credential Manager 代推并回读 `dfdda52`（含 `06e3b03`）；未修改 main。以 `dfdda52` 为唯一目标，显式传入标准输入并关闭，要求私有隔离取证；上述慢步复算全部来自原归档。

[云端匿名失败记录](bench-data/ra-100-ntcs/dev21-linux-blocked.json)：`mod-optimization` 已 fetch 并确认 detached HEAD 为 `dfdda52`。环境未找到 DedicatedServer、LuaCs、锁定 NTCS 载荷及 .NET SDK，取证前停止。CLI 正常返回不代表实验成功。R/A/A/R 实际 0 场；没有样本、Linux 六个指纹、索引 3 原因或物品分派结论。待环境具备授权依赖后再开新窗口。另在本地用合成标记和已有 CSV 试跑两种模式 × A/R 四组命令行导出，确认模式、允许字段与诊断分类，不保留混合测试数据，不计为实服。

### 后续授权匿名下载任务：私网预检被拒

[第二次云端预检记录](bench-data/ra-100-ntcs/dev21-crew-preflight.json)：协调者已正常推送并回读 `42228f6` 与 `d427a71`。用户授权一次临时匿名取依赖后，云端核对 detached HEAD `d427a71`、dev21 ZIP 摘要、Linux x86_64、bubblewrap 0.12.0、Python 3.12.14 与网络工具。在隔离网络命名空间内创建 veth 对返回 `Operation not permitted`（该操作退出码 2），立即停止，未重试或改变隔离方法。未安装 .NET SDK 和 Steam 下载工具，未开始任何依赖下载；清单和载荷均未验证，不是 Steam 拒绝访问。计划三段 crew R1/A1/A2/R2，实际 0 场、0 样本，没有 Linux 指纹、索引 3 回退原因或分段数据。该记录由本地根据云端返回的匿名摘要整理，非实服输出。

下一轮先由环境管理者确认有获准且可用的私网隔离测试环境，再准备授权依赖。保留原六项检查，未核验证据前不更换指纹或豁免外部补丁。dev21 尚未验证双 PEP 锁定版本、同舟共济、324 角色、16/32 在线接收端、长局、重连、客户端非帧率成本或 ≥16 真人重载，不宣称领先、持续稳刻或无拉回。
