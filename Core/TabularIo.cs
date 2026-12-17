using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Xml.Linq;

namespace CableRoute.Core
{
    public sealed class ImportResult
    {
        public List<CableRouteItem> Items { get; set; } = new List<CableRouteItem>();
        public List<string> Warnings { get; set; } = new List<string>();
    }

    /// <summary>
    /// Zero-dependency reader/writer for Excel (.xlsx via OpenXML) and CSV (UTF-8 / GBK auto-detect).
    /// </summary>
    public static class TabularIo
    {
        private static readonly XNamespace MainNs = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
        private static readonly XNamespace RelNs = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
        private static readonly XNamespace PkgRelNs = "http://schemas.openxmlformats.org/package/2006/relationships";

        public static ImportResult ImportSchedule(string filePath)
        {
            if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
                throw new FileNotFoundException("找不到清册文件。", filePath);

            string ext = Path.GetExtension(filePath).ToLowerInvariant();
            List<List<string>> rows;
            if (ext == ".xlsx")
                rows = ReadXlsxFirstSheet(filePath);
            else if (ext == ".csv" || ext == ".txt")
                rows = ReadCsv(filePath);
            else
                throw new NotSupportedException($"暂不支持的文件格式：{ext}（请使用 .xlsx 或 .csv）。");

            return ParseScheduleRows(rows);
        }

        private static ImportResult ParseScheduleRows(List<List<string>> rows)
        {
            var result = new ImportResult();
            if (rows == null || rows.Count == 0)
            {
                result.Warnings.Add("文件内容为空。");
                return result;
            }

            // Locate header row (first non-empty row within top 10 rows that matches at least 2 known columns)
            int headerRowIndex = -1;
            int colCode = -1, colStart = -1, colEnd = -1, colSpec = -1, colCount = -1, colWaypoints = -1, colNotes = -1;

            int scanLimit = Math.Min(rows.Count, 10);
            for (int r = 0; r < scanLimit; r++)
            {
                var row = rows[r];
                int hits = 0;
                int cCode = -1, cStart = -1, cEnd = -1, cSpec = -1, cCount = -1, cWp = -1, cNotes = -1;

                for (int c = 0; c < row.Count; c++)
                {
                    string h = NormalizeHeader(row[c]);
                    if (string.IsNullOrEmpty(h)) continue;

                    if (cCode < 0 && MatchesAny(h, "电缆编号", "回路编号", "回路号", "编号", "回路", "cablecode", "circuit", "code", "runid", "id"))
                    { cCode = c; hits++; }
                    else if (cStart < 0 && MatchesAny(h, "起点", "起点设备", "起端", "始端", "配电箱", "起点编号", "from", "start", "source"))
                    { cStart = c; hits++; }
                    else if (cEnd < 0 && MatchesAny(h, "终点", "终点设备", "终端", "末端", "用电设备", "终点编号", "to", "end", "target", "destination"))
                    { cEnd = c; hits++; }
                    else if (cSpec < 0 && MatchesAny(h, "规格型号", "电缆规格", "型号规格", "规格", "型号", "电缆型号", "spec", "specification", "type", "model"))
                    { cSpec = c; hits++; }
                    else if (cCount < 0 && MatchesAny(h, "根数", "数量", "条数", "回数", "count", "qty", "quantity"))
                    { cCount = c; hits++; }
                    else if (cWp < 0 && MatchesAny(h, "必经桥架", "必经点", "途经桥架", "waypoints", "via"))
                    { cWp = c; hits++; }
                    else if (cNotes < 0 && MatchesAny(h, "备注", "说明", "notes", "remark", "remarks", "comments"))
                    { cNotes = c; hits++; }
                }

                if (hits >= 2 && (cStart >= 0 || cEnd >= 0))
                {
                    headerRowIndex = r;
                    colCode = cCode; colStart = cStart; colEnd = cEnd;
                    colSpec = cSpec; colCount = cCount; colWaypoints = cWp; colNotes = cNotes;
                    break;
                }
            }

            // Fallback positional layout if no header matched: [编号, 起点, 终点, 规格型号, 根数, 备注]
            int dataStartRow;
            if (headerRowIndex >= 0)
            {
                dataStartRow = headerRowIndex + 1;
            }
            else
            {
                result.Warnings.Add("未识别到标准表头，已按默认列顺序（编号、起点、终点、规格型号、根数、备注）解析。");
                colCode = 0; colStart = 1; colEnd = 2; colSpec = 3; colCount = 4; colNotes = 5;
                dataStartRow = 0;
            }

            int autoIndex = 1;
            for (int r = dataStartRow; r < rows.Count; r++)
            {
                var row = rows[r];
                if (row.All(string.IsNullOrWhiteSpace)) continue;

                string code = GetCell(row, colCode);
                string start = GetCell(row, colStart);
                string end = GetCell(row, colEnd);
                string spec = GetCell(row, colSpec);
                string countStr = GetCell(row, colCount);
                string wpStr = GetCell(row, colWaypoints);
                string notes = GetCell(row, colNotes);

                if (string.IsNullOrWhiteSpace(start) && string.IsNullOrWhiteSpace(end))
                    continue;

                int count = 1;
                if (!string.IsNullOrWhiteSpace(countStr))
                {
                    if (double.TryParse(countStr, NumberStyles.Any, CultureInfo.InvariantCulture, out double d) && d >= 1)
                        count = (int)Math.Round(d);
                    else
                        result.Warnings.Add($"第 {r + 1} 行根数“{countStr}”无效，已默认取 1。");
                }

                var waypoints = new List<int>();
                if (!string.IsNullOrWhiteSpace(wpStr))
                {
                    foreach (string part in wpStr.Split(new[] { ',', ';', '，', '；', ' ', '>' }, StringSplitOptions.RemoveEmptyEntries))
                    {
                        string cleaned = part.Trim().TrimStart('#');
                        if (int.TryParse(cleaned, out int wpId) && wpId > 0)
                            waypoints.Add(wpId);
                    }
                }

                result.Items.Add(new CableRouteItem
                {
                    CableCode = string.IsNullOrWhiteSpace(code) ? $"C-{autoIndex:000}" : code.Trim(),
                    StartLabel = start.Trim(),
                    EndLabel = end.Trim(),
                    Spec = spec.Trim(),
                    Count = count,
                    WaypointElementIds = waypoints,
                    Notes = notes.Trim()
                });
                autoIndex++;
            }

            return result;
        }

