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
| **附近物品标签索引** `NearbyItemIndex` | 给 `AddNearbyTargets` 加一个“标识符/标签 → 物品”的倒排索引，只遍历标签匹配的候选物品，距离、范围和合法性仍按原生逻辑判断。索引增量维护，首次构建放到后台线程 | **服务端已启用（0.4.1 重新审计并优化）**；客户端等指纹。详见 2.1 | 合成对拍测试（3000 件物品、随机删增和改标签）中，标签定向查询要访问的物品数减少约 92%（`avoided_item_visits`），候选结果与暴力扫描 4.2 万次比对全部一致 |
| **刚体维护并行** `BodyMaintenance` | 把 `GameScreen.Update` 里对 `PhysicsBody.List` 的筛选循环并行化 | **退役**。1.15 原版改成直接遍历 `PhysicsBody.ActiveBodyList`（只含启用的非静态刚体），本来要并行的工作量大部分已经没了 | 原本就要求 ≥ 8192 个刚体才触发，实战中几乎不触发 |
| **角色碰撞体双重更新修复** `ColliderUpdateFix`（0.4.1 新增） | 1.15 原版的 `GameScreen.Update` 会对启用中的角色碰撞体每 tick 执行两次 `PhysicsBody.Update`，网络位置误差的视觉平滑被做两遍。模组在第一个循环里给实际更新过的碰撞体打标记，第二个循环跳过它们，其余逻辑和原版完全一样 | **已启用**（客户端和服务端，只在 1.15+ 安装） | 不为提速，而是改善回弹观感：误差从 0.3 消到 0.01 的时间从约 0.55 秒恢复到约 1.1 秒（和 1.13 一致），位置修正更柔和。见第 6 节 |
| **退出顺序修复** `ExitLifetimePatch` | 修复 1.13 分叉在 `OnExiting` 里先释放 LuaCs、后执行 `Client.Quit` 的问题 | **不再需要**。1.15 的 `OnExiting` 已经不负责释放 LuaCs（插件有自己的生命周期），IL 哈希不匹配，补丁自动跳过 | — |
| **程序集引用枚举修复** `LoadingLifecyclePatch` | `AssemblyLoader.AssemblyReferences` 是迭代器，`AreOperationRunning = true/false` 外面没有 try/finally，被提前 Dispose 时计数永远不会归零。模组在迭代器的 Dispose 上补一次计数释放 | **已启用**。1.15 插件里这段源码没变，bug 仍在；新的三元组哈希已加入 | 正确性修复，避免加载器一直认为“还有操作在进行” |
| **客户端回弹投影** `CorrectionPatch` | 在 `UpdateNetPlayerPositionProjSpecific` 的 >0.5 误差分支，把“回到服务器历史位置”改成“当前位置加误差”，尽量保留输入确认之后的那段移动 | **补丁可安装**（形状校验没变），实验性投影**默认依然关闭**，只采集遥测 | 1.15 官方自己修了两处回弹：眩晕时爬梯子、平台上短按下蹲（`IgnorePlatforms` 改由服务器同步）。建议先用遥测确认 1.15 上大幅修正的次数还有多少，再决定是否开启 |
| **已知模组原生热路径** `NativeModHotPaths` | 把 Mudraptor 的 `get_IsHuman` 和 TSM 的移动惩罚、瞄准抖动这几个每帧调用的 Lua hook，改成等价的 C# 实现 | 没有版本门槛，可以用。需要先用 `Optional/Install-KnownModFixes.ps1` 改写那两个模组的 Lua 源码，而它按源文件 SHA256 校验，那两个模组更新后需要重新核验 | 每次调用省掉一次 Lua 跨界调用，热路径上的收益很明显 |

### 2.1 附近物品标签索引：1.15 重新审计与优化

**审计**（逐一对比 1.13 和 1.15 的源码）：
- 匹配语义没变：`Item.HasTag` 仍然是“物品标签 ∪ 预制体标签”，`IsValidTarget(Item)` 仍然接受标识符、标签或 `"item"`。
- 1.15 里物品标签的所有修改入口（`Tags` setter、`AddTag`、`RemoveTag`、`ReplaceTag`、构造函数）都要经过私有的 `tags` HashSet；索引每次查询前都会审计它的引用、版本号和数量，所以都能捕获。
- `Item.Prefab` 是 readonly，`ItemPrefab.Tags` 是不可变集合。
- `AddNearbyTargets` 只新增了 `onlysharedhull`（只作用于同一舱室）这一个过滤。

所以门槛从“整个程序集哈希”改为“8 个定义匹配语义的方法指纹”，也就是 `AddNearbyTargets`、4 个 `IsValidTarget`、2 个 `HasTag`、`GetTags`。

