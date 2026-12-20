using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using SolidWorks.Interop.sldworks;
using SolidWorks.Interop.swconst;

namespace SolidWorksTemplateBatchGenerator;

internal sealed partial class SolidWorksTemplateGenerator
{
    internal static ISldWorks BatchApplication()
    {
        var sw = TryGetRunningApplication("SldWorks.Application");
        if (sw != null) return sw;
        return ConnectOrCreateApplication(null, true);
    }

    // Work on a private copy; neither SaveAs nor an interrupted run can dirty the source.
    internal sealed class FastPart : IDisposable
    {
        readonly ISldWorks sw;
        readonly string privatePath;
        readonly List<(string key, TemplateDimensionInfo info, Dimension dimension)> inputs = new();
        readonly List<Feature> features = new();
        ModelDoc2? doc;
        ModelView? view;
        FeatureManager? tree;
        EquationMgr? equations;
        bool? oldGraphics, oldTree, oldBusy;
        int equationCount;

        public FastPart(ISldWorks application, string template, IReadOnlyList<string> headers, bool quiet)
        {
            sw = application;
            var dir = Path.Combine(Path.GetTempPath(), "SWgen_" + Guid.NewGuid().ToString("N"));
            privatePath = Path.Combine(dir,Path.GetFileName(template));
            try
            {
                if (sw.GetOpenDocumentByName(template) != null)
                    throw new InvalidOperationException("母件已由用户打开，请先关闭该母件。");
                Directory.CreateDirectory(dir);
                File.Copy(template,privatePath,false);
                File.SetAttributes(privatePath, FileAttributes.Normal);
                oldBusy = sw.CommandInProgress;
                sw.CommandInProgress = true;
                ModelDoc2 model;
                bool background = quiet && sw.GetDocumentCount()==0 && sw.GetDocumentVisible((int)swDocumentTypes_e.swDocPART);
                try
                {
                    if(background) sw.DocumentVisible(false,(int)swDocumentTypes_e.swDocPART);
                    model = OpenTemplate(sw,privatePath);
                }
                finally { if(background) sw.DocumentVisible(true,(int)swDocumentTypes_e.swDocPART); }
                if (!String.Equals(model.GetPathName(),privatePath,StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("存在同名文档，拒绝操作。");
                doc = model;
                if (doc.Extension.ListExternalFileReferencesCount() != 0)
                    throw new InvalidOperationException("母件有外部引用，不能在独立副本上安全地批量生成。");
                if (quiet && !background)
                {
                    view = doc.ActiveView as ModelView;
                    if (view != null) { oldGraphics = view.EnableGraphicsUpdate; view.EnableGraphicsUpdate = false; }
                    tree = doc.FeatureManager;
                    oldTree = tree.EnableFeatureTree;
                    tree.EnableFeatureTree = false;
                }
                var dimensions = ExtractDimensions(doc).ToLookup(x => x.ShortName, StringComparer.OrdinalIgnoreCase);
                foreach (string key in headers.Where(h => !h.Equals("ConfigName", StringComparison.OrdinalIgnoreCase)))
                {
                    var matches = dimensions[key].ToArray();
                    if (matches.Length != 1 || matches[0].ValueKind == DimensionValueKind.Unknown)
                        throw new InvalidDataException($"尺寸 {key} 匹配 {matches.Length} 项或单位未知。");
                    var info = matches[0];
                    var dim = doc.Parameter(info.FullName) as Dimension;
                    if (dim == null) throw new InvalidDataException("未找到驱动尺寸 " + key);
                    inputs.Add((key, info, dim));
                }
                equations = doc.GetEquationMgr();
                equationCount = equations.GetCount();
                for (Feature? f = doc.FirstFeature() as Feature; f != null; f = f.GetNextFeature() as Feature)
                    features.Add(f);
            }
            catch { Dispose(); throw; }
        }

        public void SaveRow(Dictionary<string,string> row, string path)
        {
            var timing=System.Environment.GetEnvironmentVariable("SW_BATCH_TIMINGS")=="1" ? Stopwatch.StartNew() : null;
            var model = doc ?? throw new InvalidOperationException();
            var system = new double[inputs.Count];
            for (int i=0; i<inputs.Count; i++)
            {
                var (key, info, _) = inputs[i];
                var s=NormalizeInput(row[key],info.ValueKind);
                if (!double.TryParse(s,NumberStyles.Float,CultureInfo.InvariantCulture,out var v) ||
                    !Finite(v) || (info.ValueKind==DimensionValueKind.Integer && v!=Math.Truncate(v)))
                    throw new InvalidDataException($"无效尺寸 {key}={row[key]}");
                system[i]=ConvertDisplayValueToSystemValue(v,info.ValueKind);
            }
            if (!String.Equals(model.GetPathName(),privatePath,StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("工作副本路径发生了变化。");
            for (int i=0; i<inputs.Count; i++)
                inputs[i].dimension.SystemValue=system[i];
            var set=timing?.ElapsedMilliseconds;
            var eq = equations!;
            if (equationCount>0) eq.EvaluateAll();
            if (!model.ForceRebuild3(false) || !model.EditRebuild3())
                throw new InvalidOperationException("重建失败");
            var rebuilt=timing?.ElapsedMilliseconds;
            if (eq.GetDisabledEquationCount()!=0 || eq.GetCount()!=equationCount)
                throw new InvalidOperationException("方程式被禁用或数量异常");
            for(int i=0; i<equationCount; i++)
                if (!Finite(eq.get_Value(i)) || eq.Status<0)
                    throw new InvalidOperationException($"方程式 {i+1} 计算失败");
            foreach (var f in features)
            {
                int e=f.GetErrorCode2(out bool warning);
                if(e!=0) throw new InvalidOperationException($"特征 {f.Name} 代码 {e}，警告={warning}");
            }
            for(int i=0; i<inputs.Count; i++)
            {
                var (key, info, dim) = inputs[i];
                double actual=dim.SystemValue;
                if(!Finite(actual) || Math.Abs(actual-system[i])>1e-8)
                    throw new InvalidOperationException($"回读不符 {key} 期望 {row[key]} 实际 {ConvertSystemValueToDisplayValue(actual,info.ValueKind):G12}");
            }
            var bodies=((PartDoc)model).GetBodies2((int)swBodyType_e.swSolidBody,false) as object[];
            try
            {
                if(bodies==null || bodies.Length!=1 || ((Body2)bodies[0]).GetFaceCount()<1)
                    throw new InvalidOperationException("需要一个有效的实体");
            }
            finally { if (bodies!=null) foreach(var b in bodies) Release(b); }
            var verified=timing?.ElapsedMilliseconds;
            if(File.Exists(path)) throw new IOException("已有同名文件，禁止覆盖");
            model.ClearSelection2(true);
            if(model.ActiveView!=null) model.ViewZoomtofit2();
            var ready=timing?.ElapsedMilliseconds;
            int errors=0,warnings=0;
            bool saved=model.Extension.SaveAs(path,0,
                (int)(swSaveAsOptions_e.swSaveAsOptions_Silent | swSaveAsOptions_e.swSaveAsOptions_Copy),
                null,ref errors,ref warnings);
            if(!saved || errors!=0 || warnings!=0)
                throw new IOException($"保存错误 {errors}，警告 {warnings}");
            if(timing!=null) Console.WriteLine($"ms input={set} rebuild={rebuilt-set} check={verified-rebuilt} view={ready-verified} save={timing.ElapsedMilliseconds-ready}");
        }

        static bool Finite(double d) => !double.IsNaN(d) && !double.IsInfinity(d);
        static void Release(object? o)
        {
            try { if(o!=null && Marshal.IsComObject(o)) Marshal.ReleaseComObject(o); } catch { }
        }
        public void Dispose()
        {
            try { if(oldGraphics.HasValue && view!=null) view.EnableGraphicsUpdate=oldGraphics.Value; } catch { }
            try { if(oldTree.HasValue && tree!=null) tree.EnableFeatureTree=oldTree.Value; } catch { }
            foreach(var d in inputs) Release(d.dimension);
            foreach(var f in features) Release(f);
            inputs.Clear();
            features.Clear();
            Release(equations); Release(tree); Release(view);
            if(doc!=null)
            {
                try { if(String.Equals(doc.GetPathName(),privatePath,StringComparison.OrdinalIgnoreCase)) sw.CloseDoc(doc.GetTitle()); }
                catch { }
                Release(doc);
                doc=null;
            }
            try { if(oldBusy.HasValue) sw.CommandInProgress=oldBusy.Value; } catch { }
            try { File.Delete(privatePath); Directory.Delete(Path.GetDirectoryName(privatePath)!); } catch(IOException) { } catch(UnauthorizedAccessException) { }
        }
    }
}
