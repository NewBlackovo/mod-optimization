using System;
using System.Collections.Generic;
using System.Globalization;
using System.Reflection;
using Barotrauma;

namespace ReboundGuard
{
    // Human-readable status (Chinese with common English terms) shared by the client window
    // and the "rg" console command. Numbers come from the last 10 s metrics window and from
    // totals since this process started; nothing here is estimated.
    internal static partial class StatusReport
    {
        internal enum Kind { Title, Header, Good, Off, Text, Note }
        internal readonly struct Line
        {
            internal readonly string Text; internal readonly Kind Kind;
            internal Line(string text, Kind kind) { Text = text; Kind = kind; }
        }

        private sealed class Feature
        {
            internal string Name, Hint, Type, Field, Setting, Role;
            internal bool Tradeoff; // not equivalent: trades a visual detail for frame rate
            internal bool Display;  // not an optimization (console/display option): only on the switch page
            internal Feature(string name, string hint, string type, string field, string setting, string role, bool tradeoff = false, bool display = false)
            { Name = name; Hint = hint; Type = type; Field = field; Setting = setting; Role = role; Tradeoff = tradeoff; Display = display; }
        }

        // role: both / server / client. Type+field: the static install flag of that feature.
        private static readonly Feature[] Features =
        {
            new Feature("Lua 事件快速通道", "没人订阅的信号/状态效果事件直接跳过，读锁零分配", "LuaEventFastPath", "installed", nameof(Settings.OptimizeLuaEvents), "both"),
            new Feature("Lua 桥接优化", "Lua Hook 空阶段直接返回，少一次包装调用", "LuaBridgeOptimizer", "Installed", nameof(Settings.OptimizeLuaBridge), "both"),
            new Feature("附近物品标签索引", "效果找“附近的某类物品”时只查同标签物品", "NearbyItemIndex", "installed", nameof(Settings.UseNearbyItemIndex), "both"),
            new Feature("容器无效搜索跳过", "容器里本 tick 不会触发的效果，不再重建目标表、不再全图找附近目标", "ContainerEffectFastPath", "installed", nameof(Settings.SkipIrrelevantContainerSearches), "both"),
            new Feature("角色碰撞体双更新修复", "修复 1.15 原版每帧更新两次导致的修正更“跳”", "ColliderUpdateFix", "installed", nameof(Settings.FixDoubleColliderUpdate), "both"),
            new Feature("活动刚体表 O(1)", "刚体启用/禁用不再整表扫描", "ActiveBodyIndex", "installed", nameof(Settings.IndexActiveBodyList), "both"),
            new Feature("电压读取零分配", "Powered.Voltage 去掉 LINQ，结果完全相同", "VoltageFastPath", "installed", nameof(Settings.AllocationFreeVoltage), "both"),
            new Feature("接触约束并行准备", "大规模碰撞时把约束初始化分给多核", "ParallelConstraintPreparation", "installed", nameof(Settings.ParallelConstraintPreparation), "both"),
            new Feature("速度约束有序并行求解", "大物理岛按依赖分批并行，顺序与原版一致", "ConstraintSolverResearch", "installed", nameof(Settings.ParallelConstraintSolver), "both"),
            new Feature("LuaCs 加载器计数修复", "修复插件加载器的计数泄漏", "LoadingLifecyclePatch", "Installed", nameof(Settings.FixReferenceEnumerationLifetime), "both"),
            new Feature("位置同步队列索引", "服务器给每个玩家排队发位置时不再线性查重", "NetworkQueuePatch", "Installed", nameof(Settings.OptimizePositionQueue), "server"),
            new Feature("物品生成同步顺序修复", "人物装备读档和生成队列中的物品先登记生成事件，再提交初始化状态事件", "ItemSpawnEventOrder", "Installed", nameof(Settings.FixItemSpawnEventOrder), "server"),
            new Feature("实体事件去重索引", "服务器每产生一个网络事件，不再和本局所有历史事件逐个比对（长局、多射弹/刷物品时越来越慢）", "EntityEventIndex", "Installed", nameof(Settings.IndexUniqueEntityEvents), "server"),
            new Feature("待发事件索引", "服务器每产生一个网络事件，原版都要把最近十几秒的全部待发事件扫两遍（清理+查重）；射弹/弹幕暴增时事件成千上万，变成平方级卡顿。现在清理每帧最多做一次、查重只看同一实体", "PendingEventIndex", "Installed", nameof(Settings.IndexPendingEntityEvents), "server"),
            new Feature("开局升级检查加速", "战役开局时的潜艇升级检查按物品种类复用结果（原版按每件物品逐一重算），大存档开局快几秒", "UpgradeSanityFastPath", "Installed", nameof(Settings.FastUpgradeSanityCheck), "both"),
            new Feature("可清理物品索引", "物品放入/取出容器时不再线性扫描全图可清理物品表，大存档加载更快", "CleanableItemIndex", "Installed", nameof(Settings.IndexCleanableItems), "both"),
            new Feature("站点物资放置加速", "开局自动放置物资时，容器分类由“物品种类的平方次”比较改为一次汇总查表，结果与随机数使用完全相同", "AutoItemPlacerFastPath", "Installed", nameof(Settings.FastAutoItemPlacerClassification), "server"),
            new Feature("物理关节计时器跳过", "物理引擎每个关节每次迭代都启停一次调试计时器，结果没有任何地方读取；去掉后物理计算完全不变", "IslandTimerFix", "Installed", nameof(Settings.SkipUnreadPhysicsTimers), "both"),
            new Feature("网络枚举范围缓存", "网络包每写一个枚举字段，原版都要用反射重新算一遍枚举取值范围；改为按类型缓存，写出的字节完全相同", "EnumRangeCache", "Installed", nameof(Settings.CacheEnumRanges), "both"),
            new Feature("肢体穿戴物遍历复用", "绘制角色肢体时，不再每次新建 LINQ 迭代器来筛选“生效中的穿戴物”（每个肢体每次绘制 5~6 个）；筛选方式和顺序与原版相同", "LimbWearablesFastPath", "Installed", nameof(Settings.PoolLimbWearableViews), "client"),
            new Feature("位置同步间隔捷径", "服务器给每个玩家筛选要同步位置的物品时，静止且还没到发送间隔的物品不再逐个计算到玩家的距离（结果必然是跳过）；物品多、人多时省得最多", "PositionIntervalShortcut", "Installed", nameof(Settings.ShortcutPositionIntervals), "server"),
            new Feature("属性事件列表缓存", "物品属性变化事件每次发给玩家（包括网络差时的重发）不再重建整件物品的可编辑属性列表；列表内容与原版逐项相同", "PropertyListCache", "Installed", nameof(Settings.CachePropertyChangeLists), "both"),
            new Feature("输入积压监控", "统计服务器丢弃了多少玩家输入（只观测）", "InputBacklogMonitor", "Installed", null, "server"),
            new Feature("怪物 AI 目标优先级零分配", "怪物每次评估目标时，按同样的规则挑优先级最高的目标，不再新建 LINQ 迭代器和闭包；怪物多（如登陆舱士兵）时省得最多", "AiTargetPriorityFastPath", "Installed", nameof(Settings.FastAiTargetPriority), "both"),
            new Feature("渲染零分配", "视线阴影每帧不再复制顶点数组、角色关节绘制不再新建委托、肢体染色参数不再反复装箱；画面与原版完全相同，只是少产生垃圾、少 GC", "RenderAllocationFixes", "Installed", nameof(Settings.ReduceRenderAllocations), "client"),
            new Feature("飞行射弹不出拖尾粒子", "飞行中的子弹/弹幕不再喷拖尾、光晕粒子（问君炮塔弹每发每秒 50~300 个，东方 65 种弹幕带拖尾）；命中、爆炸等其他粒子照常", "FpsTradeoffs", "Installed", nameof(Settings.SkipProjectileTrailParticles), "client", tradeoff: true),
            new Feature("飞行射弹光源不投阴影", "照明弹、发光弹幕飞行时的光源不计算阴影（光照仍在），把阴影光源名额留给潜艇自己的灯；落地/停止后恢复原样", "FpsTradeoffs", "Installed", nameof(Settings.ProjectileLightsNoShadows), "client", tradeoff: true),
            new Feature("F3 显示详细日志", "每 10 秒的统计报告和每个功能的安装信息也显示在 F3 控制台（默认只写进 ReboundGuardReports 日志文件，F3 只显示加载、出错和开关变化）", "Plugin", "ConsoleAvailable", nameof(Settings.ConsoleVerbose), "both", display: true),
            new Feature("回弹投影修正", "本地角色被服务器拉回时保留之后的移动，减轻回弹", "Plugin", "ClientPatchInstalled", nameof(Settings.ApplyExperimentalCorrection), "client"),
            new Feature("自适应范围查询", "依赖附近物品标签索引。多标签按物品顺序去重，低频或高命中时走原版查询", "NearbyItemIndex", "installed", nameof(Settings.AdaptiveNearbyQueries), "both"),
            // Append to preserve the existing numeric rg set shortcuts.
            new Feature("结构绘制批次", "复用未受损结构的贴图切片，按实时深度更新破损层排序", "MapGeometry", "Installed", nameof(Settings.CacheMapGeometry), "client"),
            new Feature("动态光照与视线", "只更新新增遮挡线段，视点与遮挡边界未变时复用阴影顶点", "LightGeometry", "Installed", nameof(Settings.CacheLightGeometry), "client"),
            new Feature("物品目标条件", "状态效果和 AI 共用标签查询，动态标签变化时重新匹配", "TargetPlans", "Installed", nameof(Settings.ShareTargetPlans), "both"),
            new Feature("供电组件遍历", "直接使用游戏维护的供电组件表，保留实时电网和回调顺序", "PowerDispatch", "Installed", nameof(Settings.IndexPowerDispatch), "both"),
            new Feature("独立刚体 SIMD", "四个无接触且无关节的动态刚体一起计算，碰撞和关节继续由原生求解", "FreeIslandBatch", "Installed", nameof(Settings.BatchFreeIslands), "both"),
            new Feature("船员共享查询", "同艇共用物品和舱室等候选，各船员分别判断权限和优先级", "CrewCandidates", "Installed", nameof(Settings.ShareCrewCandidates), "both"),
            new Feature("活动物品调度", "逐件检查实时状态，只省去原版会直接返回的调用", "ItemDispatch", "Installed", nameof(Settings.ScheduleActiveItems), "both"),
            new Feature("移除队列索引", "大批物品入队时复用查重结果，保持原生出队顺序", "RemovalQueue", "Installed", nameof(Settings.IndexRemovalQueue), "both"),
            new Feature("绘制顺序复用", "绘制批次的全部排序键一致时复用原版排列", "BatchOrder", "Installed", nameof(Settings.ReuseBatchOrder), "client"),
            new Feature("阴影光源筛选", "一次移除超出原有画质上限的投影光源，保留顺序", "ShadowLights", "Installed", nameof(Settings.CompactShadowLights), "client"),
            new Feature("物品生成", "索引原生组件类型并直接检查序列化标记，保留构造及属性写入", "ItemCreation", "Installed", nameof(Settings.AccelerateItemCreation), "both"),
            new Feature("实体编号", "复用已验证的连续占用区间，保持首个可用编号", "EntityIdPrefix", "Installed", nameof(Settings.IndexEntityIds), "both"),
            new Feature("寻路候选", "维持原生代价和同分顺序", "PathFrontier", "Installed", nameof(Settings.IndexPathFrontier), "both"),
            new Feature("构造属性读取", "物品生成时按当前 XML 顺序查找属性，依赖物品生成优化", "ItemXmlLookup", "Installed", nameof(Settings.IndexItemAttributes), "both"),
        };

