---
name: sw-from-photo
description: 把纸上拍的机械零件图、手绘轴测图/三视图照片转成 SolidWorks 三维零件模型（.SLDPRT）并导出视图截图。当用户发来纸质图纸照片、手绘工程图、课本习题图（如 P45、P46、P63 等习题截图），并要求“在 SolidWorks 里建出来”“导出 SW 文件 / SLDPRT”“帮我建三维模型”“按这张图建模”，或者提到机械制图作业、SolidWorks 建模时，务必使用本技能。即使用户只说“这张图帮我画成三维的/转成 SW”而没有明确提到 SLDPRT，也要加载本技能。本技能面向不会编程的小白用户，提供从目录整理、读图尺寸判读、JSON 参数生成、SolidWorks 自动建模到成品导出的完整闭环，避免鼠标点界面和反复试错。
---

# 纸上图纸照片 → SolidWorks 模型（sw-from-photo）

本技能解决一个具体任务：**用户给一张纸质图纸或手绘零件图的照片，要求你在本机已安装的 SolidWorks 里把零件三维模型建出来，交付 `.SLDPRT` 源文件和视图截图。**

## 0. 先记住三条核心原则

1. **用“建模指令单”（plan.json）驱动 SolidWorks，绝不用鼠标在界面上点来点去，也不用第三方 SolidWorks MCP。**
   - 鼠标点击（computer use）慢、坐标随窗口缩放失效、容易点错工具栏。
   - 第三方 SolidWorks MCP 底层也是调 SolidWorks COM API，多一层网络包装不会更快也不会更稳。
   - 本技能自带已实测验证的 C# 建模引擎（`scripts/SwCore.cs` + `scripts/SwBuilder.cs`），用系统自带编译器 `csc.exe` 编译成独立程序连 SolidWorks。AI 只需写一份 JSON，运行一条命令，十几秒就能建好并导出 `.SLDPRT` 和视图 PNG。
2. **所有临时文件进“草稿”，只把最终源文件和视图放进“成品”。** 小白用户最头疼的就是交作业时分不清哪个是成品。
3. **不在一处死磕尺寸。** 纸质手绘图往往画得不严格按比例，**标注数字优先于像素量取**；像素只用来判断“尺寸界线连到哪条棱”。遇到确实拿不准的标注归属，把问题攒起来一次问 1～3 个最关键的问题，不要默默放大图片量半小时。

## 1. 第一步：帮用户把目录分好

### 情况 A：用户还没分好文件夹（大多数小白用户）
用随附脚本 `scripts/prepare_project.py` 自动分好：

```bash
python scripts/prepare_project.py --workspace "<作业父目录>" --task "<题号或名称，如 P46 4-2>" --prod-views 3 --id-name "<可选：学号姓名_>" --copy-image "<原图路径>"
```

生成结构：

```
<作业父目录>/
├── 草稿/
│   └── <题名>草稿/          # plan.json、编译出的 exe/dll、日志、放大图、对比图
└── 成品/
    └── <题名>成品/          # 只放最终 .SLDPRT 源文件 + 视图 PNG
```

- 默认三视图取 **主视图、俯视图、左视图**（中国机械制图第一角画法标准三视图）。用户要轴测图则加 `--prod-views 4`。
- 脚本输出的 JSON 里有 `draft_dir`、`prod_dir`、`plan_path`、`part_path`，记下来后续直接使用。
- **Windows 中文路径铁律**：凡涉及中文路径的文件读写/移动/删除，写成 `.py` 或 `.ps1` 文件再执行（`.ps1` 必须存为 **UTF-8 with BOM**，Python 用 `utf-8` 编码显式读写）。不要在 PowerShell 单行命令里内联中文路径再回写文件，会把中文变成 `宸ョ▼` 乱码。

### 情况 B：用户自己已经分好了文件夹
**优先尊重用户现有的目录结构，不要另建一套。** 归入对应位置即可：
- `plan.json`、临时脚本、`SwBuilder.exe`、`SolidWorks.Interop.*.dll`、日志、放大图、对比拼图 → 放进该题的 **草稿目录**（`run_sw.ps1` 的 `-DraftDir` 传它）。
- `.SLDPRT` 和最终视图 PNG → 放进该题的 **成品目录**（`plan.json` 的 `output_part` 和 `export_dir` 指向它）。
- 如果根目录有本次建模散落的临时文件，移进草稿子文件夹（**绝不删除用户原图**）。

## 2. 第二步：读图与尺寸判读（效率优先）

详细方法见 `references/dimension-reading.md`。核心要点：

