using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Text;
using SolidWorks.Interop.sldworks;

// Reliable SolidWorks modeling core:
//  - Uses built-in reference planes ONLY (never creates/deletes offset planes)
//  - Uses StartOffset on FeatureExtrusion2 / FeatureCut3 with exact verified laws (no probing, no doc closing mid-build)
//  - Coordinates are in millimeters. Model frame: X (width), Y (height), Z (depth).
//    Plane "Top"   : sketch plane XZ at Y=0; 2D (u,v) = (X, Z); axis = Y.
//    Plane "Front" : sketch plane XY at Z=0; 2D (u,v) = (X, Y); axis = Z.
//    Plane "Right" : sketch plane YZ at X=0; 2D (u,v) = (Y, Z); axis = X.
//  Verified laws on SW 2020 SP5 (for all three built-in planes whose normal is +axis):
//    Extrusion (FeatureExtrusion2, Sd=true, Flip=false):
//      dir=false extrudes toward +axis, dir=true toward -axis.
//      StartOffset (T0=3, positive value off): fso=false starts at +off along axis, fso=true starts at -off along axis.
//    Cut (FeatureCut3, Sd=true, Flip=false):
//      fso=false (start at +off): di=true cuts [+off, +off+D], di=false cuts [+off-D, +off].
//      fso=true  (start at -off): di=true cuts [-off, -off+D], di=false cuts [-off-D, -off].
//    Unified blind cut rule for target interval [a,b] (a<b, S=offset>0, D=b-a>0, always di=true):
//      a>=0 -> fso=false, S=a
//      b<=0 -> fso=true,  S=-a
//    Unified blind extrude rule for [a,b] (a<b):
//      Start at a with dir = (a < b ? false : true) after offsetting to a: fso = (a<0), S=|a|, dir=false (toward +axis) when moving from a toward b>a.
public static class SwCore {
    [DllImport("ole32.dll")] static extern int GetRunningObjectTable(int reserved, out IRunningObjectTable prot);
    [DllImport("ole32.dll")] static extern int CreateBindCtx(int reserved, out IBindCtx ppbc);

    public static ISldWorks App;
    public static IModelDoc2 Doc;
    public static IFeatureManager FMgr;
    public static ISketchManager SMgr;

    public static string LogFile = "";
    public static void Log(string s) {
        Console.WriteLine(s);
        if (!string.IsNullOrEmpty(LogFile)) {
            try { File.AppendAllText(LogFile, DateTime.Now.ToString("HH:mm:ss.fff ") + s + "\r\n", new UTF8Encoding(false)); } catch {}
        }
    }

    static ISldWorks FindInRot() {
        IRunningObjectTable rot; GetRunningObjectTable(0, out rot);
        IEnumMoniker em; rot.EnumRunning(out em);
        IMoniker[] mon = new IMoniker[1]; IntPtr f = IntPtr.Zero;
        var names = new List<string>();
        while (em.Next(1, mon, f) == 0) {
            IBindCtx ctx; CreateBindCtx(0, out ctx);
            string n; try { mon[0].GetDisplayName(ctx, null, out n); } catch { continue; }
            if (n != null) names.Add(n);
        }
        foreach (string n in names) {
            if (n.StartsWith("SolidWorks_PID_") || n.StartsWith("SldWorks")) {
                IEnumMoniker em2; rot.EnumRunning(out em2);
                while (em2.Next(1, mon, f) == 0) {
                    IBindCtx ctx; CreateBindCtx(0, out ctx);
                    string n2; try { mon[0].GetDisplayName(ctx, null, out n2); } catch { continue; }
                    if (n2 == n) { object o; rot.GetObject(mon[0], out o); return (ISldWorks)o; }
                }
            }
        }
        return null;
    }

    public static string LocateSwExe() {
        foreach (var p in System.Diagnostics.Process.GetProcessesByName("SLDWORKS")) {
            try { string fn = p.MainModule.FileName; if (!string.IsNullOrEmpty(fn) && File.Exists(fn)) return fn; } catch {}
        }
        foreach (string root in new string[]{ @"C:\Program Files\SOLIDWORKS Corp", @"D:\Program Files\SOLIDWORKS Corp", @"E:\Program Files\SOLIDWORKS Corp", @"F:\Program Files\SOLIDWORKS Corp" }) {
            string p = Path.Combine(root, "SOLIDWORKS", "SLDWORKS.exe");
            if (File.Exists(p)) return p;
        }
        return null;
    }

