# Runtime Accelerator 1.0.0 · 最终维护收官、全量审计与最优调优总报告

2027-01-02 · 分支 `research/ra-1.0`（基线 `3520ced`，`main` 保持已核验工坊 `dev13` `a2b4e7a`） · 潜渊症 `1.15.40.0` / `1.15.41.0` · 必需依赖 `LuaCsForBarotrauma`（工坊 `2559634234`）

[RC3 正式候选包](../release/1.15.41/RuntimeAccelerator-1.0.0-rc3.zip) · [RC3 双语工坊更新说明](../release/Workshop-1.0.0-rc3.txt) · [dev21 诊断实验包](../release/1.15.41/RuntimeAccelerator-1.0.0-dev21.zip) · [RC3 对比记录](RA-1.0.0-rc3.md) · [dev21 诊断记录](RA-1.0.0-dev21.md)

---

## 1. 最终定版结论与双发布包选型

本项目已完成从公开工坊基线（`dev13` / 线上 `dev18`）至 `RC3` 与 `dev21` 的全仓 129 个文件静态安全审计、Codex Cloud **32/32 离线复算与单测脚本全绿核验（含 42 项单元测试全部通过）**，以及双候选 ZIP 确定性复打包与逐字节校验。即日起项目正式进入**「1.0.0 仅维护模式（Maintenance-Only）」**：冻结功能范围，不再开发未经实服闭环的新优化特性，仅在未来游戏小版本热修或实服取证确有兼容回归时按最小清单维护。

### 1.1 双候选包核验参数与精确差异

| 核验维度 | 工坊正式候选主包 `RC3` | 维护诊断包 `dev21`（与 RC3 逻辑等价） |
|---|---|---|
| 归档路径 | [`release/1.15.41/RuntimeAccelerator-1.0.0-rc3.zip`](../release/1.15.41/RuntimeAccelerator-1.0.0-rc3.zip) | [`release/1.15.41/RuntimeAccelerator-1.0.0-dev21.zip`](../release/1.15.41/RuntimeAccelerator-1.0.0-dev21.zip) |
| 启动构建号（`BuildLabel`） | `v11541-rc-1000-3` | `v11541-dev-1000-21` |
| ZIP 字节大小 | `542,148` B | `542,859` B |
| ZIP SHA-256 | `55b4290cabbedcc22d1e54207fd3d4df183d8731790dca168d2929dddc71e33a` | `b40164b5586f6f2f4a052596dafe8bca9eb814ff9cf7e38f20598eb4f82370c9` |
| 游戏 `expectedhash` | `C72BB432CBD1D9D6AF667D4C82C920CC` | `C72BB432CBD1D9D6AF667D4C82C920CC` |
| 工坊编号 / `modversion` | `3848036735` / `1.0.0` | `3848036735` / `1.0.0` |
| 包内文件结构 | 129 个文件（`PUBLIC-PACKAGE.json` 校验 128 项 + `filelist.xml`），含 121 个 C# 源文件（18,246 行），0 个编译二进制/存档/私密文件 | 同左（`release/dev_package.py` 两次独立复打包逐字节一致） |
| 默认开关状态 | `Settings.cs` 中 **90 / 118** 项 `public static bool` 默认 `true` | 与 `RC3` **完全一致**（90 / 118） |

**两包仅存在 4 个文件差异**（其余 125 个文件逐字节相同）：
1. [`ReboundGuard/CSharp/Server/ItemSpawnEventOrder.cs`](../ReboundGuard/CSharp/Server/ItemSpawnEventOrder.cs)（`11,453 → 11,972 B`）：在原有 6 处 fail-closed 门控失败退出时，将共用日志细化为首个失败原因分类（`reason=missing`、`unreadable`、`fingerprint actual=S…` 或 `foreign_patch`），不输出本机路径或第三方包名，不放宽任何准入条件。
2. [`ReboundGuard/CSharp/Shared/Plugin.cs`](../ReboundGuard/CSharp/Shared/Plugin.cs)（`23,594 → 23,596 B`）：`BuildLabel` 由 `v11541-rc-1000-3` 更新为 `v11541-dev-1000-21`。
3. [`ReboundGuard/PUBLIC-PACKAGE.json`](../ReboundGuard/PUBLIC-PACKAGE.json)（`18,950 → 18,940 B`）：同步构建号与上述文件 SHA-256 摘要。
4. [`ReboundGuard/README.zh-CN.md`](../ReboundGuard/README.zh-CN.md)（`34,059 → 34,158 B`）：顶部构建标识说明同步为 `dev21`。

### 1.2 选型建议与安装 / 工坊更新 / 回退步骤

- **普通服主、联机玩家与 Steam 创意工坊正式维护发布**：推荐使用 **`RC3`（`v11541-rc-1000-3`）**，配套工坊双语说明见 [`release/Workshop-1.0.0-rc3.txt`](../release/Workshop-1.0.0-rc3.txt)。`RC3` 版本标识规范，已完整合回工坊线上 `dev18` 的物品生成事件顺序保护（`ItemSpawnEventOrder.cs`），补齐 Linux `1.15.41.0` 生成顺序与 Linux `1.15.40.0` 客户端延迟历史指纹，并完成双端离线编译与 NTCS 本体专服验证。
- **需要诊断 Linux / 混装专服生成顺序回退原因的服主或维护者**：可选用 **`dev21`（`v11541-dev-1000-21`）**。其运行时行为、性能与兼容边界与 `RC3` 完全一致，启动日志额外给出 `item spawn event order: native (... reason=...)` 以便区分目标程序集指纹差异与第三方补丁冲突。
- **标准部署与更新步骤**：
  1. 备份存档、服务器配置及原有的 `ReboundGuardSettings.txt`。
  2. 确保服务端与需要客户端优化的本地游戏均已安装 **LuaCsForBarotrauma（2559634234）** 并在设置中允许执行 C#。
  3. **严禁多副本并装**：停用旧版工坊订阅或旧本地目录，仅保留一份启用的 Runtime Accelerator，**完整重启**专服与客户端（切勿在对局中途热替换文件）。
  4. 启动后在客户端按 `F7`（或 `F3` 控制台输入 `rg text`）、在专服控制台输入 `rg text` 与 `rg net`，核对 `build=v11541-rc-1000-3`（或 `v11541-dev-1000-21`）及各路径实际生效状态。
- **安全回退步骤**：
  - **单项功能回退**：按第 2 节调优手册在可执行文件同目录的 `ReboundGuardSettings.txt` 中写入 `<开关名>=false` 并**完整重启**。
  - **整包回退**：停服后替换为备份的工坊 `dev18` 或 [`dev13` 归档包](../release/1.15.41/RuntimeAccelerator-1.0.0-dev13.zip) 并完整重启；本模组不改写游戏存档格式，回退无需迁移存档。

---

## 2. 分场景最优 `ReboundGuardSettings.txt` 性能调优手册