1. **先区分图的类型**：
   - **印刷教材图 / 自带标准正投影视图（如 A 向视图）**：比例严格，直接用最小二乘圆拟合、直线拟合量出圆心距、槽宽、半径，再用标注值校验像素比例（例如 φ38 外圆像素直径除以 38 得 px/mm，再去验算内孔是不是整数 φ24）。
   - **纯手绘斜二测轴测图**：绝不按像素比例直接量尺寸（手绘 72 和 18 的比例可能差 25%）。用 3～4 个已知标注点拟合屏幕上的宽度向量 `Ux`、进深向量 `Ud`、高度向量 `Uh`，反解其他顶点的三维坐标来判断尺寸界线归属。
2. **45° 延伸线是硬证据**：斜二测尺寸界线常沿 45° 方向引出。用形态学开运算滤掉粗轮廓线，只留细尺寸线再追踪，比肉眼猜箭头指向准得多。
3. **必须问用户的情况（攒起来一次问）**：
   - 数字看得清但延伸线归属分不清；
   - 缺了没标的必要尺寸；
   - 命名用的题号不确定。
   **先在工作区找现成线索**：如果已有 `20230001张三_P45 4-1.SLDPRT` 这类文件名，直接沿用里面的学号、姓名、分隔符格式，**不要问用户已经给过的信息**。

### 跟小白沟通的话术
- 不说：“COM 的 IDispatch 反射返回了 HRESULT:0x8002802B，我改用 C# Interop。”
- 要说：“我已经连上你电脑里的 SolidWorks，正在根据图纸生成模型，一两分钟就好。”
- 问尺寸时给默认答案让用户确认，而不是抛一堆开放式问题。例如：“立板高度 30 我按‘高出底板顶面 30’理解（总高 38），对吗？”

## 3. 第三步：写 plan.json 建模指令单

完整字段说明、圆弧与多轮廓示例见 `references/plan-format.md`。

### 坐标系约定（务必记牢）

- 模型三轴：**X = 左右宽度，Y = 上下高度（向上为正），Z = 前后深度（正前方为 +Z 或 -Z，选定后在同一份 plan 里保持一致）**。
- 草图**永远画在三个内置基准面上**（引擎自动用 `StartOffset` 精确偏移到目标区间，避免参考平面累积误差）：

| `plane` | 平面 | 2D 坐标 `(u, v)` 含义 | 起止轴 `from/to` 对应的模型轴 |
|---|---|---|---|
| `Top` | XZ 平面（Y=0） | `u = X`，`v = Z` | **Y**（高度） |
| `Front` | XY 平面（Z=0） | `u = X`，`v = Y` | **Z**（深度） |
| `Right` | YZ 平面（X=0） | `u = Y`，`v = Z` | **X**（宽度） |

### 建模结构策略（非常实用，避免拓扑失败）

1. **多用凸台拉伸（extrude）拼整体，切除（cut）只用来做通孔和槽**：
   - 复杂外轮廓（如带圆角的 L 形底座、U 形门架）优先用 **`polygon` 的 `segments`（直线 + `arc` 圆弧）画成一条闭合轮廓一次拉伸**，或者拆成 2～3 个简单矩形凸台分别拉伸（只要相交或重叠就会被 SolidWorks 自动合并成一个实体）。
   - 立板上的斜面、门形立板的左右腿 + 顶梁，拆成简单凸台拼比硬画复杂多边形稳得多。
2. **通孔优先用 `mode: "through_both"`**（沿指定轴双向贯穿切除，不指定 `from/to`），只要孔所在的轴线上除了目标板件外没有别的实心结构，就不会误伤——不需要算起始偏移。
3. **盲槽/局部台阶用 `mode: "range"` 指定 `from` 和 `to`**（模型坐标，单位 mm，顺序不限，引擎自动取 `min~max`）。
4. **需要带孔的耳板**：先拉伸不带孔的轮廓，再用 `through_both` 或 `range` 切圆孔。

## 4. 第四步：预检 → 运行建模 → 验证

### 4.1 建模前预检（必做，2 秒）

```bash
python scripts/verify_plan.py --plan "<草稿目录>/plan.json" --check-only
```

它会提前抓出：轮廓不闭合、圆弧缺中间点、矩形/拉伸厚度为 0、多圆环导致漏切、空计划等。有报错先改 JSON，不要直接扔给 SolidWorks。

### 4.2 运行建模

先确保 SolidWorks 已打开（若没开，`run_sw.ps1` 加 `-AllowLaunch` 会自动启动并等待；若启动卡在弹窗，脚本会明确报错让你请用户看一眼屏幕）。

