# Rebound Guard：1.15 大版本适配与优化分析

- 分析对象：工坊 3822960332，Rebound Guard 0.4.0（构建 `performance-maintenance-20261019`，原目标版本 1.13.4.0）
- 目标版本：Barotrauma **1.15.33.2**（DLC Companion Update，1.15.30.0 起）+ LuaCsForBarotrauma **1.0.121**（插件版）
- 产出：模组 0.4.1（构建 `v115-adaptation-20261129`）

## 1. 结论

**未经修改的 0.4.0 在 1.15 上整体无法加载。** LuaCs 会把 `CSharp/` 下所有源码编成一个程序集。我按 LuaCs 插件版的编译参数，对着 1.15 的真实程序集编译，结果有 2 个编译错误，所以整个模组都不会生效，而不只是个别功能回退：

| 位置 | 错误 | 原因 |
| --- | --- | --- |
| `ContainerEffectFastPath.cs:96` | CS1061 `StatusEffect.type` 不存在 | 1.15 删掉了 `readonly ActionType type` 字段，换成了 `Type` 属性（为了新的 status effect override 系统） |
| `LuaBridgeOptimizer.cs:21` | CS0052 访问性不一致 | `LuaPatcherService.MethodKey` 是 private 结构体。旧版 LuaCs 和游戏程序集合在一起并做了 publicize，所以以前能编译；1.15 的 LuaCs 是独立的插件程序集 `LuaCsForBarotraumaPluginClient/Server`，没有 publicize |

另外还有一个运行时问题：模组只对 `Barotrauma`、`BarotraumaCore`、`DedicatedServer` 声明了 `IgnoresAccessChecksTo`。LuaCs 现在是独立程序集，所以 Lua 桥接和加载器生命周期修复在访问 `registeredPatches`、`AreOperationRunning` 等私有成员时，会触发 `MethodAccessException`。

0.4.1 修复了以上三点。服务端在 1.15.33.2 上编译成功，0 个错误。冒烟测试把编译产物和真实的 Windows 版、Linux 版服务端 DLL 加载到一起，指纹校验和 transpiler 形状校验全部通过（见第 5 节）。

## 2. 各优化点：原理、在 1.15 上的状态、预期收益

