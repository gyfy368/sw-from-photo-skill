# 血泪踩坑清单（这些错误在本技能开发中真实发生过，全部已规避）

## 1. 环境与通信层面

### 坑 1：用鼠标 GUI 自动化（computer use）建模
- **现象**：SolidWorks 后台点击无效；菜单下拉点不开；坐标随窗口状态失效；智能尺寸标出来显示 `0.07`（米制单位显示问题）。
- **结论**：彻底放弃鼠标 GUI 建模，改走 SolidWorks COM API（通过官方 `SolidWorks.Interop.sldworks.dll` 强类型调用）。

### 坑 2：试图找/装 SolidWorks MCP
- 本机没有现成 SolidWorks MCP，第三方 MCP 底层也是调同一套 COM API。直接用官方 Interop 编译独立程序最快最可控。

### 坑 3：在 PowerShell 会话里直接 `Add-Type` 跑 COM 建模，外层 bash 超时强杀
- **现象**：外层命令 120 秒超时后，PTC 或 bash 把 PowerShell 进程强行终止，正在处理 COM 调用的 SolidWorks 直接崩溃退出（弹崩溃报告窗口）。
- **结论**：**建模代码必须编译成独立 `.exe` 运行**（通过 `run_sw.ps1` 调用 `csc.exe` 编译），不在承载超时的 shell 会话里直接跑。并且外壳给足超时时间（180 秒以上）。

### 坑 4：`Environment` 命名空间冲突
- `SolidWorks.Interop.sldworks` 里也有一个 `Environment` 类型。在 C# 里写 `Environment.GetFolderPath` 会编译报错“Environment 是 System.Environment 和 SolidWorks... 之间不明确的引用”。
- **规避**：所有 `Environment.` 一律写 `System.Environment.`。

### 坑 5：在正式建模中途反复 `NewDocument` / `CloseDoc` 做方向探针
- **现象**：连续新建/关闭十几个临时文档时，SW 打开模板的异步速度变慢，`App.ActiveDoc` 可能返回已关闭旧文档的缓存包装对象（`GetTitle()` 还能返回字符串，但 `FirstFeature()` 抛 `RPC_E_DISCONNECTED` 或 `NullReferenceException`），最终导致 SW 卡死或崩溃。
- **结论**：`SwCore.cs` **彻底取消运行期方向探针和偏移参考平面**，全部在**内置三基准面（Top/Front/Right）上画草图**，用实测验证过的 `StartOffset` 数学公式一次计算拉伸和切除区间，建模中途不新建多余测试文档、不关闭任何文档（只新建当前这一个正式文档并保留打开）。

### 坑 6：PowerShell 字符串编码损坏中文路径
- 在 bash 工具里用 `Get-Content` / `Set-Content` 处理含中文的 `.py` 或 `.cs` 文件时，若不加显式编码或经过多层转义，中文会变成 `宸ョ▼鍒跺浘` 这样的乱码，导致 C# 字符串末尾 `"` 把引号转义掉甚至编译失败。
- **规避**：所有写文件/改文件操作统一用 `write` / `edit` 工具或 Python 脚本（`open(..., encoding='utf-8')`），PowerShell 脚本 `.ps1` 存为 **UTF-8 with BOM**（PowerShell 5.1 读无 BOM 的中文脚本会按 ANSI 解析出错）。

## 2. SolidWorks API 参数细节

### 坑 7：`FeatureExtrusion` / `FeatureCut` 参数个数不对
- 凭记忆猜参数个数（比如给 `FeatureCut2` 传 20 个参数）会导致运行时 `TargetParameterCountException` 或 `DISP_E_PARAMNOTOPTIONAL`。
- **正确签名（SW 2020 / 强类型 Interop）**：
  - 拉伸用 `FeatureExtrusion2`（**23 参数**，含最后的 `T0, StartOffset, FlipStartOffset`）：
    `FeatureExtrusion2(Sd, Flip, Dir, T1, T2, D1, D2, Dchk1, Dchk2, Ddir1, Ddir2, Dang1, Dang2, OffsetReverse1, OffsetReverse2, TranslateSurface1, TranslateSurface2, Merge, UseFeatScope, UseAutoSelect, T0, StartOffset, FlipStartOffset)`
  - 切除用 `FeatureCut3`（**26 参数**，含装配作用域 3 个 bool 再加 `T0, StartOffset, FlipStartOffset`）：
    `FeatureCut3(Sd, Flip, Dir, T1, T2, D1, D2, Dchk1, Dchk2, Ddir1, Ddir2, Dang1, Dang2, OffsetReverse1, OffsetReverse2, TranslateSurface1, TranslateSurface2, NormalCut, UseFeatScope, UseAutoSelect, AssemblyFeatureScope, AutoSelectComponents, PropagateFeatureToParts, T0, StartOffset, FlipStartOffset)`

