# RA dev20 · Linux 专服三方对照与 LuaCs 读锁实验

`v11541-dev-1000-20` · [实验包](../release/1.15.41/RuntimeAccelerator-1.0.0-dev20.zip) · 工坊编号 3848036735

SHA-256 `cf82dde079f636c168d3685101b5a937dbcd7a5426b2774392e7b42e35e5dcc0`

## 可复现实验

本轮以 RC1 f8c2680 为研发基线，PEP master 2d3e9ea3d6d8e0fc800c01ac8b0a5e692835095a 使用对应 Release Linux 专服归档（SHA256 edf19c9d477329efde9bd845e3478ada63b34bed1eae150518d174ee021a0115），Dev efac4e6eb4c2389eb5bb6d13bf523801076ceb5b 按 LinuxServer.csproj 的 Unstable x64 配置构建。Nightly 7777f82 与 Dev 相差 21 文件。未移植 PEP 代码。

Linux x64 两核配额，真实专服零连接，独立网络命名空间和临时目录。各组使用 1.15.41.0 服务端、同一份 1.15.38.1 内容，Berilia、epaudit34、8 名初始船员。测量期间每步须有 324 个存活且启用的角色、5680 件物品、15615 个物理体和 16015 个世界刚体。内容版本不齐、短窗口和独立世界模拟差异限制结论。物体计数一致仍可能有不同的碰撞及 AI 工作量。

用现有 vanilla324/Probe.csproj 编译探针，在私有副本创建 .ra-isolated-lab，设置 DOTNET_STARTUP_HOOKS 指向 Probe.dll，RA_FIXED_TICKS=160、RA_WARMUP_TICKS=32、RA_LINUX_CPU=1、RA_WORLD_COUNTS=1、EP_AUDIT_DURATION=120。输出 EP_AUDIT_CSV 指向每次独立目录的 ticks.csv，标准输出存 log.txt。导出命令为 python3 -IB tools/bench/vanilla324/fixed.py --linux-private --expect 标识 --export 目录 文件名.frames.csv，标识分别为 pep-2d3e9ea、pep-efac4e6e 和 v11541-rc-1000-1。用 python3 -IB tools/bench/vanilla324/pep41.py 复算。

第一轮 m2、d2、r3 仅作试跑，d2 与依赖编译重叠。正式短窗顺序 d4、r4、m4、m5、r5、d5。每次新进程，比较每组两次的中位数。时间以实测步间隔计，分配为主线程每步字节数，CPU 为主线程每步毫秒。目标为吞吐增幅及各项成本降幅分别至少 20%。零连接压测仅覆盖一个场景。

## 环境失效记录

- m0 因系统盘满无法创建 Lidgren 全局互斥锁。m1 独立临时目录解决该问题，但仅有回环设备时网卡初始化失败。后续在隔离网络中建立私有虚拟网卡。Steam 注册不可用，未测公网、房主和 P2P。
- r2 中 LuaCs 1.0.124 的 Character_Create_Post 找不到补丁目标。专服仍能完成采集，工具按加载标志拒绝该样本。随后从 Luatrauma/LuaCsForBarotraumaPlugin b424de54756463686f0c87863cf16b6061019575 及固定 MoonSharp 子模块构建 Linux 插件，引用 1.15.41。实际加载日志确认 RA 与 LuaCs C# 运行。该构建与工坊 1.0.125 的二进制对应关系尚待核实。
- RC1 在上述插件上回退 Lua 事件、桥接和引用枚举优化。事件首个不匹配方法为 Connection_SendSignal_Post。使用现有 semfp 比较插件和 1.0.124 的读写锁获取、释放、两个异步状态机 MoveNext、令牌构造和释放，八项语义指纹逐项一致。更大范围离线枚举遇到 Microsoft.Toolkit.Diagnostics 解析失败，未放行事件或桥接。

## 文件清单及影响

本轮无文件或功能删除。运行时文件均在 ReboundGuard/CSharp/Shared 下。