| 功能 | 原理 | 1.15 状态（0.4.1） | 优化程度（定性和量级） |
| --- | --- | --- | --- |
| **Lua 桥接优化** `LuaBridgeOptimizer` | LuaCs 每 patch 一个方法，都会同时生成前置和后置两个 Harmony 包装器（源码 `LuaPatcherService.cs:727-728`），就算 Lua 只注册了其中一个阶段。模组在工厂方法 `CreateDynamicHarmonyPatch` 的 postfix 里把包装器换成一个动态桥：先查一次字典，这个阶段没有回调就直接返回，不再构造 ParameterTable、不再装箱参数；元数据（`MethodBase`）缓存到静态字段；`__result` 按类型转交，不再走 object 往返 | **已启用**（客户端和服务端）。工厂方法、`ClearAll` 的源码在 1.13 分叉和 1.15 插件之间逐行一致，只是重编译导致 token 变了；新哈希已加入白名单 | 被 hook 的方法里，大约一半的阶段调用会变成“一次委托调用加一次字典查询”。README 记录的局部包装器分配下降约 57%，这是包装器本身的数字，不等于整局 FPS。Lua 模组越多、被 hook 的方法越热（比如每帧调用的 `Update`、`get_IsHuman`），收益越明显 |
| **服务端位置队列索引** `NetworkQueuePatch` + `QueueMembership` | 原版 `ClientWriteIngame` 对 `client.PendingPositionUpdates`（一个 `Queue<Entity>`）调 3 次 `Contains`，每次都是 O(n) 线性扫描。模组把这 3 处 Contains、3 处 Enqueue、2 处 Dequeue 换成带引用计数的成员字典，并靠 `Queue._version` 发现队列被外部修改，改了就重建。FIFO 顺序和包预算都不变 | **已启用**。transpiler 按“Contains 3 / Enqueue 3 / Dequeue 2”的精确数量校验，1.15 源码里这个数量没变，冒烟测试通过 | 每个客户端每个发送 tick 从 O(实体数 × 待发数) 降到 O(实体数)。收益和 `max_pending` 成正比：带宽受限、待发队列积压到几百个时，能省掉几万次比较；队列短的时候收益接近 0 |
| **输入积压监控** `InputBacklogMonitor` | 只观测：替换 `ServerReadInput` 里唯一一处 `memInput.RemoveRange`，统计原版丢弃了多少输入，丢弃策略不变 | **已启用** | 本身不提速，用来定位“服务端丢输入导致回弹”这类问题 |
| **容器无效附近搜索跳过** `ContainerEffectFastPath` | `ItemContainer.Update` 对每个容器内物品的效果都要先 `ShouldApplyEffects`，带 NearbyItems/NearbyCharacters 目标的效果会触发 `AddNearbyTargets`，遍历整个 `Item.ItemList` 或 `Character.CharacterList`。但随后只会用 OnActive/OnContaining/OnWearing 三种类型调 `Apply`，类型不符时 `Apply` 第一行就返回。模组把这个类型判断提前，类型不匹配就直接跳过整次附近搜索 | **服务端已启用**（Windows 和 Linux 的 1.15.33.2 指纹已审计）。**客户端回退原版**：拿不到客户端二进制，指纹还没测，但启动日志会打印出来 | 每命中一次就省一次全量物品遍历。地图上一万个物品时，一次就是一万次距离判断。命中频率取决于模组和物品配置，`irrelevant_searches_skipped` 计数会给出实际次数 |
| **接触约束初始化并行** `ParallelConstraintPreparation` | 复制原生的 `ContactSolver.InitializeVelocityConstraints` IL，只改外层循环的上下界，再按区段并行。每个接触只写它自己的约束对象 | **已启用**。1.15 的 Farseer 只改了 `Settings.AABBExtension` 这个常量，三个相关方法的 IL 逐字节相同；新的文件哈希已加入 | 只在单个物理岛的接触数 ≥ 1024 时触发，最多 4 个 worker。它只覆盖求解器里的初始化阶段，估计占物理步的一成左右（未实测），所以就算这个阶段加速 2~3 倍，整个物理步通常也只有个位数百分比的改善，而且只在大规模碰撞场景（大量碎片、尸体堆）里出现 |
| **附近物品标签索引** `NearbyItemIndex` | 给 `AddNearbyTargets` 加一个“标识符/标签 → 物品”的倒排索引，只遍历标签匹配的候选物品，距离、范围和合法性仍按原生逻辑判断。索引增量维护，后台首次构建 | **回退原版**（需要重新审计）。1.15 改动很大：`AddNearbyTargets` 新增 `onlysharedhull` 过滤，还新增了 item extensions 和 status effect override 等标签变更路径。0.4.1 先补上 `OnlySameHull` 的保护：带这个标记的效果一律走原生路径，否则前置补丁会绕过同舱过滤，造成语义错误 | 原理上收益最大：按标签定向的效果，物品遍历量能降一到两个数量级（日志里的 `avoided_item_visits`）。但审计 1.15 的标签变更路径之前不应启用 |
| **刚体维护并行** `BodyMaintenance` | 把 `GameScreen.Update` 里对 `PhysicsBody.List` 的筛选循环并行化 | **退役**。1.15 原版改成直接遍历 `PhysicsBody.ActiveBodyList`（只含启用的非静态刚体），本来要并行的工作量大部分已经没了 | 原本就要求 ≥ 8192 个刚体才触发，实战中几乎不触发 |
| **退出顺序修复** `ExitLifetimePatch` | 修复 1.13 分叉在 `OnExiting` 里先释放 LuaCs、后执行 `Client.Quit` 的问题 | **不再需要**。1.15 的 `OnExiting` 已经不负责释放 LuaCs（插件有自己的生命周期），IL 哈希不匹配，补丁自动跳过 | — |
| **程序集引用枚举修复** `LoadingLifecyclePatch` | `AssemblyLoader.AssemblyReferences` 是迭代器，`AreOperationRunning = true/false` 外面没有 try/finally，被提前 Dispose 时计数永远不会归零。模组在迭代器的 Dispose 上补一次计数释放 | **已启用**。1.15 插件里这段源码没变，bug 仍在；新的三元组哈希已加入 | 正确性修复，避免加载器一直认为“还有操作在进行” |
| **客户端回弹投影** `CorrectionPatch` | 在 `UpdateNetPlayerPositionProjSpecific` 的 >0.5 误差分支，把“回到服务器历史位置”改成“当前位置加误差”，尽量保留输入确认之后的那段移动 | **补丁可安装**（形状校验没变），实验性投影**默认依然关闭**，只采集遥测 | 1.15 官方自己修了两处回弹：眩晕时爬梯子、平台上短按下蹲（`IgnorePlatforms` 改由服务器同步）。建议先用遥测确认 1.15 上大幅修正的次数还有多少，再决定是否开启 |
| **已知模组原生热路径** `NativeModHotPaths` | 把 Mudraptor 的 `get_IsHuman` 和 TSM 的移动惩罚、瞄准抖动这几个每帧调用的 Lua hook，改成等价的 C# 实现 | 没有版本门槛，可以用。需要先用 `Optional/Install-KnownModFixes.ps1` 改写那两个模组的 Lua 源码，而它按源文件 SHA256 校验，那两个模组更新后需要重新核验 | 每次调用省掉一次 Lua 跨界调用，热路径上的收益很明显 |