    static string FindTemplate() {
        try { string p = App.GetUserPreferenceStringValue(8); if (!string.IsNullOrEmpty(p) && File.Exists(p)) return p; } catch {}
        string pd = Path.Combine(System.Environment.GetFolderPath(System.Environment.SpecialFolder.CommonApplicationData), "SolidWorks");
        if (Directory.Exists(pd)) {
            string[] all = Directory.GetFiles(pd, "*.prtdot", SearchOption.AllDirectories);
            foreach (string f in all) { string fn = Path.GetFileName(f).ToLower(); if ((fn.Contains("part") || fn.Contains("零件")) && !f.ToLower().Contains("mbd")) return f; }
            if (all.Length > 0) return all[0];
        }
        throw new Exception("找不到零件模板 (*.prtdot)。");
    }

    public static void Connect(bool allowLaunch, string explicitSwExe) {
        App = FindInRot();
        if (App == null && allowLaunch) {
            string exe = !string.IsNullOrEmpty(explicitSwExe) && File.Exists(explicitSwExe) ? explicitSwExe : LocateSwExe();
            if (string.IsNullOrEmpty(exe)) throw new Exception("找不到 SLDWORKS.exe，请先手动打开 SolidWorks 或传入 -SwExe 路径。");
            Log("SolidWorks 未运行，正在启动: " + exe);
            System.Diagnostics.Process.Start(exe);
            for (int i = 0; i < 90 && App == null; i++) {
                System.Threading.Thread.Sleep(2000);
                try { App = FindInRot(); if (App != null) { string r = App.RevisionNumber(); } } catch { App = null; }
            }
            if (App == null) throw new Exception("SolidWorks 启动超时（180秒）。请检查是否有启动弹窗挡住。");
            System.Threading.Thread.Sleep(5000);
            App = FindInRot();
        }
        if (App == null) throw new Exception("未检测到正在运行的 SolidWorks。请先打开 SolidWorks（或加 -AllowLaunch 自动启动）。");
        try { App.Visible = true; } catch {}
        Log("Connected to SolidWorks " + App.RevisionNumber());
    }

    static void SetDoc(IModelDoc2 d) {
        Doc = d; FMgr = d.FeatureManager; SMgr = d.SketchManager;
        try { Doc.SetUserPreferenceIntegerValue(9, 0); } catch {}
    }

    public static IModelDoc2 NewPart() {
        // Never close existing documents mid-run: just create a new part and switch to it.
        string tpl = FindTemplate();
        IModelDoc2 d = null;
        for (int i = 0; i < 5 && !IsLive(d); i++) {
            try { d = (IModelDoc2)App.NewDocument(tpl, 0, 0.0, 0.0); } catch (Exception e) { Log("NewDoc retry: " + e.Message); }
            if (!IsLive(d)) System.Threading.Thread.Sleep(1000);
        }
        if (!IsLive(d)) throw new Exception("NewDocument 创建零件失败");
        SetDoc(d);
        Log("New part: " + Doc.GetTitle());
        return d;
    }

    static bool IsLive(IModelDoc2 d) {
        if (d == null) return false;
        try { string t = d.GetTitle(); return !string.IsNullOrEmpty(t); } catch { return false; }
    }

    public static IFeature BuiltInPlane(string kind) {
        string cn = kind == "Top" ? "上视" : (kind == "Front" ? "前视" : "右视");
        IFeature f = (IFeature)Doc.FirstFeature();
        while (f != null) {
            if (f.GetTypeName2() == "RefPlane") {
                string n = f.Name;
                if (n.Contains(cn) || n.ToLower().Contains(kind.ToLower())) return f;
            }
            f = (IFeature)f.GetNextFeature();
        }
        throw new Exception("找不到内置基准面 " + kind);
    }

    static HashSet<string> beforeNames;
    static List<IFeature> AllSketches() {
        var list = new List<IFeature>();
        IFeature f = (IFeature)Doc.FirstFeature();
        while (f != null) { if (f.GetTypeName2() == "ProfileFeature") list.Add(f); f = (IFeature)f.GetNextFeature(); }
        return list;
    }

    public static void BeginOnBuiltIn(string kind) {
        try { if (SMgr.ActiveSketch != null) Doc.InsertSketch2(true); } catch {}
        Doc.ClearSelection2(true);
        beforeNames = new HashSet<string>();
        foreach (var s in AllSketches()) beforeNames.Add(s.Name);
        BuiltInPlane(kind).Select2(false, 0);
        Doc.InsertSketch2(false);
        SMgr.AddToDB = false;
        SMgr.DisplayWhenAdded = true;
    }

    public static IFeature EndSketch() {
        Doc.InsertSketch2(true);
        Doc.ClearSelection2(true);
        IFeature found = null;
        foreach (var f in AllSketches()) if (!beforeNames.Contains(f.Name)) found = f;
        if (found == null) throw new Exception("EndSketch: 未找到新建的草图特征");
        ISketch sk = (ISketch)found.GetSpecificFeature2();
        object[] segs = null;
        try { segs = (object[])sk.GetSketchSegments(); } catch {}
        int n = segs == null ? 0 : segs.Length;
        Log("Sketch " + found.Name + " segments=" + n);
        if (n == 0) throw new Exception("草图 " + found.Name + " 内没有线段");
        return found;
    }