**修复和优化**：
1. **`onlysharedhull` 在索引里原样实现**：每次查询算一次 `Hull.FindHull(worldPosition)`，再比较 `item.CurrentHull`，和原生实现一致。这类效果不用再退回全量扫描。
2. **修复 0.4.0 的“索引永远建不起来”**：后台首次构建期间，只要 `Item.ItemList` 有变化，结果就会被整份丢弃。战斗中投射物不停生成和销毁，列表几乎每几帧都在变，索引可能一直处于构建中。现在过期的快照直接接管，再用下面的增量合并追平。
3. **中间删除改为增量合并**：`Item.ItemList` 只会在尾部追加（构造函数），删除却可以发生在任意位置（`Item.Remove`）。0.4.0 只处理尾部变化，中间删掉一件物品就要整表重建，对每件物品做一次字典查询并对所有桶排序。现在用双指针按引用比对新旧列表：中间删除加尾部追加最多 512 处变化时走增量；遇到重排、中间插入或重复就回退整表重建。
4. **顺序号单调递增**：中间删除会留下空位，新物品改用递增计数器作为顺序号，不再用列表下标，保证候选列表的顺序始终和原生遍历顺序一致。
5. **单标识符候选不再排序**：最常见的“只认一个标签”的效果，候选列表直接复制已排好序的桶，省掉去重用的 HashSet 和 O(n log n) 排序。
6. **删除时精确失效**：只让包含被删物品的那几个桶失效，不再清空所有候选缓存，候选缓存复用得更多。

## 3. 1.15 适配改动清单（0.4.1）

1. `Plugin.cs`：加上对 `LuaCsForBarotraumaPluginClient/Server` 的 `IgnoresAccessChecksTo`；版本号改为 0.4.1，Harmony ID 改为 `...v041`。`Dispose` 拆成彼此独立的步骤，Lua 桥接还原失败也不会让 Harmony 补丁残留。新增 `TryInstall`：新放开的功能遇到未知 IL 时，只关掉它自己，不会触发 `Initialize` 的整体回滚。
2. 新增 `GameVersions.cs`：形状校验类补丁（位置队列、输入监控、修正分支）同时允许 1.13.4.0 和 1.15.30+。
3. 新增 `Fingerprints.cs`：把散落在各文件里的哈希集中起来，并写明来源。1.15 的值来自 Steam 原版服务端（app 1026340，Windows 和 Linux depot）和 LuaCs 1.0.121，每个方法都先做过源码比对再加入。
4. `ContainerEffectFastPath.cs`：用反射同时兼容 1.13 的 `type` 字段和 1.15 的 `Type` 属性（修复编译错误）；改用指纹表。
5. `LuaBridgeOptimizer.cs`：`State.Key` 改成装箱的 `object`，修复 CS0052；查询时拆箱，不产生分配。
6. `ParallelConstraintPreparation.cs`、`LoadingLifecyclePatch.cs`：改用指纹表。
7. `NearbyItemIndex.cs`：对 `OnlySameHull` 的效果回退原生路径，并新增 `same_hull_fallbacks` 计数；未审计时打印原因。
8. `BodyMaintenance.cs`、`ExitLifetimePatch.cs`：在 1.15 上给出明确的退役、不需要的说明。
9. `BinaryEvidence.cs`：启动时额外打印 `ItemContainer.Update`、`ShouldApplyEffects`、`StatusEffect.Apply`、`HasTag`、`GetTags`、`IsValidTarget` 的 IL 哈希（带参数类型），方便你跑一次客户端就把还没审计的客户端指纹拿回来。
10. `NearbyItemIndex.cs`：按 2.1 重新审计，服务端在 1.15 上启用，并做了上面的优化。
11. 新增 `ColliderUpdateFix.cs` 和 `Settings.FixDoubleColliderUpdate`：修复 1.15 原版的角色碰撞体双重更新。

## 4. 还需要你在真机上做的事

1. **客户端指纹**：客户端二进制要正版账号才能下载，这里拿不到。请在 Windows 客户端启用 0.4.1，进一局联机，然后把 `ReboundGuardReports` 里的 `method evidence` 这几行发给我。拿到后可以审计并放开客户端的容器快速路径，Farseer 客户端文件哈希也一并核实。
2. **重新发布**：`filelist.xml` 里的 `expectedhash`、`gameversion`、名称没有改，因为游戏在发布时会自己重写。用游戏内发布工具重新上传即可。
3. **服务端实测**：在真实服务器上对比 0.4.1 开启和关闭（`Settings.cs`）时日志里的 `avg_update_ms`、`max_update_ms`、`membership_checks`、`irrelevant_searches_skipped`、`parallel_calls`，就能得到实际收益。这里只能给出原理层面的量级。

## 5. 验证记录

- `tools/compilecheck`（复刻 LuaCs 插件的编译参数）：
  - 原版 0.4.0：服务端 2 个错误（就是上表那两个）；客户端也是这 2 个，外加 MonoGame 引用缺失造成的环境报错。
  - 0.4.1：**服务端编译成功，0 个错误**；客户端只剩 MonoGame 缺失造成的环境报错。