|位置及操作|前后行为、风险和验证|
|---|---|
|改 LuaEventFastPath.cs 120、153–158、181–211、402、410|原来一个事件方法不匹配即整体回退。启用实验后允许单独审核读锁，每个角色分别匹配 8 个指纹并检查外部补丁。仅安装既有读取前缀，继续沿用取消和竞争时原生等待。事件仍由 LuaCs 执行。记录 reader_only，卸载重置。对未知指纹和冲突保持回退。|
|改 Settings.cs 84–85、SettingsOverrides.cs 37、StatusReport.cs 225–226|安装前读取 LabLuaReaderFallback，默认关。状态区分仅优化读锁与完整事件通道。需重启，OptimizeLuaEvents 仍为总开关。|
|改 Plugin.cs 22、ReboundGuard/PUBLIC-PACKAGE.json 7–9、373、425、461、465、469、517、ReboundGuard/README.zh-CN.md 1–5|RC1 后另设 dev20 实验构建，ModVersion 仍为 1.0.0。工坊编号及依赖沿用原包，按构建号识别。|
|改 tools/bench/vanilla324/fixed.py 102–127、146–148、154–157、173–182、295、302|保留旧 AI 实验限制。增加 Linux 三方导出选项，要求执行标志、预期版本、逐步世界计数和主线程数据完整，拒绝加载失败的空白对照。|
|改同目录 test_capture.py 22–35、新增 pep41.py 全文|增加角色和构建不符的负例。复用 fixed 的读取和统计，按独立进程复算，不合并预跑。|
|改同目录 StartupHook.cs 168，新增 ReaderCheck.cs 全文|私有专服显式设置 RA_READER_CHECK=reader 或 native 后才运行。在独立锁上检查取消、嵌套读取、写入阻塞、读者等待及预热后的托管分配。超时或状态错误直接中止该次测试。|
|改 README.md、HANDOFF.md、PROJECT_STATUS.md 第 3 行，新增本报告全文、release/1.15.41/RuntimeAccelerator-1.0.0-dev20.zip 全包|接续入口、实验开关和候选下载。只打包模组文件。|
|新增 [匿名原始数据](bench-data/ra-100-pep41/) 全部文件|每个进程保留 .frames.csv 逐 Tick 数据、.frames.json 构建及场景、.cpu.csv 主线程时间、.world.csv 实体数量。m 为 master，d 为 Dev，r 为 RA RC1，reader 和 native 为 dev20 的实验开关两组。|

## RC1 对照结果

|指标|RA RC1|PEP master|PEP Dev|相对 master 改善|相对 Dev 改善|
|---|---:|---:|---:|---:|---:|
|每秒模拟步数|16.650|13.759|10.711|+21.01%|+55.45%|
|P95 ms|106.14|140.85|183.22|+24.64%|+42.07%|
|P99 ms|255.49|206.55|271.03|−23.69%|+5.74%|
|主线程每步分配 B|2875105|2936636|2795224|+2.10%|−2.86%|
|主线程每步 CPU ms|59.53|73.78|93.95|+19.32%|+36.64%|
|窗口内 GC 暂停 ms|933.86|775.22|645.44|−20.46%|−44.69%|

每端的两次数据分散。RC1 单次 P99 为 335.89 和 175.09 ms，按 160 步样本的第二慢一步确定，排序不稳。d5 采集期间执行过短时文档检查。上述比较用于选方向，尚未通过 20% 目标。优先调查主线程分配和 GC，再用更长窗口验证。容量、16/32 人、重 MOD、同步重连、长期稳定性和客户端非帧率成本均待测。

## dev20 读锁实验

Linux 服务端使用本轮源码构建的 LuaCs，客户端编译用本地 1.0.124 辅助依赖。1.15.41 双端离线编译、公开和内部重复特性隔离及下游绑定检查通过。客户端图形程序未运行。专服用实际 C# 加载路径。实验的读锁审核仅对这次加载进行，未覆盖运行中新增 Harmony 补丁、锁对象身份依赖或长期并发压力，因此默认关闭。

在相同的私人场景中，设置 REBOUNDGUARD_SETTINGS 指向独立设置文件，LabLuaReaderFallback=true 对应 RA_READER_CHECK=reader，false 对应 native。按 reader20、native20、native21、reader21 串行重启。每次开局前单独创建锁，取消请求、两个读者阻塞写入、持有写锁时阻塞新读者、最后再写入的检查都须通过。预热 2000 次，随后计量 10 万次无竞争读锁的线程分配。游戏数据来自之后的独立窗口。首次 reader20 的启动期并行了离线编译。所有进程仅测主线程读取，无法据此判断高争用场景。

### 实测及取舍

两次实验均从 16,000,160 B 降至 160 B，每次读锁平均减少 160 B。两次反序对照的整服主线程每步分配分别减少 100,129 和 101,616 B。GC 暂停在两个配对中均下降，但吞吐也均下降。

