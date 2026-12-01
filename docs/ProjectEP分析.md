# ProjectEP（Barotrauma Performance Enhanced）分析

- 工坊：3629459376（Windows，约 2.4 万订阅），另有 Linux 版 3632586273、macOS 版 3672543756；附属包 ProjectEP Network 3802023001
- 源码：GitHub `NotAlwaysTrue/BarotraumaEP`（原版游戏源码的 fork）。分析版本是 master `OBT/2.0.0/Preview-2`（2026-11-28，基于 1.15.33.2），另外看了开发分支 `Dev_4sh`（2026-11-29）
- 对照基准：FakeFishGames/Barotrauma master（1.15.33.2）

## 1. 它是怎么做的

**它不是插件，而是一份魔改的完整服务端。** 工坊包是 96 MB 的整套 `DedicatedServer.exe` 加 .NET 运行时，`filelist.xml` 用 `<ServerExecutable>` 让游戏内开服时选它；独立服务器则要从 GitHub Release 下载后覆盖安装。工坊上只有服务端，客户端不受影响。它直接改游戏和 Farseer 的源码，然后整体重新编译。

master 相对原版改了约 1200 行，主要有以下几块：

| 模块 | 做法 |
| --- | --- |
| **ThreadManager / WorkScope**（`BarotraumaCore/Utils/ThreadManager.cs`） | 统一管理线程生命周期：命名作用域、协作式取消（CancellationToken）、主线程任务派发队列（`TryInvokeOnMainThread`）、退出时按作用域等待所有任务结束再关闭派发。`RunParallel` 是对 `Parallel.For` 的包装，确保停机时会等并行循环退出 |
| **水体和缝隙并行模拟**（`Map/HullGapUpdateBatch.cs`，508 行） | 把 Hull 和 Gap 建成图，用 BFS 求连通分量；分量之间没有水的往来，所以可以按分量分组并行跑 `Hull.UpdateWater` 和 `Gap.UpdateWaterAndAir`。拓扑会缓存，舱室或缝隙增删、开关时调用 `InvalidateHullGapTopology()` 失效 |
| ↳ 工作量门槛 | 缝隙 ≥ 1536 个、待传播的漏水源 ≥ 16 个、单组 hull×漏水 ≥ 8192、波浪采样 ≥ 8192，至少 2 组有实际工作量才并行；否则走原版串行。不划算时会冷却 7~8 帧再检查（滞回） |
| ↳ 保持确定性 | 原版每帧会打乱 Gap 顺序；它保留这个顺序并按组分配，用“随机数 + 下标”排序复刻 LINQ 稳定排序的结果。客户端的粒子发射延后，按原顺序重放，保证粒子预算和 RNG 消耗一致。有火源、压载藻或 Hull/Gap 子类的情况直接回退。被淹深度用的 `AtDamageDepth` 先在主线程预取（它有惰性初始化） |
| ↳ 模组兼容 | `ModCompability`：涉及的约 50 个方法上只要有任何 Harmony patch，就不并行 |
| **Farseer 线程安全**（`DynamicTree`、`EdgeShape`、`ChainShape`、`World`） | 射线检测里共享的 `_raycastStack`、静态 `_edgeShape`、实例级 `_rayCastCallback` 都改成 ThreadStatic 或局部变量，使 `RayCast` 可以并发；新增 `World.RayCastBatch` 批量并行射线 API，并在所有 Body、Fixture、World 的修改入口加上 `ThrowIfRayCastBatchActive()` 守卫。**master 里还没有任何调用方**，目前是为后续准备的基础设施 |
| **服务端性能监控**（`ServerPerformance*.cs`、`HttpContent/`） | 按模块计时（Update、Networking），提供 HTTP 面板、CSV 录制、管理 API（改密码、结束回合、看日志等）；默认关闭，Bearer token 认证 |
| 其它 | `NetConfig.MaxPlayers` 改成 255；检测到 LuaCs 插件时会卸掉它的 `UpdatePriorityService`（与 EP 的更新路径冲突）；修了一些存档、回合开始的竞态 |

**开发分支 `Dev_4sh`（还没发布，+1191/-324 行）** 是下一步的方向：
- `PositionUpdateBatch`：每个发送 tick 先对所有角色、物品、潜艇的位置做一次快照，再按客户端并行筛选“这次该发哪些位置”，最后串行写包。
- `ServerEntityEventManager`：不再为每个客户端复制整个事件列表，改成只求下标区间。
- 寻路 `PathFinder` 优化、客户端光照遮挡批处理 `LosGeometryBatch`。
- `PhysicalCores` 和 `WindowsCores`：识别物理核心数，避开超线程。