## 3. 1.15 适配改动清单（0.4.1）

1. `Plugin.cs`：加上对 `LuaCsForBarotraumaPluginClient/Server` 的 `IgnoresAccessChecksTo`；版本号改为 0.4.1，Harmony ID 改为 `...v041`。`Dispose` 拆成彼此独立的步骤，Lua 桥接还原失败也不会让 Harmony 补丁残留。新增 `TryInstall`：新放开的功能遇到未知 IL 时，只关掉它自己，不会触发 `Initialize` 的整体回滚。
2. 新增 `GameVersions.cs`：形状校验类补丁（位置队列、输入监控、修正分支）同时允许 1.13.4.0 和 1.15.30+。
3. 新增 `Fingerprints.cs`：把散落在各文件里的哈希集中起来，并写明来源。1.15 的值来自 Steam 原版服务端（app 1026340，Windows 和 Linux depot）和 LuaCs 1.0.121，每个方法都先做过源码比对再加入。
4. `ContainerEffectFastPath.cs`：用反射同时兼容 1.13 的 `type` 字段和 1.15 的 `Type` 属性（修复编译错误）；改用指纹表。
5. `LuaBridgeOptimizer.cs`：`State.Key` 改成装箱的 `object`，修复 CS0052；查询时拆箱，不产生分配。
6. `ParallelConstraintPreparation.cs`、`LoadingLifecyclePatch.cs`：改用指纹表。
7. `NearbyItemIndex.cs`：对 `OnlySameHull` 的效果回退原生路径，并新增 `same_hull_fallbacks` 计数；未审计时打印原因。
8. `BodyMaintenance.cs`、`ExitLifetimePatch.cs`：在 1.15 上给出明确的退役、不需要的说明。
9. `BinaryEvidence.cs`：启动时额外打印 `ItemContainer.Update`、`ShouldApplyEffects`、`StatusEffect.Apply` 的 IL 哈希，方便你跑一次客户端就把还没审计的客户端指纹拿回来。

## 4. 还需要你在真机上做的事

