# 研发文档与发布核对

[项目入口](../README.md) · [研发状态](../PROJECT_STATUS.md) · [交接记录](../HANDOFF.md) · [复核工具](../tools/README.md)

## 两个长期分支

`main` 保存已经在工坊发布并回读核验的最新版本，`research/ra-1.0` 累积下次更新。

1. 从远端 `research/ra-1.0` 接续开发，把实验结果、功能回退和验证条件写进交接文档。不为每次实验新增长期远端分支。
2. 获得发布授权后，在研发分支选定候选提交，记录构建号和 ZIP 摘要。用这份归档验证，工坊提交成功后回读订阅副本并逐文件对照。
3. 只将已验证的发布提交和配套文档合入 `main`。如果研发分支已经前移，按发布提交号定位，避免把未发布改动带入主分支。核对远端、工坊和本地归档，保留旧版本在历史中的位置。
4. 主分支文档修订同步回研发分支，未提交的实验独立保存。旧版本按提交号追溯。[离线基准档案](benchmark-archive/README.md)与原始测试数据随仓库保存。

## 2026-12-23 工坊 dev13

[工坊条目](https://steamcommunity.com/sharedfiles/filedetails/?id=3848036735)从 dev9 更新至 `v11541-dev-1000-13`。[源码 75a5089](https://github.com/NewBlackovo/mod-optimization/commit/75a50895040e11b292b7dda86d3b0ca64849f6f0) · [归档](../release/1.15.41/RuntimeAccelerator-1.0.0-dev13.zip) · [回读与默认配置](RA-1.0.0-dev13.md#工坊发布与默认设置)。本次保留原包，两个分支共享本次发布文档。以下为历史交接范围。

## 2026-12-21 同步范围

| 位置 | 已核对的版本 | 用途 |
|---|---|---|
| `main` | [dev6 源码 0a37bce](https://github.com/NewBlackovo/mod-optimization/commit/0a37bce99b055a1f259a6360c8fe73ed9d165bbf) · `v11540-dev-1000-6` | 复核 1.15.40.0 和 dev6 已归档结果 |
| `research/ra-1.0` | [正式 dev7 源码 3b7e4ed](https://github.com/NewBlackovo/mod-optimization/commit/3b7e4edb1c30017cdc1bd1630a2d9ec92f672302) · `v11541-dev-1000-7` | 继续 .41 研发前先拉取远端并核对后续提交 |
| [Steam 工坊](https://steamcommunity.com/sharedfiles/filedetails/?id=3848036735) | 交接时为正式 dev7 | 发布记录与主分支分开核对，避免用 dev6 包回写 |

本次从 `149470b` 沿原历史快进 41 个提交，截止 `0a37bce`。本次追加的文档和检查工具不改变 dev6 游戏代码、配置、发布包或基准原始数据。旧网络实验构建号为 `v11540-dev-1000-7`，与工坊的正式构建不同。工作区有未提交修改时优先使用独立工作树。

## 自动复核

[GitHub Actions 工作流](../.github/workflows/release-docs.yml) 在推送至 `main`、向 `main` 提交拉取请求或手动触发时运行。它以只读权限执行下述第 4 步，不上传包、不发布工坊、不修改分支。查看[执行记录](https://github.com/NewBlackovo/mod-optimization/actions/workflows/release-docs.yml)。

## 每次交接怎样更新

1. 核对远端分支、目标提交、工作区状态、`Plugin.cs` 和 `PUBLIC-PACKAGE.json` 的构建号。单独记录工坊回读结果。先确认用户授权的目标分支和版本边界。
2. [README](../README.md) 提供适用游戏版本、构建号和下载入口。[PROJECT_STATUS](../PROJECT_STATUS.md) 汇总实测范围、已知限制和当前优先级。[HANDOFF](../HANDOFF.md) 写清接续分支、未完成实验、复现步骤和验收条件。以前的数字保留在对应版本下。
3. 版本报告按 [dev6 示例](RA-1.0.0-dev6.md) 写清代码路径、触发条件、兼容回退、测试环境、失败试验及哈希。实服、专服协议端、客户端 DLL 回放和 Linux 目标验证分开记录。原始数据经匿名处理后放在 `docs/bench-data/`，私人存档、原始玩家日志和游戏 DLL 留在本机。
4. 在仓库根用 Python 3.11 以上运行 `python -I -B tools/check_release_docs.py`。检查入口文档相对链接、构建号、报告内 ZIP 摘要、dev2 至 dev6 归档和 dev13 复算结果。dev3 用原 ZIP 的 C# 文件重算快照，保留当前菜单与默认值的回归检查。新版本进入主分支时一并登记对应校验脚本和包路径。
5. 用 `python -I -B release/dev_package.py dist` 在独立目录重建。核对归档、源文件清单、SHA-256 和游戏 expectedhash。改了运行时代码时，按[工具说明](../tools/README.md)另跑目标版本验证。文档检查只复核已有证据。
6. 主分支推送前核对允许合入的提交和排除项。推送后回读分支指针、下载文件和校验结果。研发分支、主分支、Steam 分别记录，不从一个平台的成功推断另一个平台也已同步。
