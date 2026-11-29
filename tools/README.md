# 适配检查工具

游戏大版本更新后，用这几样工具确认 Rebound Guard（或其它 LuaCs C# 模组）在新版上的状态，不用启动游戏。

| 工具 | 作用 |
| --- | --- |
| `ilhash.py` | 计算 .NET 方法 IL 的 SHA256。结果与 `MethodBody.GetILAsByteArray()` 相同，已用模组内置的 Farseer 哈希核对过。 |
| `compilecheck/` | 复刻 LuaCs 插件版的脚本编译流程：同样的全局 using、`IgnoresAccessChecksTo`、`MetadataImportOptions.All` 和 `IgnoreAccessibility` 绑定标志，报告模组在新版上的编译错误。 |
| `indextest/` | 附近物品索引的随机化对拍测试：用未初始化的真实游戏对象，反复做中间删除、尾部追加、改标签，把索引的候选列表和暴力扫描逐项比对。用法和 smoketest 相同，可以用环境变量 `SEED` 换随机种子 |
| `smoketest/` | 把编译出的服务端程序集和真实的游戏 DLL 加载到同一个进程，执行各功能的指纹校验和 transpiler 的 IL 形状校验，再用游戏自带的 HarmonyX 真实执行补丁，并演示碰撞体双重更新的影响。 |

## 准备引用（不进仓库，放在 `.ref/`）

```bash
steamcmd +force_install_dir "$PWD/.ref/server-linux" +login anonymous +app_update 1026340 +quit
```

```bash
steamcmd +@sSteamCmdForcePlatformType windows +force_install_dir "$PWD/.ref/server-win" +login anonymous +app_update 1026340 +quit
```

```bash
steamcmd +login anonymous +workshop_download_item 602960 2559634234 +quit
```

最后一条下载的是 LuaCsForBarotrauma。把它的目录链接或复制成 `.ref/LuaCs`，里面的 `Content/Publicized/<平台>/` 就是编译要用的 publicize 版游戏程序集。

客户端程序（app 602960）必须用正版账号才能下载，所以这里只能完整验证服务端。客户端编译时会多出一批“缺少 MonoGame 引用”的报错，那是环境缺件，可以忽略。

## 用法

```bash
python3 -I tools/ilhash.py .ref/server-win/DedicatedServer.dll Barotrauma.StatusEffect::AddNearbyTargets
```

```bash
dotnet build tools/compilecheck -c Release -o .ref/bin/compilecheck -p:LuaCsDir="$PWD/.ref/LuaCs/Windows/Server"
```

下面这条的引用目录顺序有讲究：publicize 版游戏 DLL 放第一个，LuaCs 插件目录第二个，游戏安装目录最后。

```bash
dotnet .ref/bin/compilecheck/compilecheck.dll SERVER ReboundGuard/CSharp .ref/pub_server .ref/LuaCs/Windows/Server .ref/server-win
```

```bash
dotnet build tools/smoketest -c Release -o .ref/bin/smoketest
```

```bash
dotnet .ref/bin/smoketest/smoketest.dll "$TMPDIR/ReboundGuardCheck_SERVER.dll" .ref/server-linux .ref/LuaCs/Linux/Server
```

`.ref/pub_server` 里只放 `DedicatedServer.dll` 和 `BarotraumaCore.dll`，都从 LuaCs 的 `Content/Publicized/Windows/` 复制过来。