    public static double[] ToSketchMM(double mx, double my, double mz) {
        ISketch sk = SMgr.ActiveSketch;
        if (sk == null) throw new Exception("当前没有活动草图");
        IMathUtility mu = (IMathUtility)App.GetMathUtility();
        MathPoint mp = (MathPoint)mu.CreatePoint(new double[]{ mx * 0.001, my * 0.001, mz * 0.001 });
        IMathTransform mt = sk.ModelToSketchTransform;
        MathPoint tp = (MathPoint)((IMathPoint)mp).MultiplyTransform(mt);
        double[] a = (double[])tp.ArrayData;
        return new double[]{ a[0], a[1], 0.0 };
    }

    public static void Line3(double x1,double y1,double z1, double x2,double y2,double z2) {
        double[] a = ToSketchMM(x1,y1,z1), b = ToSketchMM(x2,y2,z2);
        SMgr.CreateLine(a[0],a[1],0,b[0],b[1],0);
    }
    public static void Arc3(double x1,double y1,double z1, double xm,double ym,double zm, double x2,double y2,double z2) {
        double[] a = ToSketchMM(x1,y1,z1), m = ToSketchMM(xm,ym,zm), b = ToSketchMM(x2,y2,z2);
        SMgr.Create3PointArc(a[0],a[1],0,b[0],b[1],0,m[0],m[1],0);
    }
    public static void CircleR(double cx,double cy,double cz, double r, string planeKind) {
        double px = cx, py = cy, pz = cz;
        if (planeKind == "Right") py = cy + r; else px = cx + r;
        double[] c = ToSketchMM(cx,cy,cz), p = ToSketchMM(px,py,pz);
        SMgr.CreateCircle(c[0],c[1],0,p[0],p[1],0);
    }

    public static double[] P2To3(string kind, double c, double u, double v) {
        if (kind == "Top") return new double[]{ u, c, v };
        if (kind == "Front") return new double[]{ u, v, c };
        return new double[]{ c, u, v };
    }
    public static void P2Line(string kind, double c, double u1, double v1, double u2, double v2) {
        double[] a = P2To3(kind, c, u1, v1), b = P2To3(kind, c, u2, v2);
        Line3(a[0],a[1],a[2], b[0],b[1],b[2]);
    }
    public static void P2Arc(string kind, double c, double u1, double v1, double um, double vm, double u2, double v2) {
        double[] a = P2To3(kind, c, u1, v1), m = P2To3(kind, c, um, vm), b = P2To3(kind, c, u2, v2);
        Arc3(a[0],a[1],a[2], m[0],m[1],m[2], b[0],b[1],b[2]);
    }
    public static void DrawRectOnPlane(string kind, double c, double u1, double v1, double u2, double v2) {
        P2Line(kind, c, u1, v1, u2, v1); P2Line(kind, c, u2, v1, u2, v2);
        P2Line(kind, c, u2, v2, u1, v2); P2Line(kind, c, u1, v2, u1, v1);
    }

    static IFeature lastSketch;
    public static IFeature StartRangeSketch(string kind, double ignoredPlaneCoord) {
        BeginOnBuiltIn(kind); // Always draw on built-in plane at 0; offset handled analytically in ExtrudeRange/CutRange
        return null;
    }
    public static void FinishRangeSketch() { lastSketch = EndSketch(); }

    // Extrude interval [fromMM, toMM] (a < b). Direction along axis is dir=false (+axis) or dir=true (-axis).
    public static IFeature ExtrudeRange(string kind, string axis, double fromMM, double toMM, string label) {
        double a = Math.Min(fromMM, toMM), b = Math.Max(fromMM, toMM);
        if (b - a < 1e-4) throw new Exception(label + ": 拉伸厚度为 0");
        // Start at a (or b when cutting backwards not needed here; extrude from a toward b (+axis) if a>=0? Better: always extrude from lower bound a toward +axis! dir=false always -> covers [S, S+D] with S=a when a>=0; for a<0 use fso=true (start at -S) and dir=false (toward +axis) -> covers [-S, -S+D] = [a, a+D] = [a, b] since -S=a => S=-a!)
        // Verify with extrusion law: StartOffset S with fso=true means start at -S, dir=false extrudes toward +axis -> [-S, -S+D]. Yes! Universal for ALL a:
        //   a>=0: fso=false, S=a, dir=false -> [a, a+D] = [a,b]
        //   a<0 : fso=true,  S=-a, dir=false -> [-S, -S+D] = [a, a+D] = [a,b]
        bool fso = a < 0;
        double off = Math.Abs(a);
        double depth = b - a;
        Doc.ClearSelection2(true); lastSketch.Select2(false, 0);
        int T0 = off > 1e-6 ? 3 : 0;
        IFeature r = FMgr.FeatureExtrusion2(true, false, false, 0, 0, depth*0.001, depth*0.001,
            false,false,false,false,0,0,false,false,false,false,true,true,true, T0, off*0.001, fso);
        Doc.EditRebuild3(); Doc.ClearSelection2(true);
        Log(label + " ExtrudeRange [" + a + "," + b + "] (off=" + off + ", fso=" + fso + ") -> " + (r != null ? r.Name : "NULL") + " vol=" + VolMM3().ToString("F1") + " box=" + BoxStr());
        if (r == null) throw new Exception(label + " 拉伸返回 NULL。常见原因：1) 草图轮廓不闭合/自相交；2) 该凸台与已有实体只共面或共边接触而没有体积重叠（请让相邻凸台重叠 1~3mm）；3) 轮廓所在平面位置不对。");
        return r;
    }