### 坑 8：`FeatureCut2`（23 参数）带偏移调用失败 / 返回 NULL
- `FeatureCut2` 末尾是 `AssemblyFeatureScope, AutoSelectComponents, PropagateFeatureToParts` 三个布尔值，**不接受偏移参数**。带偏移必须用 `FeatureCut3`（26 参数）。
- `FeatureCut`（20 参数）不支持起始偏移（偏移必须靠 `T0=3` 的 `FeatureCut3`）。

### 坑 9：`SMgr.AddToDB = true` 导致圆拉伸或切除返回 NULL
- 在 `AddToDB=true` 模式下直接 `CreateCircleByRadius` 然后 `EndSketch` 再拉伸/切除圆，极易返回 `null`（几何位置映射异常）；而在正常模式 `AddToDB=false` 下绘制完全正常。
- **规避**：`BeginSketch` 里固定 `SMgr.AddToDB = false; SMgr.DisplayWhenAdded = true;`。

### 坑 10：一个草图里画多个圆或相交轮廓导致漏切或拉伸 NULL
- 一个草图里画两个 φ9 圆做双向切除，只切出了一个（体积只减了一半）！
- 外轮廓和内部圆环同时放一个草图做凸台拉伸，返回 `null`。
- 轮廓线交叉/重叠（如桥接梯形与大圆轮廓重叠画在同一个草图里）会报轮廓自交失败。
- **规避**：
  1. **一步一个圆孔**：多个孔拆成多个 `cut` 步骤逐个切。
  2. 多个相交或相邻的凸台**拆成独立的 `extrude` 步骤**分别拉伸，让 SolidWorks 实体合并（Merge=true）自动并成一体，不要在同一草图里画重叠轮廓。
  3. 需要精确外轮廓且不想有内部接缝线时，用**一条闭合无重叠的外轮廓多边形/圆弧序列**一次拉伸。

## 3. 验收层面

### 坑 11：只看体积变化，漏掉方向反了的位置错误
- 拉伸方向反了但长度对，体积增量一模一样；之后再双向切个孔，总体积竟然也能凑得和理论值一模一样，但零件位置完全错了。
- **规避**：建模时 `SwCore` 每一步都打印 `box=bodies=N x[...] y[...] z[...]`，验收时必须核对包围盒数值！`verify_plan.py` 预检轮廓闭合性，最后用 `compare_views.py` 和原图并排对照。

### 坑 12：辅助参考基准面出现在导出视图里
- 如果用了 `InsertRefPlane`，那些黄色大方框会挡住导出的 PNG 截图。
- **规避**：`SwCore` 只用内置基准面（默认隐藏）；若用户自己创建过参考平面，导出视图前可调 `BlankRefGeom()` 隐藏。另外导出的视图可用 `ViewZoomtofit2()` 保证模型居中放大。

### 坑 13：凸台只共边/共面接触导致 FeatureExtrusion2 返回 NULL
- 示例：立板 `Z` 范围是 `[-20, -12]`，三角肋板底边也画在 `Z=-12` 往外延伸，二者只在 `Z=-12` 一条直线上相交，拉伸返回 NULL。
- **规避**：相邻凸台的重叠区往对方内部延伸 1～3mm（拉伸起点 `from` 也往对方内部偏 1mm），靠实体并集合并，外形不会多出东西。

## 4. 尺寸显示层面（自动显示精挑尺寸时必看）

