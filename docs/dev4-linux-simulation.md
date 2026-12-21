# dev4 · Linux 1.15.40 服务端模拟兼容

2026-12-21。基于 [dev3](RA-1.0.0-dev3.md) 的 `567b47c`，沿用 [实体生成](dev3-entities.md) 和 [船员寻路](dev3-crew.md) 的算法与边界。

## 现场现象

12 月 20 日性能日志第 1 行为 `v11540-dev-1000-2`。第 34–43 行连续十项显示 `native (version or IL changed)`。其中供电遍历一项、船员查询五项、活动物品调度一项、移除队列一项、组件类型和属性默认值各一项。它们在该次启动时沿用了游戏原生实现。第 44 行的独立物理岛 SIMD 和第 49 行的电压优化均已安装。

在本机 Linux 目标程序集上复核了以上全部方法的指纹差异。现场日志没有逐一记录这批方法的语义指纹，仍需用实服启动记录确认。寻路候选和物品循环诊断来自 dev3，另行核验，未计入现场十项。

## 逐项核查

用 `tools/semfp` 和 Mono.Cecil 对照 LuaCs 提供的 Windows 与 Linux 服务端程序集。表中的指令数按 Windows → Linux 排列。新增指纹只在 `Linux11540.Match` 确认服务端、1.15.40.0、Posix64 引用和完整方法指纹后生效。原有 Windows 和客户端指纹仍单独判定，外部补丁检查保持有效。

| 路径 | 原生 IL 差异与保留条件 |
| --- | --- |
| 供电 | `Powered.UpdatePower` 401 → 395。三处 `GetComponents<Powered>` 紧接枚举器，均匹配才替换。`Item.GetComponents<T>` 指纹相同。原电网计算、回调顺序和枚举失效检测保持原样。 |
| 船员 | `Submarine.IsEntityFoundOnThisSub` 62 → 60，省去一对临时变量存取。物品、舱室、破口、路径点、墙体各自的入口与共享泛型查询均通过原指纹。五项独立检测冲突。 |
| 活动物品 | `MapEntity.UpdateAll` 190 → 180。Linux 以 `dup / stloc.0` 同时保留当前物品和故障定位所用的上一个物品，更新调用从物品列表后的第 12 条移至第 10 条。按精确指纹选择布局，复核参数、枚举推进、清理块和出口。`Item.Update` 446 → 446，入口的非活动返回条件相同。仍逐件读取实时状态，派生物品保留虚调用。 |
| 移除队列 | `EntitySpawner.IsInRemoveQueue` 31 → 29，临时变量存取减少，实体比较和队列读取相同。保留 .NET 8、主线程、队列长度和引用身份校验。 |
| 物品构建 | `ItemComponent.Load(ContentXElement, Item, bool)` 319 → 317。差异在索引插入点之后，前 28 条的结构不变。`SerializableProperty.GetProperties(object)` 65 → 63，仍直接调用该实现。`DeserializeProperties` 原指纹匹配。组件加载和默认值分开启停，插件类型和未知组件仍交原生解析。 |
| 寻路 | `PathFinder.FindPath(PathNode,…)` 和 `IndoorsSteeringManager.GetNodePenalty` 分别为 298 → 294。六处状态写入顺序和三次节点表访问不变，代价函数和其余依赖仍走原校验。保留原生代价、同分顺序、过滤回调。 |
| 生命周期诊断 | 复用同一个 `UpdateAll` 审核入口。`UpdatePendingConditionUpdates`、`EntitySpawner.Update`、`ProcessAll` 仍按各自原指纹验证。XML 属性和实体 ID 索引也通过原校验，无需新增例外。 |

供电、组件类型和活动物品调度只有在实际改写成功后才标记已安装。Harmony 重建时若发现不兼容的指令布局，只撤下对应优化，保留传入的指令流。

## 复核结果

以 dev3 加上述模拟改动的隔离快照，分别针对 Linux 和 Windows 服务端目标编译，均为零错误。四套测试在两套程序集各通过一次。宿主为 Windows .NET 8。Linux 侧使用 LuaCs 的 publicized `DedicatedServer.dll` 和 `BarotraumaCore.dll`，Steamworks Posix64 仅做离线类型转发。现场服务器报告的程序集文件哈希与 publicized 副本不同。此验证不涉及 Linux 进程、Steam 联机或真人压测。

| 检查 | 观察结果 |
| --- | --- |
| `campaigncheck` | Harmony 当前指令中实际存在三处供电调用，顺序、重入和修改集合检查通过。 |
| `dev2check` | 8,192 件物品含 745 件活动物品，同步唤醒、休眠和列表修改通过。5 类船员共 1,280 次独立结果检查。89 个组件类型，首组 53 次属性写入含 10 次 XML 覆盖。开启时核对默认值命中，关闭时计数不变。 |
| `entity3check` | 18,006 次移除队列、20,007 次实体 ID、194 次 XML 原生对照。300 件非活动物品进入真实 `MapEntity.UpdateAll`，诊断开关两侧均核对 `ItemDispatch.Hits`。LuaCs 默认放行时命中，间隔设为 2 时其完整步和部分步均无重复调度，恢复默认后重新命中。 |
| `crew3check` | 704 个用例，687 次候选查询中 489 次走索引，198 次保留原生查询。路径、代价、父节点、回调、轮次释放和后加载补丁检查通过。 |

## T.S.M 与 LuaCs 复核

混装回环中，军需终端的前置加载器先触发整条类型索引退出。仅在 ItemComponent.Load 接受参数签名为 ContentXElement、Item、ref ItemComponent 的静态布尔前置加载器，允许其继续短路原方法。外部后置、终结、转译与其他 IL 改写不放行。所有其余门禁沿用既有策略。测试覆盖安装前已有的 T.S.M 加载器、安装后模拟短路和卸载、外部后置触发单项退出。

首次改完加载器，11 个完整窗口内组件类型仍为 0/21843。LuaCs 在 ReflectionUtils_GetDerivedNonAbstract_Post 里合并类型后重新创建不可变数组。现在只索引连续的游戏内建类型。对新数组从首项比到目标位置，逐项检查引用和顺序。没有证明、第一个同名类型改变、遇到插件类型或代理均用原始查找。缓存不保存混合数组或插件类型。双端检查有序命中、插入遮蔽、换序、短路、卸载和属性执行顺序。实际数据见 [dev4 汇总](RA-1.0.0-dev4.md)。

## 实服复核

1. 用相同 MOD 集合检查启动日志第 34–43 行对应的功能名，逐项记录安装结果和冲突所有者。补丁冲突需要按具体方法复核。
2. 在同一艘船的稳定航行和集中生成或移除窗口分别记录尝试、命中、原生回退与峰值耗时。只看启动成功无法判断运行时覆盖率。
3. 对照 LuaCs 更新间隔和物品采样状态。LuaCs 自行调度、活动物品过密、正在做逐物品分析时，调度命中可为零。分开核对队列、物品循环和寻路，避免把离线覆盖率折算为实服 TPS 或断线原因。
