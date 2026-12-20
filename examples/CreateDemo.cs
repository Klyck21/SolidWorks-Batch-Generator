using System;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using SolidWorks.Interop.sldworks;
using SolidWorks.Interop.swconst;

// Deliberately self-contained: the only input is DemoRing.csv and the only
// output is a native part beside this source file.
internal static class CreateDemo
{
    private static ISldWorks _sw;
    private static ModelDoc2 _model;
    private static SketchManager _sketchManager;
    private static FeatureManager _featureManager;
    private static string _folder;

    private sealed class RingSize
    {
        public string Name;
        public double OuterD;
        public double InnerD;
        public double Thickness;
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    private static string ScriptFolder()
    {
        return Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location);
    }

    private static RingSize ReadFirstSize(string csv)
    {
        string[] lines = File.ReadAllLines(csv);
        Require(lines.Length >= 2, "DemoRing.csv has no data rows.");
        string[] cells = lines[1].Split(',');
        Require(cells.Length == 4, "DemoRing.csv first data row must have four columns.");
        return new RingSize {
            Name = cells[0].Trim(),
            OuterD = ParseMm(cells[1]),
            InnerD = ParseMm(cells[2]),
            Thickness = ParseMm(cells[3])
        };
    }

    private static double ParseMm(string text)
    {
        double value;
        Require(double.TryParse(text.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out value),
            "Invalid millimetre value in DemoRing.csv: " + text);
        Require(value > 0, "Ring dimensions must be positive.");
        return value;
    }

    private static Feature SelectFrontPlane()
    {
        for (Feature feature = (Feature)_model.FirstFeature(); feature != null;
             feature = (Feature)feature.GetNextFeature())
            if (feature.GetTypeName2() == "RefPlane") return feature;
        throw new InvalidOperationException("The default part template has no reference plane.");
    }

    private static void Select(object entity, bool append)
    {
        bool selected;
        if (entity is Feature)
            selected = ((Feature)entity).Select2(append, 0);
        else
            selected = ((SketchSegment)entity).Select4(append, null);
        Require(selected, "Could not select sketch geometry.");
    }

    private static void Select(SketchPoint point, bool append)
    {
        Require(point != null && point.Select4(append, null), "Could not select sketch point.");
    }

    private static void AddDiameter(string name, SketchSegment circle, double xMm, double yMm)
    {
        _model.ClearSelection2(true);
        Select(circle, false);
        object display = _model.AddDiameterDimension2(xMm / 1000.0, yMm / 1000.0, 0);
        Require(display != null, "Could not create diameter dimension " + name + ".");
        Dimension dimension = (Dimension)((DisplayDimension)display).GetDimension2(0);
        dimension.Name = name;
        Require(dimension.DrivenState == 2, name + " is not a driving dimension.");
        _model.ClearSelection2(true);
    }

    private static string DefaultPartTemplate()
    {
        string template = _sw.GetUserPreferenceStringValue(
            (int)swUserPreferenceStringValue_e.swDefaultTemplatePart);
        Require(!string.IsNullOrWhiteSpace(template) && File.Exists(template), "Choose a default part template in SOLIDWORKS first.");
        return template;
    }