        internal static List<Line> Build()
        {
            var lines = new List<Line>();
            void Add(string text, Kind kind = Kind.Text) => lines.Add(new Line(text, kind));
            bool server = GameVersions.IsServer;

            Add("Runtime Accelerator 深渊不卡 " + Plugin.ModVersion + " · " + Plugin.BuildLabel, Kind.Title);
            Add("游戏 " + GameVersions.Current + " · " + (server ? "服务端 Server" : "客户端 Client") +
                " · 配置 profile: " + (SettingsOverrides.Profile == "baseline" ? "baseline（全部优化已关闭，对照用）" : "optimized") +
                " · 已运行 " + Duration(MetricsCsv.Uptime), Kind.Note);

            Dictionary<string, double> last; Dictionary<string, double> totals;
            lock (MetricsCsv.LastWindow)
            {
                last = new Dictionary<string, double>(MetricsCsv.LastWindow);
                totals = new Dictionary<string, double>(MetricsCsv.Totals);
            }

            string frames = null;
            ReadFrameRate(ref frames);
            if (frames != null) Add(frames, Kind.Good);
            Add("模拟性能（最近 10 秒）", Kind.Header);
            Add(Settings.FullDiagnostics ? "诊断模式：完整" : Settings.Diagnostics ? "诊断模式：轻量" : "诊断已关闭", Kind.Note);
            if (last.Count == 0)
            {
                Add("暂无模拟统计。联机每 10 秒汇总，单人需启用 DetailedProfiling。", Kind.Note);
            }
            else
            {
                Add($"每秒更新 {N(last, "updates_per_s", "0.0")} 次 (updates/s) · 模拟速度 {N(last, "sim_per_wall", "0.00")}x");
                Add($"每 tick 耗时：平均 {N(last, "avg_update_ms")} ms · 中位 P50 {N(last, "p50_update_ms")} ms · P95 {N(last, "p95_update_ms")} ms · P99 {N(last, "p99_update_ms")} ms · 最慢 {N(last, "max_update_ms")} ms");
                if (last.ContainsKey("avg_net_ms"))
                    Add($"网络收发（服务端 GameServer.Update，不含在上面的 tick 里）：平均 {N(last, "avg_net_ms")} ms · P99 {N(last, "p99_net_ms")} ms · 最慢 {N(last, "max_net_ms")} ms · 每秒合计 {N(last, "net_ms_per_s", "0")} ms");
                Add($"内存分配 {N(last, "alloc_mb_per_s")} MB/s · GC 次数 Gen0/1/2 = {N(last, "gc_gen0", "0")}/{N(last, "gc_gen1", "0")}/{N(last, "gc_gen2", "0")} · GC 暂停 {N(last, "gc_pause_ms", "0")} ms · 进程内存 {N(last, "working_set_mb", "0")} MB");
                Add($"场景规模：物品 {N(last, "items", "0")} · 角色 {N(last, "characters", "0")} · 舱室 {N(last, "hulls", "0")} · 缝隙 {N(last, "gaps", "0")} · 物理刚体 {N(last, "physics_bodies", "0")}");
                if (!server && last.ContainsKey("correction_local_targets"))
                    Add($"本地位置校正目标 {N(last, "correction_local_targets", "0")} 次 · 调整 {N(last, "correction_adjusted", "0")} 次 · 最大目标跳跃 {N(last, "correction_local_max_target_sim")} 模拟单位（未测屏幕实际位移）");
                if (MetricsCsv.Windows > 0) Add($"已统计 {MetricsCsv.Windows} 个窗口，最近一次在 {Ago(MetricsCsv.LastWindowUtc)} 前。", Kind.Note);
            }

            Add(Settings.GcPacingMegabytes > 0
                ? $"GC 节奏回收：阈值 {Settings.GcPacingMegabytes} MiB · 已执行 {GcPacing.Paced} 次 · 平均暂停 {GcPacing.AverageMs:F1} ms"
                : "GC 节奏回收：关闭（沿用 .NET 的自动回收策略）", Kind.Note);
            if (ProjectEpCompat.Summary() is string pep) Add(pep, Kind.Note);
            if (Settings.OutpostDiagnostics && OutpostDiagnostics.Summary is string outpost) Add(outpost, Kind.Note);
            if (Settings.CaptureProfiler)
            {
                Add(CaptureProfiler.Status, Kind.Note);
                if (CaptureProfiler.LastSummary is string summary) Add("上次采样 / Last · " + summary, Kind.Note);
            }
            Add("优化成果（最近 10 秒 / 本次运行累计）", Kind.Header);
            Gain(lines, last, totals, "lua_signal_events_skipped", "跳过的无订阅信号事件", "每次省掉字符串拼接、闭包和两次锁");
            Gain(lines, last, totals, "lua_signal_events_forwarded", "照常转发给 Lua 的信号事件", "有人订阅的照常触发");
            Gain(lines, last, totals, "lua_apply_hooks_skipped", "跳过的无订阅状态效果钩子", "statusEffect.apply 查询");
            Gain(lines, last, totals, "lua_lock_fast", "零分配读锁", "原版每次分配 Task/状态机/令牌");
            Gain(lines, last, totals, "lua_bridge_empty_phases_avoided", "Lua Hook 空阶段直接返回", null);
            Gain(lines, last, totals, "nearby_avoided_item_visits", "附近搜索少检查的物品", "标签索引跳过的无关物品");
            Gain(lines, last, totals, "nearby_queries", "走索引的附近搜索", null);
            Gain(lines, last, totals, "container_searches_skipped", "跳过的无效容器附近搜索", "每次省一次全图物品遍历");
            Gain(lines, last, totals, "container_target_builds_skipped", "跳过的无效容器目标表重建", "容器里不会在 Update 触发的效果（OnUse 等）");
            Gain(lines, last, totals, "collider_duplicate_updates_skipped", "跳过的碰撞体重复更新", "1.15 原版 bug，跳过后修正更平滑");
            Gain(lines, last, totals, "voltage_fast_reads", "零分配电压读取", "原版每次分配 LINQ 迭代器");
            Gain(lines, last, totals, "active_body_ops", "O(1) 活动刚体表操作", "原版每次整表扫描");
            Gain(lines, last, totals, "position_queue_indexed_checks", "位置同步队列 O(1) 查重", "服务器给每个玩家排队发位置");
            Gain(lines, last, totals, "gc_paced", "GC 节奏回收", "大缓存 CPU 上把近 1 秒的 GC 冻结拆成十几毫秒的小回收");
            Gain(lines, last, totals, "event_index_lookups", "网络事件去重走索引", "原版每次扫描本局全部唯一事件");
            Gain(lines, last, totals, "constraint_parallel_calls", "接触约束并行准备", "大规模碰撞时触发");
            Gain(lines, last, totals, "ordered_solver_parallel_calls", "速度约束有序并行求解", "大物理岛时触发");
            Gain(lines, last, totals, "correction_adjusted", "回弹投影修正", "本地角色被拉回时保留后续移动");
            if (lines[lines.Count - 1].Kind == Kind.Header) Add(Settings.FullDiagnostics ? "暂无计数：进入联机对局后开始累计。" : "要查看逐功能计数，在配置文件中开启 DetailedDiagnostics 后重启。", Kind.Note);

            Effects(lines);
            Add("功能安装与配置", Kind.Header);
            foreach (Feature feature in Features)
            {
                if (feature.Role == "server" && !server || feature.Role == "client" && server || feature.Display) continue;
                var (state, why, good) = Describe(feature);
                Add(state + " " + feature.Name + (feature.Tradeoff ? "（画质取舍）" : "") + " — " + why, good ? Kind.Good : Kind.Off);
            }
            if (!server) Add("[说明] 刚体维护并行在 1.15 原版已由 ActiveBodyList 取代；退出顺序修复在 1.15 不再需要。", Kind.Note);

            Add("数据文件：游戏目录/ReboundGuardReports（*.log 文字报告，*_metrics.csv 每 10 秒一行）。" +
                (server ? "命令：rg 再次输出本报告。" : $"快捷键 {WindowHotkey()}：精简 → 完整 → 关闭（可拖动标题栏移动）；命令 rg 打开/关闭完整窗口，rg text 输出到控制台。"), Kind.Note);
            return lines;
        }

