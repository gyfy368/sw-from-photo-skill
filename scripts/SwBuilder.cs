// SwBuilder.cs - JSON-driven modeling runner on top of SwCore
// Usage: SwBuilder.exe plan.json
// Reads UTF-8 JSON (with a tiny built-in JSON parser so there is NO external Newtonsoft dependency).
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using SolidWorks.Interop.sldworks;

// Minimal self-contained JSON parser (objects, arrays, strings, numbers, booleans, null)
public static class MiniJson {
    public static object Parse(string s) { int i = 0; return ParseVal(s, ref i); }
    static void Ws(string s, ref int i) { while (i < s.Length && char.IsWhiteSpace(s[i])) i++; }
    static object ParseVal(string s, ref int i) {
        Ws(s, ref i);
        if (i >= s.Length) throw new Exception("JSON unexpected end");
        char c = s[i];
        if (c == '{') return ParseObj(s, ref i);
        if (c == '[') return ParseArr(s, ref i);
        if (c == '"') return ParseStr(s, ref i);
        if (c == 't') { i += 4; return true; }
        if (c == 'f') { i += 5; return false; }
        if (c == 'n') { i += 4; return null; }
        return ParseNum(s, ref i);
    }
    static Dictionary<string, object> ParseObj(string s, ref int i) {
        var d = new Dictionary<string, object>(); i++; Ws(s, ref i);
        if (s[i] == '}') { i++; return d; }
        while (true) {
            Ws(s, ref i); string k = ParseStr(s, ref i); Ws(s, ref i);
            if (s[i] != ':') throw new Exception("Expected ':' in JSON");
            i++; d[k] = ParseVal(s, ref i); Ws(s, ref i);
            if (s[i] == ',') { i++; continue; }
            if (s[i] == '}') { i++; break; }
            throw new Exception("Expected ',' or '}' in JSON");
        }
        return d;
    }
    static List<object> ParseArr(string s, ref int i) {
        var l = new List<object>(); i++; Ws(s, ref i);
        if (s[i] == ']') { i++; return l; }
        while (true) {
            l.Add(ParseVal(s, ref i)); Ws(s, ref i);
            if (s[i] == ',') { i++; continue; }
            if (s[i] == ']') { i++; break; }
            throw new Exception("Expected ',' or ']' in JSON");
        }
        return l;
    }
    static string ParseStr(string s, ref int i) {
        if (s[i] != '"') throw new Exception("Expected string at " + i);
        i++; var sb = new StringBuilder();
        while (i < s.Length && s[i] != '"') {
            char c = s[i++];
            if (c == '\\') {
                char n = s[i++];
                if (n == 'n') sb.Append('\n'); else if (n == 't') sb.Append('\t');
                else if (n == 'r') sb.Append('\r'); else if (n == 'u') { sb.Append((char)Convert.ToInt32(s.Substring(i, 4), 16)); i += 4; }
                else sb.Append(n);
            } else sb.Append(c);
        }
        i++;
        return sb.ToString();
    }
    static double ParseNum(string s, ref int i) {
        int st = i;
        while (i < s.Length && (char.IsDigit(s[i]) || s[i] == '-' || s[i] == '+' || s[i] == '.' || s[i] == 'e' || s[i] == 'E')) i++;
        return double.Parse(s.Substring(st, i - st), CultureInfo.InvariantCulture);
    }
    public static string S(Dictionary<string, object> d, string k, string def = null) {
        if (!d.ContainsKey(k) || d[k] == null) return def;
        return d[k].ToString();
    }
    public static double N(Dictionary<string, object> d, string k, double def = 0) {
        if (!d.ContainsKey(k) || d[k] == null) return def;
        return Convert.ToDouble(d[k], CultureInfo.InvariantCulture);
    }
    public static List<object> A(Dictionary<string, object> d, string k) {
        if (!d.ContainsKey(k) || d[k] == null) return new List<object>();
        return (List<object>)d[k];
    }
}