`RC3` / `dev21` 默认开启了 90 项开关，但在代码审计与实测核对中确认了**两项关键的启动期机制**，直接决定专服能否发挥当前代码库的极限已验证性能：
1. **多人位置批处理与 `LabPositionEarlyOut` 的启动期互斥（[`PositionBatch.cs`](../ReboundGuard/CSharp/Server/PositionBatch.cs) 第 20 行）**：`PrepareBatch` 在 `Settings.LabPositionEarlyOut == true`（RC3/dev21 默认值）时会直接放弃挂接 `PositionBatch.TryBatch` 与 `PositionWheel.Hook`，退回 0.5.12 的单客户端逐物品循环短路分支，导致 **4–32 人共享候选索引（`RecipientIndex`）、时间轮（`PositionWheel`）、空间分桶（`UseSubmarineCells`）及混装实时队列复查（`LabLiveQueuePass`）在启动期均不启用**。对于 **≥4 名玩家的联机专服**，在启动前将 `LabPositionEarlyOut=false`（及依赖它的 `LabPositionUnrecorded=false`）写入配置文件，即可重新激活整套多人位置共享与时间轮管线（0.5.14 / 0.5.15 同局 16/32 协议端实测物品位置同步中位耗时降低 `43.2%–54.1%`）。
2. **敌对 AI 扫描补丁在低核 / 大规模怪物下的安装成本规避（[`EnemyScan.cs`](../ReboundGuard/CSharp/Server/EnemyScan.cs) 第 26、105 行）**：`CandidateLocals.Install` 与 `ItemTargetRules.Install` 在启动时直接检查开关值（不经过 `LiveToggles`）。`dev20` 在 Linux 2 核配额 324 角色独立进程复验中实测：开启这两项虽降低主线程分配约 `33%`，但吞吐退步 `11.42% / 45.54%`，且即便“启动安装后运行期关闭”（`I` 模式）吞吐仍比未安装低 `17.79% / 21.62%`。因此**必须在启动前通过配置文件设为 `false` 并重启**，才能完全免除转译包装开销。

配置文件需放置在专服 `DedicatedServer`（或客户端 `Barotrauma`）可执行文件所在目录，文件名为 `ReboundGuardSettings.txt`，每行一个 `键=值`，修改后**必须完整重启进程**。

### 场景 A：≥4 核常规 / 大型多人混装专服（4–32 人联机推荐基线）

解锁完整的多人位置批处理、`RecipientIndex` 空间候选共享、混装队列去重、大名单可靠通道分离（`RouteLargeRosters`）与事件流模板共享：

```ini
# 解锁 PositionBatch + RecipientIndex + PositionWheel 多人位置同步主路径（≥4 人专服必配）
LabPositionEarlyOut=false
LabPositionUnrecorded=false

# 混装脚本服必须保持不跨帧盲信第三方时间戳写入（安全红线，切勿改为 true）
TrustNetworkWriters=false

# 如在部分平台或复杂重连环境下不希望守卫主动断开停滞超过 10 秒的非房主中途加入者，可取消下一行注释：
# GuardStalledJoin=false
```

- **核验命令**：开局且 ≥4 名玩家入场后，在专服控制台输入 `rg net`，确认 `batch=True` 且 `recipients=True`（纯原版/纯数据包服另可见 `wheel` 计数增长；含 Lua/C# MOD 的混装服会自动显示使用兼容实时筛选路径，属预期安全行为）。

### 场景 B：2–3 核低核云专服 / 高密度怪物战斗服（稳平均吞吐优先）

在场景 A 基础上，针对 `<4` 逻辑核云主机或数百只生物高压力场景，保留低核跳过无效物理并行钩子（`LabSkipIneligibleConstraintHooks=true`，已默认开启），并在**启动前卸载** 3 项在 Linux 2 核独立进程中实测出现 CPU/吞吐回退的敌对 AI 扫描补丁：

```ini
# 激活多人位置共享管线
LabPositionEarlyOut=false
LabPositionUnrecorded=false

# 启动前关闭并跳过安装 3 项敌对 AI 扫描实验补丁，规避 2 核 Linux 实测吞吐回退与安装包装成本
LabCandidateLocals=false
LabItemTargetRules=false
LabItemTagScreen=false

# 确认保持低核跳过永不触发并行的两处物理约束补丁（默认已为 true，此处显式锁定）
LabSkipIneligibleConstraintHooks=true
TrustNetworkWriters=false
```

- **实测依据**：`dev20` Linux 2 核 Xeon 324 角色独立进程 `A/D/D/A` 与 `A/I/I/A` 对照（见第 4.2 节总表）；`dev13` 微测亦表明 `LabItemTagScreen` 在密集标签（`-13.26%~-19.89%`）与短规则下有负优化风险。若专服使用大缓存服务器 CPU（如 Xeon / EPYC）且在 `rg text` 中观察到偶发数百毫秒的跨数十秒 Gen2 大停顿，可额外试验 `GcPacingMegabytes=32`（默认 `0` 关闭）。

### 场景 C：NTCS（Neurotrauma CS）重载服与稳尾延迟逐级排障配置

`dev20` 与 `RC3` 实测证明：8192 件物品下，**将散落医疗物资装箱收纳（`stored`）**可使 2 核专服从 `~30–38 TPS` 回到 `~60 TPS`（同时 RA 削减 `72%–73%` 主线程分配）；而大量地面散落物品（`loose`）仍存在非 GC 尾延迟（`P99` 偏高）。建议服主结合游戏内收纳管理，使用以下稳态配置：

```ini
# 1. 多人联机启用位置候选共享，并在低核或重负载下关闭高开销 AI 规则扫描
LabPositionEarlyOut=false
LabPositionUnrecorded=false
LabCandidateLocals=false
LabItemTargetRules=false
LabItemTagScreen=false
TrustNetworkWriters=false

# 2. 若混装服在中途加入/重连或高频刷物品时怀疑新开实验项引起尾延迟波动，可按以下顺序逐级回退至工坊 dev18 口径排查：
# GuardStalledJoin=false
# LabLuaReaderFallback=false
# LabLiveQueuePass=false
# LabPendingPrefix=false
```

- **排障提示**：正式运营与性能对比时**必须保持** `DetailedDiagnostics=false`、`DetailedProfiling=false` 及所有 `Verify*=false`（子系统计时约有 `~6%` 额外模拟开销，双算校验会成倍重复执行原版逻辑）。若搭载可选扩展 **NT First Responder（`3843288059`）**，需知悉其在 8192 件物品下曾实测出现周期性单步 `~500 MiB / 1.3s` 扩展自身脚本扫描尖峰（非 RA 缺陷）。

### 场景 D：客户端推荐配置（默认画质等价 vs 极端弹幕帧率取舍）

- **默认等价模式（推荐绝大多数玩家，无需新建配置文件）**：默认开启地图/光照几何缓存（`CacheMapGeometry`、`CacheLightGeometry`）、批次顺序复用（`ReuseBatchOrder`）、阴影光源裁剪（`CompactShadowLights`）、肢体穿戴物惰性视图池（`PoolLimbWearableViews`）、渲染零分配修复（`ReduceRenderAllocations`）、晚到重复历史尾段保护（`GuardLateHistory`）以及同舱室 0.5–2 单位平滑回弹修正（`ApplyExperimentalCorrection`）。联机按 `Esc` 可按需手动切换本地「主播模式」。
- **纯原版位置拉回呈现**：若玩家希望本地角色被服务器纠正位置时完全保持原版硬拉回表现，可在客户端 `ReboundGuardSettings.txt` 写入：
  ```ini
  ApplyExperimentalCorrection=false
  ```
