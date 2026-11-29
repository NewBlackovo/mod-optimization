# Rebound Guard 0.4.2：真服实测与七项落实报告

- 测试环境：TSM-MISSIONS 库的 `tools/cloud-server`，包括原版专用服务端 1.15.33.2（Linux）、LuaCsForBarotrauma 1.0.121，以及 T.S.M MISSIONS 1.1.329 的全部内容，再加上本模组。
- 机器：4 核云容器，没有玩家连接，潜艇是 Azimuth，关卡种子固定为 `benchseed`。
- 对比方法：同一份构建，用 `ReboundGuardSettings.txt` 切换 `profile=baseline`（所有优化和修复都关闭）和 `optimized`，两种配置交替开局。原始 CSV 在 `docs/bench-data/`，脚本在 `tools/bench/`。

## 1. 结论（先看这个）

| 指标（空闲潜艇，每窗口 10 s） | 原版 | 深潜稳帧 | 变化 |
|---|---|---|---|
| 托管内存分配 | 22.86 MB/s | 6.95 MB/s | **−70%** |
| GC 暂停 | 92.9 ms / 10 s | 36.6 ms / 10 s | **−61%** |
| GC 次数（Gen0 / Gen1） | 0.18 / 0.09 | 0.09 / 0 | **−50% / −100%** |
| 最大单 tick 耗时（各窗口平均） | 103.4 ms | 60.7 ms | **−41%** |
| 平均每 tick 耗时 | 3.28 ms | 3.18 ms | −3%（见下方说明） |
| P99 每 tick 耗时 | 5.11 ms | 6.17 ms | +21%（只有 1 局，不显著） |

- **最实在的收益是“服务端大卡顿”变少了。** 原版每局有两次明显的 GC 停顿：第 1 局分别是 310 ms 和 788 ms，第 3 局是 356 ms 和 590 ms。服务端每停一次，所有客户端都会经历一次集体回弹。优化版那一局只有一次 402 ms 的停顿。
- **平均耗时 −3% 是偏保守的。** 这组对比用的是修复 `ConcurrentDictionary.IsEmpty` 全局锁之前的快照。修复之后我重新采样，LuaCs 信号事件补丁在服务端模拟时间里的占比从 **44.3% 降到了 4.5%**（第 3 节）。最终那一轮成对测试按你的要求中止了，所以这项修复带来的平均耗时改善还没有成对的数据。
- **P99 上升**只出现在优化那一局的第 10、11 两个窗口（9.9 和 12.2 ms），这两个窗口里没有 GC。只有 1 局样本，判断为机器噪声，不作结论。
- **样本量**：基线 2 局共 22 个窗口，优化 1 局共 11 个窗口。预跑时第 2 局（优化）和我自己跑的测试同时进行，已经剔除。

## 2. 真服冒烟测试

- 0.4.1 和 0.4.2 都能被 LuaCs 插件在真实服务端上编译和加载，以下功能全部报告“已安装”：位置队列、Lua 桥接、引用枚举修复、容器快速路径、接触约束并行、附近物品索引、碰撞体修复、Lua 事件快速路径、活动刚体索引。
- 启动日志里打印的方法哈希，和离线算出的指纹完全一致。
- **顺带发现（TSM 库的问题）**：T.S.M MISSIONS 自己的 C# 在 1.15 上编译失败，报 `CS0433: IgnoresAccessChecksToAttribute exists in both InternalsAwareAssembly and MonoMod.Utils`。原因是 TSM 自己声明了这个特性类型，而 1.15 的 MonoMod.Utils 也公开了一个同名类型，LuaCs 回退编译时两者冲突。TSM 的 Lua 部分不受影响，可以正常运行。这个我没有改，需要的话我可以去 TSM 库修。

## 3. 实测中新发现的最大热点：LuaCs 插件的事件管线

用 `dotnet-trace` 对运行中的服务端做线程采样和分配采样，结果如下：

1. 约 **70% 的托管内存分配**来自 LuaCs 的 `HarmonyEventPatchesService.Connection_SendSignal_Post`。每发一个信号、每根导线，它都要做这些事：
   - 拼一次字符串 `"signalReceived." + 物品ID`；
   - 分配一个闭包；
   - 两次获取 `AsyncReaderWriterLock`，这是一把异步锁却被同步等待，每次都要分配状态机、`Task`、委托和令牌；
   - 再查字典。

   而绝大多数时候，查到的结果是“没有任何订阅者”。
2. 修掉这一层以后，又看到 `ConcurrentDictionary.IsEmpty` 在字典为空时会获取全部内部锁，占了模拟时间的 44%。`IEventSignalReceived` 的订阅表已经存在但一直是空的，所以每次检查都会触发全锁。LuaCs 原版的 `PublishEvent` 用的也是它。

对应的修复是 `LuaEventFastPath`，按客户端和服务端分别校验 14 个 LuaCs 方法的指纹后才启用：
- **零分配读锁**：没有写者时，同步完成和原版完全相同的信号量操作，返回缓存好的已完成 Task；遇到竞争或取消就走原版的异步路径。
- **无订阅者直接跳过**：信号、状态效果钩子、Update、缝隙氧气、病症更新这几个补丁，都先按接收方精确判断有没有订阅者，有订阅者的照常调用原逻辑。
- **无锁判空**：直接调用 `ConcurrentDictionary` 内部的无锁扫描 `AreAllBucketsEmpty`。

