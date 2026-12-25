// ShowDimensions.cs - Add curated sketch dimensions on a file-backed document and show them on open.
// Exact proven recipe from CleanSketchFinal (verified persistent on SW 2020 SP5 / 28.5):
//  - Call Apply AFTER .SLDPRT has been saved and reopened from disk (SwBuilder handles close/reopen).
//  - Inside each sketch, AddDimension in sketch 2D coordinates (meters); returns IDimension (cast NOT to IDisplayDimension).
//  - ShowFeatureDimensions ONLY on sketch features (never on Extrusion/RefPlane, which would expose D19 start offsets).
//  - Hide non-chosen dims ONCE over a deduplicated list (HideDimension is a toggle).
//  - Never call Save2 after Extension.SaveAs("*.png").
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using SolidWorks.Interop.sldworks;

public static class DimShower {
    public static void ResetInfos() {}
    public static void NoteSketchInfo(string plane, double a, double b) {}

    class Pick { public int sketchIdx; public string kind; public double valueMM; public bool hasValue; public double dtxMM, dtyMM; public bool hasOffset; public double cuMM = double.NaN, cvMM = double.NaN; }

    public static void Apply(Dictionary<string, object> plan) {
        bool enabled = true;
        if (plan.ContainsKey("show_dimensions") && plan["show_dimensions"] != null) {
            enabled = Convert.ToBoolean(plan["show_dimensions"]);
        }
        if (!enabled) { SwCore.Log("Dimension display disabled by show_dimensions=false"); return; }
        try { DoApply(plan); }
        catch (Exception ex) {
            SwCore.Log("Dimension display warning (geometry unaffected): " + ex.Message);
            try { SwCore.Doc.ClearSelection2(true); SwCore.Doc.InsertSketch2(true); } catch {}
        }
    }

    static List<IFeature> GetSketches() {
        var list = new List<IFeature>();
        IFeature f = (IFeature)SwCore.Doc.FirstFeature();
        while (f != null) {
            if (f.GetTypeName2() == "ProfileFeature") list.Add(f);
            f = (IFeature)f.GetNextFeature();
        }
        return list;
    }