        // Five short lines for the compact HUD (client hotkey view).
        internal static List<Line> BuildCompact()
        {
            var lines = new List<Line>();
            Dictionary<string, double> last, totals;
            lock (MetricsCsv.LastWindow)
            {
                last = new Dictionary<string, double>(MetricsCsv.LastWindow);
                totals = new Dictionary<string, double>(MetricsCsv.Totals);
            }
            string frames = null;
            ReadFrameRate(ref frames);
            if (last.Count == 0)
            {
                if (frames != null) lines.Add(new Line(frames, Kind.Good));
                lines.Add(new Line("联机每 10 秒汇总，单人模拟统计需启用 DetailedProfiling", Kind.Note));
            }
            else
            {
                lines.Add(new Line($"tick 平均 {N(last, "avg_update_ms")} ms · P99 {N(last, "p99_update_ms")} · 最慢 {N(last, "max_update_ms", "0")} ms", Kind.Text));
                lines.Add(new Line($"分配 {N(last, "alloc_mb_per_s", "0.0")} MB/s · GC {N(last, "gc_gen0", "0")} 次 · 暂停 {N(last, "gc_pause_ms", "0")} ms /10s", Kind.Text));
                lines.Add(new Line($"角色 {N(last, "characters", "0")} · 物品 {N(last, "items", "0")} · 刚体 {N(last, "physics_bodies", "0")}", Kind.Text));
            }
            double skipped = Sum(totals, "lua_signal_events_skipped", "lua_apply_hooks_skipped", "lua_bridge_empty_phases_avoided", "container_searches_skipped", "container_target_builds_skipped", "collider_duplicate_updates_skipped");
            double visits = Sum(totals, "nearby_avoided_item_visits");
            lines.Add(new Line($"累计省掉 {Count(skipped)} 次无效调用 · 少查 {Count(visits)} 个物品", Kind.Good));
            int on = 0, all = 0;
            foreach (Feature feature in Features)
            {
                if (feature.Role == "server" && !GameVersions.IsServer || feature.Role == "client" && GameVersions.IsServer) continue;
                if (feature.Tradeoff || feature.Display) continue;
                all++; if (Installed(feature) && (feature.Setting == null || Setting(feature.Setting))) on++;
            }
            var suffix = frames != null && last.Count != 0 ? frames : "profile " + SettingsOverrides.Profile;
            lines.Add(new Line($"功能 {on}/{all} 已安装并打开 · {suffix}", on == all ? Kind.Good : Kind.Off));
            return lines;
        }