- **重度弹幕 / 射弹卡顿时的非等价画质取舍（默认关闭，按需手动开启）**：仅在大量武器射弹同屏导致客户端掉帧严重、且愿意牺牲部分视觉效果时写入（或通过 `F7` 面板切换）：
  ```ini
  SkipProjectileTrailParticles=true
  ProjectileLightsNoShadows=true
  ```

---

## 3. 全仓 121 个 C# 模块维护级审计结论

### 3.1 代码规模与总体安全评级

| 目录分区 | 文件总数 | C# 文件数 | 文本总行数 | 审计结论 |
|---|---:|---:|---:|---|
| `ReboundGuard/CSharp/Client/` | 19 | 19 | 2,573 | **0 P0 / 0 P1**（4 项 P2 维护注记） |
| `ReboundGuard/CSharp/Server/` | 33 | 33 | 6,197 | **0 P0 / 0 P1**（4 项 P2 维护注记） |
| `ReboundGuard/CSharp/Shared/` | 69 | 69 | 9,476 | **0 P0 / 0 P1**（3 项 P2 维护注记） |
| `ReboundGuard/Optional/` 及根目录清单/文档 | 8 | 0 | 909（另 `preview.jpg` 200,405 B） | **0 隐私泄露 / 0 编译二进制混入**（4 项 P3 文案维护项） |
| **全包合计** | **129** | **121** | **19,155**（其中 C# **18,246** 行） | **通过维护收官安全审计，无需修改或重编未验证 C#** |

**核心安全机制核验结论**：
- **双实例加载防护**：`Plugin.Initialize` 通过 `AppDomain.CurrentDomain` 原子锁登记 `ReboundGuard.ActiveInstance`，防止 LuaCs 偶发双实例化时后一实例 `Dispose` 误卸首实例的 Harmony 补丁；`ReleaseResources` 每步独立 `Safely(...)` 隔离异常，卸载干净。
- **Fail-Closed 语义指纹与冲突退避**：所有 IL 转译与关键前缀均经 `SemanticFingerprint` / `FeatureGate.Prepare` 校验方法语义指纹、局部槽位与指令形状，并通过 `PatchSafety.Watch`（1 秒节流）与 `FeatureGate.Allow`（16 ms 节流）监测第三方 Harmony 补丁；不匹配或检测到外部未知补丁时仅停用该单项功能并退回原版，绝不强行改写、伪造 ACK、篡改超时或丢弃必需网络事件。

### 3.2 P2 维护级注意事项清单（均非崩溃/失步缺陷，供运维与后续小版本升级备查）

1. **[P2-Server-1] `LabPositionEarlyOut=true` 对 `PositionBatch` / `RecipientIndex` / `PositionWheel` 的启动期屏蔽**（`PositionBatch.cs:20`、`PositionIntervalShortcut.cs:80-82`）：已于第 2 节详述；≥4 人专服通过配置 `LabPositionEarlyOut=false` 即可恢复多人位置批处理与时间轮挂接。
2. **[P2-Server-2] 3 项敌对 AI 扫描开关在 2 核 Linux 重载下的 CPU/吞吐折损**（`EnemyScan.cs:26,105`、`ItemTagScreen.cs:37`）：低核或重怪物服建议启动前配置为 `false` 以彻底跳过转译安装。
3. **[P2-Server-3] `GuardStalledJoin` 的平台指纹差异与连接跟踪边界**（`JoinSafety.cs:34-58, 99-151`）：Windows `1.15.41.0` 真实专服上 `ServerEntityEventManager.Update` 指纹（`S27E1EFE…`）与门控常量（`S58EE9DB…`）不匹配，会自动拒装并打印 `join guard inactive`（不影响 `GuardHistoryCapacity` 容量守卫）；在指纹匹配的平台上，基线按 `Client` 实例跟踪停滞且未绑定底层连接，离线双模型提示极端换链/短房主/同链及 2 秒内整次漏观存在理论边界误选可能。遇到中途加入误断时设 `GuardStalledJoin=false` 重启即可卸载。
4. **[P2-Server-4] 混装服 `NetworkScope.Known()` 默认拒绝时间轮跨帧信任**（`PositionWheel.cs:60-85`）：只要启用了含 Lua/C#/二进制的第三方模组且 `TrustNetworkWriters=false`（默认），时间轮即安全让位给 `RecipientIndex` 实时字典扫描路径，严禁盲目开启 `TrustNetworkWriters`。
5. **[P2-Shared-1] 主线程访问约定**（`LuaEventFastPath.cs`、`FeatureGate.cs:11,64`、`PatchSafety.cs:50`）：`LuaEventFastPath` 内部缓存字典（`EmptyChecks`、`ApplyItemKeys`、`ApplySpeciesKeys`、`SignalHookKeys`）及 `FeatureGate` 节流时间戳均针对游戏主线程设计；各热路径已加 `Thread.CurrentThread == GameMain.MainThread` 守卫，未来维护严禁从后台工作线程直接调用事件快路或动态注册门控。
6. **[P2-Shared-2] `RemovalQueue` 的 .NET 8 主版本门控**（`RemovalQueue.cs:39,93`）：依赖 .NET 8 `Queue<T>._version` 算术关系，代码中已硬性限定 `Environment.Version.Major == 8`，未来运行时升级后将自动安全回退原版。
7. **[P2-Shared-3] `profile=baseline` 未关闭的 11 项默认 `true` 开关**（`Settings.cs` vs `SettingsOverrides.cs:22-51`）：`Settings.cs` 共 118 个 `public static bool`（默认 `true` 90 项、`false` 28 项）；`SettingsOverrides.Optimizations` 覆盖了其中 79 项默认 `true` 优化（另含 5 项默认已为 `false` 的开关并关闭 `LiveToggles`），仍有 **11 项默认 `true` 未列入 `Optimizations`**：
   - 诊断与监控（4 项，保留属预期）：`Diagnostics`、`SaveDiagnostics`、`MeasureNetworkPeaks`、`NetworkIntegrity`；
   - 附属子开关（3 项，因主开关 `UseNearbyItemIndex` 已关而不生效）：`BackgroundNearbyIndexBuild`、`IncrementalNearbyListMaintenance`、`ParallelNearbyTagAudit`；
   - **独立功能项（4 项，`profile=baseline` 下仍会生效）**：`RouteLargeRosters`、`ReuseCampaignMetadata`、`SingleTransferRead`、`RecycleLuaPatchModules`。后续若做严格纯净原版 A/B 基准，需在 `profile=baseline` 后显式将这 4 项追加设为 `false`。
8. **[P2-Client-1~4] 客户端 4 项轻微边界**（详见客户端审计记录）：
   - `FpsTradeoffs.Reset()` 未重置 `changedCount/changedLights`（仅手动开启非默认 `ProjectileLightsNoShadows=true` 后每组件更新多一次字典查找，且关闭开关时已改阴影标志的光源需待物品销毁自然释放）；
   - `StreamerMode.Set(false)` 关闭时恢复首次登记文本，若遮罩期间原控件被游戏改写则会还原旧文（仅手动开关主播模式时影响本地外观）；
   - `MapGeometry.DepthOrder.DrawBack` 在极端回调重入缩短可见列表时抛出 `ArgumentOutOfRangeException` 而非原生枚举器的 `InvalidOperationException`；
   - `LateHistoryGuard.Install` 异常捕获块仅 `Unpatch` 了 `clear`（因 `active=false`，即便残留在 `read` 上的钩子亦直接放行无副作用）。