|指标|关闭实验|开启实验|改善|
|---|---:|---:|---:|
|每秒模拟步数|17.191|15.108|−12.11%|
|P95 ms|91.66|99.86|−8.95%|
|P99 ms|215.78|194.36|+9.93%|
|主线程每步 CPU ms|56.83|66.21|−16.50%|
|主线程每步分配 B|2867833|2766960|+3.52%|
|160 步 GC 暂停 ms|1138.10|848.27|+25.47%|

仅各两次，首对 P99 实际变差，尚不能确定主线程时间增加的原因。维持默认关闭，现阶段不推荐发布。下一轮在单进程交替读锁模式下验证调用量、争用和每步 CPU 差异，另测带真实订阅者的混装场景。只要 CPU 回归可重复，就停止推广该路径。先查高频事件发布与回调分配，逐个核实新版 LuaCs 的行为。

[逐轮复算](bench-data/ra-100-pep41/summary.txt)及[编译与故障摘录](bench-data/ra-100-pep41/checks.txt)均为新增记录。新增 13 组共 52 份数字采集文件，包含三组预跑、六组三方对照和四组读锁消融。初次运行 Python 测试因临时盘满失败，切换到有空间的临时目录后 3 项通过。压缩包从清单重新生成，128 文件逐字节复核通过。

## 追加同局读锁交替实验

dev20 的独立进程试验同时改变了补丁是否安装和是否走快速路径。为测量已安装前缀的内部开关成本，本轮用同一份 dev20 创建两个私有 Linux 专服进程。两场均确认仅安装读锁优化。A 关闭 OptimizeLuaEvents，读锁经过前缀后走原方法。B 开启该开关，复用现有快速路径。其他五个 LuaCs 事件均保持原生。主线程运行探针，每 8 步换一组，每 16 步包含一次 A 和一次 B。用两种互补顺序平衡场景运行到特定步时的负载波动。沿用上文的场景、依赖和零连接条件。两个进程之间仍可能发生模拟分歧，GC 可能由前面许多步的分配触发。

复现时沿用上文读锁测试设置，RA_READER_CHECK=reader、LabLuaReaderFallback=true，逐轮设置 RA_READER_PAIRS=ABBABAAB 和 BAABABBA，RA_FIXED_TICKS=384，RA_WARMUP_TICKS=32，RA_WORLD_COUNTS=1，RA_LINUX_CPU=1。导出时同目录保留 ticks.csv.reader，使用 --expect v11541-dev-1000-20。首次运行测试进程外部上限为 150 秒，反序进程外部上限为 300 秒，两轮均按相同的模拟步数采集。游戏内部超时逻辑沿用原版。

### 追加文件明细

所有代码位于 tools/bench/vanilla324，改动仅供测试。未删文件或功能。发布包仍为上文的 dev20。

|文件和位置|前后逻辑及影响|
|---|---|
|修改 ReaderCheck.cs 5、11–65、78|从单次启动检查扩展到可选同局交替。在独立读锁模式核验后才绑定开关和计数器，每步存内存，结束恢复开启并导出。诊断窗口重置计数器会导致实验失效。|
|修改 StartupHook.cs 112、152、337|在原探针配置、计时边界、保存阶段接入检查。未指定实验时不切换开关。|
|修改 fixed.py 114–132、177–182、233–237 和 test_capture.py 36–55|导出前检查序列与实际命中。增加两种顺序以及缺行、错位、误命中、计数回退和空跑的反例。|
|新增 reader_pairs.py 全文|核对每步工作量，逐进程算各指标，再将两个进程相同步号的相反处理配平。另列去掉含 GC 暂停的整对数据的敏感性结果。|
|新增 [reader-pairs 原始记录](bench-data/ra-100-pep41/reader-pairs/) 全部文件|每场包含 .frames.json、.frames.csv、.cpu.csv、.world.csv 和 .reader.csv。summary.txt 由 python3 -IB tools/bench/vanilla324/reader_pairs.py 重算。|
|修改本报告追加章节及 HANDOFF.md 第 3 行|保存实验条件、局限及后续交接。|

### 同局结果与决策

|顺序|快速读取次数|竞争或取消回退|每对主线程 CPU 降幅中位数|CPU 获胜对数|每对分配降幅中位数|
|---|---:|---:|---:|---:|---:|
|ABBABAAB|101432|0|−10.13%|8/24|−1.84%|
|BAABABBA|100789|0|+7.53%|16/24|+5.41%|
|相同步号配平|202221|0|−2.77%|11/24|+3.90%|