        public static void WriteImportTemplateXlsx(string filePath)
        {
            var sheets = new List<SheetPayload>
            {
                new SheetPayload
                {
                    Name = "电缆清册模板",
                    Headers = new[] { "电缆编号", "起点", "终点", "规格型号", "根数", "必经桥架", "备注" },
                    ColumnWidths = new[] { 14.0, 18.0, 18.0, 22.0, 8.0, 16.0, 24.0 },
                    Rows = new List<object[]>
                    {
                        new object[] { "WL1", "AL1", "AP1", "YJV-4x50+1x25", 1, "", "填配电箱标记/名称或构件ElementId" },
                        new object[] { "WL2", "AL1", "AP2", "WDZN-YJV-5x16", 2, "", "多根并联填根数" }
                    }
                }
            };
            WriteXlsx(filePath, sheets);
        }

        public static void ExportReportXlsx(string filePath, IList<CableRouteItem> items, IList<CableSpecSummary> summaries)
        {
            var detailRows = new List<object[]>();
            foreach (var it in items ?? new List<CableRouteItem>())
            {
                string offTray = (it.StartOffTrayDistM > 0.001 || it.EndOffTrayDistM > 0.001)
                    ? $"起:{it.StartOffTrayDistM:0.##} / 终:{it.EndOffTrayDistM:0.##}"
                    : "0";

                detailRows.Add(new object[]
                {
                    it.CableCode ?? "",
                    it.Spec ?? "",
                    it.Count,
                    it.StartLabel ?? "",
                    it.EndLabel ?? "",
                    it.StatusDisplay,
                    Math.Round(it.SingleLengthM, 3, MidpointRounding.AwayFromZero),
                    Math.Round(it.TotalLengthM, 3, MidpointRounding.AwayFromZero),
                    Math.Round(it.StraightLengthM, 3, MidpointRounding.AwayFromZero),
                    Math.Round(it.FittingLengthM, 3, MidpointRounding.AwayFromZero),
                    Math.Round(it.VerticalRiseM, 3, MidpointRounding.AwayFromZero),
                    offTray,
                    it.PathElementIds != null ? it.PathElementIds.Count : 0,
                    it.StatusMessage ?? "",
                    it.Notes ?? ""
                });
            }

            var summaryRows = BuildSummaryRows(summaries);

            var sheets = new List<SheetPayload>
            {
                new SheetPayload
                {
                    Name = "电缆敷设明细",
                    Headers = new[]
                    {
                        "电缆编号", "规格型号", "根数", "起点", "终点", "状态",
                        "单根桥架全长(m)", "合计长度(m)", "直段/立管(m)", "配件中心线(m)",
                        "竖向累计爬升(m)", "离桥距离参考(m)", "途经桥架段数", "诊断说明", "备注"
                    },
                    ColumnWidths = new[] { 14.0, 22.0, 8.0, 16.0, 16.0, 14.0, 15.0, 14.0, 13.0, 13.0, 15.0, 17.0, 13.0, 32.0, 20.0 },
                    Rows = detailRows
                },
                new SheetPayload
                {
                    Name = "规格工程量汇总",
                    Headers = new[] { "规格型号", "回路数", "总根数", "合计长度(m)" },
                    ColumnWidths = new[] { 26.0, 12.0, 12.0, 16.0 },
                    Rows = summaryRows
                }
            };

            WriteXlsx(filePath, sheets);
        }

