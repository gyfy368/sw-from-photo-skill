# sw-from-photo — 纸上机械图纸照片转 SolidWorks 三维模型（AI Skill）

![示例模型](assets/example-preview.png)

把一张**纸上拍的机械零件图 / 手绘轴测图 / 课本习题图**发给 AI，让它在**你电脑里的 SolidWorks** 中自动把三维零件建出来，并输出 `.SLDPRT` 源文件和标准三视图截图（源文件默认自动精挑几个关键尺寸并在打开时显示）。

本技能是一个遵循 [Agent Skills 规范](https://agentskills.io) 的 `SKILL.md` 技能包，可在 **Claude Code、MiniMax Code、Codex 等支持 Agent Skills 的 AI 编程助手**中使用。

## 它适合谁
- 机械制图 / 工程制图课学生：手上有纸质作业照片，需要交 SolidWorks 三维源文件。
- **AI 和编程小白**：不需要会写代码、不需要懂 SolidWorks API，只要把图纸照片发给 AI 并装上这个 skill。

## 为什么它好用（踩过坑后的结论）
市面上常见的做法是 AI 控制鼠标在 SolidWorks 里点菜单，或者找各种第三方 SolidWorks MCP。实际用下来：
- **鼠标点击**：慢、容易点错、窗口缩放后坐标全废。
- **第三方 MCP**：底层同样调 SolidWorks COM 接口，多包一层网络协议不会更快也不会更稳。

本 skill 采用一条更直接、已在本机 SolidWorks 2020 SP5 上实测跑通的路径：

> **图纸照片 → 尺寸判读 → 生成一份 `plan.json` 建模指令单 → 预检脚本检查轮廓/尺寸合法性 → C# 编译独立程序直接驱动本机 SolidWorks → 自动建出单实体零件并导出三视图 → 原图与模型并排拼图对比验收。**

自带一套稳定可靠的 C# 建模引擎（约 300 行），内嵌 JSON 解析器，**零第三方依赖**（不需要 pip 装包、不需要装 NuGet、不需要装 MCP 服务器）。

## 前置条件（只需要这几样，绝大多数装了 SolidWorks 的 Windows 电脑都已经有了）
1. Windows 10 / 11，已安装 **SolidWorks**（本技能在 SolidWorks 2020 SP5 上开发并实测，理论上支持 2018～2025 各版本）。
2. Windows 自带的 **.NET Framework 4.x 编译器 `csc.exe`**（路径 `C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe`，系统自带）。
3. **Python 3**（用于目录初始化、JSON 预检和拼图对比脚本；如果用 AI 助手让它跑，直接告诉 AI 你的 Python 路径即可）。

## 安装方法（给小白）

### 方法一：直接下载本仓库放进你的 AI 技能目录
1. 点击 GitHub 页面右上角绿色 **Code → Download ZIP**，下载并解压。
2. 把解压得到的文件夹（确保里面有 `SKILL.md`）复制到你的 AI 工具的技能目录：
   - **Claude Code**：`C:\Users\<你的用户名>\.claude\skills\sw-from-photo\`
   - **MiniMax Code**：复制后告诉你的 AI：“把这个文件夹安装成技能”即可；
   - **Codex 等支持 AGENTS/skills 的工具**：放进对应的 `skills/sw-from-photo/` 目录。

### 方法二：让 AI 帮你装（最省事）
打开你的 AI 助手，对它说：
> 帮我安装这个 GitHub 仓库里的 skill：https://github.com/gyfy368/sw-from-photo-skill ，装好后我发一张机械图纸照片让你用 SolidWorks 建模。

## 怎么用（小白示例）
把图纸照片放到电脑里，然后对 AI 说：

> 帮我把这张图在 SolidWorks 里建出来，图纸路径是 `D:\作业\P46 4-2.jpg`。帮我分好草稿和成品文件夹，最后给我 `.SLDPRT` 源文件和三视图。

AI 会自动执行：
1. 在你的目录下建立 `草稿/<题名>草稿` 和 `成品/<题名>成品`（如果你自己已经分好文件夹，它会尊重你现有的目录）；
2. 读图识别尺寸，拿不准的关键尺寸会列成简短选项问你（不会对着图片死磕半小时）；
3. 生成 `plan.json` 并预检，然后调用 `run_sw.ps1` 自动建模；
4. 导出 `.SLDPRT` 和视图 PNG 到成品目录，并生成一张**原图 vs 模型视图**的并排对比图放在草稿目录让你检查。

## 手动命令行用法（不通过 AI 也能跑）

如果你已经有了一份 `plan.json`（格式见 `references/plan-format.md`，示例见 `assets/plan.example.json`）：

```powershell
# 1. 建模前预检（抓轮廓未闭合、深度为0、漏参数等低级错误）
python scripts/verify_plan.py --plan path/to/plan.json --check-only

# 2. 一键编译并连接 SolidWorks 建模（-DraftDir 传草稿目录放编译产物，-AllowLaunch 表示若 SW 没开会自动启动）
powershell -NoProfile -ExecutionPolicy Bypass -File scripts/run_sw.ps1 `
  -Plan path/to/plan.json `
  -DraftDir path/to/draft_folder `
  -AllowLaunch

# 3. 建模后验收产物是否齐全
python scripts/verify_plan.py --plan path/to/plan.json --check-output
```

## 目录与文件结构
```
sw-from-photo/
├── SKILL.md                      # AI 读取的主技能说明（工作流、话术、目录规范）
├── README.md                     # 本文件
├── assets/
│   ├── example-preview.png       # 示例模型渲染图
│   └── plan.example.json         # 可运行的示例建模指令单
├── references/
│   ├── plan-format.md            # plan.json 全部字段与坐标系说明
│   ├── dimension-reading.md      # 手绘斜二测图与印刷图的尺寸判读方法
│   └── pitfalls.md               # 13 条血泪踩坑实录（COM 参数、编码、方向等）
└── scripts/
    ├── SwCore.cs                 # SolidWorks 建模核心（C# / 官方 Interop）
    ├── SwBuilder.cs              # JSON 执行器 + 内置自检（内嵌 JSON 解析器）
    ├── run_sw.ps1                # 自动定位 Interop DLL 与 csc.exe 并编译运行
    ├── prepare_project.py        # 自动建立草稿/成品分离目录
    ├── verify_plan.py            # 建模预检与产物验收
    └── compare_views.py          # 原图与模型视图并排对照拼图
```

## 常见问题（FAQ）

- **提示找不到 `SolidWorks.Interop.sldworks.dll`？**
  `run_sw.ps1` 会自动从运行中的 SW 进程路径和 `C/D/E/F:\Program Files\SOLIDWORKS Corp\SOLIDWORKS` 查找。若你的 SolidWorks 装在特殊路径，手动在 `run_sw.ps1` 里用 `-SwExe "<你的路径>\SLDWORKS.exe"` 指定即可。
- **建模超时或卡住了怎么办？**
  先打开 `sw_run_log.txt`（在 `output_part` 同目录下）看最后停在哪一步。**千万不要直接强杀正在运行 COM 的 `SwBuilder.exe` 或 PowerShell 进程**——强杀会连带把 SolidWorks 搞崩。正确做法是先查看 SW 窗口是否有弹窗（如模板选择、文件保存提示）挡住了，人工点掉弹窗让它跑完。
- **为什么成品目录里有 `~$` 开头的文件？**
  那是 SolidWorks 打开文档时的锁文件，正常关闭 SolidWorks 里的文档后会自动消失，不影响你的 `.SLDPRT`。
- **本技能会自动压缩打包交作业吗？**
  默认不打包，除非你主动要求——很多课程要求同学自己打包并上传教学平台。

## License
MIT License（见 `LICENSE`）。欢迎 Star、Fork 和提 Issue 反馈你遇到的 SolidWorks 版本兼容问题。