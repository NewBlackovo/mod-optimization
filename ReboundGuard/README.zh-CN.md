# 深潜稳帧 | Rebound Guard 0.4.2

适用于 Barotrauma 1.15.30 及以上版本（已实测 1.15.33.2）和 LuaCsForBarotrauma 插件版（已实测 1.0.121）。客户端和服务端都要加载。

## 安装
1. 订阅 LuaCsForBarotrauma（工坊 2559634234），在 LuaCs 设置里允许 C#。
2. 启用本模组，排在 LuaCs 下面；停用任何旧版 Rebound Guard，然后完整重启游戏。
3. 服务器也要同时安装 LuaCs 和本模组。只装在客户端上，不会让服务器生效。
4. 按 F3 打开控制台，应能看到 `[ReboundGuard] loaded; version=0.4.2`，以及各项功能“installed / not installed”的原因。

## 它做了什么（全部行为等价，不降低任何频率或精度）
- LuaCs 事件管线：读锁零分配；没有订阅者时跳过信号、状态效果、Update、缝隙、病症事件的查询；判空不加锁。有订阅者的 Lua 回调照常触发。
- 附近物品标签索引（包括同时以角色和物品为目标的混合查询）、跳过无效的容器附近搜索。
- 服务端位置队列成员索引、O(1) 活动刚体表、零分配的 `Powered.Voltage`、接触约束初始化并行。
- 修复：1.15 原版角色碰撞体每 tick 更新两次的问题（它会让位置修正更突兀）、LuaCs 加载器的计数泄漏。

实测（原版专用服务端 1.15.33.2 + LuaCs + T.S.M MISSIONS，同种子 A/B）：托管内存分配 -70%，GC 暂停 -61%，最大卡顿尖峰 -41%，原版每局两次 300~800 ms 的 GC 大停顿减为一次。这是在空闲潜艇场景测得的，不代表整局 FPS 一定提升这么多。

## 安全回退
每项功能在启用前都会校验目标方法的 IL 指纹，并检查是否有其他模组的补丁。遇到未知版本或冲突时，只关闭那一项，回到原版逻辑，原因会写进 F3 和报告里。目前客户端侧有部分功能等待指纹审计，会自动保持原版逻辑。

## 设置和对照
在游戏根目录新建 `ReboundGuardSettings.txt`，每行写一项：
```
profile=baseline          # 一键关闭全部优化和修复，用于 A/B 对照
UseNearbyItemIndex=false  # 单项开关，名称见 CSharp/Shared/Settings.cs
DetailedProfiling=true    # 打开子系统计时（自身约有 6% 开销）
```
改完后完整重启。

## 报告
报告写在对应进程目录下的 `ReboundGuardReports`：`*.log` 是文字报告，`*_metrics.csv` 每 10 秒一行性能指标，只保存在本地，不会自动上传。`Collect-Reports.ps1 -GameDir '你的游戏目录'` 可以把近期的报告打包成 ZIP，公开前请检查里面有没有本地路径之类的个人信息。

## 可选项
`Optional` 目录里是 Mudraptor 和 TSM 部分规则的原生移植，需要手动执行，普通使用不需要。

源码随包提供，不包含任何游戏 DLL。源码、进展和测试数据：https://github.com/NewBlackovo/mod-optimization