    static void DoApply(Dictionary<string, object> plan) {
        ISldWorks app = SwCore.App;
        IModelDoc2 doc = SwCore.Doc;
        ISketchManager sm = doc.SketchManager;

        app.SetUserPreferenceToggle(10, false);
        app.SetUserPreferenceToggle(96, false);
        app.SetUserPreferenceToggle(100, false);
        doc.SetUserPreferenceToggle(32, true);
        doc.SetUserPreferenceToggle(33, true);

        double volBefore = SwCore.VolMM3();
        double[] boxBefore = SwCore.BodyBoxMM();

        var sketches = GetSketches();
        var picks = ParsePicks(plan, sketches);
        var chosenPtrs = new HashSet<IntPtr>();
        var showSketchIdx = new HashSet<int>();

        var bySketch = new Dictionary<int, List<Pick>>();
        foreach (var p in picks) {
            if (p.sketchIdx < 0 || p.sketchIdx >= sketches.Count) continue;
            if (!bySketch.ContainsKey(p.sketchIdx)) bySketch[p.sketchIdx] = new List<Pick>();
            bySketch[p.sketchIdx].Add(p);
        }

        foreach (var kv in bySketch) {
            int si = kv.Key;
            IFeature skf = sketches[si];
            var beforePtrs = new HashSet<IntPtr>();
            IDisplayDimension b_dd = (IDisplayDimension)skf.GetFirstDisplayDimension();
            while (b_dd != null) { beforePtrs.Add(Marshal.GetIUnknownForObject(b_dd)); b_dd = (IDisplayDimension)skf.GetNextDisplayDimension(b_dd); }

            doc.ClearSelection2(true);
            skf.Select2(false, 0);
            doc.EditSketchOrSingleSketchFeature();
            ISketch sk = sm.ActiveSketch as ISketch;
            if (sk != null) {
                double cx = 0, cy = 0; int np = 0;
                object[] segs = (object[])sk.GetSketchSegments();
                foreach (object so in segs) {
                    ISketchSegment seg = (ISketchSegment)so;
                    if (seg.GetType() != 0) continue;
                    double[] sp = (double[])((ISketchLine)seg).GetStartPoint();
                    double[] ep = (double[])((ISketchLine)seg).GetEndPoint();
                    cx += (sp[0] + ep[0]) / 2; cy += (sp[1] + ep[1]) / 2; np++;
                }
                if (np > 0) { cx /= np; cy /= np; }

                foreach (Pick p in kv.Value) {
                    ISketchSegment target = null;
                    double tx = 0, ty = 0;
                    foreach (object so in segs) {
                        ISketchSegment seg = (ISketchSegment)so;
                        int st = seg.GetType();
                        if (p.kind == "H" || p.kind == "V") {
                            if (st != 0) continue;
                            double[] s0 = (double[])((ISketchLine)seg).GetStartPoint();
                            double[] e0 = (double[])((ISketchLine)seg).GetEndPoint();
                            double dx = e0[0] - s0[0], dy = e0[1] - s0[1];
                            double L = Math.Sqrt(dx * dx + dy * dy) * 1000.0;
                            bool hor = Math.Abs(dy) < 1e-5, ver = Math.Abs(dx) < 1e-5;
                            if (p.kind == "H" && !hor) continue;
                            if (p.kind == "V" && !ver) continue;
                            if (p.hasValue && Math.Abs(L - p.valueMM) > 0.6) continue;
                            target = seg;
                            double mx = (s0[0] + e0[0]) / 2, my = (s0[1] + e0[1]) / 2;
                            if (p.hasOffset) { tx = mx + p.dtxMM * 0.001; ty = my + p.dtyMM * 0.001; }
                            else if (hor) { tx = mx; ty = my + ((my >= cy) ? 0.018 : -0.018); }
                            else { tx = mx + ((mx >= cx) ? 0.018 : -0.018); ty = my; }
                            break;
                        } else {
                            if (st != 1) continue;
                            ISketchArc a = (ISketchArc)seg;
                            double rMM = a.GetRadius() * 1000.0;
                            bool wantCirc = (p.kind == "CIRC");
                            double wantR = wantCirc ? p.valueMM / 2.0 : p.valueMM;
                            if (p.hasValue && Math.Abs(rMM - wantR) > 0.6) continue;
                            double ccx = 0, ccy = 0;
                            ISketchArc arc = (ISketchArc)seg;
                            try {
                                object cp = arc.GetCenterPoint2();
                                Type t = cp.GetType();
                                ccx = Convert.ToDouble(t.InvokeMember("X", System.Reflection.BindingFlags.GetProperty, null, cp, null));
                                ccy = Convert.ToDouble(t.InvokeMember("Y", System.Reflection.BindingFlags.GetProperty, null, cp, null));
                            } catch {}
                            if (!double.IsNaN(p.cuMM) && Math.Abs(ccx * 1000 - p.cuMM) > 1.5) continue;
                            if (!double.IsNaN(p.cvMM) && Math.Abs(ccy * 1000 - p.cvMM) > 1.5) continue;
                            target = seg;
                            if (p.hasOffset) { tx = ccx + p.dtxMM * 0.001; ty = ccy + p.dtyMM * 0.001; }
                            else { double off = (rMM * 1.45) * 0.001; tx = ccx - off; ty = ccy + off * 0.7; }
                            break;
                        }
                    }
                    if (target == null) {
                        SwCore.Log(string.Format("DimShow: sketch[{0}] 未找到匹配 {1}={2} 的几何，已跳过（绝不乱标）", si, p.kind, p.valueMM));
                        continue;
                    }
                    doc.ClearSelection2(true);
                    if (!target.Select4(false, null)) continue;
                    object dObj = null;
                    try { dObj = doc.AddDimension(tx, ty, 0); } catch {}
                    doc.ClearSelection2(true);
                    if (dObj != null) SwCore.Log("DimShow: sketch[" + si + "] 已添加尺寸 " + p.kind);
                }
            }
            doc.ClearSelection2(true);
            doc.InsertSketch2(true);
            doc.EditRebuild3();

            IDisplayDimension dd = (IDisplayDimension)skf.GetFirstDisplayDimension();
            while (dd != null) {
                IntPtr p = Marshal.GetIUnknownForObject(dd);
                if (!beforePtrs.Contains(p)) chosenPtrs.Add(p);
                dd = (IDisplayDimension)skf.GetNextDisplayDimension(dd);
            }
            showSketchIdx.Add(si);
        }

        foreach (int si in showSketchIdx) {
            IFeature skf = sketches[si];
            doc.ClearSelection2(true);
            skf.Select2(false, 0);
            try { doc.ShowFeatureDimensions(); } catch {}
            doc.ClearSelection2(true);
        }
        doc.EditRebuild3();

        var allDD = new List<KeyValuePair<IntPtr, IDisplayDimension>>();
        var seenDD = new HashSet<IntPtr>();
        IFeature ff = (IFeature)doc.FirstFeature();
        while (ff != null) {
            IDisplayDimension dd = (IDisplayDimension)ff.GetFirstDisplayDimension();
            while (dd != null) {
                IntPtr p = Marshal.GetIUnknownForObject(dd);
                if (!seenDD.Contains(p)) { seenDD.Add(p); allDD.Add(new KeyValuePair<IntPtr, IDisplayDimension>(p, dd)); }
                dd = (IDisplayDimension)ff.GetNextDisplayDimension(dd);
            }
            ff = (IFeature)ff.GetNextFeature();
        }

        foreach (var kv in allDD) {
            if (chosenPtrs.Contains(kv.Key)) continue;
            IAnnotation an = null; IDimension dim = null;
            try { an = (IAnnotation)kv.Value.GetAnnotation(); dim = (IDimension)kv.Value.GetDimension(); } catch {}
            if (an == null || dim == null) continue;
            int vis = 0; try { vis = Convert.ToInt32(an.Visible); } catch {}
            if (vis == 0) continue;
            bool sel = false;
            try { sel = doc.Extension.SelectByID2(dim.FullName, "DIMENSION", 0, 0, 0, false, 0, null, 0); } catch {}
            if (sel) { try { doc.HideDimension(); } catch {} }
            doc.ClearSelection2(true);
        }
        doc.EditRebuild3();
        foreach (var kv in allDD) {
            if (!chosenPtrs.Contains(kv.Key)) continue;
            IAnnotation an = null; IDimension dim = null;
            try { an = (IAnnotation)kv.Value.GetAnnotation(); dim = (IDimension)kv.Value.GetDimension(); } catch {}
            if (an == null || dim == null) continue;
            int vis = 0; try { vis = Convert.ToInt32(an.Visible); } catch {}
            if (vis == 0) {
                bool sel = false;
                try { sel = doc.Extension.SelectByID2(dim.FullName, "DIMENSION", 0, 0, 0, false, 0, null, 0); } catch {}
                if (sel) { try { doc.HideDimension(); } catch {} }
                doc.ClearSelection2(true);
            }
        }
        doc.EditRebuild3();
        doc.ClearSelection2(true);

        double[] boxAfter = SwCore.BodyBoxMM();
        double volAfter = SwCore.VolMM3();
        bool geomSame = Math.Abs(volBefore - volAfter) < 1e-3;
        for (int k = 0; k < 6; k++) if (Math.Abs(boxBefore[k] - boxAfter[k]) > 1e-4) geomSame = false;
        SwCore.Log("DimShow complete: chosen dims = " + chosenPtrs.Count + ", geometry unchanged = " + geomSame);
    }