public static class SwBuilder {
    public static void Main(string[] args) {
        if (args.Length < 1) { Console.WriteLine("Usage: SwBuilder.exe plan.json [selftest]"); return; }
        string planPath = args[0];
        bool isSelfTest = false, allowLaunch = false;
        string explicitSwExe = null;
        for (int ai = 1; ai < args.Length; ai++) {
            string a = args[ai] == null ? "" : args[ai].Trim();
            if (a == "") continue;
            if (string.Equals(a, "selftest", StringComparison.OrdinalIgnoreCase)) isSelfTest = true;
            else if (a == "-AllowLaunch" || a == "/AllowLaunch") allowLaunch = true;
            else if (a.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) explicitSwExe = a;
        }
        string selfTest = isSelfTest ? "selftest" : "";
        string outDir = Path.GetDirectoryName(Path.GetFullPath(planPath));
        SwCore.LogFile = Path.Combine(outDir, "sw_run_log.txt");
        try { File.WriteAllText(SwCore.LogFile, "SwBuilder start " + DateTime.Now + "\r\n", new UTF8Encoding(false)); } catch {}

        try {
            var root = (Dictionary<string, object>)MiniJson.Parse(File.ReadAllText(planPath, Encoding.UTF8));
            SwCore.Connect(allowLaunch, explicitSwExe);

            if (selfTest == "selftest") {
                RunSelfTest();
                return;
            }

            BuildFromPlan(root, planPath);
        } catch (Exception ex) {
            SwCore.Log("FATAL: " + ex.ToString());
            System.Environment.ExitCode = 1;
        }
    }