### 3.3 P3 文档与辅助脚本陈旧文案（保持已核验 ZIP 字节不变，列入下版维护待办）

1. `ReboundGuard/README.zh-CN.md` 第 147 行历史章节仍保留“过期清理 `LabPendingPrefix`…和客户端 `GuardLateHistory` 仍为独立实验，默认关闭”及第 227 行 `version=0.4.11` 示例日志（顶部第 5–33 行「RC3 全优化预设」章节已正确说明最新默认值并给出回退列表，以顶部章节为准）。
2. `ReboundGuard/CSharp/Client/LateHistoryGuard.cs` 顶部注释仍写 `Opt-in client experiment`（实际在 `RC3`/`dev21` 已默认 `true`）。
3. `ReboundGuard/Optional/README.zh-CN.md` 与 `Install-KnownModFixes.ps1` 提示文本仍沿用早期 `0.4.0` 备份后缀名称（脚本本身含哈希预检与失败回滚，且仅限用户手动执行，不影响默认运行）。
4. `ReboundGuard/Collect-Reports.ps1` 首行 `-GameDir` 默认参数带有作者开发机示例目录前缀（不含任何用户名或玩家隐私，使用时传入 `-GameDir "<实际游戏目录>"` 即可覆盖；下次发包可改为空默认值加必填提示）。

---

## 4. 全版本演进谱系与经实测验证的性能数据总表

### 4.1 全版本改动谱系表（`main/dev13` → 工坊 `dev18` → `dev19/RC1` → `dev20` → `RC3` → `dev21@3520ced`）

> **版本基线说明**：`main` 分支锁定在已核验的 Steam 工坊版 **`dev13`**（源码 `75a5089` / 文档 `a2b4e7a`，127 文件）。此后研究分支经 `dev14–dev18(9531719)` 推进；**Steam 工坊线上实际运行的 `dev18`**（匿名回读清单 `2325076971540127834`，128 文件，`Settings.cs` 布尔开关 **79/114** 默认开）相比研究分支 `9531719` 额外包含 `Server/ItemSpawnEventOrder.cs` 生成顺序修复。**`RC3`**（`edb4ed9`，129 文件，**90/118** 默认开）将工坊 `dev18` 生成顺序保护完整合回并补齐 Linux 指纹，同时将 9 项原关闭开关改为开启、新增 2 项默认开启。**`dev21`**（包源码 `06e3b03`，离线模型与文档至 `3520ced`）仅在 `ItemSpawnEventOrder.cs` 增加回退原因分类日志，其余运行时逻辑与 `RC3` 完全一致。