两次均完成 384 步。配平后每 16 步一对，步间隔中位降幅 −0.18%，12/24 对改善。排除有 GC 的 3 对后，剩余 21 对的 CPU 降幅为 −2.74%，每步分配降幅 +4.19%，步间隔降幅 −2.68%。第一场 GC 暂停在第 24 和 266 步，均为 B。第二场在第 17、23 和 256 步，均为 A。两次尖峰集中在相近模拟阶段，不能据此把长帧归因到读锁。配平后的小幅 CPU 劣势也不支持把之前的 12.11% 吞吐回归全部归因到该调用。A 仍经过已安装前缀，未测前缀本身的固定成本。384 步窗口不足以测长期 GC 频率。

保留默认关闭并停止扩大该路径。下一轮在 324 角色场景按模拟步号定位分配来源，优先比较 17–24、256–266 及邻近步骤的 AI、物品、物理与 GC。4 项采集测试通过，原有 pep41.py 汇总逐字节一致，探针编译无警告或错误。与此前跨进程的绝对速度差异较大，不能拼接成 PEP 对照。

## 324 角色逐步分配定位

沿用上文 Linux 环境，研发基线 c84cb0d。再次回读 PEP 两分支，提交与上文一致。本轮只测 dev20 默认设置，无接收端。8 名初始船员，另生成 139 只 tigerthresher、2 只 hammerhead 和 175 只 crawler。各场预热 32 步，再独立测 384 步。保持原版更新、消息和 GC 策略。设置 RA_ALLOCATIONS=1，细分场另设 RA_ALLOC_CREW=1。两种采样分别导出 .alloc 和 .crew，不能把两场字节数相加。下载[匿名数据](bench-data/ra-100-pep41/allocations/)后在仓库执行 `python3 -IB tools/bench/vanilla324/allocation_windows.py` 复算。

|重复场|主线程 B/步|Character.UpdateAll|Ragdoll.UpdateAll|MapEntity.UpdateAll|World.Step|GC 暂停所在步（毫秒）|
|---|---:|---:|---:|---:|---:|---|
|alloc1|2,763,230|75.04%|12.03%|10.07%|0.67%|17（1142）、250（801）|
|alloc2|2,772,332|75.31%|11.95%|10.01%|0.66%|16（1782）、247（957）、270（123）|

两场每个大类都实际调用 384 次。第 17–24 步主线程每步平均分配 5.75、5.96 MB，其中角色占 5.09、5.29 MB。第 256–266 步回落到 3.05、2.88 MB。第二波长暂停提前到第 250、247 步，前者当步仅分配 1.80 MB。暂停时长来自全进程累计暂停差值，可能与代际计数跨步，不能仅凭当步大户认定暂停原因。物理步的分配占比小也无法说明物理 CPU 开销小。

|细分场|EnemyAIController.UpdateTargets 调用|平均 B/次|占主线程分配|17–24 步选目标 MB/步|全场最长 GC 暂停|
|---|---:|---:|---:|---:|---:|
|crew1|1694|406681|62.57%|4.93|1111 ms（第 227 步）|
|crew2|1719|406662|63.15%|4.23|1496 ms（第 15 步）|

两次 EnemyAIController.Update 均进入 121344 次。选目标数字包括未另行插桩的下游方法。两场分配均超过六成，第一场早期高分配窗口并未伴随长暂停。四次运行的初始物品数量允许不同，采样窗口内各项规模校验均通过。四场分两批构建，后两场增加 crew 模式，导出统一按文件后缀校验。6 项单测通过，探针构建零警告零错误。未测试客户端、联机、混装、长局或吞吐提升。

日志中 AI 优先级快速路径已安装，未测该补丁命中。Lua 桥、引用枚举及事件快速路径受版本或补丁检查保护，保留回退。专服缺 steamclient.so，隔离 Lidgren 可开局，不代表 Steam 接入。原版 1.15.41 程序集 UpdateTargets 在 IL_015f 为每个候选创建捕获对象，IL_017b 才判断是否忽略。此处及标签查询各自占比仍未知。[dev12 的两项实验](RA-1.0.0-dev12.md)已经覆盖该方向。下一轮复用 EnemyScan.cs 和现有四组消融，在 dev20 对照局部捕获及物品规则，并用相同输入核对候选顺序、首选目标和回调次数。细分插桩可能触发同方法兼容保护，消融时关闭本探针，核对 scans/rules 实际命中。维持默认关闭。

### 文件与边界