    static void BuildFromPlan(Dictionary<string, object> plan, string planPath) {
        string outPart = MiniJson.S(plan, "output_part");
        // If a previously generated document with the same filename is still open in SW, close it so SaveAs overwrite never fails.
        if (!string.IsNullOrEmpty(outPart)) {
            string targetFile = System.IO.Path.GetFileName(outPart);
            try {
                object[] docs = (object[])SwCore.App.GetDocuments();
                if (docs != null) {
                    foreach (object dObj in docs) {
                        IModelDoc2 dm = (IModelDoc2)dObj;
                        string fullP = dm.GetPathName();
                        if (!string.IsNullOrEmpty(fullP) && string.Equals(fullP, outPart, StringComparison.OrdinalIgnoreCase)) {
                            SwCore.App.CloseDoc(dm.GetTitle());
                            System.Threading.Thread.Sleep(500);
                        }
                    }
                }
            } catch (Exception e) { SwCore.Log("Pre-close check note: " + e.Message); }
        }
        DimShower.ResetInfos();
        SwCore.NewPart();
        if (string.IsNullOrEmpty(outPart)) outPart = Path.ChangeExtension(Path.GetFullPath(planPath), ".SLDPRT");
        string exportDir = MiniJson.S(plan, "export_dir", Path.GetDirectoryName(outPart));
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(outPart)));
        Directory.CreateDirectory(exportDir);

        var ops = MiniJson.A(plan, "ops");
        foreach (var oObj in ops) {
            var op = (Dictionary<string, object>)oObj;
            string type = MiniJson.S(op, "op").ToLower();
            string label = MiniJson.S(op, "label", type);
            SwCore.Log("--- OP: " + label + " (" + type + ") ---");

            if (type == "newpart") {
                SwCore.NewPart();
            } else if (type == "extrude" || type == "cut") {
                string planeKind = MapKind(MiniJson.S(op, "plane", "Top")); // Top(horizontal XZ), Front(XY), Right(YZ)
                double coord = MiniJson.N(op, "plane_coord", MiniJson.N(op, "y", 0)); // reference plane position in mm
                // Also allow user to pass explicit "coord" meaning plane position along normal
                if (op.ContainsKey("coord")) coord = MiniJson.N(op, "coord");
                string axis = planeKind == "Top" ? "Y" : (planeKind == "Front" ? "Z" : "X");
                SwCore.StartRangeSketch(planeKind, coord);
                DrawShapes(planeKind, coord, op);
                SwCore.FinishRangeSketch();

                double fromV = MiniJson.N(op, "from", coord);
                double toV = MiniJson.N(op, "to", coord + 10);
                DimShower.NoteSketchInfo(planeKind, Math.Min(fromV, toV), Math.Max(fromV, toV));
                if (type == "extrude") {
                    SwCore.ExtrudeRange(planeKind, axis, fromV, toV, label);
                } else {
                    string mode = MiniJson.S(op, "mode", "range").ToLower(); // range | through_both
                    if (mode == "through_both") {
                        SwCore.CutThroughBoth(axis, label);
                    } else {
                        double from = MiniJson.N(op, "from", coord);
                        double to = MiniJson.N(op, "to", coord - 10);
                        SwCore.CutRange(axis, from, to, label);
                    }
                }
            } else if (type == "hide_planes") {
                SwCore.HideAllRefPlanes();
            } else {
                throw new Exception("Unknown op: " + type);
            }
        }

        SwCore.HideAllRefPlanes();
        SwCore.Doc.ClearSelection2(true);
        int nb = SwCore.BodyCount();
        SwCore.Log("FINAL " + SwCore.BoxStr() + " vol=" + SwCore.VolMM3().ToString("F2") + " mm^3");

        int err = 0, warn = 0;
        SwCore.Doc.Extension.SaveAs(outPart, 0, 1, null, ref err, ref warn);
        if (err != 0) throw new Exception("初始保存源文件失败 err=" + err);
        SwCore.Log("Saved base part -> " + outPart);

        // Close and reopen from disk so DimShower runs on a clean file-backed document (proven persistent recipe)
        string savedTitle = SwCore.Doc.GetTitle();
        try { SwCore.App.CloseDoc(savedTitle); } catch {}
        System.Threading.Thread.Sleep(1500);
        SwCore.Doc = (IModelDoc2)SwCore.App.OpenDoc6(outPart, 1, 1, "", ref err, ref err);
        for (int rty = 0; rty < 8 && SwCore.Doc == null; rty++) {
            System.Threading.Thread.Sleep(1200);
            SwCore.Doc = (IModelDoc2)SwCore.App.OpenDoc6(outPart, 1, 1, "", ref err, ref err);
        }
        if (SwCore.Doc == null) throw new Exception("保存后重开源文件失败 err=" + err);
        SwCore.FMgr = SwCore.Doc.FeatureManager;
        SwCore.SMgr = SwCore.Doc.SketchManager;
        SwCore.Doc.EditRebuild3();

        // Add & show curated dimensions on the reopened file, then Save2 BEFORE exporting PNGs
        try { DimShower.Apply(plan); } catch (Exception ex) { SwCore.Log("DimShower warning: " + ex.Message); }
        string openView = MiniJson.S(plan, "open_view", "*等轴测");
        try { SwCore.Doc.ShowNamedView2(openView, -1); } catch {}
        try { SwCore.Doc.ShowNamedView2("*Isometric", -1); } catch {}
        SwCore.Doc.ViewZoomtofit2();
        SwCore.Doc.ClearSelection2(true);
        SwCore.Doc.Save2(false);
        SwCore.Log("Dimensions saved.");

        // Export view PNGs LAST (never Save2 after exporting PNGs)
        var views = MiniJson.A(plan, "views");
        if (views.Count == 0) { views.Add("*前视"); views.Add("*上视"); views.Add("*左视"); views.Add("*等轴测"); }
        var names = MiniJson.A(plan, "view_names");
        string prefix = MiniJson.S(plan, "view_prefix", "view_");
        string[] fallbackEn = { "*Front", "*Top", "*Left", "*Isometric" };
        for (int i = 0; i < views.Count; i++) {
            string v = views[i].ToString();
            try { SwCore.Doc.ShowNamedView2(v, -1); } catch {}
            if (i < fallbackEn.Length) { try { SwCore.Doc.ShowNamedView2(fallbackEn[i], -1); } catch {} }
            SwCore.Doc.ViewZoomtofit2();
            string vname = (i < names.Count) ? names[i].ToString() : ("view_" + i + ".png");
            string outPng = Path.Combine(exportDir, (vname.StartsWith(prefix) ? vname : (prefix + vname)));
            SwCore.Doc.Extension.SaveAs(outPng, 0, 1, null, ref err, ref warn);
            SwCore.Log("Exported view " + outPng + " err=" + err);
        }
        try { SwCore.Doc.ShowNamedView2(openView, -1); } catch {}
        SwCore.Doc.ViewZoomtofit2();
        SwCore.Log("BUILD SUCCESS. Bodies=" + nb);
    }

    static string MapKind(string p) {
        string s = p.ToLower();
        if (s == "top" || s == "上视" || s == "xz" || s == "horizontal") return "Top";
        if (s == "front" || s == "前视" || s == "xy") return "Front";
        if (s == "right" || s == "右视" || s == "yz") return "Right";
        throw new Exception("Unknown plane: " + p);
    }

    // Shapes use 2D plane coordinates (u, v) in mm:
    //   plane=Top   (XZ plane): u = X, v = Z, plane position coord = Y
    //   plane=Front (XY plane): u = X, v = Y, plane position coord = Z
    //   plane=Right (YZ plane): u = Y, v = Z, plane position coord = X
    static void DrawShapes(string kind, double c, Dictionary<string, object> op) {
        // Optional shapes array (each shape is a closed loop of segments: line / arc / circle)
        var shapes = MiniJson.A(op, "shapes");
        if (shapes.Count > 0) {
            foreach (var sObj in shapes) DrawOneShape(kind, c, (Dictionary<string, object>)sObj);
            return;
        }
        DrawOneShape(kind, c, op);
    }

    static void DrawOneShape(string kind, double c, Dictionary<string, object> sh) {
        string kindShape = MiniJson.S(sh, "shape", "rect").ToLower();
        if (kindShape == "circle") {
            double u = MiniJson.N(sh, "u", MiniJson.N(sh, "x", 0));
            double v = MiniJson.N(sh, "v", MiniJson.N(sh, "z", MiniJson.N(sh, "y", 0)));
            double r = MiniJson.N(sh, "r", 5.0);
            var p = SwCore.P2To3(kind, c, u, v);
            SwCore.CircleR(p[0], p[1], p[2], r, kind);
        } else if (kindShape == "rect") {
            double u1 = MiniJson.N(sh, "u1", 0), v1 = MiniJson.N(sh, "v1", 0);
            double u2 = MiniJson.N(sh, "u2", 10), v2 = MiniJson.N(sh, "v2", 10);
            SwCore.DrawRectOnPlane(kind, c, u1, v1, u2, v2);
        } else if (kindShape == "poly" || kindShape == "polygon") {
            // points: [[u1,v1],[u2,v2],...] or segments: [{type:'line'...}, {type:'arc'...}]
            var segs = MiniJson.A(sh, "segments");
            if (segs.Count > 0) {
                foreach (var sgObj in segs) {
                    var sg = (Dictionary<string, object>)sgObj;
                    string t = MiniJson.S(sg, "type", "line").ToLower();
                    if (t == "arc") {
                        SwCore.P2Arc(kind, c, MiniJson.N(sg,"u1"), MiniJson.N(sg,"v1"), MiniJson.N(sg,"um"), MiniJson.N(sg,"vm"), MiniJson.N(sg,"u2"), MiniJson.N(sg,"v2"));
                    } else {
                        SwCore.P2Line(kind, c, MiniJson.N(sg,"u1"), MiniJson.N(sg,"v1"), MiniJson.N(sg,"u2"), MiniJson.N(sg,"v2"));
                    }
                }
            } else {
                var pts = MiniJson.A(sh, "points");
                for (int i = 0; i < pts.Count; i++) {
                    var p1 = (List<object>)pts[i];
                    var p2 = (List<object>)pts[(i + 1) % pts.Count];
                    SwCore.P2Line(kind, c, Convert.ToDouble(p1[0]), Convert.ToDouble(p1[1]), Convert.ToDouble(p2[0]), Convert.ToDouble(p2[1]));
                }
            }
        } else {
            throw new Exception("Unknown shape: " + kindShape);
        }
    }

    static void AssertBox(string name, double[] exp) {
        double[] b = SwCore.BodyBoxMM(); // [xmin,xmax,ymin,ymax,zmin,zmax]
        for (int i=0;i<6;i++) {
            if (Math.Abs(b[i] - exp[i]) > 0.2) {
                throw new Exception(name + " 包围盒不符: 实际 [" + string.Join(",", Array.ConvertAll(b, x=>x.ToString("F2"))) + "] 期望 [" + string.Join(",", Array.ConvertAll(exp, x=>x.ToString("F2"))) + "]");
            }
        }
        SwCore.Log(name + " 包围盒精确匹配 OK");
    }

    static void RunSelfTest() {
        SwCore.Log("=== Running SwCore self-test (L-bracket with cross hole & slot) ===");
        SwCore.NewPart();
        // 1) Base 40 x 30 x 6 (X width 40, Z depth 30, Y height 0..6)
        SwCore.StartRangeSketch("Top", 0.0);
        SwCore.DrawRectOnPlane("Top", 0.0, -20, -15, 20, 15);
        SwCore.FinishRangeSketch();
        SwCore.ExtrudeRange("Top", "Y", 0, 6, "SelfTest Base");
        AssertBox("Base box", new double[]{ -20, 20, 0, 6, -15, 15 });

        // 2) Vertical wall spanning Z in [-12, -6] drawn directly on plane Z=-6, extruded to Z=-12
        SwCore.StartRangeSketch("Front", 0);
        SwCore.DrawRectOnPlane("Front", 0, -20, 6, 20, 30);
        SwCore.FinishRangeSketch();
        SwCore.ExtrudeRange("Front", "Z", -12, -6, "SelfTest Wall");
        AssertBox("After wall box", new double[]{ -20, 20, 0, 30, -15, 15 });

        // 3) Through hole phi8 along Z in the wall at (X=0, Y=20)
        SwCore.StartRangeSketch("Front", 0.0);
        var p = SwCore.P2To3("Front", 0.0, 0, 20);
        SwCore.CircleR(p[0], p[1], p[2], 4.0, "Front");
        SwCore.FinishRangeSketch();
        SwCore.CutThroughBoth("Z", "SelfTest Wall hole");

        double v = SwCore.VolMM3();
        // Expected volume: base 40*30*6=7200 + wall above base 40*6*(30-6)=5760 -> 12960; minus hole pi*16*6 = 301.59 => 12658.41
        double expected = 7200 + 5760 - Math.PI * 16 * 6;
        SwCore.Log(string.Format("SELFTEST volume = {0:F2}, expected = {1:F2}, diff = {2:F2}, bodies = {3}, box = {4}",
            v, expected, Math.Abs(v - expected), SwCore.BodyCount(), SwCore.BoxStr()));

        bool pass = Math.Abs(v - expected) < 5.0 && SwCore.BodyCount() == 1;
        string resPath = Path.Combine(Path.GetDirectoryName(SwCore.LogFile), "selftest_result.json");
        File.WriteAllText(resPath, "{\"pass\": " + (pass ? "true" : "false") + ", \"volume\": " + v.ToString("F2", CultureInfo.InvariantCulture) + ", \"expected\": " + expected.ToString("F2", CultureInfo.InvariantCulture) + ", \"bodies\": " + SwCore.BodyCount() + "}", new UTF8Encoding(false));
        SwCore.Log("SELFTEST PASS = " + pass);
        try { SwCore.App.CloseAllDocuments(true); } catch {}
        if (!pass) System.Environment.ExitCode = 2;
    }
}