## 2. 值得学的地方

1. **工作量门槛加滞回。** 并行之前先估算一下这一帧有多少工作，不划算就串行，并且冷却几帧再检查，避免每帧都付出调度和检查的开销。Rebound Guard 有门槛（比如 1024 个接触、8192 个刚体），但没有冷却，每次调用都会重新判断和检查外部补丁。可以给 `ParallelConstraintPreparation` 和 `NearbyItemIndex` 加上“连续 N 次不划算就冷却 M 帧”。
2. **按连通分量切分耦合模拟。** 水体模拟看起来是全局耦合的，其实以舱室图的连通分量为界天然隔离。这个思路可以推广到电网（`Powered.UpdatePower` 按电网分组）、信号网络这类图结构的子系统。这些是 Rebound Guard 还没碰的热点，也是 1.15 里新增农业系统（种植箱接电、发信号）之后负载会变重的地方。
3. **保持确定性的并行。** 有副作用的部分（粒子、RNG）在并行时只记录，并行结束后按原顺序重放。我们以后做任何并行，都应该把“共享 RNG 和全局计数器”列为必须显式处理的项。
4. **线程生命周期集中管理。** Rebound Guard 的后台索引构建 `Task.Run`、诊断日志线程、`Parallel.For` 各管各的，退出时没有统一的取消和等待；`DiagnosticLog.Stop` 只 `Join(500)`。可以学 WorkScope：一个模组级的作用域，Dispose 时统一取消并等待。
5. **常驻的低开销模块计时和可视化。** 我们现在每 10 秒往文本日志里写一段。可以输出 CSV 或结构化数据，方便画曲线、做 A/B 对比，这也正好解决“优化程度有多大”很难量化的问题。
6. **Dev_4sh 的“先快照、并行筛选、串行写入”三段式**，适合网络发送这类“读多写少、写入必须有序”的路径。它和我们的位置队列成员索引是互补的：我们减少每次查重的开销，它把查重之前那一大段距离和间隔计算并行化。
7. **物理核心识别。** 我们用 `ProcessorCount / 2` 粗略估计核心数，在没有超线程或者核心是大小核的机器上会估错。

## 3. 缺点，我们要避开的

1. **替换整个可执行文件，每次游戏更新都会失效。** EP 必须在每个版本上重新 fork、合并、编译、发布，所以每次大版本更新都要连夜重来，工坊页也写着“NOT FULLY TESTED - EXPECT BUGS”“Server Crashes”。Rebound Guard 走 Harmony 插件路线，在新版上可以按功能逐个回退，这是我们最大的结构优势，要坚持。
2. **安全和信任成本。** 1.15 官方刚刚给代码模组加了“启用前警告”和“必须从工坊安装”的限制，`ServerExecutable` 让玩家直接运行一个第三方编译的 exe，审计门槛比源码模组高得多。我们坚持“源码随包、运行时编译、不分发游戏 DLL”。
3. **只优化服务端。** 客户端的 FPS、回弹、光照完全没碰（客户端改动只在 Dev 分支）。我们的客户端功能是差异化优势。
4. **兼容检查在热路径上分配内存。** 每一帧只要通过了工作量门槛，`ModCompability.HasPatches` 就会对约 20~45 个方法调一遍 `Harmony.GetPatchInfo(target)?.Owners`，而 `Owners` 每次都会新建 HashSet 并跑 LINQ（这正是我们 `PatchSafety` 注释里专门避开的写法），在热路径上制造 GC 压力。我们要继续保持“直接遍历五组补丁、不分配”的做法，并把检查结果缓存到每个仿真步。
5. **任何外部补丁都会静默关掉并行，并且不报原因。** 别的模组哪怕只是给 `Hull.Oxygen` 加一个只读的统计补丁，水体并行也会整体失效，用户却完全不知道。我们在 F3 控制台和报告里写明“回退原因：某某方法上有其他补丁”，这一点要保持，还可以更进一步，把冲突的补丁所属模组也打印出来。
6. **擅自改动其他模组的行为。** 它会主动 Unpatch LuaCs 的 `UpdatePriorityService`，只打一条警告。我们应该只关自己的功能，不去拆别人的补丁；需要改别人的东西时，像 `Optional/Install-KnownModFixes.ps1` 那样，必须用户手动选择、校验哈希并保留可恢复的备份。
7. **管理面板的默认值偏危险。** 默认监听 `*` 所有网卡，用明文 HTTP 传 Bearer token（同一网络里可被嗅探）；`TokenEnabled=false` 时，远程管理（改密码、结束回合）完全不需要认证。虽然默认关闭，但一旦开启就是一个远程控制面。我们如果做面板，应该默认只绑定 `127.0.0.1`，并且不允许关闭认证。
8. **为未来准备的代码先上了生产。** `RayCastBatch` 在 master 里还没有调用方，但给 Body 和 Fixture 所有修改入口都加了一次 volatile 读守卫，实际收益为零，却带来了复杂度和少量开销。我们坚持“研究路径默认关闭”（比如 `ParallelConstraintSolver = false`），并且在有实测收益之前不进默认路径。
9. **继承了原版的问题。** 第 6 节提到的 1.15 角色碰撞体每 tick 更新两次，EP 原样保留了。