- 新增 `tools/bench/vanilla324/AllocationSamples.cs`。原有整步计数看不到来源。Bind 在隔离副本加载指定方法，Enter/Exit 按主线程调用栈切换记账，父级扣除被测子级。Mark 丢弃预热，Save 在结束时集中写盘。其他线程、原生内存及未覆盖的调用不能归入所测方法。未覆盖的主线程分配单列 outside。
- 修改同目录 `StartupHook.cs` 的 AfterNetwork、BeforeTick 和 Finish，分别接入安装、切步、导出。实验探针会改变方法包装及耗时，仅用于定位。未设开关不安装这组补丁。与读锁、标签交叉及扫描消融分开运行。
- 修改 `fixed.py` 的 SIDECARS、allocations 和导出校验，原来只有总量，现在拒绝文件与日志不符、缺行、越界、无调用却有分配、全场未命中的探针。修改 `test_capture.py` 覆盖两组格式、混用及异常。新增 `allocation_windows.py` 复核版本、规模、调用和分配占比。
- 数据目录每场新增 .frames.json（环境和计数）、.frames.csv（逐步总量）、.world.csv（规模）、.cpu.csv（线程 CPU）及 .alloc.csv 或 .crew.csv（独占字节和次数）。修改本节和 HANDOFF.md 首段，保留旧实验。无删除。未修改游戏、工坊包及 RA 默认逻辑。

## dev20 怪物目标扫描四组消融

沿用上述 1.15.41 Linux 专服与 1.15.38.1 内容，研发提交 82b1c97，默认配置另开 LabCandidateLocals 和 LabItemTargetRules，关闭 LabItemTagScreen。未加载分配细分探针，未修改发行包。两次独立启动，零连接，预热 120 步，每次测 640 步。A 关闭两实验，B 仅复用未逸出的局部捕获对象，C 仅优化物品规则列表枚举，D 两者开启。所有组保留 RA 其他优化和已安装的入口检查。四步一组，按 ABDC、BCAD、CDBA、DACB 轮换。每 16 步分别与 A 比较，再取 40 个降幅的中位数。A 不代表无 RA 的游戏。

|场次与指标（相对 A 的配对中位降幅）|B 局部捕获|C 物品规则|D 同开|
|---|---:|---:|---:|
|a 主线程分配|21.28%|19.33%|38.00%|
|b 主线程分配|23.03%|24.12%|39.63%|
|a 主线程 CPU|2.64%|10.85%|16.17%|
|b 主线程 CPU|2.75%|6.30%|4.98%|
|a 步间隔|2.63%|10.86%|17.09%|
|b 步间隔|2.62%|6.15%|5.00%|

两场 D 分配均为 40/40 组改善，主线程 CPU 为 24/40、23/40。排除有 GC 的整块后 D 分配降幅 39.13%、39.63%，CPU 降幅 16.96%、5.20%。B 排除 GC 后 CPU 仅改善 0.57%、1.31%。D 在测量期分别命中局部捕获 706、682 次，物品规则 2291196、2215355 次。A 两项均零命中。计数不同说明各组并未处理完全相同的查询流。

**尾延迟未通过。** a 的 A→D 平均步间隔 161.45→130.02 ms，P99 380.73→288.60 ms。b 则为 187.07→188.67 ms，P99 416.88→978.12 ms。b 的第 457 步 GC 暂停 658.09 ms，第 464 步即便无 GC 也耗时 876.70 ms。每组仅 160 步，分布尾部受少数极值影响，回收也可能来自前一组分配。不能认定 D 导致尖峰或保证更快。实验保留关闭，下轮用独立进程交错 D/A、增加非空目标及同分决策对照。未覆盖 16/32 接收端、同舟共济或重连，未跑新的 PEP 排名。

### 复算与文件变化