        private static List<object[]> BuildSummaryRows(IList<CableSpecSummary> summaries)
        {
            var summaryRows = new List<object[]>();
            int totalRoutes = 0;
            int totalPieces = 0;
            double grandLength = 0.0;

            foreach (var s in summaries ?? new List<CableSpecSummary>())
            {
                totalRoutes += s.RouteCount;
                totalPieces += s.CablePieceCount;
                grandLength += s.TotalLengthM;
                summaryRows.Add(new object[]
                {
                    s.Spec ?? "",
                    s.RouteCount,
                    s.CablePieceCount,
                    Math.Round(s.TotalLengthM, 3, MidpointRounding.AwayFromZero)
                });
            }
            summaryRows.Add(new object[]
            {
                "总计",
                totalRoutes,
                totalPieces,
                Math.Round(grandLength, 3, MidpointRounding.AwayFromZero)
            });
            return summaryRows;
        }

        public static void ExportReportCsv(string filePath, IList<CableRouteItem> items)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(filePath)));
            File.WriteAllText(filePath, BuildDetailCsv(items), new UTF8Encoding(true));
        }

        public static void ExportReportCsvPackage(string filePath, IList<CableRouteItem> items, IList<CableSpecSummary> summaries)
        {
            string fullPath = Path.GetFullPath(filePath);
            string dir = Path.GetDirectoryName(fullPath);
            Directory.CreateDirectory(dir);
            string staged = Path.Combine(dir, Guid.NewGuid().ToString("N") + ".tmp");
            try
            {
                using (var output = new FileStream(staged, FileMode.CreateNew, FileAccess.Write))
                using (var zip = new ZipArchive(output, ZipArchiveMode.Create))
                {
                    using (var detail = new StreamWriter(zip.CreateEntry("电缆敷设明细.csv").Open(), new UTF8Encoding(true)))
                        detail.Write(BuildDetailCsv(items));
                    using (var summary = new StreamWriter(zip.CreateEntry("规格工程量汇总.csv").Open(), new UTF8Encoding(true)))
                    {
                        summary.WriteLine("规格型号,回路数,总根数,合计长度(m)");
                        foreach (var row in BuildSummaryRows(summaries))
                            summary.WriteLine(string.Join(",", row.Select(v => CsvEscape(Convert.ToString(v, CultureInfo.InvariantCulture)))));
                    }
                }
                if (File.Exists(fullPath)) File.Replace(staged, fullPath, null);
                else File.Move(staged, fullPath);
            }
            finally { if (File.Exists(staged)) File.Delete(staged); }
        }

        private static string BuildDetailCsv(IList<CableRouteItem> items)
        {
            var sb = new StringBuilder();
            sb.AppendLine(string.Join(",", new[]
            {
                "电缆编号", "规格型号", "根数", "起点", "终点", "状态",
                "单根桥架全长(m)", "合计长度(m)", "直段/立管(m)", "配件中心线(m)",
                "竖向累计爬升(m)", "途经桥架段数", "诊断说明", "备注"
            }.Select(CsvEscape)));

            foreach (var it in items ?? new List<CableRouteItem>())
            {
                sb.AppendLine(string.Join(",", new[]
                {
                    it.CableCode ?? "",
                    it.Spec ?? "",
                    it.Count.ToString(CultureInfo.InvariantCulture),
                    it.StartLabel ?? "",
                    it.EndLabel ?? "",
                    it.StatusDisplay,
                    Math.Round(it.SingleLengthM, 3, MidpointRounding.AwayFromZero).ToString("0.###", CultureInfo.InvariantCulture),
                    Math.Round(it.TotalLengthM, 3, MidpointRounding.AwayFromZero).ToString("0.###", CultureInfo.InvariantCulture),
                    Math.Round(it.StraightLengthM, 3, MidpointRounding.AwayFromZero).ToString("0.###", CultureInfo.InvariantCulture),
                    Math.Round(it.FittingLengthM, 3, MidpointRounding.AwayFromZero).ToString("0.###", CultureInfo.InvariantCulture),
                    Math.Round(it.VerticalRiseM, 3, MidpointRounding.AwayFromZero).ToString("0.###", CultureInfo.InvariantCulture),
                    (it.PathElementIds != null ? it.PathElementIds.Count : 0).ToString(CultureInfo.InvariantCulture),
                    it.StatusMessage ?? "",
                    it.Notes ?? ""
                }.Select(CsvEscape)));
            }

            return sb.ToString();
        }

        // ---------------- XLSX Reader ----------------

        public static List<List<string>> ReadXlsxFirstSheet(string filePath)
        {
            using (var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            using (var zip = new ZipArchive(fs, ZipArchiveMode.Read))
            {
                var sharedStrings = ReadSharedStrings(zip);
                string sheetEntryPath = ResolveFirstSheetPath(zip);
                var sheetEntry = zip.GetEntry(sheetEntryPath);
                if (sheetEntry == null)
                    throw new InvalidDataException("Excel 文件中未找到工作表内容。");

                XDocument doc;
                using (var stream = sheetEntry.Open())
                    doc = XDocument.Load(stream);

                var rows = new List<List<string>>();
                var sheetData = doc.Root?.Element(MainNs + "sheetData");
                if (sheetData == null) return rows;

                foreach (var rowEl in sheetData.Elements(MainNs + "row"))
                {
                    var rowCells = new List<string>();
                    int nextCol = 0;

                    foreach (var cellEl in rowEl.Elements(MainNs + "c"))
                    {
                        string rAttr = (string)cellEl.Attribute("r");
                        int colIndex = !string.IsNullOrEmpty(rAttr) ? ParseColumnIndex(rAttr) : nextCol;
                        while (rowCells.Count <= colIndex) rowCells.Add("");
                        rowCells[colIndex] = ReadCellValue(cellEl, sharedStrings);
                        nextCol = colIndex + 1;
                    }
                    rows.Add(rowCells);
                }

                return rows;
            }
        }

        private static List<string> ReadSharedStrings(ZipArchive zip)
        {
            var list = new List<string>();
            var entry = zip.GetEntry("xl/sharedStrings.xml");
            if (entry == null) return list;

            XDocument doc;
            using (var s = entry.Open())
                doc = XDocument.Load(s);

            foreach (var si in doc.Root.Elements(MainNs + "si"))
            {
                var t = si.Element(MainNs + "t");
                if (t != null)
                {
                    list.Add(t.Value);
                }
                else
                {
                    var sb = new StringBuilder();
                    foreach (var r in si.Elements(MainNs + "r"))
                    {
                        var rt = r.Element(MainNs + "t");
                        if (rt != null) sb.Append(rt.Value);
                    }
                    list.Add(sb.ToString());
                }
            }
            return list;
        }

        private static string ResolveFirstSheetPath(ZipArchive zip)
        {
            var wbEntry = zip.GetEntry("xl/workbook.xml");
            var relsEntry = zip.GetEntry("xl/_rels/workbook.xml.rels");
            if (wbEntry != null && relsEntry != null)
            {
                XDocument wbDoc, relsDoc;
                using (var s = wbEntry.Open()) wbDoc = XDocument.Load(s);
                using (var s = relsEntry.Open()) relsDoc = XDocument.Load(s);

                var firstSheet = wbDoc.Root?.Element(MainNs + "sheets")?.Element(MainNs + "sheet");
                string rId = (string)firstSheet?.Attribute(RelNs + "id");
                if (!string.IsNullOrEmpty(rId))
                {
                    var rel = relsDoc.Root?.Elements(PkgRelNs + "Relationship")
                        .FirstOrDefault(x => (string)x.Attribute("Id") == rId);
                    string target = (string)rel?.Attribute("Target");
                    if (!string.IsNullOrEmpty(target))
                    {
                        target = target.Replace('\\', '/').TrimStart('/');
                        if (!target.StartsWith("xl/", StringComparison.OrdinalIgnoreCase))
                            target = "xl/" + target;
                        return target;
                    }
                }
            }
            return "xl/worksheets/sheet1.xml";
        }

        private static string ReadCellValue(XElement cellEl, List<string> sharedStrings)
        {
            string type = (string)cellEl.Attribute("t") ?? "";
            if (type == "inlineStr")
            {
                var isEl = cellEl.Element(MainNs + "is");
                if (isEl == null) return "";
                var t = isEl.Element(MainNs + "t");
                if (t != null) return t.Value;
                return string.Concat(isEl.Descendants(MainNs + "t").Select(x => x.Value));
            }

            var v = cellEl.Element(MainNs + "v");
            if (v == null) return "";
            string raw = v.Value;

            if (type == "s")
            {
                if (int.TryParse(raw, out int idx) && idx >= 0 && idx < sharedStrings.Count)
                    return sharedStrings[idx];
                return "";
            }
            if (type == "b")
                return raw == "1" ? "TRUE" : "FALSE";

            return raw;
        }

        private static int ParseColumnIndex(string cellRef)
        {
            int col = 0;
            foreach (char ch in cellRef)
            {
                if (ch >= 'A' && ch <= 'Z')
                    col = col * 26 + (ch - 'A' + 1);
                else if (ch >= 'a' && ch <= 'z')
                    col = col * 26 + (ch - 'a' + 1);
                else
                    break;
            }
            return Math.Max(0, col - 1);
        }

        // ---------------- XLSX Writer ----------------

        private sealed class SheetPayload
        {
            public string Name { get; set; }
            public string[] Headers { get; set; }
            public double[] ColumnWidths { get; set; }
            public List<object[]> Rows { get; set; }
        }

        private static void WriteXlsx(string filePath, List<SheetPayload> sheets)
        {
            string dir = Path.GetDirectoryName(Path.GetFullPath(filePath));
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

            using (var fs = new FileStream(filePath, FileMode.Create, FileAccess.Write, FileShare.None))
            using (var zip = new ZipArchive(fs, ZipArchiveMode.Create))
            {
                WriteZipText(zip, "[Content_Types].xml", BuildContentTypesXml(sheets.Count));
                WriteZipText(zip, "_rels/.rels", BuildRootRelsXml());
                WriteZipText(zip, "xl/workbook.xml", BuildWorkbookXml(sheets));
                WriteZipText(zip, "xl/_rels/workbook.xml.rels", BuildWorkbookRelsXml(sheets.Count));
                WriteZipText(zip, "xl/styles.xml", BuildStylesXml());

                for (int i = 0; i < sheets.Count; i++)
                {
                    WriteZipText(zip, $"xl/worksheets/sheet{i + 1}.xml", BuildWorksheetXml(sheets[i]));
                }
            }
        }

        private static void WriteZipText(ZipArchive zip, string entryName, string content)
        {
            var entry = zip.CreateEntry(entryName, CompressionLevel.Optimal);
            using (var sw = new StreamWriter(entry.Open(), new UTF8Encoding(false)))
                sw.Write(content);
        }

        private static string BuildContentTypesXml(int sheetCount)
        {
            var sb = new StringBuilder();
            sb.Append("<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>");
            sb.Append("<Types xmlns=\"http://schemas.openxmlformats.org/package/2006/content-types\">");
            sb.Append("<Default Extension=\"rels\" ContentType=\"application/vnd.openxmlformats-package.relationships+xml\"/>");
            sb.Append("<Default Extension=\"xml\" ContentType=\"application/xml\"/>");
            sb.Append("<Override PartName=\"/xl/workbook.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml\"/>");
            sb.Append("<Override PartName=\"/xl/styles.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.spreadsheetml.styles+xml\"/>");
            for (int i = 1; i <= sheetCount; i++)
            {
                sb.Append($"<Override PartName=\"/xl/worksheets/sheet{i}.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml\"/>");
            }
            sb.Append("</Types>");
            return sb.ToString();
        }

        private static string BuildRootRelsXml()
        {
            return "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>" +
                   "<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\">" +
                   "<Relationship Id=\"rId1\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument\" Target=\"xl/workbook.xml\"/>" +
                   "</Relationships>";
        }

        private static string BuildWorkbookXml(List<SheetPayload> sheets)
        {
            var sb = new StringBuilder();
            sb.Append("<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>");
            sb.Append("<workbook xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\" xmlns:r=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships\">");
            sb.Append("<sheets>");
            for (int i = 0; i < sheets.Count; i++)
            {
                string safeName = XmlEscape(sheets[i].Name ?? $"Sheet{i + 1}");
                sb.Append($"<sheet name=\"{safeName}\" sheetId=\"{i + 1}\" r:id=\"rId{i + 1}\"/>");
            }
            sb.Append("</sheets></workbook>");
            return sb.ToString();
        }

        private static string BuildWorkbookRelsXml(int sheetCount)
        {
            var sb = new StringBuilder();
            sb.Append("<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>");
            sb.Append("<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\">");
            for (int i = 1; i <= sheetCount; i++)
            {
                sb.Append($"<Relationship Id=\"rId{i}\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/worksheet\" Target=\"worksheets/sheet{i}.xml\"/>");
            }
            sb.Append($"<Relationship Id=\"rId{sheetCount + 1}\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/styles\" Target=\"styles.xml\"/>");
            sb.Append("</Relationships>");
            return sb.ToString();
        }

        private static string BuildStylesXml()
        {
            // Style 0 = normal, Style 1 = bold header with soft teal fill, Style 2 = number 0.000
            return "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>" +
                   "<styleSheet xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\">" +
                   "<numFmts count=\"1\"><numFmt numFmtId=\"164\" formatCode=\"0.000\"/></numFmts>" +
                   "<fonts count=\"2\">" +
                   "<font><sz val=\"10\"/><name val=\"Microsoft YaHei\"/></font>" +
                   "<font><b/><sz val=\"10\"/><color rgb=\"FF1E3A4C\"/><name val=\"Microsoft YaHei\"/></font>" +
                   "</fonts>" +
                   "<fills count=\"3\">" +
                   "<fill><patternFill patternType=\"none\"/></fill>" +
                   "<fill><patternFill patternType=\"gray125\"/></fill>" +
                   "<fill><patternFill patternType=\"solid\"><fgColor rgb=\"FFE2F1F6\"/><bgColor indexed=\"64\"/></patternFill></fill>" +
                   "</fills>" +
                   "<borders count=\"2\">" +
                   "<border><left/><right/><top/><bottom/><diagonal/></border>" +
                   "<border><left style=\"thin\"><color rgb=\"FFD0DCE2\"/></left><right style=\"thin\"><color rgb=\"FFD0DCE2\"/></right><top style=\"thin\"><color rgb=\"FFD0DCE2\"/></top><bottom style=\"thin\"><color rgb=\"FFD0DCE2\"/></bottom><diagonal/></border>" +
                   "</borders>" +
                   "<cellStyleXfs count=\"1\"><xf numFmtId=\"0\" fontId=\"0\" fillId=\"0\" borderId=\"0\"/></cellStyleXfs>" +
                   "<cellXfs count=\"3\">" +
                   "<xf numFmtId=\"0\" fontId=\"0\" fillId=\"0\" borderId=\"1\" xfId=\"0\"/>" +
                   "<xf numFmtId=\"0\" fontId=\"1\" fillId=\"2\" borderId=\"1\" xfId=\"0\" applyFont=\"1\" applyFill=\"1\" applyBorder=\"1\"/>" +
                   "<xf numFmtId=\"164\" fontId=\"0\" fillId=\"0\" borderId=\"1\" xfId=\"0\" applyNumberFormat=\"1\" applyBorder=\"1\"/>" +
                   "</cellXfs></styleSheet>";
        }

        private static string BuildWorksheetXml(SheetPayload sheet)
        {
            var sb = new StringBuilder();
            sb.Append("<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>");
            sb.Append("<worksheet xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\">");

            if (sheet.ColumnWidths != null && sheet.ColumnWidths.Length > 0)
            {
                sb.Append("<cols>");
                for (int i = 0; i < sheet.ColumnWidths.Length; i++)
                {
                    string w = sheet.ColumnWidths[i].ToString("0.#", CultureInfo.InvariantCulture);
                    sb.Append($"<col min=\"{i + 1}\" max=\"{i + 1}\" width=\"{w}\" customWidth=\"1\"/>");
                }
                sb.Append("</cols>");
            }

            sb.Append("<sheetData>");
            int rowNum = 1;

            // Header row
            sb.Append($"<row r=\"{rowNum}\">");
            for (int c = 0; c < sheet.Headers.Length; c++)
            {
                string cellRef = ColumnLetter(c) + rowNum;
                sb.Append($"<c r=\"{cellRef}\" t=\"inlineStr\" s=\"1\"><is><t>{XmlEscape(sheet.Headers[c])}</t></is></c>");
            }
            sb.Append("</row>");
            rowNum++;

            // Data rows
            if (sheet.Rows != null)
            {
                foreach (var row in sheet.Rows)
                {
                    sb.Append($"<row r=\"{rowNum}\">");
                    for (int c = 0; c < row.Length; c++)
                    {
                        string cellRef = ColumnLetter(c) + rowNum;
                        object val = row[c];
                        if (val is int iv)
                        {
                            sb.Append($"<c r=\"{cellRef}\" s=\"0\"><v>{iv.ToString(CultureInfo.InvariantCulture)}</v></c>");
                        }
                        else if (val is double dv)
                        {
                            sb.Append($"<c r=\"{cellRef}\" s=\"2\"><v>{dv.ToString("0.###", CultureInfo.InvariantCulture)}</v></c>");
                        }
                        else
                        {
                            string s = val?.ToString() ?? "";
                            sb.Append($"<c r=\"{cellRef}\" t=\"inlineStr\" s=\"0\"><is><t>{XmlEscape(s)}</t></is></c>");
                        }
                    }
                    sb.Append("</row>");
                    rowNum++;
                }
            }

            sb.Append("</sheetData></worksheet>");
            return sb.ToString();
        }

        private static string ColumnLetter(int colIndex)
        {
            int n = colIndex + 1;
            var sb = new StringBuilder();
            while (n > 0)
            {
                int rem = (n - 1) % 26;
                sb.Insert(0, (char)('A' + rem));
                n = (n - 1) / 26;
            }
            return sb.ToString();
        }

        // ---------------- CSV Reader ----------------

        public static List<List<string>> ReadCsv(string filePath)
        {
            byte[] bytes = File.ReadAllBytes(filePath);
            string text = DecodeTextSmart(bytes);
            return ParseCsvText(text);
        }

        private static string DecodeTextSmart(byte[] bytes)
        {
            if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF)
                return Encoding.UTF8.GetString(bytes, 3, bytes.Length - 3);

            try
            {
                var strictUtf8 = new UTF8Encoding(false, throwOnInvalidBytes: true);
                return strictUtf8.GetString(bytes);
            }
            catch
            {
                return Encoding.GetEncoding(936).GetString(bytes); // GBK/GB18030 fallback for Chinese Excel CSV
            }
        }

        private static List<List<string>> ParseCsvText(string text)
        {
            var rows = new List<List<string>>();
            var row = new List<string>();
            var cell = new StringBuilder();
            bool inQuotes = false;

            for (int i = 0; i < text.Length; i++)
            {
                char ch = text[i];
                if (inQuotes)
                {
                    if (ch == '"')
                    {
                        if (i + 1 < text.Length && text[i + 1] == '"')
                        {
                            cell.Append('"');
                            i++;
                        }
                        else
                        {
                            inQuotes = false;
                        }
                    }
                    else
                    {
                        cell.Append(ch);
                    }
                }
                else
                {
                    if (ch == '"')
                    {
                        inQuotes = true;
                    }
                    else if (ch == ',')
                    {
                        row.Add(cell.ToString());
                        cell.Clear();
                    }
                    else if (ch == '\r')
                    {
                        if (i + 1 < text.Length && text[i + 1] == '\n') i++;
                        row.Add(cell.ToString());
                        cell.Clear();
                        rows.Add(row);
                        row = new List<string>();
                    }
                    else if (ch == '\n')
                    {
                        row.Add(cell.ToString());
                        cell.Clear();
                        rows.Add(row);
                        row = new List<string>();
                    }
                    else
                    {
                        cell.Append(ch);
                    }
                }
            }

            if (cell.Length > 0 || row.Count > 0)
            {
                row.Add(cell.ToString());
                rows.Add(row);
            }

            return rows;
        }

        private static string CsvEscape(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            if (s.IndexOfAny(new[] { ',', '"', '\r', '\n' }) >= 0)
                return "\"" + s.Replace("\"", "\"\"") + "\"";
            return s;
        }

        private static string XmlEscape(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            return s.Replace("&", "&amp;")
                    .Replace("<", "&lt;")
                    .Replace(">", "&gt;")
                    .Replace("\"", "&quot;")
                    .Replace("'", "&apos;");
        }

        private static string NormalizeHeader(string s)
        {
            if (string.IsNullOrWhiteSpace(s)) return "";
            return s.Trim().Replace(" ", "").Replace("_", "").Replace("-", "").Replace("（", "(").Replace("）", ")").ToLowerInvariant();
        }

        private static bool MatchesAny(string normalized, params string[] keys)
        {
            foreach (string k in keys)
            {
                if (normalized == k || normalized.Contains(k)) return true;
            }
            return false;
        }

        private static string GetCell(List<string> row, int col)
        {
            if (col < 0 || col >= row.Count) return "";
            return row[col] ?? "";
        }
    }
}
