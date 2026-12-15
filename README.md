# Ember · 粒子工坊

在 Windows 上批量调整 CS2 / Source 2 粒子源文件中的精灵渲染参数。可先预览差异，再按筛选结果和勾选项应用更改。每次写入前自动备份，并支持按批次撤销。

![Ember 粒子工坊主界面](预览/主界面.png)

## 快速使用

1. 下载本仓库中的 [Ember.exe](Ember.exe)，放在可写目录下运行。程序面向 Windows x64，自带 .NET 运行环境。
2. 粘贴或拖入项目的 `particles` 目录，也可以用[目录选择器](预览/目录选择.png)浏览。首次启动只读扫描预设目录；如果它不存在，请自行指定粒子目录。
3. 设置目标值，按 `F5` 扫描。用 `Ctrl+F` 搜索文件，检查[待修改列表](预览/修改前的扫描示例.png)。
4. 保存并关闭粒子编辑器内对应文件，确认当前列表中勾选的项目后应用。回到创意工坊工具中刷新并重新编译资源。

`Ctrl+L` 可选中路径。日志右上角可开关自动滚动。更多操作见[使用说明](使用说明.txt)。

## 默认参数

| Render sprites 参数 | 目标值 |
| --- | ---: |
| Only Render in Effects Game Overlay | 开启 |
| Self Illum Amount | 2 |
| Diffuse Lighting Amount | 1 |
| Diffuse Lighting Origin Control Point | -1 |
| Particle Shadows | 关闭 |

仅编辑 UTF-8 文本 `.vpcf` 中的 `C_OP_RenderSprites`，不写入 `.vpcf_c`，不更改其他渲染器，也不自动编译地图。若输入来自随机数或曲线，应用后相应强度会切换为固定值。修改前请检查提示。

备份保存在程序旁的 `Backups/`。在同一扫描目录中可以撤销上一次批量修改；如文件已被外部编辑，工具会停止覆盖。

## 从源码构建

在 Windows 上安装 .NET 10 SDK，从仓库根目录运行：

```powershell
dotnet publish .\源码\app\Ember.csproj -c Release -o .\publish
.\publish\Ember.exe --check
```

`--check` 为离屏只读自检。`源码/uitest`、`源码/batcheval` 是原开发环境的测试项目，依赖本地地图或测试数据，不是运行程序的前提。见[源码说明](源码/说明.txt)。