- [StartupHook.cs](../tools/bench/vanilla324/StartupHook.cs) 的 BindFlags、BeforeTick、Finish 从仅记录结束计数，改为在 RA_SCAN_ABLATION=1 且 RA_SCAN_COUNTS=1 时预编译两个静态字段读取器，在相邻边界做差，结束后一次写入。原始启动及预热次数单列，避免它们冒充某个测量组的命中。实验开关只用于有 .ra-isolated-lab 的专服副本。
- [fixed.py](../tools/bench/vanilla324/fixed.py) 的 scan_counts 和导出校验新增 dev20 独立采集格式，检查平台、构建、实体、线程 CPU、每组实际执行、未启用时零命中和首尾计数守恒。[test_capture.py](../tools/bench/vanilla324/test_capture.py) 新增错组、计数漂移、重置及空组反例。导出沿用上文命令，去掉 --expect，保留 --linux-private。原跨项目对照继续拒绝消融数据。
- [linux_ai.py](../tools/bench/vanilla324/linux_ai.py) 保留默认 dev12 汇总，新增 `python3 -IB tools/bench/vanilla324/linux_ai.py --dev20` 读取[匿名数据](bench-data/ra-100-pep41/scans/)，按场报告，并额外剔除有 GC 计数或暂停的整块作敏感性分析。每场新增 .frames.csv、.frames.json、.world.csv、.cpu.csv 和 .scans.csv。保留全部长帧。新增 summary.txt 和 offline.txt 分别保留复算输出及程序集测试输出。
- [EnemyChecks.cs](../tools/crew3check/EnemyChecks.cs) 在原单次重入检查后增加固定种子 256 组输入，每组按四种开关回放，覆盖重复候选、随机位置重入、候选反序、标签修改及预制件变化。对照输出列表身份与顺序、访问序列、回调次数、空选择与命中计数。使用 1.15.41 真实服务端程序集及离线构造对象，RA_CHECK_ENEMY=1。1024 条回放通过，晚到冲突回退通过。候选在 ShouldBeIgnored 被过滤，尚未覆盖真正命中目标后的攻击决策、委托逸出、非空首选及同分目标。没有对真实游戏重复执行更新。
- 修改本节和 HANDOFF.md 首段，无文件删除。实验计数会产生少量测量开销，四组均带相同计数读取器。两次构建（专服探针、离线验证器）均无错误或警告。没有改变玩家默认配置、模拟顺序、画质或网络行为。

## dev20 独立进程复验

基线 e03f68c。在同一台两核配额 Linux 机器按 A、D、D、A 顺序逐场重启，避免上轮同一堆内切换配置引起的 GC 跨组干扰。A 是 dev20 关闭局部捕获和物品规则的默认配置，连这两处补丁也未安装。D 打开 LabCandidateLocals 与 LabItemTargetRules。两组均关闭 LabItemTagScreen。原版内容 1.15.38.1，服务端 1.15.41.0，LuaCs，零接收端。沿用 Berilia 和 epaudit34。每场预热 120 步后采 512 步，强制逐步核验 324 名存活启用角色、5680 件物品、15615 个物理体和 16015 个世界刚体。每场独立生成世界，实体规模一致不能保证工作量逐步相同。各方向仅一对，不能排除云端调度变化和不同 AI 状态。

|进程|模拟步/秒|P95 ms|P99 ms|线程 CPU ms/步|主线程 B/步|累计暂停 ms|捕获 / 规则命中|
|---|---:|---:|---:|---:|---:|---:|---:|
|1 A|9.591|187.73|262.04|104.18|2784446|1683.51|0 / 0|
|2 D|8.496|200.79|262.06|117.64|1865479|1059.27|2238 / 7260017|
|3 D|5.805|296.00|423.22|171.86|1867590|2459.01|2245 / 7287229|
|4 A|10.660|154.58|204.78|93.47|2797506|1020.59|0 / 0|

**未通过性能准入。** D 相对相邻 A 的每步分配下降 33.00% / 33.24%，吞吐下降 11.42% / 45.54%，P99 增加 0.01% / 106.67%。第 3 场第 306 步耗时 2725.59 ms，记录暂停 2407.76 ms。第 3、4 场平均 CPU 时间每步相差 78.39 ms，即便扣掉第 3 场全部暂停，时间差仍很大。不能从分配降幅预测暂停或吞吐。不能将两对差距直接当成因果估计。第 3 场相较第 2 场配置相同而吞吐也相差约三成。

上轮同进程 A 保留两项改写入口，本轮 A 不安装这两项。下一轮增加已安装但关闭的独立进程，隔离补丁包装及运行时编译差异，再分拆 B、C，按相同工作量检查实际 CPU 热点。暂不默认开启。未新增 PEP 同场比较、混装、16/32 端、重连或长局证据。PEP 远端 master 与 Dev 仍分别为 2d3e9ea 和 efac4e6e。

### 复验改动