    // Blind cut interval [fromMM, toMM] (a < b) using unified di=true rule
    public static IFeature CutRange(string axis, double fromMM, double toMM, string label) {
        double a = Math.Min(fromMM, toMM), b = Math.Max(fromMM, toMM);
        if (b - a < 1e-4) throw new Exception(label + ": 切除深度为 0");
        double depth = b - a;
        IFeature r = CutSegment(a, b, label);
        return r;
    }

    static IFeature CutSegment(double a, double b, string label) {
        // Verified laws for di=true: fso=false cuts [S, S+D]; fso=true cuts [-S, -S+D]
        bool fso = a < 0;          // negative start a uses fso=true
        double S = fso ? (-a) : a; // S >= 0 always
        double D = b - a;          // positive depth
        int T0 = S > 1e-6 ? 3 : 0;
        Doc.ClearSelection2(true); lastSketch.Select2(false, 0);
        double v0 = VolMM3();
        IFeature r = FMgr.FeatureCut3(true, false, true, 0, 0, D*0.001, D*0.001,
            false,false,false,false,0,0,false,false,false,false,false,true,true,true,true,false, T0, S*0.001, fso);
        Doc.EditRebuild3(); Doc.ClearSelection2(true);
        Log(label + " CutSegment [" + a + "," + b + "] (S=" + S + ", fso=" + fso + ", D=" + D + ") -> " + (r != null ? r.Name : "NULL") + " dV=" + (VolMM3()-v0).ToString("F1") + " box=" + BoxStr());
        return r;
    }

    public static IFeature CutThroughBoth(string axis, string label) {
        Doc.ClearSelection2(true); lastSketch.Select2(false, 0);
        double v0 = VolMM3();
        IFeature r = FMgr.FeatureCut3(false, false, false, 1, 1, 0.01, 0.01,
            false,false,false,false,0,0,false,false,false,false,false,true,true,true,true,false,0,0,false);
        Doc.EditRebuild3(); Doc.ClearSelection2(true);
        Log(label + " CutThroughBoth(" + axis + ") -> " + (r != null ? r.Name : "NULL") + " dV=" + (VolMM3()-v0).ToString("F1") + " box=" + BoxStr());
        return r;
    }

    public static void HideAllRefPlanes() { Doc.ClearSelection2(true); }

    public static double VolMM3() {
        try { IMassProperty mp = Doc.Extension.CreateMassProperty(); return mp.Volume * 1e9; } catch { return -1; }
    }
    public static double[] BodyBoxMM() {
        object[] bodies = (object[])((IPartDoc)Doc).GetBodies2(0, true);
        if (bodies == null || bodies.Length == 0) return new double[6];
        double[] mn = new double[]{1e9,1e9,1e9}, mx = new double[]{-1e9,-1e9,-1e9};
        foreach (object bo in bodies) {
            double[] b = (double[])((IBody2)bo).GetBodyBox();
            for (int k=0;k<3;k++) { if (b[k]<mn[k]) mn[k]=b[k]; if (b[k+3]>mx[k]) mx[k]=b[k+3]; }
        }
        return new double[]{ mn[0]*1000, mx[0]*1000, mn[1]*1000, mx[1]*1000, mn[2]*1000, mx[2]*1000 };
    }
    public static int BodyCount() {
        try { object[] b = (object[])((IPartDoc)Doc).GetBodies2(0, true); return b == null ? 0 : b.Length; } catch { return -1; }
    }
    public static string BoxStr() {
        double[] b = BodyBoxMM();
        return string.Format("bodies={0} x[{1:F1},{2:F1}] y[{3:F1},{4:F1}] z[{5:F1},{6:F1}]", BodyCount(), b[0],b[1],b[2],b[3],b[4],b[5]);
    }
}