1. **客户端指纹**：客户端二进制要正版账号才能下载，这里拿不到。请在 Windows 客户端启用 0.4.1，进一局联机，然后把 `ReboundGuardReports` 里的 `method evidence` 这几行发给我。拿到后可以审计并放开客户端的容器快速路径，Farseer 客户端文件哈希也一并核实。
2. **重新发布**：`filelist.xml` 里的 `expectedhash`、`gameversion`、名称没有改，因为游戏在发布时会自己重写。用游戏内发布工具重新上传即可。
3. **服务端实测**：在真实服务器上对比 0.4.1 开启和关闭（`Settings.cs`）时日志里的 `avg_update_ms`、`max_update_ms`、`membership_checks`、`irrelevant_searches_skipped`、`parallel_calls`，就能得到实际收益。这里只能给出原理层面的量级。

## 5. 验证记录

- `tools/compilecheck`（复刻 LuaCs 插件的编译参数）：
  - 原版 0.4.0：服务端 2 个错误（就是上表那两个）；客户端也是这 2 个，外加 MonoGame 引用缺失造成的环境报错。
  - 0.4.1：**服务端编译成功，0 个错误**；客户端只剩 MonoGame 缺失造成的环境报错。
- `tools/smoketest`，分别在真实的 1.15.33.2 Linux 服务端和 Windows 服务端程序集上跑：

```
GameVersions.AllowsShapeValidatedPatches: True
ContainerEffectFastPath.SupportedCodeMatches: True
ParallelConstraintPreparation.SupportedCodeMatches: True
NearbyItemIndex.SupportedCodeMatches (expected False: unaudited): False
BodyMaintenance.SupportedCodeMatches (expected False: retired): False
NetworkQueuePatch.Transpiler(ClientWriteIngame): 669 instructions
InputBacklogMonitor.Transpiler(ServerReadInput): 184 instructions
ContainerEffectFastPath.Transpiler(ItemContainer.Update): 322 instructions
LuaFactory fingerprint: True
LuaClearAll fingerprint: True
StatusEffect type reader: True
NearbyItemIndex OnlySameHull accessor present: True
```

- `tools/ilhash.py` 算出的 Farseer 方法哈希（`BE4F1BF0…`、`F10B8512…`、`B8F6C140…`），和模组 0.4.0 在 Windows 上实测写死的值完全一致，说明这个工具可信。
- 没有做的：实际进游戏或服务器跑一局；客户端运行时验证。

## 6. 顺带发现：1.15 原版疑似的双重更新

`GameScreen.Update`（1.15.33.2，`GameScreen.cs:148-160`）：

```csharp
foreach (PhysicsBody body in PhysicsBody.ActiveBodyList) { body.Update(); }
foreach (var character in Character.CharacterList)
{
    if (character.AnimController.Collider is { Enabled: false } or { BodyType: not BodyType.Static })
        character.AnimController.Collider.Update();
}
```

一个启用的、非静态的角色碰撞体，既在 `ActiveBodyList` 里，又满足 `{ BodyType: not Static }`，所以每个 tick 会被 `Update()` **执行两次**。`PhysicsBody.Update` 会把 `drawOffset` 乘以 0.8~0.95 的平滑系数（`NetConfig.InterpolateSimPositionError`），执行两次就相当于系数被平方，网络修正的视觉平滑时间缩短一半左右，回弹看起来会更“跳”。从注释看，原意应该只是额外更新被禁用的碰撞体。这条还需要你在游戏里确认。如果属实，有两种做法：用一个很小的 transpiler 修掉（属于回弹体验的范畴，正好对得上本模组的定位），或者报给官方。ProjectEP 的分叉里同样保留了这段代码。

同时，1.15 里 `PhysicsBody.AddOrRemoveToActiveBodyList` 用的是 `List.Contains/Remove`，都是 O(n)。官方在 1.15 里把屏幕外的布娃娃禁用得更激进，刚体启用状态切换会更频繁，这里可以照搬 `QueueMembership` 的思路做成 O(1)，作为下一个优化点。