- 修改 [StartupHook.cs](../tools/bench/vanilla324/StartupHook.cs) 的安装检查、BeforeTick 和 Finish。新增隔离实验变量 RA_SCAN_PROCESS=A 或 D。此前仅有进程内开关切换，这次只读核验两个开关、补丁状态及计数起止值。读取在预热结束和测量结束各一次。与四组切换、分配细分和读锁实验互斥。运行时用 REBOUNDGUARD_SETTINGS 指向相应私有配置，保留 RA_LINUX_CPU=1、RA_WORLD_COUNTS=1。
- 修改 [fixed.py](../tools/bench/vanilla324/fixed.py) 的导出和 process_counts。A 必须全程零命中，D 两个计数必须分别增长。沿用 --linux-private --expect v11541-dev-1000-20。修改 [test_capture.py](../tools/bench/vanilla324/test_capture.py) 添加预热误计、路径未执行、计数回退、错组反例。
- 新增 [scan_process.py](../tools/bench/vanilla324/scan_process.py)，执行 `python3 -IB tools/bench/vanilla324/scan_process.py` 复算。新增[独立进程数据](bench-data/ra-100-pep41/scan-process/)每场四份文件 .frames.csv、.frames.json、.cpu.csv 和 .world.csv，另存 summary.txt 与 offline.txt。更新本节、交接和状态。没有删除文件，未改默认开关或工坊包。
- 修改 [EnemyChecks.cs](../tools/crew3check/EnemyChecks.cs) 的四组回放，从只对照候选访问与标签，扩展到对照实际 TryGetHighestPriorityTarget 的返回值和规则对象身份。固定种子 256 组非空规则输入，170 组最高分并列，四种配置共 1024 次比较均通过，含同分按原序取首项。直接调用规则选择器，不代表已通过完整 UpdateTargets 非空实体攻击回放。原有空目标、嵌套回调、冲突回退仍通过。初次离线验证因临时目录空间不足在 Harmony 安装阶段中止，改为独立 tmpfs 后从头复跑成功。

## AI 补丁安装成本与局部编译实验

沿用上一节专服、内容和场景，以 7f7d2ef 为基线。每场新进程。A 不装两个实验，I 安装后在 120 步预热前关掉两个实验开关，保持原方法改写和原版分支。没有重复调用模拟。两场 I 关停、预热结束、512 步结束时均为 316 / 37288，测量命中为零。A 全程零。第一场 A 沿用前一版探针，后续探针新增 I 模式。首轮离线微测曾与第 2 场启动阶段共享 CPU，另作独立微测。

|进程|步/秒|P95 ms|P99 ms|主线程 CPU ms/步|B/步|
|---|---:|---:|---:|---:|---:|
|1 A|7.556|229.27|321.87|132.05|2770167|
|2 I|6.212|284.39|473.96|160.89|2992740|
|3 I|7.287|218.16|274.78|136.54|3015458|
|4 A|9.297|165.50|226.11|107.47|2776319|

两个方向 I 吞吐低 17.79% / 21.62%，每步分配高 8.03% / 8.61%。I 启动初期已运行过优化，独立世界的行为、负载和调度可能不同，不能把差距全部归因于方法改写。默认关闭时继续不安装。此处不代表相对 PEP 的结果。

### 文件变化与复算

- 修改 tools/bench/vanilla324/StartupHook.cs 的 ParkScanPatches、CheckProcessArm，新增 RA_SCAN_PROCESS=I，需以 D 的设置启动。fixed.py、test_capture.py 新增三边界相等检查及反例；scan_process.py 增加 --parked。原 A/D 复算不变。
- 新增 tools/crew3check/ScanMicro.cs，修改 Program.cs、EnemyChecks.cs 共用原有程序集对象。在 RA_CHECK_ENEMY=1 下按 RA_SCAN_MICRO=A/I/D 另起进程。独立计时 512 个被忽略候选的扫描和 24 条规则的物品查询，验证输出与命中。16 批，首 4 批保留但不计入中位数。新增 tools/bench/vanilla324/scan_micro.py 复算。[数据目录](bench-data/ra-100-pep41/scan-parked/)含四场 frames.csv、frames.json、cpu.csv、world.csv、summary.txt、28 进程 micro.csv、micro.txt 和 checks.txt。
- 独立微测 solo 中物品查询 A 为 1151 / 750 ns，I 为 3319 / 3317 ns，D 为 4784 / 3990 ns。物品规则路径需要重新设计。空候选扫描 D 的 512 项合计分配由 16384 B 降至 400 B，不能据此推算整服速度。
- 修改 ReboundGuard/CSharp/Server/EnemyScan.cs 的 ItemTargetRules.Scan，仅在实验路径测试 AggressiveOptimization，尝试首编译直接优化，可能增加首次编译开销并错过动态 PGO。D 为原 dev20，T 仅增加此属性。微测 compare、reverse、confirm 顺序为 DTTD、TDDT、DTTDTDDT。8 对中 6 对更快，2 对分别慢 2.02% 和 28.58%。未验证 T 整服收益，未调整默认值或准入。服务端编译、访问属性冲突、回调及规则身份回归通过。运行时改动在实验分支，既有包未改。

