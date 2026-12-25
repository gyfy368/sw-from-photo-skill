"""
verify_plan.py - Static pre-flight check for plan.json and post-build deliverable verification.

Two modes:
  1) Before modeling:  python verify_plan.py --plan plan.json --check-only
  2) After modeling:   python verify_plan.py --plan plan.json --check-output

Checks catch the common silent-failure mistakes before they waste 1-2 minutes of SolidWorks runtime.
"""
import argparse
import json
import os
import sys

_CURRENT_PLAN_PATH = None


def check_plan(plan_path):
    errors = []
    warnings = []
    try:
        with open(plan_path, "r", encoding="utf-8-sig") as f:
            plan = json.load(f)
    except Exception as e:
        return None, [f"plan.json 无法解析（确保是 UTF-8 编码的合法 JSON，无多余逗号）：{e}"], []

    out_part = plan.get("output_part")
    if not out_part:
        errors.append("缺少 output_part（.SLDPRT 目标保存路径）。")
    else:
        prod_dir = os.path.dirname(os.path.abspath(out_part))
        if "草稿" in prod_dir:
            warnings.append(f"output_part 指向了含「草稿」的目录：{out_part}（源文件通常应放到成品目录）。")
        if not out_part.lower().endswith(".sldprt"):
            errors.append(f"output_part 必须以 .SLDPRT 结尾：{out_part}")

    ops = plan.get("ops")
    if not isinstance(ops, list) or len(ops) == 0:
        errors.append("ops 为空：至少需要一个 extrude（拉伸凸台）或 cut（切除）步骤。")
        return plan, errors, warnings

    has_extrude = False
    for idx, op in enumerate(ops):
        tag = f"ops[{idx}]({op.get('label', op.get('op', '?'))})"
        t = str(op.get("op", "")).lower()
        if t not in ("extrude", "cut"):
            if t in ("newpart", "hide_planes"):
                warnings.append(f"{tag}：SwBuilder 会在建模前后自动处理新零件和隐藏参考线，一般不需要 {t} 步骤。")
                continue
            errors.append(f"{tag}：不支持的 op 类型 '{t}'（支持 extrude / cut）。")
            continue
        plane = str(op.get("plane", "Top")).lower()
        if plane not in ("top", "上视", "front", "前视", "right", "右视"):
            errors.append(f"{tag}：plane 应为 Top / Front / Right（当前是 {op.get('plane')}）。")

        if t == "extrude":
            has_extrude = True
        # Check from/to when present
        if "from" in op and "to" in op:
            try:
                a, b = float(op["from"]), float(op["to"])
                if abs(b - a) < 1e-3:
                    errors.append(f"{tag}：from 和 to 相等（{a}），拉伸/切除深度为 0！")
                if t == "cut" and str(op.get("mode", "range")).lower() == "range":
                    # Warn if cutting interval looks far away from solid (hard to know statically, check magnitude)
                    if abs(b - a) > 500:
                        warnings.append(f"{tag}：盲切深度 {abs(b-a)} mm 很大，确认是否想用 through_both（双向贯通切）。")
            except Exception:
                errors.append(f"{tag}：from/to 必须是数字。")
        elif t == "cut" and str(op.get("mode", "through_both")).lower() == "range":
            if "to" not in op:
                errors.append(f"{tag}：盲切(mode=range) 必须指定 from 和 to（模型坐标轴方向起止位置，单位 mm）。若做通孔请用 mode='through_both'。")

        # Validate shapes (shape-level or shapes array)
        shapes = op.get("shapes")
        shape_list = shapes if isinstance(shapes, list) and shapes else [op]
        for si, sh in enumerate(shape_list):
            sk = str(sh.get("shape", "rect")).lower()
            prefix = f"{tag} 轮廓#{si}" if len(shape_list) > 1 else tag
            if sk == "circle":
                r = sh.get("r")
                if not isinstance(r, (int, float)) or r <= 0:
                    errors.append(f"{prefix}：圆半径 r 必须为正数（当前 r={r}）。")
            elif sk == "rect":
                vals = [sh.get(k) for k in ("u1", "v1", "u2", "v2")]
                if any(not isinstance(v, (int, float)) for v in vals):
                    errors.append(f"{prefix}：rect 需要 u1, v1, u2, v2 四个数值坐标。")
                elif abs(vals[2] - vals[0]) < 1e-4 or abs(vals[3] - vals[1]) < 1e-4:
                    errors.append(f"{prefix}：矩形宽度或高度为 0（检查 u1/u2, v1/v2）。")
            elif sk in ("poly", "polygon"):
                segs = sh.get("segments")
                pts = sh.get("points")
                if segs:
                    for sj, sg in enumerate(segs):
                        for k in ("u1", "v1", "u2", "v2"):
                            if not isinstance(sg.get(k), (int, float)):
                                errors.append(f"{prefix} 线段#{sj} 缺少数值参数 {k}。")
                        if sg.get("type") == "arc":
                            for k in ("um", "vm"):
                                if not isinstance(sg.get(k), (int, float)):
                                    errors.append(f"{prefix} 圆弧#{sj} 缺少中间点坐标 {k}（um, vm）。")
                    # Check continuity of segment chain: end point of seg k == start of seg k+1 (or first point for last seg)
                    n = len(segs)
                    for sj in range(n):
                        end_u, end_v = segs[sj].get("u2"), segs[sj].get("v2")
                        nxt = segs[(sj + 1) % n]
                        st_u, st_v = nxt.get("u1"), nxt.get("v1")
                        if isinstance(end_u, (int, float)) and isinstance(st_u, (int, float)):
                            gap = ((end_u - st_u) ** 2 + (end_v - st_v) ** 2) ** 0.5
                            if gap > 0.05:
                                errors.append(f"{prefix} 轮廓未闭合：第 {sj} 段终点 ({end_u},{end_v}) 与第 {(sj+1)%n} 段起点 ({st_u},{st_v}) 不重合（间距 {gap:.2f}mm）。")
                elif pts:
                    if len(pts) < 3:
                        errors.append(f"{prefix}：多边形至少需要 3 个点。")
                else:
                    errors.append(f"{prefix}：polygon 需要提供 points 或 segments。")
            else:
                errors.append(f"{prefix}：未知 shape '{sk}'（支持 rect / circle / polygon）。")

    # Optional dimension display fields
    if "show_dimensions" in plan and not isinstance(plan["show_dimensions"], bool):
        errors.append("show_dimensions 应为 true 或 false（布尔值）。")
    dp = plan.get("dim_picks")
    if dp is not None:
        if not isinstance(dp, list):
            errors.append("dim_picks 必须是数组（或省略让其自动挑选）。")
        else:
            for di, d in enumerate(dp):
                tag = f"dim_picks[{di}]"
                if not isinstance(d, dict):
                    errors.append(f"{tag} 必须是对象，如 {{\"sketch\":0,\"kind\":\"H\",\"value\":64}}")
                    continue
                sk_i = d.get("sketch", 0)
                if not isinstance(sk_i, int) or sk_i < 0:
                    errors.append(f"{tag}.sketch 应为非负整数（草图序号，第1个草图为0）。")
                k = str(d.get("kind", "H")).upper()
                if k not in ("H", "V", "CIRC", "ARC", "R"):
                    errors.append(f"{tag}.kind 应为 H（水平线长）/ V（竖直线长）/ CIRC（圆直径）/ ARC 或 R（圆弧半径）。")
                if "value" in d and (not isinstance(d["value"], (int, float)) or d["value"] <= 0):
                    errors.append(f"{tag}.value 应为正数（单位 mm）。")
                for ck in ("cu", "cv", "tx", "ty"):
                    if ck in d and not isinstance(d[ck], (int, float)):
                        errors.append(f"{tag}.{ck} 应为数值（单位 mm）。")

    if not has_extrude:
        errors.append("整个计划中没有任何 extrude（凸台拉伸），零件会是空的！")

    return plan, errors, warnings