        private static double Sum(Dictionary<string, double> values, params string[] keys)
        {
            double sum = 0;
            foreach (string key in keys) if (values.TryGetValue(key, out double v)) sum += v;
            return sum;
        }

        private static void Gain(List<Line> lines, Dictionary<string, double> last, Dictionary<string, double> totals, string key, string label, string hint)
        {
            bool hasLast = last.TryGetValue(key, out double now), hasTotal = totals.TryGetValue(key, out double total);
            if (!hasLast && !hasTotal) return;
            if (total <= 0 && now <= 0) return;
            string text = $"{label}：{Count(now)} / {Count(total)}";
            if (hint != null) text += "（" + hint + "）";
            lines.Add(new Line(text, Kind.Text));
        }

        // State of one feature: running / switched off (live) / switched off (needs restart) / fell back to vanilla.
        private static (string state, string why, bool good) Describe(Feature feature)
        {
            bool installed = Installed(feature);
            bool enabled = feature.Setting == null || Setting(feature.Setting);
            if (installed && enabled && feature.Setting == nameof(Settings.OptimizeLuaEvents) && LuaEventFastPath.ReaderOnly)
                return ("[仅优化读锁]", LuaEventFastPath.FallbackReason, true);
            if (installed && enabled) return ("[已安装]", feature.Hint, true);
            if (installed) return ("[已关闭]", "已在开关里关闭，随时可以再打开（立即生效）", false);
            if (!enabled) return ("[已关闭]", "设置中已关闭" + (Settings.LiveToggles ? "" : "（profile=baseline：重启后才能打开）"), false);
            if (feature.Setting == nameof(Settings.OptimizeLuaEvents) && LuaEventFastPath.FallbackReason is string reason)
                return ("[回退原版]", reason, false);
            return ("[回退原版]", "当前运行未安装此功能，启动日志有详细原因", false);
        }