| 子系统分类 | `main / dev13` 已核验基线 (`v11541-dev-1000-13`) | `dev14–17` → 研究版/工坊线上版 `dev18` (`v11541-dev-1000-18`) | `dev19` → `RC1` (`v11541-dev-1000-19` / `rc-1000-1`) | `dev20` 及同轮实验迭代 (`v11541-dev-1000-20`..`640c541`) | `RC3` 全优化候选 (`v11541-rc-1000-3`) | `dev21` 至 `3520ced` (`v11541-dev-1000-21`) |
|---|---|---|---|---|---|---|
| **1. 网络同步 / 长历史 / 位置批处理与时间轮** | 默认开 `LabHistoryCursor`、`LabLongHistory`(32769–65535 追赶)、`StreamHistoryWrites`、`BatchItemPositions`、`IndexPositionRecipients`、`ScheduleItemPositions`、`DistanceDeadlineMasks`、`ShareEventStream`、`AssembleEventRanges`、`TemplateSpawnEvents`、`PlanEventLengths`、`OptimizePositionQueue`、`ShortcutPositionIntervals`、`CacheEnumRanges`、`CachePropertyChangeLists`；入队前复查时限；`TrustNetworkWriters=false`；`LabLiveQueuePass`、`LabPositionEarlyOut/Unrecorded`、`LabPendingPrefix` 默认**关**。 | **dev14**：`PositionWheel.Use` 首次取用前过期补记 `ri_late`。<br>**dev16**：`RecipientIndex` 扩展 `LabLiveQueuePass`（默认**关**），位图记录并保留未来时间戳清理。<br>**dev17**：新增 `ri_fifo_*`/`ri_future_*` 队列深度与未来时间戳统计。<br>**dev18**：`QueueMembership.cs` 拆分 `Rebuild`，前 64 项全异且长 ≥256 时预留 ≤2048，唯一键出队直删。 | **dev19**：`PositionWheel.cs` 重建只清已写槽位（≤4096 不同 ID 时），同次 `Prepare` 内清零复用最多 4096 行时间戳数组。<br>**RC1**：改为 1024×64 位 + 16 索引字**两层位图**追踪脏 ID，>4096 件亦逐位精确清理（消除整表清零突变）。 | 保持 `RC1` 网络与时间轮代码不变；`TrustNetworkWriters` 仍默认**关**。 | **默认新开 4 项**：`LabPendingPrefix=true`、`LabPositionEarlyOut=true`（注：会屏蔽 `PositionBatch`，见第 2 节）、`LabPositionUnrecorded=true`、`LabLiveQueuePass=true`。 | 包内网络与时间轮代码与 `RC3` **零改动**。 |
| **2. 实体 / 物品 / 生成顺序** | 默认开 `IndexEntityIds`、`ScheduleActiveItems`(`ItemDispatch`)、`IndexRemovalQueue`、`AccelerateItemCreation`、`IndexItemAttributes`、`IndexCleanableItems`、`FastUpgradeSanityCheck`、`FastAutoItemPlacerClassification`、`UseNearbyItemIndex`、`IndexUniqueEntityEvents`、`IndexPendingEntityEvents`；**dev13** 补 Linux `1.15.40` `ItemComponent.Load` 语义指纹。 | **研究版 dev18**：不含生成顺序补丁。<br>**工坊线上版 dev18**：包含 `Server/ItemSpawnEventOrder.cs`（`FixItemSpawnEventOrder=true`），生成事件入历史表后按原序回放状态，但在 Linux `.41` 专服于索引 1 回退。 | 沿用研究分支（当时尚未合回 `ItemSpawnEventOrder.cs`）。 | 在 NTCS 8192 件收纳/散落对照中实测主线程每步分配降低 `72.3%–73.0%`。 | **恢复并补强 `ItemSpawnEventOrder.cs`**：合回工坊 `dev18` 实现及接线，新增 Linux `1.15.41.0 (c2f136acb6)` 6 入口指纹组（Linux NTCS 实服于索引 3 物品构造器回退）。 | **`ItemSpawnEventOrder.cs` 唯一运行时改动**：回退日志增加 `reason=missing \| unreadable \| fingerprint actual=S… \| foreign_patch`。另在离线工具中拆出 `PhaseProbe` 三段 `crew` 模式避免干扰 `ItemDispatch`。 |
| **3. AI / 物理 / 低核策略** | 默认开 `ShareCrewCandidates`、`IndexPathFrontier`、`FastAiTargetPriority`、`BatchFreeIslands`、`IndexActiveBodyList`、`SkipUnreadPhysicsTimers`、`ParallelBodyMaintenance`、`ParallelConstraintPreparation`、`ParallelConstraintSolver`、`IndexPowerDispatch`、`AllocationFreeVoltage`；`LabCandidateLocals`、`LabItemTargetRules`、`LabItemTagScreen` 默认**关**。 | 无新增运行时改动（3 项 AI 实验保持默认**关**）。 | 无新增运行时改动。 | `ItemTargetRules.Scan` 加 `AggressiveOptimization`；因 Linux 2 核独立进程吞吐退步维持 3 项 AI 默认**关**。<br>新增低核门控 `LabSkipIneligibleConstraintHooks` 及拆分项（默认**关**）：`<4` 逻辑核且无详细诊断时省去安装两处永不并行的物理约束补丁。 | **默认新开 4 项**：`LabCandidateLocals=true`、`LabItemTargetRules=true`、`LabItemTagScreen=true`、`LabSkipIneligibleConstraintHooks=true`（两项拆分消融开关保持 `false`）。 | 包内 AI/物理代码未改。**离线候选（未接入模组）**：`tools/healthcheck` 验证 `CharacterHealth.Update` 三阶段逆序无分配肢体查找候选。 |
| **4. LuaCs 桥接与事件锁** | 默认开 `OptimizeLuaBridge`、`RecycleLuaPatchModules`、`FixReferenceEnumerationLifetime`、`OptimizeLuaEvents`（无竞争读锁零分配 + 无订阅跳过事件查询）；工坊 `dev18` 另含 `LabSignalDispatch=true`、`LabWearableConditions=true`。 | 任一事件入口指纹不匹配时 `LuaEventFastPath` 整体回退原版。 | 无新增改动。 | **新增 `LabLuaReaderFallback`（默认关）**：事件指纹未通过时允许单独审核 8 个读写锁/状态机/令牌指纹并启用 `reader_only` 快速读锁。隔离探针剖析 NTFR 桥接成本，否定空库存全局缓存。 | **默认新开 1 项**：`LabLuaReaderFallback=true`（完整事件快路可用时不叠加）。 | 包内代码未改。`tools/signalcheck` 完成 Win `1.15.41.0` + LuaCs `1.0.125` 12 组配置/冲突回退与 10 窗口离线回归；复算 `cpuMedA` 证实外层可见 `CallFunctionSafe` 仅占墙钟 `0.08048%`。 |
| **5. 跨轮内存与大名单 / 传输** | 默认开 `RouteLargeRosters`（超预算名单走 `UPDATE_LOBBY` 可靠独立消息）、`SingleTransferRead`、`ReuseCampaignMetadata`、`RoundRetention` 跨轮弱表解绑与大数组缩容；`GcPacingMegabytes=0`。 | **dev18**：`retention3check` 解耦字典接口，18 轮 90 根引用离线释放通过。 | **RC1**：`PositionWheel` 65536 ID 掩码清理无残留引用离线通过。 | 保持不变，`GcPacingMegabytes=0`。 | 保持默认开启。 | 保持不变。 |
| **6. 客户端渲染 / 纠正 / 延迟历史 / 主播模式** | 默认开 `CacheMapGeometry`、`CacheLightGeometry`、`ReuseBatchOrder`、`CompactShadowLights`、`ReduceRenderAllocations`、`LabShadowBatches`、`PoolLimbWearableViews`、`FixDoubleColliderUpdate`、`FixExitDisposalOrder`、`ApplyExperimentalCorrection`、`RoundLoadBroadcast`；画质取舍两项与 `GuardLateHistory` 默认**关**。 | **dev15**：新增 `Client/StreamerMode.cs`（联机按 Esc 本地切换化名与简中 NPC 台词遮罩，不改网络包，不保证全界面匿名）。 | **RC1**：修复 `StreamerMode.cs` 重复登记同一文本控件抛异常的问题，保留遮罩前真实原文。 | 无客户端运行时新增改动。 | **默认新开 1 项 + 补指纹**：`GuardLateHistory=true`，`LateHistoryGuard.cs` 增补 Linux `1.15.40.0` 客户端成对读取/分发指纹。画质取舍两项仍默认**关**。 | 客户端代码与 `RC3` **零改动**。 |
| **7. 停滞加入守卫与诊断工具** | `GuardHistoryCapacity=true`（>65535 历史截断前保护）；`GuardStalledJoin=false`；`Diagnostics=true`、`SaveDiagnostics=true`、`MeasureNetworkPeaks=true`；详细剖析与 `Verify*` 双算默认**关**。 | **dev18**：`MetricsCsv.cs` 改为按名查表，面板发布与 CSV 排序写出分离并复用缓冲。 | **RC1**：`dev_package.py` 与 `check_release_docs.py` 支持 `rc` 通道与固定依赖校验。 | `tools/` 新增 `AllocationSamples`、`ReaderCheck`、`NtLab`、`CallbackProbe`、`BridgeCosts`、`MemberProbe`、`CoreCpu`（均不进模组 ZIP）。 | **默认新开 1 项**：`GuardStalledJoin=true`。`tools/` 新增 `PhysicsProbe`。 | **离线审计（未改 `JoinSafety.cs`）**：确认 Win `1.15.41.0` 专服因 `Update` 指纹不符实际拒装停滞守卫；`JoinGuardRegression`（82 断言）+ Python `join_model.py`（12 单测 / 288 轨迹）完成边界建模。 |

### 4.2 经实测验证的性能数据总表（严格按场景、环境与连接类型隔离）

> **阅读红线**：下表所有数据均经仓库 `tools/bench/` 校验脚本（Codex Cloud 32/32 退出码 `0`）复算核对。**零连接** = 专服无任何客户端收发；**本机回环协议端（非真人）** = 合成 Lidgren 协议连接，无图形渲染与真人操作；**离线程序集微测/夹具（非实服）** = 独立测试进程调用目标方法，未运行专服主循环。严禁跨行合并数字或将离线/零连接/协议端结果宣传为 16 人真人联机实测。

