# dev3 实体生成与移除

2026-12-20。以 [dev3 计划](RA-1.0.0-dev3-plan.md) 和 dev2 的 `97b81ab` 为起点。验证使用游戏 1.15.40.0 的真实 Windows 程序集和 .NET 8，进程内构造负载。未启动图形客户端。

## 已测到的变化

| 负载 | 基准中位 | 新路径中位 | 样本 |
| --- | ---: | ---: | --- |
| 已有连续 ID 1–1,300，再从偏移 1 分配并登记 8,000 个 ID | 232.918 ms | 0.554 ms | [同构建开关交叉，各 6 次](bench-data/ra-100-dev3/entity3-id.txt) |
| 1,024 深度队列，连续 2,048 次出队、查询缺失、入队、查询刚加入者 | 51.292 ms | 0.430 ms | [dev2 与 dev3 独立进程交叉，各 12 次](bench-data/ra-100-dev3/entity3-rotation.txt) |

第一项只包括原生 FindFreeId、Dictionary.Add 和顺序断言。关闭为带相同钩子的原生循环。第二项只包括队列操作及查重，复用预先构造的条目。使用 dev2 源码快照与仅叠加实体改动的隔离构建，未计时读档、实体初始化、Lua 或客户端收包。保留了 4.4042 ms 的离群值。两组负载特意持续触发重复查找，不能折算为 TPS、整步或 ProcessAll 提升。

## 为什么可以复用

- **IndexEntityIds** 控制 [EntityIdPrefix](../ReboundGuard/CSharp/Shared/EntityIdPrefix.cs)，与 AccelerateItemCreation 分开。原生搜索返回 r，说明从本次偏移到 r 之前的每个键都被占用。下一次偏移落在这段区间时，若仍是同一个标准字典，且只增不删，就能从 r 继续原生循环。r 自身仍实时检查，偏移更低时重扫。保留原生上限、满表异常及显式编号逻辑。
- .NET 8 的 Dictionary.Remove 和 Clear 不保证递增版本。这里同时比较 Count 与版本的非负增量。普通新增键两者同增，删除仅减少 Count，删后等量补回仍会失配。扩缩容额外的版本变化只会触发重扫。缓存只保留标量及一个字典弱引用，没有实体强引用。
- **IndexRemovalQueue** 沿用 [RemovalQueue](../ReboundGuard/CSharp/Shared/RemovalQueue.cs) 的原生入口与独立回退。在 .NET 8 的 Queue 上，版本增量减长度增量，等于出队次数的两倍再加 Clear 和换缓冲区带来的正增量。两种操作均将头部归零。仅当头指针向前移动或不动、移动量的两倍与上述差值相等、剩余长度可行时才复用未出队部分。头部回绕触发重建。长度低于 32 或高于 65,536 时交还原版。
- 每个对象身份哈希仅保存最后一个排队的槽号。该槽已出队时，按 FIFO，所有同哈希的更早条目也已出队。仍在队列内则核对槽内实体的引用，冲突或槽位复用时调用原生查询。索引不保存实体、回调或缓冲数组。过多过期项触发重建，卸载时可整体释放。
- 两条路径均要求主线程、游戏及方法指纹、.NET 8 和补丁所有者检查。基础假设与原有集合索引相同，依赖标准集合操作，不支持绕开集合 API 直接改写私有存储、并发写入或在两次观察之间让 32 位版本完整回绕。没有跨步推迟、批量重排、删减回调或更改网络事件编号。

## 拆分慢步

历史数据可恢复的 275 个严重慢步中，251 个以 ProcessAll 为主。物品构造、删除与容器赋值三项含子调用计时合计只相当于这些队列时间的约 4.07%。需重新采样才能确认主因。

服务端打开 DetailedProfiling 和 ProfileItemLifecycle。启动时检查 ItemLifecycle 的 qExclusive、qRegister、qCharacter。只有 qExclusive=True 才有分段。已有 queue、createIn 等仍为含子调用的时间。新增 q 字段彼此互斥，每项为调用数 / 毫秒 / 当前线程分配字节，gcDelta 仍是整步回收次数变化。

| 字段 | 覆盖范围 |
| --- | --- |
| qSelf、qDequeue | 队列循环剩余部分及出队。qSelf 次数按进入 ProcessAll 计 |
| qSpawn、qItem、qCharacter、qRegister | Spawn 剩余部分、物品构造、角色构造及 Entity 基类构造。基类构造含编号与登记 |
| qPending、qNetwork | 移除前的待发更新和创建生成或移除网络事件的调用 |
| qRemove、qOnRemoved | 实体 Remove 和移除后回调 |
| qOnSpawned、qEventMgr | 生成后回调及 EventManager.EntitySpawned |

回调重新进入队列时暂停外层分段，异常通过原生路径传播并关闭当前分段。嵌套 queue 本身仍重复计父子时间，不能再与 q 字段相加。构造器有外部补丁时相应细分可退回父段。Lua/C# 代码按所处调用点归属，尚不能据此指认具体 MOD。对比整服性能应保持计时配置一致。

## 物品构造中的 XML 属性

[dev2 大批量专服采样](bench-data/ra-100-dev3/D2Dense-paths.txt) 里，第 47 步的队列耗时 3,098.022 ms，8,458 次物品构造累计 3,000.552 ms、849,726,344 字节，整步 gcDelta 为 133。物品构造计时含子调用，不能与容器赋值、嵌套构造再相加。这一集中生成负载与历史长局所见的队列慢步分布明显不同。