## 4. 两者对比

| 维度 | ProjectEP | Rebound Guard |
| --- | --- | --- |
| 形态 | 整个服务端重编译、替换 exe | LuaCs C# 插件，用 Harmony 补丁 |
| 覆盖范围 | 只有服务端 | 客户端加服务端 |
| 适配新版 | 每版都要重新 fork 和编译，发布前无法优雅降级 | 按功能逐个回退；0.4.1 已适配 1.15 |
| 优化深度 | 深：能改数据结构、改 Farseer | 受限于补丁能触达的范围，但侵入性低 |
| 并行化 | 水体和缝隙按连通分量并行（已发布）；位置同步（开发中） | 接触约束初始化、标签审计（已发布） |
| 正确性策略 | 部分门槛加“有补丁就不并行” | 精确 IL 指纹、形状校验、可解释的回退原因 |
| 可观测性 | HTTP 面板和 CSV | 文本报告和 F3 控制台 |

**建议路线**：借鉴 EP 的“图分量并行”“滞回门槛”“统一线程作用域”“结构化指标”，用我们的插件方式和严格的回退机制来实现，先从电网或水体这类按图分组的子系统入手，同时把客户端作为差异化重点。

## 5. 实测对比（2026-12-01，PEP Linux 版 `OBT/2.0.0(assembly fix)`）

同一台云服务器，GC 按家用 CPU 设定（`DOTNET_GCgen0size=16MB`），怪物场景（船内 40 只、船外 20 只），原版和 PEP 在同一时段交替各跑 2 轮，每轮测 120 秒：

| 指标 | 原版 | PEP | 变化 |
| --- | --- | --- | --- |
| 平均 tick | 8.27 ms | 8.81 ms | +6.5%（在误差范围内，没有变快） |
| P99 | 15.1 ms | 15.5 ms | 持平 |
| 内存分配 | 28.4 MB/s | 28.9 MB/s | 持平 |
| GC 暂停（每 10 秒） | 54.9 ms | 59.7 ms | 持平 |

注意：这台云机器的速度会随时间漂移，同场景原版早先测得 10.74 ms，同一时段重测只有 8.01 ms。如果不是同时段交替测试，就会得出“PEP 快 20%”这种错误结论。

同一场景，深渊不卡相对原版（0.4.4 的同时段交替测试）：内存分配 −37%，GC 暂停 −30%，卡顿窗口从 1 个降到 0；平均 tick 基本不变（−1%）。

**为什么 PEP 在这里没有收益：**
1. 水体并行有很高的工作量门槛（缝隙 ≥ 1536 个等），普通潜艇达不到。
2. 只要它列出的 50 个方法上有任何补丁，它就不并行。**LuaCs 自己给 `Gap.UpdateOxygen` 打了补丁**（补丁所有者是 `LuaCsForBarotrauma.Events`），所以装了 LuaCs 的 PEP 服务器上，缝隙并行始终关闭；舱室并行没有被阻止。这一点已在真服上用 0.4.6 的检测确认。
3. 它启动时会卸掉 LuaCs 的 `UpdatePriorityService`，但实测并没有因此提速。

## 6. 0.4.6 的适配

- 深渊不卡全部 16 项功能在 PEP 服务端上都能正常装载，指纹全部通过（PEP 重新编译后，这些方法的 IL 没有变化）。
- 新增 `ProjectEpCompat`：通过 `Barotrauma.Plugins.ModCompability` 类型识别 PEP，读取它的三组目标方法。
  - 启动时自检：深渊不卡没有给其中任何一个方法打补丁，不会让 PEP 的并行失效（日志：`Rebound Guard patches none of its 50 water-batch targets`）。
  - F7 状态窗口和 10 秒报告显示 PEP 的舱室和缝隙并行有没有被补丁阻止，以及阻止它的补丁属于谁。
- 只读检测，不改动 PEP、LuaCs 或其他模组的任何补丁。
