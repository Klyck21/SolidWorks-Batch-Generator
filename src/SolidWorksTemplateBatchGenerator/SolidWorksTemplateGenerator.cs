using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Reflection;
using SolidWorks.Interop.sldworks;
using SolidWorks.Interop.swconst;

namespace SolidWorksTemplateBatchGenerator;

internal sealed partial class SolidWorksTemplateGenerator
{
    public IReadOnlyList<TemplateDimensionInfo> InspectTemplate(string templatePath, bool keepVisible)
    {
        ValidateTemplatePath(templatePath);

        ISldWorks? application = null;
        ModelDoc2? model = null;
        try
        {
            application = ConnectOrCreateApplication(null, keepVisible);
            model = OpenTemplate(application, templatePath);

            var dimensions = ExtractDimensions(model)
                .OrderBy(item => item.ShortName, StringComparer.OrdinalIgnoreCase)
                .ThenBy(item => item.FullName, StringComparer.OrdinalIgnoreCase)
                .ToList();

            if (dimensions.Count == 0)
            {
                throw new InvalidOperationException("没有从母模型中抓取到尺寸。请确认模型里已有可驱动尺寸。");
            }

            return dimensions;
        }
        finally
        {
            CloseDocument(application, model);
            ReleaseComObject(model);
            ReleaseComObject(application);
        }
    }