检查双端程序集发现，许多组件属性的字符串、整数、浮点和布尔值读取共用一条 XML 名称查找路径。每次原生查找都创建闭包、谓词和属性枚举器。[ItemXmlLookup](../ReboundGuard/CSharp/Shared/ItemXmlLookup.cs) 从 E 版起需同时启用 AccelerateItemCreation 和独立开关 IndexItemAttributes，仅在主线程物品构造期间沿 XML 的 FirstAttribute 与 NextAttribute 实时遍历。按原顺序比较含命名空间的 XName.ToString，保留比较模式并返回首个匹配的实际属性引用。属性值没有缓存，组件、脚本、解析、默认值和 setter 仍照常执行。无效参数走原生错误路径。嵌套构造用线程深度跟踪，异常退出恢复作用域。入口、委托重载、闭包构造与匹配谓词分别校验指纹和补丁所有者，冲突可单独停用此项。

[服务端](bench-data/ra-100-dev3/Server-entity3.txt) 和 [客户端](bench-data/ra-100-dev3/Client-entity3.txt) 离线各核对 194 个案例，含大小写、命名空间、属性顺序、模拟 MOD 变更、空输入和无效比较模式。另验证嵌套构造、异常退出和后装补丁。相同的 4,096 次普通 XML 属性查找，半数命中，当前线程分配均由 655,456 字节降至 0。测试仅用合成 XML 替代构造器内的游戏内容，未计时。含命名空间的名称仍可能因 ToString 分配。Attempts 记录作用域内查询次数，Hits 记录快速完成次数，包含确认缺失，Matches 只计返回属性，Fallbacks 为交回原版的次数。实际覆盖度应以专服计数差值为准。

## 区分物品更新与射击生成

[16 端射击采样](bench-data/ra-100-dev3/Profile3Crew-paths.txt) 的 461 步窗口中，MapEntity.UpdateAll 平均 12.537 ms，线程分配合计 154.839 MiB。[同一窗口的计数](bench-data/ra-100-dev3/Profile3Crew.csv) 有 1,191 次 ID 查询和 175,408 次 XML 快查。这里的 MapEntity.UpdateAll 包含舱室、结构、缺口、电力、物品更新和队列处理。每秒 155 发的[探针](../tools/bench/rgstress/CSharp/Shared/Stress.cs) 还在生成回调里发射弹体，到达 400 枚上限后筛选存活列表并安排移除。不能把整段耗时或分配全部计入静置物品。

1.15.40.0 的 Item.Update 在 IsActive 为假时直接退出。刚体仍启用时，静止不等于停用，组件更新、位置同步间隔和水中状态仍可能变化。ApplyStatusEffects 的常见空路径查询布尔数组并使用值类型枚举器。Item.UpdateTransform 中的 ContainedItems 确实分配迭代器，但双端 IL_021a 到 IL_0221 仅在 Submarine 引用变化时进入这一段。没有为此加入全局 getter 补丁或跳过模拟。

开启 DetailedProfiling 与 ProfileItemLifecycle 后，检查启动日志的 itemLoop=True。探针只观察三个方法边界，不逐件插入计时，记录调用数、线程耗时和线程分配字节。

- itemLoop 从 Item.UpdatePendingConditionUpdates 结束到本服 EntitySpawner.Update(true) 进入。覆盖实际的物品更新循环及边界间的插件开销，排除本次常规队列处理。
- itemToExit 从相同起点计到 MapEntity.UpdateAll 退出，用于没有调用生成器的情况，例如 LuaCs 仅更新优先物品的一步。该值包含余下的退出钩子，单独报告。
- itemUnpaired 只计边界重复、起点缺失或异常退出的次数，不归算耗时。三个字段均在 map 时间范围附近，不能与 map 直接相加。统计平均值时分别按各字段调用数计算。

[离线验证](bench-data/ra-100-dev3/Server-entity3.txt) 使用实际 MapEntity.UpdateAll、ItemDispatch 和 LuaCs 的 MapEntity_UpdateAll_Pre，涵盖原生放行、优先级完整步及部分步、外部补丁跳过、重复边界与关闭采样。空队列的 qSelf 与 queue 共用起止时间戳，减少两次读时钟造成的偏差。

## 复测

[entity3check](../tools/entity3check) 使用与 dev2check 相同的 GameDir、PubDir、Role 构建属性。运行参数依次为编译检查生成的模组 DLL、游戏目录、对应端 LuaCs 依赖目录。默认不计时。设置 RA_ENTITY_TIMING=1 可复测，另设 RA_REMOVAL_ONLY=1 可以使用旧版程序集单独比较移除。ID 测试按关开开关顺序运行 4 轮，第一轮预热。移除测量设置 DOTNET_TieredCompilation=0，独立进程按 dev2、dev3、dev3、dev2 顺序，各 2 次预热后保留 6 次。

双端各完成 20,007 次 ID 原生对照，17,216 次命中，跳过 9,454,357 次重复键检查。涵盖首个空位、删后同数补入、清空重填、偏移、扩容、缩容、上界、满表异常及迟到补丁。双端各完成 18,006 次移除查重对照，包含改写 Equals 和 GetHashCode 的实体及实际身份哈希碰撞。服务端另外对照真实 ProcessAll，覆盖生成、空生成、递归入队、回调重入、原生删除、移除回调、异常传播及分段次数。该测试中没有实际网络连接，已验证进入创建事件的调用点，线上发送顺序仍需专服记录。