    static List<Pick> ParsePicks(Dictionary<string, object> plan, List<IFeature> sketches) {
        var result = new List<Pick>();
        var raw = MiniJson.A(plan, "dim_picks");
        if (raw.Count > 0) {
            foreach (object o in raw) {
                var d = o as Dictionary<string, object>;
                if (d == null) continue;
                string kind = MiniJson.S(d, "kind", "H").ToUpper();
                if (kind == "R") kind = "ARC";
                var p = new Pick {
                    sketchIdx = (int)MiniJson.N(d, "sketch", 0),
                    kind = kind,
                    valueMM = MiniJson.N(d, "value", -1),
                    hasValue = d.ContainsKey("value"),
                    dtxMM = MiniJson.N(d, "tx", 0),
                    dtyMM = MiniJson.N(d, "ty", 0),
                    hasOffset = d.ContainsKey("tx") || d.ContainsKey("ty")
                };
                if (d.ContainsKey("cu")) p.cuMM = MiniJson.N(d, "cu", 0);
                if (d.ContainsKey("cv")) p.cvMM = MiniJson.N(d, "cv", 0);
                result.Add(p);
            }
            return result;
        }

        var usedSig = new HashSet<string>();
        for (int si = 0; si < sketches.Count && result.Count < 5; si++) {
            ISketch sk = (ISketch)sketches[si].GetSpecificFeature2();
            object[] segs = null;
            try { segs = (object[])sk.GetSketchSegments(); } catch { continue; }
            if (segs == null || segs.Length == 0) continue;

            double bestHL = 0, minV = 1e9, maxCircleR = 0;
            bool hasLine = false, allCircle = true;
            foreach (object so in segs) {
                ISketchSegment seg = (ISketchSegment)so;
                int st = seg.GetType();
                if (st == 0) {
                    hasLine = true; allCircle = false;
                    double[] s0 = (double[])((ISketchLine)seg).GetStartPoint();
                    double[] e0 = (double[])((ISketchLine)seg).GetEndPoint();
                    double dx = e0[0] - s0[0], dy = e0[1] - s0[1];
                    double L = Math.Sqrt(dx * dx + dy * dy) * 1000;
                    if (Math.Abs(dy) < 1e-5 && L > bestHL) bestHL = L;
                    if (Math.Abs(dx) < 1e-5 && L < minV) minV = L;
                } else if (st == 1) {
                    ISketchArc a = (ISketchArc)seg;
                    double r = a.GetRadius() * 1000;
                    if (r > maxCircleR) maxCircleR = r;
                } else { allCircle = false; }
            }

            if (si == 0 && hasLine) {
                if (bestHL >= 10) { result.Add(new Pick { sketchIdx = si, kind = "H", valueMM = Math.Round(bestHL, 1), hasValue = true }); usedSig.Add("H" + Math.Round(bestHL)); }
                if (minV >= 3 && minV <= 20) { result.Add(new Pick { sketchIdx = si, kind = "V", valueMM = Math.Round(minV, 1), hasValue = true }); usedSig.Add("V" + Math.Round(minV)); }
            } else if (si == 1 && hasLine) {
                if (bestHL >= 10 && !usedSig.Contains("H" + Math.Round(bestHL))) {
                    result.Add(new Pick { sketchIdx = si, kind = "H", valueMM = Math.Round(bestHL, 1), hasValue = true });
                    usedSig.Add("H" + Math.Round(bestHL));
                }
            } else if (allCircle && maxCircleR > 0 && maxCircleR <= 15 && result.Count < 5) {
                result.Add(new Pick { sketchIdx = si, kind = "CIRC", valueMM = Math.Round(maxCircleR * 2, 1), hasValue = true });
            }
        }
        return result;
    }
}
