# dev9 · LuaCs 同名访问特性编译冲突

在 [dev8](RA-1.0.0-dev8.md) c470fde 上修复。构建 v11541-dev-1000-9，保留工坊 ID 3848036735 和版本 1.0.0。[研发包](../release/1.15.41/RuntimeAccelerator-1.0.0-dev9.zip)含 125 个文件，SHA-256 为 `354f26d4e26f7bda804676bd4270e73de7022567c4cae9b394c0cdb62f18b132`。未发布。

LuaCs 会向每个脚本注入两个访问特性并引用先前的模组。用前置程序集定义同名特性，与 MonoMod.Utils 25.0.11.0 混装，在 dev8 专服编译复现 9 处 CS0433，其中两处在注入的 imports 中。只删除 Plugin.cs 的显式声明仍会报错。开启 IgnoreAccessibility 时，单用 internal 也会污染后续编译。未收到本次现场完整错误，无法确定具体前置模组。

AccessAttributes.cs 使用 Roslyn 的 Microsoft.CodeAnalysis.Embedded 标记，将内部定义限制在本次源码绑定中。后续从程序集图像读取引用时 Roslyn 不导入该定义，反射仍能看到它。保留原有五个目标，未修改第三方、加载顺序、协议或任何游戏模拟逻辑。RA 可以在前置重复定义存在时编译。若其他模组仍同时引用原冲突双方，它们仍可能失败。

[原始记录](bench-data/ra-100-dev9/)使用 .NET 8、1.15.41 Publicized 与 Libraries、LuaCs 1.0.124 的编译依赖，辅助运行库来自 1.15.38.1。Linux 专服和 Windows 客户端目标均编译通过。构建 tools/compilecheck 后设 RA_CHECK_ACCESS=1，分别执行 SERVER、CLIENT。AccessRegression 使用公开与内部同名夹具，要求无修复的注入代码出现 CS0433，再编译带前置冲突的完整 RA，最后移除原冲突源，确认后置包能引用 RA。干净后置包校验实际绑定 MonoMod.Utils。此项通过 Roslyn 离线模拟 LuaCs 的导入选项，不启动图形客户端。

在同一环境变量下运行 tools/lifecycletest，核对目标集合及隔离 LuaCs 加载器上实际私有 setter 调用。Linux 专服离线生命周期、卸载、smoketest、freeislandtest 通过。此前 dev8 的网络性能数据不重复计作本版收益。仍需实际 LuaCs 1.0.125 混装日志及真实加载顺序验证。更新时替换整个旧目录并重启，不能把旧源码残留在第二个已启用包。