- `tools/indextest`：随机化对拍测试。用未初始化的真实 `Item`、`ItemPrefab`、`StatusEffect` 对象，3000 件物品，每步随机做中间删除、尾部追加、原地改标签或替换整个标签集合，再把 5 种目标组合的候选列表和暴力扫描逐个比对（顺序也要一致）。3 个随机种子共 42435 次比对，**0 个不一致**。中间删除 4170 次全部走增量合并，过期快照接管 1 次。
- `tools/smoketest`，分别在真实的 1.15.33.2 Linux 服务端和 Windows 服务端程序集上跑（下面是 Linux 的输出）：

```
GameVersions.AllowsShapeValidatedPatches: True
ContainerEffectFastPath.SupportedCodeMatches: True
ParallelConstraintPreparation.SupportedCodeMatches: True
NearbyItemIndex.SupportedCodeMatches: True
BodyMaintenance.SupportedCodeMatches (expected False: retired): False
NetworkQueuePatch.Transpiler(ClientWriteIngame): 669 instructions
InputBacklogMonitor.Transpiler(ServerReadInput): 184 instructions
ColliderUpdateFix.Transpiler(GameScreen.Update): 175 instructions
ContainerEffectFastPath.Transpiler(ItemContainer.Update): 322 instructions
LuaFactory fingerprint: True
LuaClearAll fingerprint: True
StatusEffect type reader: True
NearbyItemIndex OnlySameHull accessor present: True
Harmony.Patch GameServer.ClientWriteIngame: ok
Harmony.Patch Character.ServerReadInput: ok
Harmony.Patch ItemContainer.Update: ok
Harmony.Patch StatusEffect.AddNearbyTargets: ok
Harmony.Patch GameScreen.Update: ok
collider smoothing (vanilla 1.15 double update vs fixed): after one tick drawOffset.X: vanilla=0.683 fixed=0.800
```

最后几行是用游戏自带的 HarmonyX 真实执行补丁（会生成并 JIT 编译替换后的方法，但不执行），以及在真实的 `PhysicsBody` 对象上演示双重更新的影响。

- `tools/ilhash.py` 算出的 Farseer 方法哈希（`BE4F1BF0…`、`F10B8512…`、`B8F6C140…`），和模组 0.4.0 在 Windows 上实测写死的值完全一致，说明这个工具可信。
- 没有做的：实际进游戏或服务器跑一局；客户端运行时验证。

## 6. 1.15 原版的角色碰撞体双重更新（0.4.1 已修复）

`GameScreen.Update`（1.15.33.2，`GameScreen.cs:148-160`）：

```csharp
foreach (PhysicsBody body in PhysicsBody.ActiveBodyList) { body.Update(); }
foreach (var character in Character.CharacterList)
{
    if (character.AnimController.Collider is { Enabled: false } or { BodyType: not BodyType.Static })
        character.AnimController.Collider.Update();
}
```

一个启用的、非静态的角色碰撞体，既在 `ActiveBodyList` 里，又满足 `{ BodyType: not Static }`，所以每个 tick 会被 `Update()` **执行两次**。`PhysicsBody.Update` 会把 `drawOffset` 乘以 0.8~0.95 的平滑系数（`NetConfig.InterpolateSimPositionError`），执行两次就相当于系数被平方，网络修正的视觉平滑时间缩短一半左右，回弹看起来会更“跳”。从注释看，原意应该只是额外更新被禁用的碰撞体。我在真实的 `PhysicsBody` 上测过：同样 1 单位的位置误差，一个 tick 之后原版剩 0.683，修复后是 0.800。误差小的时候每 tick 的系数是 0.95，原版相当于 0.95² ≈ 0.90，所以误差从 0.3 消到 0.01 要 33 tick（约 0.55 秒）而不是 66 tick（约 1.1 秒），网络修正看起来更突兀。

修复方式：`ColliderUpdateFix` 先校验 IL 形状（`GameScreen.Update` 里恰好有两处 `PhysicsBody.Update`，且第二处作用在 `Ragdoll.Collider` 上），然后把第一处换成“更新并标记”，第二处换成“已标记就跳过”。之所以不用“已启用且非静态”来推断，是因为 `BodyType` 可以绕过 `PhysicsBody` 直接在 Farseer 刚体上被修改，所以只认这一帧实际发生过的更新。禁用的、静态的、不在活动列表里的碰撞体，仍然和原版一样会被更新。ProjectEP 的分叉里同样保留了这个问题。建议也报给官方。

同时，1.15 里 `PhysicsBody.AddOrRemoveToActiveBodyList` 用的是 `List.Contains/Remove`，都是 O(n)。官方在 1.15 里把屏幕外的布娃娃禁用得更激进，刚体启用状态切换会更频繁，这里可以照搬 `QueueMembership` 的思路做成 O(1)，作为下一个优化点。