```bash
powershell -NoProfile -ExecutionPolicy Bypass -File "<skill路径>/scripts/run_sw.ps1" -Plan "<草稿目录>/plan.json" -DraftDir "<草稿目录>" -AllowLaunch
```

参数说明：
- `-DraftDir`：编译产物 `SwBuilder.exe` 和 `SolidWorks.Interop.*.dll` 的存放目录，**一定传草稿目录**，绝不要传成品目录！
- `-AllowLaunch`：可选，若 SolidWorks 未运行则自动启动。
- 若 SolidWorks 装在非默认盘/非 C 盘，加 `-SwExe "F:\Program Files\SOLIDWORKS Corp\SOLIDWORKS\SLDWORKS.exe"`。

### 4.3 建模后验收（三道关，缺一不可）

1. **看日志和包围盒（不要只看体积！）**：
   - 检查终端输出和草稿目录的日志文件：是否有 `FATAL` 或 `拉伸返回 NULL`。
   - 日志里每一步都打印了 `box=bodies=N x[...] y[...] z[...]`，核对**关键尺寸范围**（例如底板宽是否正好 72、立板高度是否到位）以及最终 `Bodies` 是否为 **1**（除非设计本身就是分离多实体，否则单零件必须 `Bodies=1`）。
   - 为什么强调包围盒：拉伸方向反了但长度一样时，总体积增量可能完全相同，只有包围盒能抓出来！
2. **运行产物验收脚本**：
   ```bash
   python scripts/verify_plan.py --plan "<草稿目录>/plan.json" --check-output
   ```
3. **拼图对照原图，让用户当裁判（最重要的一步）**：
   用 `scripts/compare_views.py` 把原图和导出的主视/俯视/左视拼成一张并排大图，放在草稿目录：
   ```bash
   python scripts/compare_views.py --reference "<原图路径>" --views "<成品>/xxx_主视图.png" "<成品>/xxx_俯视图.png" "<成品>/xxx_左视图.png" --labels "主视图" "俯视图" "左视图" --out "<草稿目录>/模型对照图.jpg"
   ```
   **你自己先用 read 工具查看这张对照图**，确认外形轮廓、孔槽位置无明显偏差，然后连同模型预览一起发给用户。

## 5. 出错时的安全处理

- **绝对不要强杀正在执行 COM 调用的进程**（`Stop-Process` 杀掉 SwBuilder.exe 会连带导致 SolidWorks 崩溃退出！）。如果程序超时，先检查是否有残留的 `SwBuilder.exe` 或 PowerShell 子进程在跑，先看 `sw_run_log.txt` 最后停在哪一步，用正常 COM 关闭文档而不是强杀。
- **不要反复新建/删除测试文档做方向试错**：本引擎的方向规律已经在真实 SolidWorks 上测死并写进代码，正常情况直接一次建对。如果你在别的 SolidWorks 版本上怀疑方向不对，新建一份只有单个测试块的 plan.json 跑一次，看 `box` 输出即可，**永远不要在正式零件上试错了再删特征**（删特征容易连带删除子特征或父基准面）。
- **成品目录出现 `~$xxx.SLDPRT` 小文件**：这是 SolidWorks 打开该文件时的锁文件，正常关闭文档后自动消失，不要手动强删。
- **命名与打包**：源文件命名按用户作业要求（常见为 `学号+姓名+题号` 或 `学号姓名_题号`），用户没特别要求时用 `prepare_project.py` 的命名即可。除非用户明确要求，**不要替用户做压缩打包**（很多老师会要求学生自己打包提交）。

## 随附文件索引

- `scripts/prepare_project.py`：初始化草稿/成品目录并生成模板 plan.json。
- `scripts/verify_plan.py`：建模前预检 plan.json、建模后验收产物完整性。
- `scripts/compare_views.py`：把原图与模型视图拼成并排对照图（放草稿目录供用户审阅）。
- `scripts/run_sw.ps1`：自动定位 SolidWorks Interop DLL 和 csc.exe，编译并运行建模器。
- `scripts/SwCore.cs` / `scripts/SwBuilder.cs`：C# 建模核心与 JSON 执行器（内嵌 JSON 解析器，无需安装任何第三方 NuGet 包）。
- `assets/plan.example.json`：一个完整的 bracket 示例（底板 + 立板 + 通孔 + 盲槽 + 圆角轮廓）。
- `references/plan-format.md`、`references/dimension-reading.md`、`references/pitfalls.md`：详细手册与踩坑实录。