        // Switches this process can change: (name, setting, installed, on, tradeoff, hint). Server-only ones on a server, client-only on a client.
        internal static List<(string name, string setting, bool installed, bool on, bool tradeoff, string hint)> Switches()
        {
            var result = new List<(string, string, bool, bool, bool, string)>();
            foreach (Feature f in Features)
            {
                if (f.Setting == null || f.Role == "server" && !GameVersions.IsServer || f.Role == "client" && GameVersions.IsServer) continue;
                result.Add((f.Name, f.Setting, Installed(f), Setting(f.Setting), f.Tradeoff, f.Hint));
            }
            return result;
        }
        internal static List<(string name, string setting)> ServerSwitches()
        {
            var result = new List<(string, string)>();
            foreach (Feature f in Features) if (f.Setting != null && f.Role == "server") result.Add((f.Name, f.Setting));
            return result;
        }

        // Live switch. Returns a message for the user.
        internal static string Toggle(string setting, bool on)
        {
            Feature feature = Array.Find(Features, f => string.Equals(f.Setting, setting, StringComparison.OrdinalIgnoreCase));
            if (feature == null) return "没有这个开关: " + setting;
            if (!SettingsOverrides.SetAndSave(feature.Setting, on ? "true" : "false", out string error)) return "失败: " + error;
            if (on && !Installed(feature))
                return feature.Name + " 当前未生效。启用请求" + (error == null ? "已保存，重启时重新检查。" : "未保存：" + error);
            return feature.Name + (on ? " 已开启" : " 已关闭") + (error == null ? "（已保存）" : " " + error);
        }

