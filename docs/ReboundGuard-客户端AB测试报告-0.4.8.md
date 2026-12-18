# 深渊不卡 0.4.8 客户端 A/B 测试报告（玩家电脑实测）

## 测试条件
- 玩家自己的 Windows 笔记本（16 线程），正版 Steam 版 Barotrauma 1.15.33.2，LuaCs + 深渊不卡 0.4.8。
- 用 `tools/bench/client_ab.ps1` 全自动测试：本机启动专用服务器，客户端用 `-connect` 自动连接，开局后让玩家角色无敌，刷 30 只画皮。稳定 30 秒后测 180 秒。按 原版、优化、优化、原版 交替各 2 轮。
- 开启 `DetailedProfiling=true`（两组都开）。原始数据在 `docs/bench-data/client-ab-0.4.8/`，路径已脱敏。

## 客户端
| 指标 | 原版 | 深渊不卡 |
| --- | --- | --- |
| 平均帧率 | 222 fps（221~224） | 218 fps（215~220） |
| 帧间隔 P99 | 12.3 ms | 12.4 ms |
| 超过 50 ms 的卡顿帧 | 0 | 0 |
| 游戏逻辑每帧（`avg_update_ms`） | 5.33 ms | 5.34 ms |
| 内存分配 | 75.3 MB/s | 59.7 MB/s（−21%） |
| GC 暂停（每 10 秒） | 62.8 ms | 51.0 ms（−19%） |

帧率差 2%，和两轮之间的波动差不多。深渊不卡这组，几乎所有子系统（包括没有改动过的声音、前景绘制）都慢了 5%~15%，而两轮原版之间本身就差 4.6%。所以判断为测量噪声（笔记本的温度和睿频会波动），但不能完全排除。

## 本机服务端
| 指标 | 原版 | 深渊不卡 |
| --- | --- | --- |
| 服务端每 tick | 6.73 ms | 6.51 ms（−3%） |
| 最慢一帧 | 14.1 ms | 12.5 ms |
| 内存分配 | 41.1 MB/s | 20.9 MB/s（−49%） |
| GC 暂停（每 10 秒） | 60.6 ms | 32.2 ms（−47%） |

## 客户端每帧时间分布（`DetailedProfiling`）
| 子系统 | 每秒耗时 | 每秒分配 |
| --- | --- | --- |
| `GameScreen.DrawMap`（地图绘制，包含下面几项） | 约 360 ms | 35 MB |
| `MapEntity.UpdateAll` | 约 165 ms | 原版 30 MB，深渊不卡 9.5 MB |
| `LightManager.RenderLightMap` | 约 140 ms | 15.5 MB |
| `Submarine.DrawBack` | 72 ms | 0.6 MB |
| 物理 `World.Step` | 约 65 ms | — |
| 界面、角色、布娃娃、电力、视线遮挡 | 各 15~27 ms | 每项都很小 |
| 粒子、声音 | 都不到 5 ms | — |

**客户端的瓶颈在渲染（地图绘制和光照）。** 深渊不卡目前不改动渲染；客户端分配下降，来自物品更新那一侧已有的优化。

## 渲染分配的静态排查（云端）
用 IL 扫描列出渲染路径上的分配点：
- `Limb.Draw`：每次绘制带染色遮罩（TintMask）的肢体，都要对 3 个 float 装箱，外加 `FirstOrDefault` 产生的枚举器，合计约 100~150 字节。原版只有人类的 15 个肢体都带染色遮罩，画皮没有。本次测试只有 5 个人类，所以估计只占约 2~3 MB/s。人类玩家很多时这部分会更明显。
- `LightManager.UpdateHighlights`：两次 `SelectMany` 加 `Any` 和委托。
- `GameScreen.DrawMap`：闭包、3 个谓词委托、一个 `Stopwatch`。每帧只有一次，量很小。
- `LightManager.RenderLightMap`、`LightSource.DrawLightVolume`：列表都是复用的，没有发现明显的每帧分配。

静态排查找不到能对上 35 MB/s 的单一来源，所以**不按猜测去改**。0.4.9 加上了更细的统计（`ProfileClientDraws`），测试工具包也加了 `-Diagnostic` 采样（30 秒客户端分配采样，记录对象类型和调用栈），等下一次实测数据出来再定点优化。

## 0.4.9 的物理小改动
客户端每 10 秒约 3.5 万次物理岛求解全部低于并行门槛。现在约束数量不够时，`ContactSolver.Reset` 的补丁直接返回，不再查计划表。会用到计划表的求解，之前一定有一次约束数量达到门槛的 Reset 并把它标记为需要重建，所以结果不变。估计节省不到帧时间的 0.1%。

## 0.4.10：肢体穿戴物遍历复用（云端分析的结果）
从 `GameScreen.DrawMap` 和 `LightManager.RenderLightMap` 出发，用 Cecil 沿调用图往下扫 5 层（含虚方法重写，共 1,971 个方法），找到量级能对上的来源：`Limb.ActiveWearingItems => WearingItems.Where(static w => w.IsActive)`。它每读一次就新建一个 LINQ 迭代器。`Limb.Draw` 读 4 次，`ShouldHideLimb` 读 1 次（每个肢体可能调用两遍），`DrawWearable` 每画一件穿戴物再读 1 次。所以每个肢体每次绘制要新建 5~6 个迭代器，没有穿戴物的画皮也一样。以 30 只画皮、每只约 15 个肢体、每帧绘制 1~3 遍、220 fps 估算，约每秒几十 MB，和实测 `DrawMap` + `RenderLightMap` 合计约 50 MB/s 的量级吻合。

- 做法：只把这三个方法里读这个属性的调用，换成按肢体缓存的惰性视图。遍历时才读取 `IsActive`，用的是 `List<T>.Enumerator`（列表被修改时同样抛异常），并且在第一次 `MoveNext` 时才开始，这些都和原版的 `Where` 迭代器一致。枚举器放在池里复用，嵌套遍历会拿到不同的实例。
- 校验：属性本身做指纹校验（Windows 和 Linux 客户端相同）；调用方做形状校验（Draw 4 处、ShouldHideLimb 1 处、DrawWearable 1 处）。在 Linux 版客户端程序集上实际打补丁并编译通过。Windows 版因为依赖 SharpDX，在 Linux 上无法加载，改用 Cecil 直接核对调用次数。
- 随机对拍：在真实的 `Limb` 和 `WearableSprite` 对象上，和原版属性比较完整遍历、嵌套遍历、中途退出、遍历中切换 `IsActive`、遍历中修改列表这些情况，**54,924 组，0 次不一致**。
- 实际收益要在玩家电脑上用 `client_ab.ps1` 测量。

其他候选（没有做）：`Ragdoll.Draw` 末尾的 `LimbJoints.ForEach(j => j.Draw(spriteBatch))`，每个角色每次绘制约 3 个小对象，估计 2~5 MB/s，等分配采样数据出来再决定。`Item.Draw` 里的 LINQ 只在物品拿在手上时执行；`GetSpriteColor` 的枚举只针对少数物品；`UpdateHighlights` 和 `DrawMap` 本身每帧只有一次。这几处都不是主要来源。

另外，Linux 客户端的“开局升级检查加速”之前没有指纹，一直走原版代码。0.4.10 补上了，和 Windows 客户端相比只有局部变量编号不同。
