using System.Text;

namespace AccessGo.Api.Services;

/// <summary>
/// Streaming RFC-4180 CSV reader supporting UTF-8 BOM and quoted fields,
/// designed to avoid per-row dictionary allocations on large GTFS tables.
/// </summary>
internal static class GtfsCsvReader
{
    public static List<Dictionary<string, string>> ReadAllDictionaries(Stream stream)
    {
        using var reader = new StreamReader(stream, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false), detectEncodingFromByteOrderMarks: true);
        var header = ReadCsvRecord(reader);
        if (header is null || header.Count == 0)
        {
            return [];
        }

        var rows = new List<Dictionary<string, string>>();
        while (ReadCsvRecord(reader) is { } fields)
        {
            var dict = new Dictionary<string, string>(header.Count, StringComparer.Ordinal);
            for (var i = 0; i < header.Count; i++)
            {
                dict[header[i]] = i < fields.Count ? fields[i] : string.Empty;
            }
            rows.Add(dict);
        }
        return rows;
    }

    public static void StreamSelectedColumns(
        Stream stream,
        string[] columnNames,
        Action<string[]> onRow)
    {
        using var reader = new StreamReader(stream, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false), detectEncodingFromByteOrderMarks: true);
        var header = ReadCsvRecord(reader);
        if (header is null || header.Count == 0)
        {
            return;
        }

        var headerMap = new Dictionary<string, int>(header.Count, StringComparer.Ordinal);
        for (var i = 0; i < header.Count; i++)
        {
            headerMap.TryAdd(header[i], i);
        }

        var indices = new int[columnNames.Length];
        for (var i = 0; i < columnNames.Length; i++)
        {
            indices[i] = headerMap.TryGetValue(columnNames[i], out var idx) ? idx : -1;
        }

        var buffer = new string[columnNames.Length];
        while (ReadCsvRecord(reader) is { } fields)
        {
            for (var i = 0; i < indices.Length; i++)
            {
                var idx = indices[i];
                buffer[i] = idx >= 0 && idx < fields.Count ? fields[idx] : string.Empty;
            }
            onRow(buffer);
        }
    }

    private static List<string>? ReadCsvRecord(StreamReader reader)
    {
        if (reader.EndOfStream)
        {
            return null;
        }

        var fields = new List<string>();
        var current = new StringBuilder();
        var inQuotes = false;
        var hasContent = false;

        while (true)
        {
            var chInt = reader.Read();
            if (chInt == -1)
            {
                if (!hasContent && fields.Count == 0)
                {
                    return null;
                }
                fields.Add(current.ToString());
                return fields;
            }

            var ch = (char)chInt;
            if (inQuotes)
            {
                if (ch == '"')
                {
                    if (reader.Peek() == '"')
                    {
                        reader.Read();
                        current.Append('"');
                    }
                    else
                    {
                        inQuotes = false;
                    }
                }
                else
                {
                    current.Append(ch);
                }
            }
            else
            {
                if (ch == '"')
                {
                    inQuotes = true;
                    hasContent = true;
                }
                else if (ch == ',')
                {
                    fields.Add(current.ToString());
                    current.Clear();
                    hasContent = true;
                }
                else if (ch == '\r')
                {
                    if (reader.Peek() == '\n')
                    {
                        reader.Read();
                    }
                    fields.Add(current.ToString());
                    return fields;
                }
                else if (ch == '\n')
                {
                    fields.Add(current.ToString());
                    return fields;
                }
                else
                {
                    current.Append(ch);
                    hasContent = true;
                }
            }
        }
    }
}
