# 0.5.11 接手审查与离线故障注入

2026-12-17。基线为本机 RA `v11540-rc-0511-1`。下面将旧日志、已安装文件、离线故障注入分开记录。未改玩家的配置或第三方 MOD，未在本次审查中启动游戏。

## 三项复现

### A2 启动失败后的下一次加载

在隔离进程中用真实 HarmonyX 拦截 `ConstraintSolverResearch.Install`，确认已挂载补丁且已注册 rg 命令，再注入异常。0.5.11 退掉了主 Harmony owner 的补丁，日志线程也已回收，但 `ReboundGuard.ActiveInstance` 和命令仍在。随后对失败对象调用 `OnLoadCompleted` 仍进了一次 `BodyMaintenance.RefreshSafety`，新实例会被残留标记拦下。

候选在安装前一次性认领实例，把 Harmony 构造放入受保护范围。启动失败与卸载走同一套清理，结束后才释放标记。失败、重复、未初始化对象的迟到回调不能再卸载接替实例。离线注入后标记、命令、日志线程、目标补丁均已清空，失败对象的后续回调计数为 0。再给清理中的 `BodyMaintenance.Reset` 注入异常，其余清理仍完成。下一实例实际挂载 34 个目标，重复通知后保留，卸载两次后目标为 0。

覆盖的是顶层失败和后续实例生命周期。尚未逐个验证各模块多次 Patch 中途失败时的局部回滚，也未模拟游戏内热加载与并发卸载。局部 `TryInstall` 捕获异常并不证明已移除同模块的前一个补丁。

### 角色与地图实体计时漏算

LuaCs 1.0.125 实装服务端 IL 中，`UpdatePriorityService` 在 `Character.UpdateAll` 和 `MapEntity.UpdateAll` 上注册普通优先级前缀。该前缀可以自行执行更新并跳过原方法。以角色为例，即便间隔为 1，优先列表非空也会进入替代路径。如果 RA 计时晚于此工作，两项诊断会显示正常调用数却漏掉部分成本。

在两处真实专服方法上，用与该服务同名的 Harmony owner 安装**合成**替代前缀，并加入另一个普通优先级前缀检查相对顺序。每种顺序每处调用 4 次，每次分配 65,536 字节并跳过原方法。以下是替代前缀先装时的线程分配字节。264 KB 左右的读数还包括少量计时及框架开销。

| 方案 | SubsystemProfiler | OutpostDiagnostics | 调用数 | 两个外部前缀顺序 |
|---|---:|---:|---|---|
| 0.5.11 | 384 | 768 | 正确 | 保持 |
| 指定 before owner，舍弃 | 262,624 | 263,008 | 正确 | 改变 |
| 仅两个 UpdateAll 的计时前缀用 Priority.First | 262,624 | 263,008 | 正确 | 保持 |

计时器先装时三组均捕获了全部载荷。字节作为确定性探针，验证的是计时起点和补丁顺序。未执行实际 PF 或 LuaCs 替代逻辑，不能推算旧服漏测量或整机加速。新口径会包括普通优先级前缀内的工作，嵌套耗时和分配不可相加。更高优先级或显式依赖排序的插件仍须独立检查。

### 活动刚体同长替换

0.5.11 `ActiveBodyIndex.Sync` 对未知 body 只核对数量。在真实专服程序集的隔离进程中，用未初始化刚体作引用标记，强转公开的 IReadOnlyList 并将 [A,B] 同长改为 [C,B]。分开测试 Add(C) 与 Remove(C)，前者实际出现两个 C，后者仍有一个 C。真实双端字段为 private static readonly List，普通只读访问不会触发此情形。尚无涉事 MOD 这样写入或导致骨骼异常的证据。

候选在安装补丁前绑定 List 的版本字段。按列表引用、版本及已有槽位检查失效，自行增删后记住新版本，重复或空元素时沿用 List 操作。关闭索引会丢弃旧映射。两个复现用例的 C 计数分别恢复为 1、0。预热后 5,120 次自身操作无重建。固定种子 511 的 10,000 步差分包含 2,000 次外部槽位写入、189 次清空重填、589 次关闭，以及 4,438 步包含重复或空对象的输入，类别可重叠。逐步比对对象身份及出现次数，未发现差异。沿用已有交换删除，未验证迭代顺序等价或物理行为。直接改底层数组且绕过 List 版本计数不在覆盖范围内。

