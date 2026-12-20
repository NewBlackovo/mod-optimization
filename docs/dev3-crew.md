# 1.0.0 dev3 船员与寻路

2026-12-20 · Windows · 游戏 1.15.40.0 · [开发计划](RA-1.0.0-dev3-plan.md)

第 14 轮第 1197–1199 窗的 1,501 步中有 1,047 步超预算，最差一窗角色更新 16.22 ms。旧记录没有 AI、伤害、寻路的子计时，无法单凭这个数定位原因。dev3 增加可选诊断，另对已核实的寻路重复工作做双端优化。

## 改动与边界

- [PathFrontier.cs](../ReboundGuard/CSharp/Shared/PathFrontier.cs) 只改变 `PathFinder.FindPath(PathNode, ...)` 选择下一节点时枚举的集合。1.15.40 原版每轮遍历整图，从 `state == 1` 中选出 F 最小的节点，同分取原列表最后一个。dev3 在原版四处状态写入后维护开放集，按源列表次序二分插入。保留原生比较、过滤及遍历次序，原生代码仍负责起终点、视线、边、阻塞、缺口、距离、惩罚、父节点和路径重建。没有跨搜索保存门、水、火、权限或路径结果。
- 以节点列表为弱键缓存按对象身份记录的原始序号。列表版本或数量改变时重建，节点入集时核对实际位置。每次搜索单独校验代次、列表与代价委托。开放集最多 128 个节点，超限或检测到变化后，从下次选点起恢复原列表，保留所有已写回的原生状态，不重放回调。只处理主线程 96–16,384 节点的搜索。小度数的直接邻居走原版。
- 版本、IL 结构和依赖方法须匹配。只接受空代价委托或原装单一 `IndoorsSteeringManager.GetNodePenalty`。过滤器只接受空值或三种游戏原生 IL，分别读取所属舱室、所属潜艇、潜艇与遗迹。未知过滤器、组合委托和外部改写的过滤器逐次走原版。核心依赖出现外部补丁时退出寻路优化，船员查询仍可工作。
- [CrewCandidates.cs](../ReboundGuard/CSharp/Shared/CrewCandidates.cs) 延续 dev2 的物品、舱室、缺口、路点与墙体候选复用。每次返回独立列表。归属艇更改可绕过全局列表版本，因此保留逐项归属核对。`ReleaseRound` 清空五类候选和路径图索引，保留已安装状态和累计计数。

## 诊断与生效口径

`IndexPathFrontier` 可独立切换。`PathFrontier` 日志中的 `indexed=Hits/Calls` 统计已安装、开关开启、主线程、通过同点早退后的搜索。`Hits` 扣除中途退回原版的搜索。`fallback=Calls-Hits`，含不合规模、相邻节点、未知过滤、无效图和中途退回。`rebuilt` 为成功重建次数，`nativeFilters` 为接纳的原生过滤次数，`custom` 为过滤或代价委托回退次数。`scans`、`candidates`、`eliminated` 为使用开放集的选点轮数、枚举候选数和省去的列表位置数，中途退回前已完成的轮次也计入。上述次数不表示节省了多少毫秒。

`CrewCandidates.Calls` 只计已安装、开启、主线程、存在游戏局且要求包含连接艇的五类查询。`Hits` 计返回独立候选列表的次数，包含重建后返回的情况。少于 128 件或依赖冲突计回退。基线、关停或未触发时，零调用不能证明补丁失败。

定位时在启动配置开启 `Diagnostics`、`DetailedProfiling` 和 `ProfileCharacterUpdates`。[CrewTimings.cs](../ReboundGuard/CSharp/Shared/CrewTimings.cs) 向已有计时器注册 17 项，检查加载日志 `character timing probes installed=17/17`。按窗口读取调用数、均值、最大耗时、线程分配和最差步耗时。

| 范围 | 入口 |
| --- | --- |
| 角色与状态 | Character.Update、AICharacter.Update、CharacterHealth.Update、Character.ApplyStatusEffects |
| AI 与目标 | HumanAIController.Update、SpotEnemies、EnemyAIController.Update、AIObjectiveManager 的 SortObjectives、UpdateObjectives、DoCurrentObjective |
| 寻路与环境 | IndoorsSteeringManager.Update、外层 FindPath、Character.GetVisibleHulls、HumanAIController.CalculateHullSafety |
| LuaCs | Affliction_Update_Post、StatusEffect_Apply_Pre、Character_DamageLimb_Pre |

