using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Microsoft.VisualBasic.FileIO;

namespace SolidWorksTemplateBatchGenerator;

internal static class CsvBatchReader
{
    public static CsvBatchData Load(string path) => Read(path, false);
    internal static CsvBatchData LoadStrict(string path) => Read(path, true);

    private static CsvBatchData Read(string path, bool strict)
    {
        if (!File.Exists(path))
        {
            throw new FileNotFoundException("找不到数据表文件。", path);
        }

        using var parser = new TextFieldParser(path, Encoding.UTF8);
        parser.TextFieldType = FieldType.Delimited;
        parser.HasFieldsEnclosedInQuotes = true;
        parser.SetDelimiters(",");

        if (parser.EndOfData)
        {
            throw new InvalidOperationException("数据表是空的。");
        }

        var headers = parser.ReadFields()?.Select(item => (item ?? string.Empty).Trim()).ToArray()
            ?? throw new InvalidOperationException("无法读取数据表表头。");

        if (headers.Length == 0)
        {
            throw new InvalidOperationException("数据表没有表头。");
        }

        if (strict && (headers.Any(string.IsNullOrWhiteSpace) ||
            headers.Distinct(StringComparer.OrdinalIgnoreCase).Count() != headers.Length ||
            !headers.Contains("ConfigName", StringComparer.OrdinalIgnoreCase) || headers.Length < 2))
            throw new InvalidDataException("需要 ConfigName 和唯一、非空的尺寸列名。");
        var rows = new List<Dictionary<string, string>>();
        while (!parser.EndOfData)
        {
            var fields = parser.ReadFields();
            if (fields == null || fields.All(string.IsNullOrWhiteSpace))
            {
                continue;
            }

            if (strict && (fields.Length != headers.Length || fields.Any(string.IsNullOrWhiteSpace)))
                throw new InvalidDataException($"第 {rows.Count + 2} 行有空值或列数不符。");
            var row = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            for (var i = 0; i < headers.Length; i++)
            {
                var value = i < fields.Length ? fields[i]?.Trim() ?? string.Empty : string.Empty;
                row[headers[i]] = value;
            }

            rows.Add(row);
        }

        return new CsvBatchData(headers, rows);
    }
}