| 构建版本 | 测试环境（OS / CPU / 游戏及加载器） | 测试场景与连接类型 | 核心量化指标（吞吐 TPS、主线程分配、P95/P99、最慢帧、GC、超包警告） | 退步、波动与严格局限性 |
|---|---|---|---|---|
| **dev5** (`v11540-dev-1000-5` vs dev4) | Win x64 · `1.15.40.0` 专服 + LuaCs `1.0.125` + TSM `1.1.341` + PF `1.0.15` + RGStress（开双算） | 650 散落物 + 34 组 TSM 开火；28 端五轮 / 28 端+2 访客重入 / 32 端三轮 · **本机回环协议端（非真人，`enabled=0`）** | • **名单超包警告**：28 端五轮 `1,331 → 0`（独立收发 `1,271/1,271`）；28 端+重入 `433 → 0`；32 端三轮 `0`（`909/909`，`60.012 TPS`）。<br>• **28 端五轮末 10s 窗**：dev4 `60.036` vs dev5 `60.031 TPS`，网络 `135.62 → 131.99 ms/s`，分配 `28.97 → 28.99 MiB/s`。<br>• **双算零分歧**：五轮位置 `56.74M`、载荷 `361K`、事件流 `42.69K` 次 0 不一致。 | • 单次网络峰值 `19.14 → 22.95 ms`、模拟峰值 `11.46 → 26.78 ms` 波动；协议端角色 `enabled=0` 不代表真人模拟成本。<br>• 未复现现场 1.5s 重连尖峰与慢处理踢人；完整 GC 后堆占用仍从 `271.39` 增至 `350.31 MiB`（存在第三方 LuaCs 闭包→MoonSharp→WiFi→旧角色持有链）。 |
| **dev11** ([`RA-324`](RA-324.md)，对照原版 / LuaCs / PEP) | Linux x64 · Xeon Platinum 8573C（cgroup **2 核配额**, 8 GiB）· `1.15.41.0` 专服 + LuaCs `1.0.125`（PEP 无 LuaCs） | 原版内容 Berilia `epaudit34`，324 角色（8 船员+316 生物）+ 5680 物品 + 16015 刚体，182s · **零连接** | • **首轮单次串行（前 1000 步全员 324 启用）**：原版 `94.71s`（全程 `12.25 TPS`, RSS `632MiB`）；纯 LuaCs `89.67s`（`10.87 TPS`, RSS `803MiB`）；**PEP Release `2d3e9ea` `61.05s`**（前千步 P99 `149.19ms`, 全程 `18.30 TPS`, RSS `668MiB`）；**LuaCs+RA `72.88s`**（前千步比 PEP 慢 `+19.4%`, P99 `253.74ms`, 全程 `18.95 TPS`, RSS `991MiB`）。<br>• **Nightly 同机单次复测**：前 1000 步 RA `90.36s`（全程 `11.83 TPS`, P99 `233.36ms`, RSS `1032MiB`）vs Nightly `7777f82` `98.68s`（`11.39 TPS`, P99 `192.65ms`, RSS `606MiB`）vs Release `109.82s`（`10.29 TPS`）。 | • **跨轮排名反转**，单轮环境波动大于组间差距。<br>• 后期启用角色数量分化，不能按全程均速排名；RA 峰值驻留内存（RSS）比 PEP 高 `323–426 MiB`，前千步 >150ms 长帧更多。 |
| **dev12** (`v11541-dev-1000-12` 开 2 项 AI vs PEP Dev `7777f82`) | ① Win x64 · Ryzen 7 7840H（`DOTNET_PROCESSOR_COUNT=2`）；<br>② Linux Xeon 8573C **2 核配额** · `1.15.41.0` | 同上 324 角色 + 5680 物品：① Win 1000 步交错；② Linux 640 步同局四组消融 · **零连接** | • **Win 五轮（RA+LuaCs vs Dev 无 LuaCs，中位数）**：TPS `22.092 vs 22.218`（`-0.57%`），P95 `-2.96%`，P99 `81.17 vs 86.22ms`（`-5.85%`），主线程分配 `1.60M vs 2.62M B/步`（**`-39.10%`**）。<br>• **Win 同加载器两对（共同前 805 步均值）**：RA 吞吐 **`-12.20%`**，P99 `+11.50%`，分配 `-44.82%`。<br>• **Linux 同局消融（D 双开 vs A 双关）**：两轮块内分配中位降 `43.65% / 41.53%`，步耗时降 `9.78% / 12.28%`。 | • Win 五轮 >150ms 步数 RA `7` vs Dev `3`（`c6` 最慢 `335.25ms` 无 GC），RSS `906.93 vs 571.25 MiB`；同加载器 `r2` 明显掉速；Linux 同局切换受跨块 GC 与基线波动影响。 |
| **main / dev13** (`v11541-dev-1000-13`) — 标签筛选与 PEP Dev `7777f82` 四组交错 | Win x64 · Ryzen 7 7840H（`DOTNET_PROCESSOR_COUNT=2`）· `1.15.41.0` 专服，**双方均加载 LuaCs `1.0.125`** | ① `GetTargetingTags` **离线微测** & 324 角色同局交错 `LabItemTagScreen`；<br>② 324 角色独立进程 `a1 d1 d2 a2 d3 a3 a4 d4` 各 1000 步（RA 开 2 项 AI、关 TagScreen）· **零连接** | • **标签初筛微测与同局**：重复/混合预制体微测快 `9.02%–55.89%`，但**密集标签 `-13.26%~-19.89%`、短规则 `-19.95%~-48.07%`**；324 角色同局四轮整步耗时 `+1.36% / -2.54% / -0.92% / +1.33%`（仅 `120/256` 块胜）。<br>• **独立进程 RA vs PEP Dev（1000 步中位数）**：TPS `21.924 vs 21.069`（**`+4.06%`**；共同前 606 步 `+4.27%`），P95 `67.74 vs 71.45ms`（`-5.20%`），P99 `79.96 vs 84.17ms`（`-5.00%`），最慢 `107.69 vs 168.05ms`，分配 `1.60M vs 2.89M B/步`（**`-44.76%`**），GC 暂停 `-20.03%`。 | • **驻留内存峰值仍高**：RA `941.98` vs Dev `750.58 MiB`（`+25.50%`）。<br>• 第 1 组吞吐 `-3.17%`，仅 2/4 组 P99 更低，与 dev12 同加载器排名反转。<br>• Win 16/32 协议端混装回环（位置核对 `4.10M / 8.10M / 15.76M` 次 0 差异 0 超包）与 QEMU Linux `.40/.41` 离线检查通过，但 Linux `.40` 严格模式仍有 `late=1` 回退记录。 |
| **dev15 / dev16 / dev17** | Linux x64 · Xeon 8573C **2 核配额** · `.40 / .41` 专服 DLL + LuaCs `1.0.125` 引用 | `tools/eventtest` 16/32 接收端对象×1025 物品 · **离线程序集夹具（非实服）** | • **dev15 分段**：筛选段中位 `7 μs`，开双算校验使近期组耗时 `37–38 → 81–82 μs`。<br>• **dev16 强制未来时间戳**：`.41` 32 端 512 预填旧时间戳耗时降 `45.96%`（`5.582 → 3.094 ms`）。<br>• **dev17 深度矩阵**：32 端 63/64 条无异常集中到期耗时降 `9.73%–19.83%`。 | • dev16 `.40` 16 端 64 预填近期各自中位数 `0.602 → 0.704 ms` 变慢；dev17 `.41` 32 端 63 条有异常近期首轮出现 **`-80.06%` 离群退步**（单独聚焦复测 `+17.19%`），多次校验预热触发 12ms 超时回退。 |
| **dev18（研究版 `9531719`）** (`v11541-dev-1000-18`) | Linux x64 · Xeon 8573C **2 核配额**, 8 GiB · .NET SDK 8.0.428 | `tools/windowbench` 同进程交替 16 对（空游戏集合）· **离线合成微测（非实服）** | • **追加预热 1/2 中位耗时降幅与分配**：面板窗口 **`73.41% / 77.31%`**（`54,496 → 4,289 B`）；带 CSV 窗口 **`39.51% / 40.55%`**（`92,743 → 33,667 B`）；1024 互异建表 **`38.63% / 40.28%`**（`102,272 → 35,616 B`）；无索引一出一入 `33.67% / 32.15%`；有索引读写 `12.11% / 4.01%`。 | • **默认分层编译首次（无追加等待）退步**：无索引一出一入 **`-21.36%`**、有索引读写 **`-15.16%`**。<br>• 统计窗口约 10s 触发一次，不能外推为每 Tick 提升；50% 整服目标无双端对照、未证实。 |
| **dev19 & RC1** (`v11541-dev-1000-19` / `rc-1000-1`) | Linux x64 · Xeon 8573C **2 核配额** · `1.15.41` 专服 DLL · .NET 8 | `WheelRebuild` 16/32 接收端对象×64–4097 物品，互换首尾端强制重建 · **离线程序集夹具（非实服）** | • **dev19 vs dev18**：16 端 64/1024/4096 件降 `49.80% / 6.26% / 1.84%`；32 端降 **`72.14% / 49.48% / 5.06%`**（32 端千件 `1258 → 635 μs`，预热后分配 `0 B`）。<br>• **RC1 vs dev19（关分层编译）**：32 端 **4097 件** `4820.23 → 4167.43 μs`（**`-13.54%`**，消除 >4096 整表清零突变）。 | • dev19 在 4097 件超复用上限时 16 端退步 **`-23.28%`**；RC1 在 16 端 64/1024 件小规模重建比 dev19 慢 **`+25.02% / +9.24%`**（多 5–38 μs）。单次千件重建仅省 `~0.62 ms`，不能解释 1.5s 重连尖峰。 |
| **dev20 基线（RC1 vs PEP 双分支三方对照）** | Linux x64 · Xeon 8573C **2 核配额** · `1.15.41.0` 专服 + `1.15.38.1` 内容；RA 加载自构建 LuaCs `b424de5`（PEP 无 LuaCs） | 324 角色 + 5680 物品，`d4 r4 m4 m5 r5 d5` 独立进程各 **160 步短窗** · **零连接** | • **两场中位数（RA RC1 / PEP master `2d3e9ea` / PEP Dev `efac4e6`）**：TPS **`16.650 / 13.759 / 10.711`**（`+21.01%` / `+55.45%`）；P95 **`106.14 / 140.85 / 183.22 ms`**（`+24.64% / +42.07%`）；主线程 CPU `59.53 / 73.78 / 93.95 ms/步`；P99 `255.49 / 206.55 / 271.03 ms`；每步分配 `2.88M / 2.94M / 2.80M B`；窗内 GC `933.86 / 775.22 / 645.44 ms`。 | • **未达各项指标均改善 ≥20% 目标**：RA P99 比 `master` **差 `-23.69%`**（单次 `335.89 / 175.09 ms` 极分散），每步分配比 `Dev` 多 `2.86%`，GC 暂停比 `master`/`Dev` 劣化 `-20.46% / -44.69%`；该 LuaCs 构建使 RA 回退了事件与桥接优化；160 步窗口极短。 |
| **dev20** — `LabLuaReaderFallback` 读锁与 AI 扫描独立复验 / 安装成本 | 同上 Linux **2 核配额** · `1.15.41.0` 专服 + `1.15.38.1` 内容 + LuaCs | 324 角色：① 读锁独立 160 步×4 & 同局 384 步配平×2；② 分配定位 384 步×4；③ AI 同局消融 640 步×2、独立进程 `A/D/D/A` 512 步×4、已装关闭 `A/I/I/A` 512 步×4 · **零连接** | • **读锁降级**：10 万次无竞争锁微测分配 `16.0M → 160 B`；独立进程每步分配 `+3.52%` 但 **TPS `-12.11%`**（`17.19→15.11`）；同局 24 对配平分配 `+3.90%`、CPU **`-2.77%`**。<br>• **分配定位**：`EnemyAIController.UpdateTargets` 占主线程总分配 **`62.57% / 63.15%`**。<br>• **AI 独立进程 `A/D/D/A`**：D 分配降 `33.00% / 33.24%`，但 **TPS 退步 `-11.42%`（`9.59→8.50`）与 `-45.54%`（`10.66→5.81`）**。<br>• **AI 安装成本 `A/I/I/A`**：已装但关闭的 `I` 比未装 `A` **TPS 仍低 `17.79% / 21.62%`**，微测物品规则 `A 1151/750 ns` vs `I 3319/3317 ns` vs `D 4784/3990 ns`。 | • **关键调优依据**：证实 2 核 Linux 324 角色下 AI 扫描补丁存在独立进程吞吐回退及转译包装固定开销，支撑第 2 节场景 B/C 在启动前配置关闭 3 项 AI 开关。 |
| **dev20 后续迭代** — NTCS 16 包合集 & 本体散落/低核/收纳交叉对照 | 同上 Linux **2 核配额**, 8 GiB · `1.15.41.0` 专服 + `1.15.38.1` 内容 + LuaCs `1.0.125` + NTCS `2.1.2`（全套 16 包或仅本体 `3744761298`） | Berilia 16 AI + 8192 件，600 步：① 16 包全套与 NTFR 回调剖析；② 本体 `core`/`medical` 与低核物理 8 场四拆；③ 本体 **收纳(`stored`) vs 散落(`loose`)** 8 场四对 · **零连接** | • **16 包全套**：定位固定第 610 步 `~479–507 MiB / 1.3s` 尖峰 `99.6%` 源于扩展 **NT First Responder (`3843288059`)** 单次回调；医院教程报错与 RA 无关。<br>• **本体低核物理四拆复验（8 场）**：`skip` 相对 `keep` 吞吐 `+3.13% / -1.69%`（初测两对 `+58.66% / +71.83%` 未复现）。<br>• **本体 `stored` vs `loose`（8 场四对，128 病症）**：四对 RA 主线程分配均降 **`72.30%–73.03%`**（`~728K → ~198K B/步`）；**收纳 `stored`** `A 58.40/57.95 → R 60.03/60.14 TPS`（`+2.79% / +3.79%`）；**散落 `loose`** `A 29.98/46.21 vs R 36.32/37.80 TPS`（`+21.16% / -18.20%`）。 | • 本体 `core` 无病症散落场 RA 因窗内长 GC 平均 TPS 低于无 RA；**收纳/散落对照中，散落两对 RA 虽 0 GC，但 P99 均恶化 `+35.29%`（`73.23→99.08ms`）与 `+50.50%`（`43.39→65.30ms`）**，且全未达 60 TPS。 |
| **RC3** (`v11541-rc-1000-3` vs 实读工坊线上版 `dev18`) | 同上 Linux **2 核配额**, 8 GiB · `1.15.41.0` 专服 + `1.15.38.1` 内容 + LuaCs `1.0.125` + NTCS 本体 `2.1.2` | 16 AI + 8192 件（4096 散落）+ 128 病症，600 步连续对照 `loose8W`（工坊 dev18）→ `loose8C`（RC3）· **零连接** | • **连续对照 `loose8W → loose8C`**：TPS `29.778 → 35.248`（`+18.37%`），主线程分配 `204,770 → 193,987 B/步`（`-5.27%`），最慢步 `684.25 → 245.90 ms`（`-64.06%`，`8W` GC `652.64ms` vs `8C` `0ms`），物理 Step 均值 `9.94 → 8.58 ms`；**P95 `53.03 → 53.52 ms`（`+0.93%`），P99 `86.63 → 118.86 ms`（恶化 `+37.21%`）**。 | • **严禁宣传为稳定提速 18%**：仅 1 对固定顺序短窗，同批另一场工坊 dev18 (`loose6W`) 曾跑出 `47.89 TPS`（P99 `42.41ms`），且 `loose8C` 的 P99 恶化 `+37.21%`；现场日志显示 `ItemSpawnEventOrder` 在索引 3（物品构造器）回退。 |
| **dev21** (`v11541-dev-1000-21` 至 `3520ced`) | ① 9 场散落与 `cpuMedA` 归档复算；<br>② Win Ryzen 7 7840H · `1.15.41.0` `DedicatedServer.dll` · .NET 8.0.18；<br>③ Codex Cloud Linux | ① 历史归档复算；<br>② `tools/healthcheck` `131,072` 次/窗 **离线合成微测（候选未入包）**；<br>③ 云端 Linux NTCS 预检 | • **9 场散落尾部复算**：每场最慢 7 步中 ≥5 步物理 `World.Step` < 步间隔一半（总占比 `11.31%–30.24%`；`loose8C` 余段均值 `130.89ms` 且 0 GC）。<br>• **`cpuMedA` 复算**：可见最外层 `CallFunctionSafe` 仅占 400 步墙钟 **`0.08048%`**。<br>• **肢体查找离线微测**：`144.07/152.37 ns`（`157.20 B/次`）→ **`31.32/30.02 ns`（`0 B/次`）**，耗时中位降 `78.45% / 79.68%`。<br>• **云端 Linux 实服**：**`0 场 / 0 样本`**。 | • 云端两次实服取证分别因缺依赖（`dfdda52`）与隔离网络 `veth` 权限被拒（`d427a71`）在开局前停止；肢体候选与停滞加入双模型候选均**未编译接入模组**。 |