    public GenerationSummary Generate(
        GenerationOptions options,
        CsvBatchData batchData,
        IReadOnlyList<TemplateDimensionInfo> templateDimensions,
        Action<string> log)
    {
        ValidateTemplatePath(options.TemplatePath);

        if (batchData.Rows.Count == 0)
        {
            throw new InvalidOperationException("数据表没有可生成的数据行。");
        }

        if (templateDimensions.Count == 0)
        {
            throw new InvalidOperationException("请先抓取母模型尺寸。");
        }

        Directory.CreateDirectory(options.OutputDirectory);

        var summary = new GenerationSummary();
        var dimensionMap = templateDimensions
            .GroupBy(item => item.ShortName, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(group => group.Key, group => group.First(), StringComparer.OrdinalIgnoreCase);

        foreach (var row in batchData.Rows)
        {
            var displayName = GetDisplayName(row);
            ISldWorks? application = null;
            ModelDoc2? model = null;

            try
            {
                application = ConnectOrCreateApplication(options.SelectedInstallation, options.KeepSolidWorksVisible);
                model = OpenTemplate(application, options.TemplatePath);

                var matched = 0;
                foreach (var header in batchData.Headers)
                {
                    if (!dimensionMap.TryGetValue(header, out var dimensionInfo))
                    {
                        continue;
                    }

                    if (!row.TryGetValue(header, out var rawValue) || string.IsNullOrWhiteSpace(rawValue))
                    {
                        continue;
                    }

                    ApplyDimensionValue(model, dimensionInfo, rawValue);
                    matched++;
                }

                if (matched == 0)
                {
                    throw new InvalidOperationException("这一行没有任何字段匹配到母模型尺寸。");
                }

                model.ForceRebuild3(false);
                model.EditRebuild3();

                var outputName = BuildOutputFileName(options.FileNamePattern, row, options.TemplatePath);
                var outputPath = Path.Combine(options.OutputDirectory, outputName);

                SaveCopy(model, outputPath);
                summary.SuccessCount++;
                log("成功: " + displayName + " -> " + outputName);
            }
            catch (Exception ex)
            {
                summary.FailureCount++;
                summary.Errors.Add(displayName + ": " + ex.Message);
                log("失败: " + displayName + " -> " + ex.Message);
            }
            finally
            {
                CloseDocument(application, model);
                ReleaseComObject(model);
                ReleaseComObject(application);
            }
        }

        return summary;
    }

    private static void ValidateTemplatePath(string templatePath)
    {
        if (string.IsNullOrWhiteSpace(templatePath))
        {
            throw new InvalidOperationException("请先选择母模型文件。");
        }

        if (!File.Exists(templatePath))
        {
            throw new FileNotFoundException("找不到母模型文件。", templatePath);
        }

        if (!string.Equals(Path.GetExtension(templatePath), ".SLDPRT", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("当前版本只支持 SLDPRT 母模型。");
        }
    }

    private static ISldWorks ConnectOrCreateApplication(SolidWorksInstallationInfo? installation, bool keepVisible)
    {
        ISldWorks? application = null;
        try
        {
            var preferredProgId = installation?.ProgId;
            if (!string.IsNullOrWhiteSpace(preferredProgId))
            {
                application = TryGetRunningApplication(preferredProgId!);
            }

            if (application == null)
            {
                application = TryGetRunningApplication("SldWorks.Application");
            }
        }
        catch
        {
        }

        if (application == null)
        {
            application = StartPreferredApplication(installation) ?? CreateFromProgId(installation?.ProgId) ?? CreateFromProgId("SldWorks.Application");
        }

        if (application == null)
        {
            throw new InvalidOperationException("当前电脑没有可用的 SolidWorks COM 接口。");
        }

        application.Visible = keepVisible;
        return application;
    }

    private static ISldWorks? TryGetRunningApplication(string progId)
    {
        try
        {
            return (ISldWorks)Marshal.GetActiveObject(progId);
        }
        catch
        {
            return null;
        }
    }

    private static ISldWorks? CreateFromProgId(string? progId)
    {
        if (string.IsNullOrWhiteSpace(progId))
        {
            return null;
        }

        var type = Type.GetTypeFromProgID(progId, throwOnError: false);
        if (type == null)
        {
            return null;
        }

        return (ISldWorks?)Activator.CreateInstance(type);
    }

    private static ISldWorks? StartPreferredApplication(SolidWorksInstallationInfo? installation)
    {
        if (installation == null || string.IsNullOrWhiteSpace(installation.ExecutablePath) || !File.Exists(installation.ExecutablePath))
        {
            return null;
        }

        System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
        {
            FileName = installation.ExecutablePath,
            UseShellExecute = true
        });

        for (var attempt = 0; attempt < 30; attempt++)
        {
            System.Threading.Thread.Sleep(1000);
            var application = !string.IsNullOrWhiteSpace(installation.ProgId)
                ? TryGetRunningApplication(installation.ProgId)
                : null;

            if (application != null)
            {
                return application;
            }
        }

        return null;
    }

    private static ModelDoc2 OpenTemplate(ISldWorks application, string templatePath)
    {
        var errors = 0;
        var warnings = 0;
        var model = application.OpenDoc6(
            templatePath,
            (int)swDocumentTypes_e.swDocPART,
            (int)swOpenDocOptions_e.swOpenDocOptions_Silent,
            string.Empty,
            ref errors,
            ref warnings);

        if (model == null)
        {
            throw new InvalidOperationException("SolidWorks 无法打开母模型，错误码: " + errors);
        }

        return model;
    }

    private static List<TemplateDimensionInfo> ExtractDimensions(ModelDoc2 model)
    {
        var result = new List<TemplateDimensionInfo>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        for (var feature = model.FirstFeature() as Feature; feature != null; feature = feature.GetNextFeature() as Feature)
        {
            var displayDimensionObject = feature.GetFirstDisplayDimension();
            while (displayDimensionObject is DisplayDimension displayDimension)
            {
                var dimension = displayDimension.GetDimension2(0) as Dimension;
                if (dimension != null)
                {
                    var fullName = SafeGetDimensionName(dimension, displayDimension);
                    if (!string.IsNullOrWhiteSpace(fullName) && seen.Add(fullName))
                    {
                        var valueKind = GetDimensionValueKind(dimension);
                        result.Add(new TemplateDimensionInfo(
                            GetShortName(fullName),
                            fullName,
                            ConvertSystemValueToDisplayValue(dimension.SystemValue, valueKind),
                            valueKind,
                            GetUnitLabel(valueKind)));
                    }
                }

                displayDimensionObject = feature.GetNextDisplayDimension(displayDimensionObject);
                ReleaseComObject(dimension);
                ReleaseComObject(displayDimension);
            }
        }

        return result;
    }

    private static string SafeGetDimensionName(Dimension dimension, DisplayDimension displayDimension)
    {
        try
        {
            var fullName = dimension.FullName;
            if (!string.IsNullOrWhiteSpace(fullName))
            {
                return fullName;
            }
        }
        catch
        {
        }

        try
        {
            var name = dimension.Name;
            if (!string.IsNullOrWhiteSpace(name))
            {
                return name;
            }
        }
        catch
        {
        }

        return displayDimension.GetNameForSelection() ?? string.Empty;
    }

    private static string GetShortName(string fullName)
    {
        var atIndex = fullName.IndexOf('@');
        return atIndex >= 0 ? fullName.Substring(0, atIndex) : fullName;
    }

    private static void ApplyDimensionValue(ModelDoc2 model, TemplateDimensionInfo dimensionInfo, string rawValue)
    {
        var normalized = NormalizeInput(rawValue, dimensionInfo.ValueKind);
        if (!double.TryParse(normalized, NumberStyles.Float, CultureInfo.InvariantCulture, out var displayValue) &&
            !double.TryParse(normalized, NumberStyles.Float, CultureInfo.CurrentCulture, out displayValue))
        {
            throw new InvalidOperationException("尺寸值不是有效数字: " + rawValue);
        }

        var dimension = model.Parameter(dimensionInfo.FullName) as Dimension;
        if (dimension == null)
        {
            throw new InvalidOperationException("找不到尺寸: " + dimensionInfo.FullName);
        }

        dimension.SystemValue = ConvertDisplayValueToSystemValue(displayValue, dimensionInfo.ValueKind);
        ReleaseComObject(dimension);
    }

    private static DimensionValueKind GetDimensionValueKind(Dimension dimension)
    {
        try
        {
            var raw = ((object)dimension).GetType().InvokeMember(
                "GetType",
                BindingFlags.InvokeMethod,
                null,
                dimension,
                null,
                CultureInfo.InvariantCulture);

            return raw switch
            {
                (int)swDimensionParamType_e.swDimensionParamTypeDoubleLinear => DimensionValueKind.LengthMm,
                (int)swDimensionParamType_e.swDimensionParamTypeDoubleAngular => DimensionValueKind.AngleDeg,
                (int)swDimensionParamType_e.swDimensionParamTypeInteger => DimensionValueKind.Integer,
                _ => DimensionValueKind.Unknown
            };
        }
        catch
        {
            return DimensionValueKind.Unknown;
        }
    }

    private static double ConvertSystemValueToDisplayValue(double systemValue, DimensionValueKind valueKind)
    {
        return valueKind switch
        {
            DimensionValueKind.LengthMm => systemValue * 1000.0,
            DimensionValueKind.AngleDeg => systemValue * 180.0 / Math.PI,
            DimensionValueKind.Integer => systemValue,
            _ => systemValue
        };
    }

    private static double ConvertDisplayValueToSystemValue(double displayValue, DimensionValueKind valueKind)
    {
        return valueKind switch
        {
            DimensionValueKind.LengthMm => displayValue / 1000.0,
            DimensionValueKind.AngleDeg => displayValue * Math.PI / 180.0,
            DimensionValueKind.Integer => displayValue,
            _ => displayValue
        };
    }

    private static string GetUnitLabel(DimensionValueKind valueKind)
    {
        return valueKind switch
        {
            DimensionValueKind.LengthMm => "mm",
            DimensionValueKind.AngleDeg => "deg",
            DimensionValueKind.Integer => "count",
            _ => "raw"
        };
    }

    private static string NormalizeInput(string rawValue, DimensionValueKind valueKind)
    {
        var normalized = rawValue.Trim();
        normalized = normalized.Replace(" ", string.Empty);

        if (valueKind == DimensionValueKind.LengthMm)
        {
            normalized = RemoveIgnoreCase(normalized, "mm");
            normalized = normalized.Replace("毫米", string.Empty);
        }
        else if (valueKind == DimensionValueKind.AngleDeg)
        {
            normalized = normalized.Replace("°", string.Empty);
            normalized = RemoveIgnoreCase(normalized, "deg");
            normalized = RemoveIgnoreCase(normalized, "degree");
            normalized = RemoveIgnoreCase(normalized, "degrees");
            normalized = normalized.Replace("度", string.Empty);
        }

        return normalized.Trim();
    }

    private static string RemoveIgnoreCase(string value, string token)
    {
        return value
            .Replace(token, string.Empty)
            .Replace(token.ToUpperInvariant(), string.Empty)
            .Replace(token.ToLowerInvariant(), string.Empty);
    }

    private static string BuildOutputFileName(string pattern, Dictionary<string, string> row, string templatePath)
    {
        var resolved = string.IsNullOrWhiteSpace(pattern) ? "{ConfigName}" : pattern;
        foreach (var pair in row)
        {
            resolved = resolved.Replace("{" + pair.Key + "}", pair.Value ?? string.Empty);
        }

        foreach (var invalid in Path.GetInvalidFileNameChars())
        {
            resolved = resolved.Replace(invalid, '_');
        }

        resolved = resolved.Trim();
        if (string.IsNullOrWhiteSpace(resolved))
        {
            resolved = "GeneratedPart";
        }

        var extension = Path.GetExtension(templatePath);
        if (!resolved.EndsWith(extension, StringComparison.OrdinalIgnoreCase))
        {
            resolved += extension;
        }

        return resolved;
    }

    private static string GetDisplayName(Dictionary<string, string> row)
    {
        if (row.TryGetValue("ConfigName", out var configName) && !string.IsNullOrWhiteSpace(configName))
        {
            return configName;
        }

        if (row.TryGetValue("DN", out var dn) && !string.IsNullOrWhiteSpace(dn))
        {
            return "DN" + dn;
        }

        return "未命名行";
    }

    private static void SaveCopy(ModelDoc2 model, string outputPath)
    {
        var errors = 0;
        var warnings = 0;
        var success = model.Extension.SaveAs(
            outputPath,
            0,
            (int)(swSaveAsOptions_e.swSaveAsOptions_Silent | swSaveAsOptions_e.swSaveAsOptions_Copy),
            null,
            ref errors,
            ref warnings);

        if (!success)
        {
            throw new InvalidOperationException("保存失败，错误码: " + errors + "，警告码: " + warnings);
        }
    }

    private static void CloseDocument(ISldWorks? application, ModelDoc2? model)
    {
        if (application == null || model == null)
        {
            return;
        }

        try
        {
            application.CloseDoc(model.GetTitle());
        }
        catch
        {
        }
    }

    private static void ReleaseComObject(object? comObject)
    {
        if (comObject == null || !Marshal.IsComObject(comObject))
        {
            return;
        }

        try
        {
            Marshal.FinalReleaseComObject(comObject);
        }
        catch
        {
        }
    }
}
