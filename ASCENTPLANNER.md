# AscentPlanner × MechJeb2 — 剖面跟踪补丁

本 fork 在 MJ 的 PVG 自动驾驶里加了一个 `TRACK_PROFILE` 阶段，用 AscentPlanner 事先算好的俯仰角剖面替代原来的
「竖直上升 / 固定角速率 / 零攻角」三段；剖面跑完后自动切回第四阶段（稳定制导）。

heading、发射窗口、油门、分级、ullage、RCS、终止制导全部仍由 MechJeb 自己处理，本补丁不碰这些。

## 改了哪些文件

| 文件 | 改动 |
| --- | --- |
| `MechJeb2/MechJebAscentProfile.cs` | 新增：读取弹道文件、按发动机时间查表 |
| `MechJeb2/MechJebModuleAscentPVGAutopilot.cs` | 新增 `TRACK_PROFILE` 模式（~130 行）：查表给 pitch、剩余燃料反推发动机时间、到达剖面终点切 GUIDANCE、heading 兜底；原三段代码保留作无文件时的回退 |
| `MechJeb2/MechJeb2.csproj` | 加入 `MechJebAscentProfile.cs` 的编译项 |

## 弹道文件

路径固定：`GameData/AscentPlanner/Plugins/PluginData/ascent_profile.cfg`

```
ASCENTPROFILE
{
    craft = 火箭名
    created = 123456.7        // 写入时的 UT
    duration = 158.700        // 上升段总时长（发动机时间，秒）
    step = 0.1000             // 每个点的间隔
    lastStage = 6             // 上升段最后一级的 KSP 级号
    count = 1588
    pitch = 90.0000 89.9960 … // 俯仰角（度），空格分隔
}
```

由 AscentPlanner 的「计算弹道」按钮生成。文件缺失或解析失败时，MJ 会保持原有行为并在状态栏显示
「未加载弹道文件：…」，同时在 `KSP.log` 里记一条警告。

## 时间基准

不用 `vessel.launchTime`（它可能明显落后于真实点火时刻）。剖面时间用「总时长 − 剩余燃烧时间」反推：

- 剩余燃烧时间来自 `Core.StageStats.VacStats`，累加当前级及后续级的 `DeltaTime`（按 `lastStage` 过滤掉上面级）；
- 10 Hz 刷新，两次刷新之间按帧时间线性外推；
- 因此燃料烧掉多少，剖面就走到哪里；点火爬升、节流、提前/推迟分级都能自对齐。

## 到第四阶段的交接

`tEngine >= duration` 后：

- `Core.Guidance.IsStable()` 为真 → 切 `GUIDANCE`，之后完全由 MJ 的 PVG 接管；
- 为假 → 保持剖面最后一个俯仰角，等制导解稳定再切。

PVG 的 Glueball 每帧都用**当前**位置/速度重新求解，所以交接时不会拿起飞时那份旧方案硬套。

## heading

- 有制导解（`Core.Guidance.Solution != null`）→ 用 `Core.Guidance.Heading`（与原三段一致）；
- 还没有解 → 用 `OrbitalManeuverCalculator.HeadingForLaunchInclination(orbit, 目标倾角, 目标远地点)` 兜底，
  该公式含发射点纬度与天体自转，10 s 更新一次。

## 构建

需要 .NET SDK 与 net48 引用程序集（不需要 Visual Studio），另外 `packages/` 目录是 NuGet 还原出来的
`JetBrains.Annotations`，编译前必须存在：

```powershell
dotnet msbuild "MechJeb2\MechJeb2.csproj" /t:Rebuild /p:Configuration=Release `
  /p:TargetFrameworkRootPath=<net48 引用程序集目录> `
  /p:ReferencePath=<KSP>\KSP_x64_Data\Managed
```

产物 `MechJeb2/bin/Release/MechJeb2.dll`，与官方同名同版本号，直接替换
`GameData/MechJeb2/Plugins/MechJeb2.dll` 即可（先备份原文件）。
