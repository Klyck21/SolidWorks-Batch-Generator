using System.Collections.Generic;

namespace SolidWorksTemplateBatchGenerator;

internal enum DimensionValueKind
{
    LengthMm = 0,
    AngleDeg = 1,
    Integer = 2,
    Unknown = 99
}

internal sealed class TemplateDimensionInfo
{
    public TemplateDimensionInfo(
        string shortName,
        string fullName,
        double currentDisplayValue,
        DimensionValueKind valueKind,
        string unitLabel)
    {
        ShortName = shortName;
        FullName = fullName;
        CurrentDisplayValue = currentDisplayValue;
        ValueKind = valueKind;
        UnitLabel = unitLabel;
    }

    public string ShortName { get; }
    public string FullName { get; }
    public double CurrentDisplayValue { get; }
    public DimensionValueKind ValueKind { get; }
    public string UnitLabel { get; }
}

internal sealed class CsvBatchData
{
    public CsvBatchData(IReadOnlyList<string> headers, IReadOnlyList<Dictionary<string, string>> rows)
    {
        Headers = headers;
        Rows = rows;
    }

    public IReadOnlyList<string> Headers { get; }
    public IReadOnlyList<Dictionary<string, string>> Rows { get; }
}

internal sealed class GenerationOptions
{
    public string TemplatePath { get; set; } = string.Empty;
    public string OutputDirectory { get; set; } = string.Empty;
    public string FileNamePattern { get; set; } = "{ConfigName}";
    public bool KeepSolidWorksVisible { get; set; } = true;
    public SolidWorksInstallationInfo? SelectedInstallation { get; set; }
}

internal sealed class GenerationSummary
{
    public int SuccessCount { get; set; }
    public int FailureCount { get; set; }
    public List<string> Errors { get; } = new();
}

internal sealed class SolidWorksInstallationInfo
{
    public string DisplayName { get; set; } = string.Empty;
    public int MajorVersion { get; set; }
    public int Year { get; set; }
    public string ProgId { get; set; } = string.Empty;
    public string InstallLocation { get; set; } = string.Empty;
    public string ExecutablePath { get; set; } = string.Empty;
    public string PersistedKey => Year > 0 ? Year.ToString() : ProgId;

    public override string ToString()
    {
        return string.IsNullOrWhiteSpace(DisplayName) ? ("SOLIDWORKS " + Year) : DisplayName;
    }
}