        private static bool Installed(Feature feature)
        {
            Type type = typeof(StatusReport).Assembly.GetType("ReboundGuard." + feature.Type);
            FieldInfo field = type?.GetField(feature.Field, BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
            return field != null && field.FieldType == typeof(bool) && (bool)field.GetValue(null);
        }

        private static bool Setting(string name)
        {
            FieldInfo field = typeof(Settings).GetField(name, BindingFlags.Static | BindingFlags.Public);
            return field != null && field.FieldType == typeof(bool) && (bool)field.GetValue(null);
        }

        private static string N(Dictionary<string, double> values, string key, string format = "0.00") =>
            values.TryGetValue(key, out double value) ? value.ToString(format, CultureInfo.InvariantCulture) : "-";

        // 12,345 / 1.2 万 / 3.4 亿 — readable without losing the order of magnitude.
        internal static string Count(double value)
        {
            if (value >= 1e8) return (value / 1e8).ToString("0.##", CultureInfo.InvariantCulture) + " 亿";
            if (value >= 1e4) return (value / 1e4).ToString("0.#", CultureInfo.InvariantCulture) + " 万";
            return value.ToString("#,0", CultureInfo.InvariantCulture);
        }

        private static string Duration(TimeSpan span) => span.TotalHours >= 1
            ? $"{(int)span.TotalHours} 小时 {span.Minutes} 分" : $"{span.Minutes} 分 {span.Seconds} 秒";
        private static string Ago(DateTime utc) => Duration(DateTime.UtcNow - utc);

        // Console command: "rg" toggles the client window (server: prints), "rg text" prints.
        private static DebugConsole.Command command;
        static partial void NetworkReport(ref string text);
        internal static void InstallCommand()
        {
            if (command != null) return;
            command = new DebugConsole.Command("rg|reboundguard", "rg: 深渊不卡 Rebound Guard 状态窗口 / status (rg text: 输出到控制台; rg list: 开关列表; rg set <编号或名称> on|off: 实时开关)", args =>
            {
                string sub = args.Length > 0 ? args[0].ToLowerInvariant() : "";
                if (sub == "network" || sub == "net")
                {
                    string text = "请在专服控制台执行 rg network / server console only";
                    NetworkReport(ref text);
                    DebugConsole.NewMessage(text, Microsoft.Xna.Framework.Color.LightSkyBlue);
                    return;
                }
                if (sub == "capture")
                {
                    DebugConsole.NewMessage(CaptureProfiler.Command(args), Microsoft.Xna.Framework.Color.LightSkyBlue);
                    return;
                }
                if (sub == "outpost")
                {
                    DebugConsole.NewMessage(OutpostDiagnostics.Command(args), Microsoft.Xna.Framework.Color.LightSkyBlue);
                    return;
                }
                if (sub == "list") { PrintSwitches(); return; }
                if (sub == "set")
                {
                    var switches = Switches();
                    if (args.Length < 3) { DebugConsole.NewMessage("用法: rg set <编号或设置名> on|off", Microsoft.Xna.Framework.Color.Orange); PrintSwitches(); return; }
                    string key = args[1];
                    if (int.TryParse(key, out int index) && index >= 1 && index <= switches.Count) key = switches[index - 1].setting;
                    bool on = args[2] == "1" || args[2].Equals("on", StringComparison.OrdinalIgnoreCase) || args[2].Equals("true", StringComparison.OrdinalIgnoreCase) || args[2] == "开";
                    DebugConsole.NewMessage(Toggle(key, on), Microsoft.Xna.Framework.Color.LightGreen);
                    return;
                }
                bool print = GameVersions.IsServer || sub == "text";
                if (print) Print(); else ToggleWindow();
            });
            DebugConsole.Commands.Add(command);
        }
        internal static void RemoveCommand()
        {
            if (command != null) DebugConsole.Commands.Remove(command);
            command = null;
            CloseWindow();
        }

        internal static void PrintSwitches()
        {
            var switches = Switches();
            for (int i = 0; i < switches.Count; i++)
            {
                var sw = switches[i];
                DebugConsole.NewMessage($"{i + 1}. [{(sw.on ? "开" : "关")}] {sw.name}{(sw.tradeoff ? "（画质取舍）" : "")}  ({sw.setting}){(sw.installed ? "" : " 本次未安装，改动重启后生效")}",
                    sw.on ? Microsoft.Xna.Framework.Color.LightGreen : Microsoft.Xna.Framework.Color.Orange);
            }
            DebugConsole.NewMessage("rg set <编号> on|off 实时开关，并写入 ReboundGuardSettings.txt" + (GameVersions.IsServer ? "" : "；服务器功能请在服务器控制台设置"), Microsoft.Xna.Framework.Color.LightGray);
        }

        internal static void Print()
        {
            foreach (Line line in Build())
            {
                Microsoft.Xna.Framework.Color color = line.Kind switch
                {
                    Kind.Title => Microsoft.Xna.Framework.Color.Cyan,
                    Kind.Header => Microsoft.Xna.Framework.Color.LightSkyBlue,
                    Kind.Good => Microsoft.Xna.Framework.Color.LightGreen,
                    Kind.Off => Microsoft.Xna.Framework.Color.Orange,
                    Kind.Note => Microsoft.Xna.Framework.Color.LightGray,
                    _ => Microsoft.Xna.Framework.Color.White,
                };
                DebugConsole.NewMessage((line.Kind == Kind.Header ? "== " : "") + line.Text, color);
            }
        }

        private static string WindowHotkey()
        {
            string key = Settings.StatusWindowKey;
            WindowHotkeyImpl(ref key);
            return key;
        }
        static partial void ReadFrameRate(ref string frames);
        static partial void WindowHotkeyImpl(ref string key);
        static partial void InstallWindowImpl(HarmonyLib.Harmony harmony);
        internal static void InstallWindow(HarmonyLib.Harmony harmony) { InstallWindowImpl(harmony); }
        static partial void ToggleWindowImpl();
        static partial void CloseWindowImpl();
        private static void ToggleWindow() { ToggleWindowImpl(); }
        private static void CloseWindow() { CloseWindowImpl(); }
    }
}