## Neurotrauma CS 首轮云端实服

并列目标为至少 16 人、巨量物品及大量 MOD 病症的完整兼容组合，不掉刻、不拉回。本次仅为隔离 Linux 专服开局验证。原版内容 1.15.38.1，服务端 1.15.41.0，LuaCs、RA dev20 默认设置，未启用 AI 实验。无图形客户端、零连接。无 Steam 注册。第一、二次隔离环境初始化因网络命名空间权限失败，调整挂载后在封闭网络完成以下两次。未更改游戏或工坊原件。

从[作者合集](https://steamcommunity.com/sharedfiles/filedetails/?id=3763414046)取得本体 3744761298 与 14 个扩展，补齐 Finka’s Mod Core 3756598473。使用 Steam 匿名公开下载，未复制扩展源码或分发它们。[更新记录](https://steamcommunity.com/sharedfiles/filedetails/changelog/3744761298)和 filelist 均为 2.1.2，启动横幅 2.1.1，程序集版本 1.0.0.0。按 Steam manifest 7838641819172769291 和文件摘要锁定，未用旧 GitHub Release。NTCS Adrenaline 的 3852775218 与其内置编号 3462275186 不同。保留原件并提示差异。

|场景|物品|状态条目首尾|步/秒|P95 / P99 ms|最慢 ms|超 16.67 ms 步数|
|---|---:|---:|---:|---:|---:|---:|
|工坊文件原样|3884|112→256|37.019|43.35 / 181.48|1215.62|327/600|
|仅映射大小写|4069|112→256|33.573|45.99 / 131.07|1788.25|380/600|

两次均为 Berilia、rant16、16 名 AI 船员，GameServer.Update 结束至下一次结束的墙钟间隔，120 步预热后 600 步。首尾计数无法证明全程恒定。状态条目含基础状态和增益，未确认每条都属于 NT，也未造病。没有 16 位在线玩家、巨量负载、回弹、整局稳定性或 RA 对照数据。物品数量不同，不得把差值解读为补丁效果。两次都未稳定达到 60 步/秒。

NT 汇报 11 个 Lua 扩展，Finka 单独报告初始化。NT Boxed Supplies 的 lua/Scripts/tofunction.lua 在 Linux 实际为 Lua/Scripts/tofunction.lua。第二场仅用 bwrap --ro-bind 将该扩展 Lua/Scripts 映射到同包 lua/Scripts，缺文件报错消失，尚未验证功能等价。两场均有 NeuroTutorial 初始化失败，之后 NT 本体出现启动横幅，不能据此前者判定本体缺失。尚未确认全部扩展正常运行。下一步隔离教程依赖及加载顺序，再在匹配内容、固定实体/病症数量下比较基线和 RA。记录真实位置纠正仍需有完整状态应用和预测的客户端，协议端不得代替真人验收。

### 新增文件及复跑

- tools/bench/ntcs/workshop.json 和 verify.py 锁定各包标识、依赖、版本与内容签名。用 python3 -IB tools/bench/ntcs/verify.py 下载根目录，按工坊编号分目录，排除下载工具缓存。16 包共 45 个 Afflictions XML 声明，不等于病症数量。
- NtLab.csproj、StartupHook.cs 仅供隔离专服。传入 GameDir 编译，用 DOTNET_STARTUP_HOOKS 加载 NtLab.dll，设置 RA_NT_PRIVATE=1，要求副本有 .ra-isolated-lab。仅在私有网络使用，会发起巡回并在记录后退出。配置顺序为 LuaCs、RA、3756598473、3816467889、3816468932、3816469440、3820738363、3821023763、3744761298、3816468450、3816471654、3816472416、3816469939、3845935453、3849182288、3852775218、3843288059、3648510948。探针仅观察主线程分配及全进程暂停，不改病症、协议和确认。
- report.py 接受专服日志、nt.csv、无扩展名输出路径，提取数值和固定告警。test_report.py 反例覆盖行缺失、版本或人数不符、重复结束。新增[匿名证据](bench-data/ra-100-ntcs/)的 stock 与 alias 各一份 CSV 和 JSON。不保存聊天与玩家标识。两专项均无删除，更新 HANDOFF.md、PROJECT_STATUS.md 首段和本报告。