### 4.3 对照最初两大目标的诚实差距盘点

1. **对照 ProjectEP `master (2d3e9ea)` 与 `Dev (efac4e6)`**：
   - **已实现部分**：Windows 324 角色下开启 AI 扫描后每步主线程分配稳定低于 PEP Dev `7777f82` 约 `39%–45%`（`dev13` 四组交错吞吐 `+4.06%`）；Linux 2 核 160 步短窗下 `RC1` 中位数吞吐领先锁定 `master (2d3e9ea)` `+21.01%`、领先锁定 `Dev (efac4e6)` `+55.45%`。
   - **明确差距**：Linux 三方对照中 `RC1` 的 P99 慢于 `master`（`-23.69%`）、窗内 GC 暂停长于双分支（`-20.46% / -44.69%`），未满足“吞吐与各项成本全面领先 ≥20%”的目标；全周期 RA 进程驻留内存（RSS）始终比 PEP 高约 `25%–70%`；`RC3` / `dev21` 新默认预设尚未对双 PEP 锁定提交做复测，且缺少 16/32 连接网络负载下的同场对比。
2. **对照 NTCS 本体 `3744761298`（`2.1.2`）散落慢步与“≥16 真人重载不掉刻、不拉回”**：
   - **已实现部分**：隔离了 NTFR 扩展单步 `~500 MiB` 异常与教程报错；在 8192 件 + 16 AI + 128 病症下，RA 将主线程每步分配稳定降低 `72.30%–73.03%`，4096 件装箱收纳（`stored`）时接近 `60 TPS`；排除了物理 `World.Step` 独占与外层可见 Lua 回调耗时独占两类假说。
   - **明确差距**：4096 件散落（`loose`）仍仅 `~25–48 TPS` 且 `RC3` / `dev20` 的 P99 存在退步；迄今所有 NTCS 数据均为 **16 AI + 零连接**，**尚无 ≥16 名真人公网联机、客户端回弹纠正率、重连 1.5s 尖峰、跨轮长局及 Linux 索引 3 生成顺序回退根因的实服闭环证据**。