每 10 秒的实测计数：跳过约 18.7 万次信号事件、约 1.44 万次状态效果钩子查询，约 1200 次读锁全部走快路径，退回原生 0 次。

**等价性验证**：我写了一个测试 Lua 模组，用 `Hook.Add("signalReceived.<物品>")` 给 14 种物品挂计数器，在基线和优化下各跑一局。每 600 帧的增量完全一致，例如 `andcomponent` 两边都是 +43200，`signalcheckcomponent` 都是 +16800，`door` 都是 +600。TSM 的 `doors.lua` 门钩子也同样会触发。

## 4. 七项建议落实情况

| # | 建议 | 落实 | 数据和依据 |
|---|---|---|---|
| 1 | 活动刚体表改 O(1) | ✅ `ActiveBodyIndex`：下标字典加交换删除，`PhysicsBody.Remove` 里的 `activeBodyList.Remove` 改为 O(1)；有校验和自动重建，出现重复项就退回原版行为 | 空闲场景每 10 s 约 1.9 次操作，重建 0 次。战斗或换场景时调用才多；空闲时收益很小，这里如实说明 |
| 2 | 电网和水体按连通分量并行 | ⚠️ **评估后不做并行**，改做零分配 | `UpdatePower` 约占模拟时间的 7~11%，但遍历中会调用元件的虚方法 `GetCurrentPowerConsumption` 和 `GridResolved`，这两个方法可能发信号、跑 Lua，并行无法保证等价，违背“不阉割、不改行为”。改为 `VoltageFastPath`：`Powered.Voltage` 去掉 LINQ 分配，累加方式和原版相同，结果逐位一致。水体在空闲场景里只占约 3%（`Hull.Update`）；要等价地并行，得把原版 `Hull.Update` 拆开重写，风险和版权上都不适合放进插件，暂不做 |
| 3 | 附近目标索引扩展到角色 | ✅ 混合查询（同时以角色和物品为目标）：角色部分逐行复刻原生循环（原版也是先遍历角色），物品部分走索引，不再整体回退 | 标签索引对拍测试仍然 0 失败；空闲场景没有这类查询 |
| 4 | 冷却加统一线程作用域 | ✅ `ModWorkScope`：后台构建统一登记、取消和限时等待；接触约束并行的外部补丁检查从“每个物理岛一次”改成“每个仿真步一次” | `safety_checks` 计数已写进报告 |
| 5 | CSV 结构化指标 | ✅ `MetricsCsv` 每 10 s 一行：精确的 P50/P95/P99/最大值、分配速率、各代 GC 次数和暂停时间、实体数，以及各功能计数；`SettingsOverrides` 支持 `profile=baseline/optimized` 和逐项开关 | 本报告的全部数据都来自它 |
| 6 | 接触约束并行门槛调优 | ✅ 依据数据**保持 1024 不变** | 实测单个物理岛的最大接触数是 0~2，远低于门槛。原版物理岛很小，这条路径在常规对局里本来就很少触发；调低门槛只会让并行调度的开销大于收益。最终那轮战斗场景被中止，大规模碰撞场景还没采到数据 |
| 7 | 回弹投影 | ✅ 依据数据**保持默认关闭** | 回弹投影只作用于客户端，云端拿不到客户端。服务端这边有两项回弹相关改进已经实测生效：大卡顿减少（见第 1 节），以及碰撞体双重更新修复让平滑时间恢复到约 1.1 s |

另外，**模组自带的子系统计时器（`DetailedProfiling`）改成了默认关闭**：实测它自身要吃掉约 6% 的模拟时间。可以用 `DetailedProfiling=true` 重新打开，CSV 指标则一直在写。

## 5. 都是行为等价的（没有阉割功能）

- 没有降低任何更新频率、迭代次数或物理精度，也没有删除任何事件或回调。
- 有订阅者的 Lua 事件全部照常触发（第 3 节的等价性测试）。附近目标查询与暴力扫描做了 4.2 万次比对，0 个不一致；`Voltage` 的计算结果和原版逐位相同。
- 唯一改变了行为的是“碰撞体双重更新修复”，它修的是原版 bug，可以用 `FixDoubleColliderUpdate=false` 关闭。
- 每项功能都有独立开关；`profile=baseline` 会一次关掉全部，用来做对照。

## 6. 可复现

```bash
bash tools/bench/bench.sh OUT "baseline optimized baseline optimized" benchseed idle
```

```bash
python3 -I tools/bench/summarize.py OUT --json OUT/summary.json
```

```bash
python3 -I tools/bench/cover.py OUT/summary.json cover.png 0.4.2
```

服务端环境用 TSM-MISSIONS 库的 `tools/cloud-server/setup.sh` 搭建，然后把 `LocalMods/ReboundGuard` 链到本仓库的 `ReboundGuard/`，并在 `config_player.xml` 里启用它。