    private static void Build(RingSize size, string destination)
    {
        Require(!File.Exists(destination), "Refusing to overwrite existing file: " + destination);
        int errors = 0;
        int warnings = 0;
        _model = _sw.NewDocument(DefaultPartTemplate(), 0, 0, 0) as ModelDoc2;
        Require(_model != null, "Could not create a part from the SOLIDWORKS default template.");
        _sketchManager = _model.SketchManager;
        _featureManager = _model.FeatureManager;

        Feature plane = SelectFrontPlane();
        _model.ClearSelection2(true);
        Select(plane, false);
        _sketchManager.InsertSketch(true);
        Sketch sketch = _sketchManager.ActiveSketch;
        Require(sketch != null, "Could not create the ring sketch.");

        _sketchManager.AddToDB = true;
        SketchSegment outer = _sketchManager.CreateCircleByRadius(0, 0, 0, size.OuterD / 2000.0);
        SketchSegment inner = _sketchManager.CreateCircleByRadius(0, 0, 0, size.InnerD / 2000.0);
        Require(outer != null && inner != null, "Could not create concentric circles.");
        _sketchManager.AddToDB = false;

        // Both circle centres are at (0,0), so coincident constraints to the
        // sketch origin make the intent explicit and leave only two diameters.
        string originName = _model.Extension.SelectByID2("Point1@Origin", "EXTSKETCHPOINT",
            0, 0, 0, false, 0, null, 0) ? "Point1@Origin" : "Point1@原点";
        Require(_model.Extension.SelectByID2(originName, "EXTSKETCHPOINT", 0, 0, 0,
            false, 0, null, 0), "Could not select sketch origin.");
        SketchPoint outerCenter = (SketchPoint)((SketchArc)outer).GetCenterPoint2();
        Select(outerCenter, true);
        _model.SketchAddConstraints("sgCOINCIDENT");
        _model.ClearSelection2(true);
        Require(_model.Extension.SelectByID2(originName, "EXTSKETCHPOINT", 0, 0, 0,
            false, 0, null, 0), "Could not select sketch origin.");
        SketchPoint innerCenter = (SketchPoint)((SketchArc)inner).GetCenterPoint2();
        Select(innerCenter, true);
        _model.SketchAddConstraints("sgCOINCIDENT");

        AddDiameter("OuterD", outer, size.OuterD / 2 + 4, size.OuterD / 2 + 4);
        AddDiameter("InnerD", inner, size.InnerD / 2 + 4, size.InnerD / 2 + 4);
        Require(sketch.GetConstrainedStatus() == 3, "The ring sketch is not fully defined.");

        _model.ClearSelection2(true);
        Feature profile = (Feature)sketch;
        _sketchManager.InsertSketch(true);
        _model.ClearSelection2(true);
        Select(profile, false);
        Feature ring = _featureManager.FeatureExtrusion2(true, false, false, 0, 0,
            size.Thickness / 1000.0, 0, false, false, false, false, 0, 0,
            false, false, false, false, true, true, true, 0, 0, false);
        Require(ring != null, "Could not create the ring extrusion.");
        ring.Name = "DemoRing_Extrusion";
        Dimension depth = _model.Parameter("D1@" + ring.Name) as Dimension;
        Require(depth != null && Math.Abs(depth.SystemValue - size.Thickness / 1000.0) < 1e-8, "Extrusion depth unavailable.");
        depth.Name = "Thickness";
        Require(depth.Name == "Thickness", "Could not name the extrusion depth.");
        _model.ClearSelection2(true);
        Require(_model.ForceRebuild3(false), "Could not rebuild the demo part.");
        _model.ShowNamedView2("", 7);
        _model.ViewZoomtofit2();
        Require(_model.Extension.SaveAs(destination, 0, 1, null, ref errors, ref warnings),
            "Could not save " + destination + " (error " + errors + ").");
        Console.WriteLine("Created {0} ({1} x {2} x {3} mm).", destination,
            size.OuterD, size.InnerD, size.Thickness);
    }

    [STAThread]
    private static int Main(string[] args)
    {
        _folder = args.Length > 0 ? Path.GetFullPath(args[0].Trim('"')) : ScriptFolder();
        string destination = Path.Combine(_folder, "DemoRing.SLDPRT");
        bool previousCommandState = false;
        bool? prompt = null;
        try
        {
            string csv = Path.Combine(_folder, "DemoRing.csv");
            Require(File.Exists(csv), "DemoRing.csv is missing.");
            Require(!File.Exists(destination), "DemoRing.SLDPRT already exists; it will not be overwritten.");
            try { _sw = (ISldWorks)Marshal.GetActiveObject("SldWorks.Application"); }
            catch (COMException) {
                Type appType = Type.GetTypeFromProgID("SldWorks.Application", true);
                _sw = (ISldWorks)Activator.CreateInstance(appType);
                _sw.Visible = true;
            }
            previousCommandState = _sw.CommandInProgress;
            _sw.CommandInProgress = true;
            prompt = _sw.GetUserPreferenceToggle(10);
            _sw.SetUserPreferenceToggle(10, false);
            Build(ReadFirstSize(csv), destination);
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine("CreateDemo failed: " + ex.Message);
            return 1;
        }
        finally
        {
            if (_sketchManager != null) try { _sketchManager.AddToDB = false; } catch { }
            if (_model != null) try { _sw.CloseDoc(_model.GetTitle()); } catch { }
            if (prompt.HasValue) try { _sw.SetUserPreferenceToggle(10, prompt.Value); } catch { }
            if (_sw != null) try { _sw.CommandInProgress = previousCommandState; } catch { }
        }
    }
}
