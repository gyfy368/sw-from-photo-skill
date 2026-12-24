"""
prepare_project.py - Scaffold draft/deliverable folders for a SolidWorks modeling task.

Creates (if missing) a clean separation between drafts and deliverables so beginners never mix
intermediate scripts, debug images, or test models with final .SLDPRT and view images.

Default layout (customizable via --draft-root / --prod-root):
  <workspace>/
    草稿/<task_label>/        (drafts: plan.json, compiled exe, logs, overlay checks)
    成品/<task_label>/        (deliverables: .SLDPRT source + view PNGs)

Usage:
  python prepare_project.py --workspace "D:/sw作业" --task "P46 4-2" [--prod-views 3|4] [--id-name "26040517曾思远"] [--copy-image "path/to/ref.jpg"]

Prints a JSON summary to stdout so the calling AI can read exact paths.
"""
import argparse
import json
import os
import shutil
import sys

VIEW_SETS = {
    3: ["主视图", "俯视图", "左视图"],          # Standard Chinese engineering three-view set (第一角法)
    4: ["主视图", "俯视图", "左视图", "轴测图"],  # Include isometric for extra clarity
}


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--workspace", required=True, help="Parent folder for the task (e.g. homework folder)")
    ap.add_argument("--task", required=True, help="Task name / drawing label, e.g. 'P46 4-2'")
    ap.add_argument("--draft-root", default="草稿", help="Draft root folder name or absolute path")
    ap.add_argument("--prod-root", default="成品", help="Deliverable root folder name or absolute path")
    ap.add_argument("--prod-views", type=int, default=3, choices=[3, 4])
    ap.add_argument("--id-name", default="", help="Optional '<id><name>_' prefix for SLDPRT filename, e.g. '20230001张三_'")
    ap.add_argument("--copy-image", default="", help="Optional reference image path to copy into the draft folder (never moves original)")
    args = ap.parse_args()

    ws = os.path.abspath(args.workspace)
    draft_root = args.draft_root if os.path.isabs(args.draft_root) else os.path.join(ws, args.draft_root)
    prod_root = args.prod_root if os.path.isabs(args.prod_root) else os.path.join(ws, args.prod_root)

    draft_dir = os.path.join(draft_root, f"{args.task}草稿")
    prod_dir = os.path.join(prod_root, f"{args.task}成品")
    os.makedirs(draft_dir, exist_ok=True)
    os.makedirs(prod_dir, exist_ok=True)

    part_name = f"{args.id_name}{args.task}.SLDPRT"
    part_path = os.path.join(prod_dir, part_name)

    views = VIEW_SETS[args.prod_views]
    view_files = [f"{args.task}_{v}.png" for v in views]

    # plan.json template written to draft folder
    plan = {
        "output_part": part_path.replace("\\", "/"),
        "export_dir": prod_dir.replace("\\", "/"),
        "view_prefix": f"{args.task}_",
        "views": ["*前视", "*上视", "*左视"] + (["*等轴测"] if args.prod_views == 4 else []),
        "view_names": view_files,
        "ops": [
            {
                "op": "extrude",
                "label": "示例底板（请按图纸修改或删除）",
                "plane": "Top",
                "from": 0,
                "to": 8,
                "shape": "rect",
                "u1": -30,
                "v1": -20,
                "u2": 30,
                "v2": 20
            }
        ]
    }
    plan_path = os.path.join(draft_dir, "plan.json")
    if not os.path.exists(plan_path):
        with open(plan_path, "w", encoding="utf-8") as f:
            json.dump(plan, f, ensure_ascii=False, indent=2)

    copied_image = None
    if args.copy_image and os.path.exists(args.copy_image):
        dst = os.path.join(draft_dir, "reference_" + os.path.basename(args.copy_image))
        shutil.copy2(args.copy_image, dst)  # copy only; original untouched
        copied_image = dst

    # Prevent SolidWorks from writing ~$ lock files confusion: deliverables folder only gets final exports.
    summary = {
        "workspace": ws,
        "draft_dir": draft_dir,
        "prod_dir": prod_dir,
        "plan_path": plan_path,
        "part_path": part_path,
        "view_files_in_prod": view_files,
        "copied_reference": copied_image,
    }
    print(json.dumps(summary, ensure_ascii=False, indent=2))


if __name__ == "__main__":
    main()