每项包含下层调用，不能相加。LuaCs 三项覆盖全局分发入口，也可能来自角色更新之外，不能当作某个 MOD 的独占耗时。做性能对照时关闭诊断探针。

## 实测与回归

**32 个协议端重载射击。** D3A32 隔离专服在 2026-12-20 19:31:30（UTC+8）的[累计读数](bench-data/ra-100-dev3/crew-D3A32.txt)中，351 次搜索有 315 次保持索引（89.74%），其中 301 次使用经核验的原生过滤器。36 次委托不符合条件，全部保留原生路径。重建索引 13 次，未发生中途回退。9,141 轮选点实际枚举 50,852 个候选，省去 10,249,336 个列表位置。该局使用加入直接邻居门槛前的构建，证实真实场景有命中。候选数的变化不能换算为角色或整步提速。

[专服 DLL 输出](bench-data/ra-100-dev3/crew-Server.txt) 与 [客户端 DLL 输出](bench-data/ra-100-dev3/crew-Client.txt) 各通过 704 个差分用例。每端 687 次计入搜索，489 次保持索引，198 次回退，另有同点早退。首个样本在装补丁前后直接对比，其余切换功能，逐一核对路径节点、可达性、室外标记、总费用，以及每个节点的状态、父对象和 F/G/H 浮点位。还覆盖动态阻塞与缺口、列表换序和无版本换序、非有限坐标、同分、宽开放集、自定义及多播回调次序、原生委托、卸载重建、计数和后挂补丁。双端各挂接 17 个计时入口。[dev2 专服回归](bench-data/ra-100-dev3/crew-legacyServer.txt) 和 [客户端回归](bench-data/ra-100-dev3/crew-legacyClient.txt) 各含 1,280 次独立候选结果。

另一次冲突测试先确认寻路已生效，再挂接会改变状态写入指令形状的高优先级转译器。早期版本抛出 `InvalidOperationException: path start`，阻止了对方安装。现版保留传入指令并退出本项优化，两端均通过后挂测试。卸载时六张弱表通过 `RoundRetention.Detach` 逐键解除引用。

[完整 ABBA 样本](bench-data/ra-100-dev3/crew-serverbench.txt) 使用同一 dev3 模块切换单项 A 关、B 开，首组预热后每侧保留 10 组，表内为组均值的中位数。图为双向直线或四邻方格，从编号 0 到末尾，直接邻居例外。原生惩罚委托的角色为空，走原版零惩罚分支。测量含防冲突检查，不含初次建图、外层寻点和实际角色的门禁等代价。

| 图 | 关 µs | 开 µs | 每次线程分配变化 |
| --- | ---: | ---: | ---: |
| 96 节点，直接邻居 | 0.64 | 0.59 | 0 B |
| 96 节点，直线 | 19.72 | 15.35 | +400 B |
| 256 节点，16 × 16 | 115.22 | 58.54 | +400 B |
| 512 节点，32 × 16 | 412.90 | 151.85 | +400 B |
| 1,024 节点，直线 | 1,575.51 | 155.14 | +400 B |
| 2,048 节点，64 × 32 | 7,211.53 | 1,150.05 | +400 B |

首轮直接邻居测试从 0.67 µs 增至 1.61 µs，因而增加短路径门槛。复测两侧均分配 264 B，差值处于抖动范围。较长搜索仍需额外的每次检查开销。合成图只验证该内循环的收益与语义，无法确定第 14 轮有多少负载发生在这里。

## 复现

使用 .NET 8、游戏目录 `$game`、LuaCs 根目录 `$lua` 和工程编译检查输出目录 `$out`。`$out` 需已有同一源码构建的两端 `ReboundGuardCheck_*.dll`。工具只加载 DLL，不运行游戏主循环。只跑正确性时移除 `RA_CREW3_TIMING`。

```powershell
$env:DOTNET_TieredCompilation = '0'
$env:RA_CREW3_TIMING = '1'
foreach ($role in 'Server','Client') {
    dotnet build tools/crew3check -c Release -o "$out/crew/$role" "-p:Role=$role" "-p:GameDir=$game" "-p:PubDir=$lua/Content/Publicized/Windows" "-p:BaseIntermediateOutputPath=$out/crew/obj/$role/"
    dotnet "$out/crew/$role/crew3check.dll" "$out/ReboundGuardCheck_$role.dll" "$game" "$lua/Windows/$role"
}
```