### 坑 14：`ShowFeatureDimensions` 用在拉伸特征上会把起始偏移参数一起显示
- **现象**：想显示板厚 8，对 Extrusion 调用 `ShowFeatureDimensions` 后，画面冒出 21、45、6、20 等数字——那是用偏移平面草图建模时留下的 `D19` 起始偏移参数，不是零件尺寸。
- **规避**：`ShowDimensions.cs` **只对草图特征（`ProfileFeature`）**调用 `ShowFeatureDimensions`，然后统一把非精挑清单内的可见尺寸用 `SelectByID2(dim.FullName, "DIMENSION", ...)` + `HideDimension()` 隐藏。

### 坑 15：`AddDimension` 前未关“输入尺寸值”开关 → 弹出模态框卡死整个 COM
- **现象**：调用 `doc.AddDimension(x,y,0)` 时弹出「修改」数值输入框，程序 120 秒超时不动。
- **规避**：运行前执行 `app.SetUserPreferenceToggle(10, false)`（`swInputDimValOnCreate`），并同时关掉 `96`、`100`。

### 坑 16：`HideDimension()` 是开关切换（Toggle），不是纯隐藏；`AddDimension` 返回值不是 `IDisplayDimension`
- **现象**：对一批尺寸反复循环调用 `HideDimension()`，结果隐藏了的又被重新打开；或者把 `AddDimension` 返回值强转为 `IDisplayDimension` 抛 `InvalidCastException`（它返回的是 `IDimension`）。
- **规避**：先把本次新增的 `DisplayDimension` 指针（`Marshal.GetIUnknownForObject`）收集到 `HashSet` 白名单，最后对**去重后的固定列表遍历一次**：非白名单且当前可见的才隐藏一次，白名单中不可见的才恢复显示。

### 坑 17：低内存警告弹窗与 `OpenDoc6` 非静默返回 null
- **现象**：内存紧张时 SolidWorks 弹「系统内存极低」警告框阻塞 COM；或 `OpenDoc6(path, 1, 0, ...)` 在 SW 内部残留对话框状态时返回 null（err=0）。
- **规避**：优先用 `OpenDoc6(path, 1, 1, "", ref err, ref err)`（`options=1` 即 `swOpenDocOptions_Silent`）打开；同时不要让两个同名 `.SLDPRT` 同时在 SolidWorks 里打开（SW 按文件名识别已开文档，同名会串实例或拒绝打开）。

### 坑 18：用 `Extension.SaveAs("xxx.png")` 导出视图后再调 `Save2` → 弹「保存文档失败」卡死 COM
- **现象**：导出完所有 PNG 视图后调用 `doc.Save2(false)`，弹出模态框「保存文档失败。」导致后台程序无限等待。
- **原因**：SolidWorks 的 `SaveAs`（包括导出图片）会改变文档内部的「当前文件路径」，导出 PNG 后文档的当前路径变成了最后那张 `.png`，此时 `Save2` 会尝试把零件另存为 `.png` 而失败。
- **规避**：先切好默认打开视角（如等轴测）、执行 `SaveAs(outPart)` 保存 `.SLDPRT`（验证返回 `err=0`），**之后再导出视图 PNG，导完绝不再调用 `Save2`**。若只是想让屏幕上的窗口回到等轴测，只调 `ShowNamedView2` + `ViewZoomtofit2` 即可（不影响已保存文件）。

### 坑 19：在草图内刚 `AddDimension` 的标签位置落在原点或被埋进实体里
- **现象**：`AddDimension(tx,ty,0)` 传了草图坐标，但重开文件后发现标签 `GetPosition()` 在 `(0,0,0)`（埋进零件看不见）或悬空引线极长。
- **规避**：先把零件 `SaveAs` 存盘成实体文件（文件支持状态下标注位置才能可靠持久化），然后读取 `ModelToSketchTransform.Inverse()` 把线段中点换算到模型三维坐标，沿草图平面内方向向外偏移约 28mm 后调 `IAnnotation.SetPosition(x,y,z)`（注意只沿草图平面内方向偏移，垂直草图方向会被 SolidWorks 拉回草图平面）。最后保存 `.SLDPRT` 再导出 PNG。