def check_output(plan):
    errors = []
    warnings = []
    out_part = plan.get("output_part")
    export_dir = plan.get("export_dir") or os.path.dirname(out_part)
    prefix = plan.get("view_prefix", "view_")
    names = plan.get("view_names") or ["主视图.png", "俯视图.png", "左视图.png"]

    if not out_part or not os.path.exists(out_part):
        errors.append(f"未找到生成的零件文件：{out_part}")
    else:
        size = os.path.getsize(out_part)
        if size < 20000:
            errors.append(f"零件文件异常小（{size} 字节），可能模型为空或保存失败。")

    for vname in names:
        actual_name = vname if vname.startswith(prefix) else prefix + vname
        p = os.path.join(export_dir, actual_name)
        if not os.path.exists(p):
            errors.append(f"未找到导出的视图图片：{p}")
        elif os.path.getsize(p) < 5000:
            warnings.append(f"视图图片 {p} 体积很小（{os.path.getsize(p)} 字节），建议打开确认画面非空白。")

    # Check SW run log for NULL extrusions / FATAL errors
    plan_dir = os.path.dirname(os.path.abspath(_CURRENT_PLAN_PATH)) if _CURRENT_PLAN_PATH else ""
    log_candidates = [
        (os.path.join(plan_dir, "sw_run_log.txt") if plan_dir else ""),
        os.path.join(os.path.dirname(out_part), "sw_run_log.txt"),
        os.path.join(export_dir, "sw_run_log.txt"),
    ]
    for lp in log_candidates:
        if lp and os.path.exists(lp):
            txt = open(lp, "r", encoding="utf-8", errors="ignore").read()
            if "FATAL:" in txt or "Extrude" in txt and "-> NULL" in txt:
                errors.append(f"建模日志 {lp} 中记录了失败或 NULL 特征，请查看日志详情。")
            break

    return errors, warnings


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--plan", required=True)
    ap.add_argument("--check-only", action="store_true")
    ap.add_argument("--check-output", action="store_true")
    args = ap.parse_args()

    global _CURRENT_PLAN_PATH
    _CURRENT_PLAN_PATH = args.plan
    plan, errs, warns = check_plan(args.plan)
    if args.check_output and plan is not None:
        oe, ow = check_output(plan)
        errs += oe
        warns += ow

    for w in warns:
        print(f"[提醒] {w}")
    for e in errs:
        print(f"[错误] {e}")

    if errs:
        print(f"\n预检/验收未通过，共 {len(errs)} 个错误。请先修复再运行建模。")
        sys.exit(1)
    print(f"\n检查通过（{len(warns)} 条提醒，0 个错误）。")
    sys.exit(0)


if __name__ == "__main__":
    main()