## 本机兼容性与玩家反馈

- **A6 版本识别**。本机 1.15.40.0 对应的 LuaCs 工坊包 2559634234 清单为 1.0.125。Windows 客户端和服务端插件 SHA-256 分别为 `0326BCE0FE591D8747F216DF040AB31C95DE6D40C549A3C87CB4AB71577CD30D`、`D1F9F07E0F71EAECE0B8CFF62F810F73B118C25CF482260857C7832740CFDE90`。游戏根目录的旧 `luacsversion.txt` 标 1.0.107，另有 1.13.5.0 的旧 Publicized 专服 DLL。两者都不能代表当前已载入插件，也不应据此放宽指纹。用户另附大服长局为 1.15.38.1 / LuaCs 1.0.124，须单独分析。
- **A7 TSM**。本机工坊 1.1.341 和 LocalMods 1.1.340 的 `accessoriesbuff.lua` 均已迁移到 C#，文件 SHA-256 为 `E2F12584AC9713B5CA2986EC5144F9A804B44F48CABF161223A7574DB3BF4D5E`，不符合 RA 可选脚本接受的 DDA599… 哈希。1.1.341 的 `WeaponAttachments.cs` 自己挂载 `GetAimWobble` 和 `CalculateMovementPenalty`。RA 的配置为 true 仍需要桥接显式注册。未见按包名直接置零的证据，不应为新文件增加旧规则白名单。旧桥接残留和后加载补丁仍需另查。
- **A9 与 PF**。本机 Performance Fix 1.0.15 通过 LuaCs 设置优先级和间隔。磁盘配置的角色间隔双端均为 1、优先角色含 Human、地图实体间隔客户端 4 / 服务端 2。它们不代表大服运行值。检查该版 Lua 未见直接挂到 RA 的布娃娃投影或碰撞体去重方法。不能排除间接影响。RA 默认 `ApplyExperimentalCorrection=true` 是本地角色同舱室等限制下的目标投影，改变客户端修正目标，服务端权威保留。双端 `PhysicsBody.Update` 的 IL 涉及显示位移、旋转平滑及抑制计数，独立于该投影。

同机 2026-12-16 15:13 UTC 前后的旧 0.5.11 双端日志各有 9 个约 10 秒的窗口。客户端投影开关为开，实际大修正与调整均为 0。双端原生 TSM 桥接、并行约束准备和并行求解均无执行计数。碰撞体去重客户端 86,021 次、服务端 86,189 次。服务端 unique 查询 2,813 次，pending 查询 3,307 次、候选 23,750 次、重复 494 次。旧版直接求秩只放行 1.15.38.1，故本次 rank_enabled=False。历史选择 starts 末值为 0、copies 末值为 312。以上是既有片段，不能证明中途追赶、骨骼问题或特定混装组合已通过。

下一步用同存档同负载做 LuaCs、RA、PF、RA+PF 四组，固定两端配置和加载顺序，记录实际 Harmony owner。出现异常时同步标记本地、旁观者和服务端，按同一角色比对碰撞体、肢体与关节物理位置、绘制偏移和投影计数。先分辨物理、网络与渲染，再分别消融投影和碰撞体去重。

## 复测

Windows，.NET SDK 8.0.426，专服 1.15.40.0，LuaCs 1.0.125，HarmonyX 2.16.0.0。使用当前版真实 DLL 做运行依赖。设置 `$game` 为游戏副本根、`$lua` 为 LuaCs Windows/Server 目录、`$mod` 为 compilecheck 生成的 SERVER DLL 绝对路径，分别在全新进程运行。

```powershell
foreach ($name in 'lifecycletest','profilertest','activebodytest') {
    dotnet build "tools/$name" -c Release "-p:GameDir=$game"
    if ($LASTEXITCODE) { throw "build failed: $name" }
    dotnet "tools/$name/bin/Release/net8.0/$name.dll" $mod $game $lua
    if ($LASTEXITCODE) { throw "test failed: $name" }
}
```

原始断言输出为 `orig.txt`、`candidate.txt`、`profiler-{orig,timing,priority}.txt` 和 `activebody-{orig,active}.txt`。timing 表示已舍弃的 before 试验。