---

## 5. 「仅维护模式」1.15.42+ 最小维护清单与绝对红线

### 5.1 游戏小版本更新（如 1.15.42+ / LuaCs 更新）最小维护流程

当潜渊症或 LuaCs 发布更新时，**所有受影响模块均会按 fail-closed 原则自动退回原版逻辑，不会导致崩溃或坏档**。维护者仅在确需恢复某项已回退热路径时按以下最小清单执行：

1. **只读采集回退日志**：在隔离专服与客户端启动现有包，执行 `rg text` 与 `rg net`，收集所有 `native (version or IL changed)`、`reason=fingerprint actual=S…` 或 `unsupported` 条目，严禁在未核对目标 IL 前盲目追加新指纹字符串。
2. **重点脆弱点优先核查**：
   - **服务端**：`GameVersions.cs` 版本白名单；`ItemSpawnEventOrder.cs` 6 入口（尤其 Linux 物品构造器索引 3）；`JoinSafety.cs` 中 `ServerEntityEventManager.Update`（当前 Windows `.41` 已不匹配）；`EnemyScan.cs` 编译器生成闭包类名 `<>c__DisplayClass205_0`；`LuaEventFastPath.cs` 的 `Connection_SendSignal_Post` 与 8 项读锁指纹；`PositionIntervalShortcut.cs` 局部槽号 `slot == 12`。
   - **客户端**：13 处指纹门控，特别是 `LateHistoryGuard.cs` 的编译器闭包 `<>c__DisplayClass133_0` / `b__0`（`.41` 上极易随编译变动）以及 `StreamerMode.cs` 的版本准入（当前仅认 `1.15.40` / `1.15.41`）。
3. **双端编译与全套离线回归（缺一不可）**：
   - 使用实际目标平台（Windows + Linux）游戏 DLL 与对应 LuaCs 引用运行双端 `compilecheck`（验证 0 错误及 CS0433 同名访问特性隔离）；
   - 服务端依次跑通：`eventtest`（含 `RA_TEST_SPAWN_ORDER=1`、`RA_TEST_JOIN_GUARD=1`、`RA_WHEEL_FULL=1`）、`retention3check`（18 轮 90 根释放）、`signalcheck`、`crew3check`；
   - 客户端依次跑通：`clientsmoke`（54,924 例穿戴差分 + `RG_TEST_CLIENT_EVENTS=1` 延迟历史回放）、`streamercheck`、`rosterclientcheck`；
   - 打包核验：运行 `python3 -I -B release/dev_package.py dist` 与 `python3 -I -B tools/check_release_docs.py`，确认全部脚本退出码为 `0`。

### 5.2 维护期绝对红线（严禁逾越）

1. **严禁未经实编译与目标程序集差分验证直接修改 C# 源码或篡改 `PUBLIC-PACKAGE.json` / 发布 ZIP**。
2. **严禁放宽任何 Fail-Closed 门控**：不得跳过语义指纹校验、不得忽略第三方 Harmony 补丁冲突、不得在混装服默认开启 `TrustNetworkWriters=true`、不得凭离线 Python/合成模型直接为 `JoinSafety` 补白名单指纹。
3. **严禁破坏网络协议与同步不变量**：不得伪造客户端 ACK、不得篡改实体事件序号/超时阈值/历史清理水位、不得跳过必需生成的事件或修改发送顺序。
4. **严禁以牺牲等价性或画质换取跑分**：不得默认开启非等价画质删减（`SkipProjectileTrailParticles`、`ProjectileLightsNoShadows` 必须保持默认 `false`），不得在生产代码中调用强制 `GC.Collect` 掩盖分配，不得跨轮常驻持有游戏实体/潜艇引用。
5. **严禁夸大或混用实测口径**：任何更新日志与文档必须严格区分离线微测、零连接专服、回环协议端与真人公网联机，保留全部退步与失败样本，不删改历史基准记录。
