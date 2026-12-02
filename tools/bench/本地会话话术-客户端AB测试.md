# 交给本地 Claude 会话的话术：深渊不卡客户端全自动 A/B 测试

**使用方法**：在你的 Windows 电脑上打开 Claude 桌面版，新建一个**本地会话**（不是云端会话），工作目录选测试工具包解压出来的文件夹 `RG-ClientAB-Kit`。然后把下面分隔线之间的全部内容复制粘贴过去。测试大约需要 75 分钟，期间不要动电脑。

---

你好。我需要你在这台 Windows 电脑上，对 Barotrauma 模组“深渊不卡 Rebound Guard”做一次**全自动的客户端性能 A/B 测试**，然后把结果打包。这台电脑上的 Barotrauma 是正版 Steam 版本。

## 背景
- 深渊不卡是一个 LuaCs C# 插件模组（Steam 工坊 3848036735），作用是优化游戏性能。
- 游戏目录里的 `ReboundGuardSettings.txt` 写 `profile=baseline` 时会关闭全部优化（作为对照），写 `profile=optimized` 时开启全部优化；`DetailedProfiling=true` 会把客户端每帧的更新/渲染耗时，以及光照、粒子、绘制、界面、声音等子系统的耗时写进日志。
- 模组每 10 秒在游戏目录的 `ReboundGuardReports\` 下写一行 `*_metrics.csv`，并在 `*.log` 里写详细统计。文件名带 `_client_` 的是客户端，带 `_server_` 的是服务端。
- 当前文件夹里有：
  - `client_ab.ps1`：全自动测试脚本。
  - `rgbench\`：只用于测试的辅助模组，只在服务端生效。Windows 版专用服务器会忽略重定向的标准输入，脚本没法直接输入控制台命令，所以这个模组每秒读一次游戏目录下的 `rgbench_commands.txt`，把每一行当作服务器控制台命令执行，然后删除这个文件；同时写 `rgbench_status.txt` 报告状态。它不做别的事。

## 脚本做什么（请先通读 `client_ab.ps1` 和 `rgbench\CSharp\Server\Bench.cs`，确认和下面一致）
1. 从注册表和 `libraryfolders.vdf` 找到游戏目录，检查 Steam 正在运行、游戏没有在运行、LuaCs（2559634234）和深渊不卡（3848036735，版本 ≥ 0.4.10）都已在模组列表里启用。
2. 备份 `config_player.xml` 和 `ReboundGuardSettings.txt`，把 `rgbench` 复制到 `LocalMods\RGBench` 并加入模组列表。
3. 按 原版 → 优化 → 优化 → 原版 → 原版 → 优化 跑 6 轮，每一轮：
   - 写入设置文件；
   - 启动游戏自带的 `DedicatedServer.exe`（参数：本机、不公开、无密码）；
   - 用 `Barotrauma.exe -connect "RGBench" localhost -skipintro` 启动客户端，自动连接；
   - 开局，让玩家角色无敌（`rgbench protect`，避免被打死后变成旁观视角），刷 60 只画皮（husk）；
   - 稳定 30 秒，再测 180 秒，期间保持游戏窗口在前台；
   - 结束回合，关闭客户端和服务端，复制这一轮产生的报告文件。
4. 加了 `-Diagnostic` 时，最后再多跑一轮诊断（不参与对比）：开启逐实体绘制计时（`ProfileClientDraws=true`），并在测量期间用 `dotnet-trace.exe` 对客户端采集 30 秒内存分配样本，生成 `diag_client.nettrace`。
5. 无论成功还是失败，最后都会还原 `config_player.xml` 和 `ReboundGuardSettings.txt`，删除辅助模组和临时文件，再把结果打成 zip 放到桌面。

## 你要做的
1. 先检查环境：Steam 已登录；工坊里的深渊不卡已经更新到 0.4.10，可以看工坊安装目录里 `filelist.xml` 的 `modversion`；游戏已完全关闭。有任何一项不满足就停下来告诉我，不要自己改。
2. 下载微软官方的诊断工具 dotnet-trace（单文件版，不需要安装）：
   `Invoke-WebRequest -Uri https://aka.ms/dotnet-trace/win-x64 -OutFile .\dotnet-trace.exe`
   放在 `client_ab.ps1` 同一个文件夹，然后运行 `.\dotnet-trace.exe --version` 确认能用。下载失败就告诉我，不要从其他网站找替代品。
3. 通读两个文件。如果发现会改动我电脑上脚本描述之外的东西，先告诉我，不要运行。
4. 运行：`powershell -ExecutionPolicy Bypass -File .\client_ab.ps1 -Diagnostic`
   - 游戏装在非默认位置时，加上 `-GameDir "完整路径"`。
   - 运行期间不要操作键盘鼠标，也不要切换窗口。
5. 出问题时按下面处理，每种问题最多重试一次：
   - **客户端连不上**（等待 “client joined” 超时）：看 `run.log` 和服务器窗口里的提示。如果是认证失败（Authentication），先备份游戏目录里的 `serversettings.xml`，把其中 `RequireAuthentication="True"` 改成 `"False"`，测试结束后一定要还原。
   - **客户端启动后马上退出**：脚本会自动改用 Steam 启动。还不行就停下来告诉我。
   - **游戏弹出对话框挡住**（比如模组不一致、更新提示）：截图或描述给我，不要乱点。
   - **其他报错**：把 `run.log` 最后 30 行和报错原文告诉我，不要自己大改脚本。只有路径、引号这类明显的小问题可以直接修，修了什么要告诉我。
6. 跑完后确认 6 个 `runN_xxx` 文件夹和 `diag_optimized` 文件夹里都有 `*_client_*.log`、`*_client_*_metrics.csv`、`*_server_*.log`、`*_server_*_metrics.csv`。
7. 生成一份简短汇总（Markdown 表格，每轮一行）：
   - 客户端 CSV（每轮取测量阶段的最后 18 行左右）：`avg_update_ms`、`p99_update_ms`、`alloc_mb_per_s`、`gc_pause_ms` 的平均值；
   - 客户端日志：`client frame:` 行里的 `draw_interval_p95_ms_le`、`draw_interval_p99_ms_le`、`draw_call_p95_ms_le`、`draw_intervals_over_50ms`，以及最后一条 `subsystem timings` 行；
   - 服务端 CSV：`sim_per_wall`、`avg_update_ms`、`avg_net_ms` 的平均值。
8. 确认 `diag_client.nettrace` 已经打进 zip（几十 MB 属于正常）。最后告诉我 zip 文件的完整路径，以及汇总表。**不要上传到任何网站**，文件由我自己发给需要的人。

## 必须遵守
- 只改脚本里写明的那几个文件，不动其他模组、存档和游戏设置；所有改动都要还原。
- 不登录、不修改 Steam 账号，不需要也不要询问任何密码。
- 报告里可能有电脑用户名路径，汇总时不用特别处理，我自己会检查。

---

**拿到结果后**：把桌面上那个 `RG-ClientAB-*.zip` 发回云端这边给我（在对话里上传即可），再附上本地会话给出的汇总表。我会分析客户端的瓶颈，并决定下一步优化方向。
