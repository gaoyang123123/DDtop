using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace DDtop
{
    // Only Stage receives user-selected paths. Model-facing methods address session snapshots by name.
    internal sealed class FileWorkspace : IDisposable
    {
        private sealed class Attachment
        {
            public byte[] Bytes;
            public string Text;
        }

        private readonly Dictionary<string, Attachment> files =
            new Dictionary<string, Attachment>(StringComparer.OrdinalIgnoreCase);
        private const int MaxBytes = 12 * 1024 * 1024;
        private const int MaxTotalBytes = 36 * 1024 * 1024;
        private const int MaxCharacters = 1000000;
        private const int MaxPage = 12000;
        private static readonly string[] Plain = { ".txt", ".md", ".csv", ".tsv", ".json", ".log" };
        private static readonly string[] Pictures = { ".png", ".jpg", ".jpeg", ".gif", ".bmp" };
        private static readonly string[] Outputs = { ".txt", ".md", ".csv", ".tsv", ".docx", ".xlsx" };
        private static readonly XNamespace W = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";
        private static readonly XNamespace S = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
        private static readonly XNamespace R = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
        private static readonly XNamespace P = "http://schemas.openxmlformats.org/package/2006/relationships";
        private static readonly XNamespace T = "http://schemas.openxmlformats.org/package/2006/content-types";
        private static readonly UTF8Encoding Utf8 = new UTF8Encoding(false, true);
        private readonly string outputDir = Path.Combine(LocalStorage.Root, "outputs");
        public event Action Changed;
        public string[] StagedNames { get { return files.Keys.OrderBy(n => n).ToArray(); } }

        public void Stage(string[] paths)
        {
            if (paths == null || paths.Length == 0) return;
            if (paths.Length + files.Count > 24) throw new InvalidDataException("此会话最多容纳 24 个附件。");
            // Take the whole selection or none of it, including failures mid-read.
            var added = new Dictionary<string, Attachment>(StringComparer.OrdinalIgnoreCase);
            int total = files.Values.Sum(f => f.Bytes.Length);
            foreach (string path in paths)
            {
                string name = Path.GetFileName(path);
                if (String.IsNullOrWhiteSpace(name) || Directory.Exists(path))
                    throw new InvalidDataException("请拖入文件。");
                string extension = Path.GetExtension(name).ToLowerInvariant();
                if (!Plain.Contains(extension) && !Pictures.Contains(extension) &&
                    extension != ".docx" && extension != ".xlsx")
                    throw new InvalidDataException("暂不支持附件类型 " + extension + "。支持文本、CSV、DOCX、XLSX 和常见图片。");
                using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read,
                    FileShare.ReadWrite | FileShare.Delete))
                {
                    if (stream.Length > MaxBytes || stream.Length + total > MaxTotalBytes)
                        throw new InvalidDataException("单个文件上限为 12 MiB，会话附件总上限为 36 MiB。");
                    int length = checked((int)stream.Length);
                    byte[] bytes = new byte[length];
                    int position = 0;
                    while (position < length)
                    {
                        int count = stream.Read(bytes, position, length - position);
                        if (count == 0) throw new IOException("附件在读取时发生变化，请重新拖入。");
                        position += count;
                    }
                    if (stream.Length != length) throw new IOException("附件在读取时发生变化，请重新拖入。");
                    name = UniqueName(name, candidate => files.ContainsKey(candidate) || added.ContainsKey(candidate));
                    added.Add(name, new Attachment { Bytes = bytes });
                    total += length;
                }
            }
            foreach (var entry in added) files.Add(entry.Key, entry.Value);
            Notify();
        }

        private static string UniqueName(string requested, Func<string, bool> exists)
        {
            string name = requested;
            for (int i = 2; exists(name); i++)
                name = Path.GetFileNameWithoutExtension(requested) + " (" + i + ")" + Path.GetExtension(requested);
            return name;
        }

        public void Remove(string name) { if (name != null && files.Remove(name)) Notify(); }
        private void Notify() { if (Changed != null) Changed(); }
        public void Dispose() { files.Clear(); Changed = null; }

        public string Describe()
        {
            string names = String.Join("\n", StagedNames.Select(n => n + " (" + files[n].Bytes.Length + " bytes)"));
            return "当前会话附件：\n" + (names.Length == 0 ? "（无）" : names) +
                "\n文本按字符偏移分段读取，DOCX 提取正文，XLSX 提取工作表和单元格值；图片可用视觉模型读取。" +
                "\n可创建 TXT、Markdown、DOCX、CSV、TSV、XLSX；XLSX 内容按行，以制表符分列。";
        }

        private Attachment Lookup(string name)
        {
            Attachment file;
            if (String.IsNullOrWhiteSpace(name) || !files.TryGetValue(name, out file))
                throw new InvalidDataException("未找到这个会话附件，请使用附件列表中的名称。");
            return file;
        }

        public string Read(string name, int offset, int limit)
        {
            Attachment file = Lookup(name);
            if (offset < 0 || limit <= 0) throw new ArgumentException("offset 应为非负数，limit 应为正数。");
            string ext = Path.GetExtension(name).ToLowerInvariant();
            if (file.Text == null)
            {
                if (Plain.Contains(ext)) file.Text = DecodeText(file.Bytes);
                else if (ext == ".docx" || ext == ".xlsx") file.Text = ReadPackage(file.Bytes, ext);
                else throw new InvalidDataException("请使用图片工具读取此附件。");
            }
            string text = file.Text;
            if (offset > text.Length) throw new ArgumentOutOfRangeException("offset", "偏移超过文本长度。");
            int count = Math.Min(Math.Min(limit, MaxPage), text.Length - offset);
            int next = offset + count;
            return "offset=" + offset + " total=" + text.Length + " next=" +
                (next < text.Length ? next.ToString(CultureInfo.InvariantCulture) : "end") +
                "\n" + text.Substring(offset, count);
        }

        private static string DecodeText(byte[] bytes)
        {
            string text;
            try
            {
                using (var stream = new MemoryStream(bytes))
                using (var reader = new StreamReader(stream, Utf8, true))
                    text = reader.ReadToEnd();
            }
            catch (DecoderFallbackException)
            {
                text = Encoding.GetEncoding(54936, EncoderFallback.ExceptionFallback,
                    DecoderFallback.ExceptionFallback).GetString(bytes);
            }
            if (text.Length > MaxCharacters || text.IndexOf('\0') >= 0)
                throw new InvalidDataException("文本过长或含二进制内容，请拆分并以 UTF-8 文本重新导入。");
            return text;
        }

        public string ImageDataUrl(string name)
        {
            Attachment file = Lookup(name);
            if (!Pictures.Contains(Path.GetExtension(name).ToLowerInvariant()))
                throw new InvalidDataException("此附件不是支持的图片。");
            using (var stream = new MemoryStream(file.Bytes))
            using (var image = Image.FromStream(stream, false, false))
            {
                if ((long)image.Width * image.Height > 24000000)
                    throw new InvalidDataException("单张图片上限为 2400 万像素。");
                double scale = Math.Min(1, 1800.0 / Math.Max(image.Width, image.Height));
                using (var bitmap = new Bitmap(Math.Max(1, (int)(image.Width * scale)),
                    Math.Max(1, (int)(image.Height * scale)), PixelFormat.Format24bppRgb))
                using (var g = Graphics.FromImage(bitmap))
                using (var output = new MemoryStream())
                {
                    g.Clear(Color.White);
                    g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                    g.DrawImage(image, 0, 0, bitmap.Width, bitmap.Height);
                    bitmap.Save(output, ImageFormat.Jpeg);
                    return "data:image/jpeg;base64," + Convert.ToBase64String(output.ToArray());
                }
            }
        }

        private static XElement XmlPart(ZipArchive archive, string name)
        {
            var part = archive.GetEntry(name);
            if (part == null) throw new InvalidDataException("Office 文档中缺少 " + name);
            var settings = new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit,
                XmlResolver = null, MaxCharactersInDocument = MaxBytes };
            using (var input = part.Open())
            using (var reader = XmlReader.Create(input, settings)) return XElement.Load(reader);
        }

        private static string ReadPackage(byte[] bytes, string extension)
        {
            using (var stream = new MemoryStream(bytes))
            using (var archive = new ZipArchive(stream, ZipArchiveMode.Read))
            {
                if (archive.Entries.Count > 3000 || archive.Entries.Any(e => e.Length > MaxBytes) ||
                    archive.Entries.Sum(e => e.Length) > 64L * 1024 * 1024)
                    throw new InvalidDataException("Office 文档超出解包大小限制。");
                var output = new StringBuilder();
                if (extension == ".docx")
                {
                    foreach (var para in XmlPart(archive, "word/document.xml").Descendants(W + "p"))
                    {
                        foreach (var run in para.Descendants())
                        {
                            if (run.Name == W + "t") output.Append(run.Value);
                            else if (run.Name == W + "tab") output.Append('\t');
                            else if (run.Name == W + "br") output.Append('\n');
                        }
                        output.AppendLine();
                        CheckTextLength(output);
                    }
                }
                else ReadSheets(archive, output);
                return output.ToString();
            }
        }

        private static void CheckTextLength(StringBuilder text)
        {
            if (text.Length > MaxCharacters)
                throw new InvalidDataException("提取的内容超过 100 万字符，请拆分文件后重试。");
        }

        private static string RichText(XElement parent)
        {
            return String.Concat(parent.Descendants(S + "t").Where(t =>
                !t.Ancestors(S + "rPh").Any()).Select(t => t.Value));
        }

        private static void ReadSheets(ZipArchive archive, StringBuilder output)
        {
            var workbook = XmlPart(archive, "xl/workbook.xml");
            var links = XmlPart(archive, "xl/_rels/workbook.xml.rels").Elements(P + "Relationship")
                .Where(x => (string)x.Attribute("TargetMode") != "External")
                .ToDictionary(x => (string)x.Attribute("Id"));
            var sharedLink = links.Values.FirstOrDefault(x => (string)x.Attribute("Type") == R.NamespaceName + "/sharedStrings");
            string[] shared = sharedLink == null ? new string[0] :
                XmlPart(archive, PartPath(sharedLink)).Elements(S + "si").Select(RichText).ToArray();
            foreach (var sheet in workbook.Descendants(S + "sheet"))
            {
                XElement link;
                if (!links.TryGetValue((string)sheet.Attribute(R + "id"), out link) ||
                    (string)link.Attribute("Type") != R.NamespaceName + "/worksheet") continue;
                output.AppendLine("[" + (string)sheet.Attribute("name") + "]");
                int rowIndex = 0;
                foreach (var row in XmlPart(archive, PartPath(link)).Descendants(S + "row"))
                {
                    rowIndex++;
                    int column = 0;
                    foreach (var cell in row.Elements(S + "c"))
                    {
                        string type = (string)cell.Attribute("t");
                        string value = (string)cell.Element(S + "v");
                        if (type == "inlineStr") value = RichText(cell);
                        if (type == "s" && value != null)
                        {
                            int i;
                            if (!int.TryParse(value, out i) || i < 0 || i >= shared.Length)
                                throw new InvalidDataException("表格的共享文本索引无效。");
                            value = shared[i];
                        }
                        if (value == null && cell.Element(S + "f") != null)
                            value = "=" + cell.Element(S + "f").Value;
                        if (column != 0) output.Append('\t');
                        output.Append((string)cell.Attribute("r") ?? (ColumnName(column) + rowIndex));
                        output.Append('=').Append(value);
                        column++;
                        CheckTextLength(output);
                    }
                    output.AppendLine();
                    CheckTextLength(output);
                }
            }
        }

        private static string PartPath(XElement link)
        {
            var book = new Uri("https://package.invalid/xl/workbook.xml");
            var target = new Uri(book, (string)link.Attribute("Target"));
            if (target.Host != book.Host || target.Scheme != book.Scheme)
                throw new InvalidDataException("Office 文件含外部工作表链接。");
            return Uri.UnescapeDataString(target.AbsolutePath.TrimStart('/'));
        }

        public string Write(string filename, string content)
        {
            string name = filename ?? "";
            if (name.Length > 100 || name.Length == 0 || name != name.Trim() || name.EndsWith(".") ||
                name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ||
                name.Any(c => Char.GetUnicodeCategory(c) == UnicodeCategory.Format) ||
                Regex.IsMatch(name, @"^(CON|PRN|AUX|NUL|CLOCK\$|CONIN\$|CONOUT\$|COM[1-9¹²³]|LPT[1-9¹²³]) *(\.|$)",
                    RegexOptions.IgnoreCase | RegexOptions.CultureInvariant))
                throw new InvalidDataException("请使用普通文件名，请勿包含目录或系统保留名称。");
            string ext = Path.GetExtension(name).ToLowerInvariant();
            if (!Outputs.Contains(ext)) throw new InvalidDataException("可输出 txt、md、docx、csv、tsv、xlsx。");
            if (content == null || content.Length > 200000)
                throw new InvalidDataException("每个输出文件最多 20 万字符。");
            if (files.Count >= 24) throw new InvalidDataException("会话附件已满，请先移除一个附件。");
            byte[] bytes;
            if (ext == ".docx" || ext == ".xlsx") bytes = OfficeFile(ext, content);
            else if (ext == ".csv" || ext == ".tsv")
            {
                string clean = SafeDelimitedText(content, ext == ".csv" ? ',' : '\t');
                bytes = Encoding.UTF8.GetPreamble().Concat(Utf8.GetBytes(clean)).ToArray();
            }
            else bytes = Utf8.GetBytes(content);
            if (bytes.Length + files.Values.Sum(f => f.Bytes.Length) > MaxTotalBytes)
                throw new InvalidDataException("会话已达到容量上限，请移除附件后重试。");
            Directory.CreateDirectory(outputDir);
            name = UniqueName(name, n => files.ContainsKey(n) || File.Exists(Path.Combine(outputDir, n)) ||
                Directory.Exists(Path.Combine(outputDir, n)));
            string path = Path.Combine(outputDir, name);
            // Move publishes only a complete file; a name collision never replaces an existing result.
            string temp = Path.Combine(outputDir, Guid.NewGuid().ToString("N") + ".tmp");
            try
            {
                File.WriteAllBytes(temp, bytes);
                File.Move(temp, path);
            }
            finally { if (File.Exists(temp)) File.Delete(temp); }
            files.Add(name, new Attachment { Bytes = bytes });
            Notify();
            return path;
        }

        private static string SafeDelimitedText(string content, char separator)
        {
            var result = new StringBuilder();
            var field = new StringBuilder();
            bool quoted = false, afterQuote = false;
            for (int i = 0; i <= content.Length; i++)
            {
                bool end = i == content.Length;
                char c = end ? '\0' : content[i];
                if (quoted && !end)
                {
                    if (c != '"') field.Append(c);
                    else if (i + 1 < content.Length && content[i + 1] == '"') { field.Append('"'); i++; }
                    else { quoted = false; afterQuote = true; }
                    continue;
                }
                bool line = c == '\r' || c == '\n';
                if (end || c == separator || line)
                {
                    if (quoted) throw new InvalidDataException("表格引号未闭合。");
                    string value = field.ToString();
                    string first = value.TrimStart();
                    decimal number;
                    if (first.Length != 0 && "=+-@＝＋－＠".IndexOf(first[0]) >= 0 &&
                        !Decimal.TryParse(first, NumberStyles.Float, CultureInfo.InvariantCulture, out number))
                        value = "'" + value;
                    result.Append('"').Append(value.Replace("\"", "\"\"")).Append('"');
                    field.Clear(); afterQuote = false;
                    if (line)
                    {
                        result.Append("\r\n");
                        if (c == '\r' && i + 1 < content.Length && content[i + 1] == '\n') i++;
                        if (i + 1 == content.Length) break;
                    }
                    else if (!end) result.Append(separator);
                }
                else if (c == '"' && field.Length == 0 && !afterQuote) quoted = true;
                else if (afterQuote) throw new InvalidDataException("表格引号后应为分隔符或换行。");
                else field.Append(c);
            }
            return result.ToString();
        }

        private static byte[] OfficeFile(string ext, string content)
        {
            bool word = ext == ".docx";
            string main = word ? "word/document.xml" : "xl/workbook.xml";
            string MIME = "application/vnd.openxmlformats-officedocument.";
            using (var stream = new MemoryStream())
            {
                using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, true))
                {
                    Put(zip, "[Content_Types].xml", new XElement(T + "Types",
                        new XElement(T + "Default", new XAttribute("Extension", "rels"),
                            new XAttribute("ContentType", "application/vnd.openxmlformats-package.relationships+xml")),
                        new XElement(T + "Default", new XAttribute("Extension", "xml"),
                            new XAttribute("ContentType", "application/xml")),
                        Override(main, MIME + (word ? "wordprocessingml.document" : "spreadsheetml.sheet") + ".main+xml"),
                        word ? null : Override("xl/worksheets/sheet1.xml", MIME + "spreadsheetml.worksheet+xml")));
                    Put(zip, "_rels/.rels", Relationship("officeDocument", main));
                    string[] rows = content.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
                    if (word)
                    {
                        Put(zip, main, new XElement(W + "document", new XAttribute(XNamespace.Xmlns + "w", W),
                            new XElement(W + "body", rows.Select(line => new XElement(W + "p",
                                new XElement(W + "r", new XElement(W + "t", new XAttribute(XNamespace.Xml + "space",
                                    "preserve"), line)))), new XElement(W + "sectPr"))));
                    }
                    else
                    {
                        Put(zip, main, new XElement(S + "workbook", new XAttribute(XNamespace.Xmlns + "r", R),
                            new XElement(S + "sheets", new XElement(S + "sheet", new XAttribute("name", "Sheet1"),
                                new XAttribute("sheetId", 1), new XAttribute(R + "id", "rId1")))));
                        Put(zip, "xl/_rels/workbook.xml.rels", Relationship("worksheet", "worksheets/sheet1.xml"));
                        Put(zip, "xl/worksheets/sheet1.xml", Worksheet(rows));
                    }
                }
                return stream.ToArray();
            }
        }

        private static XElement Worksheet(string[] rows)
        {
            if (rows.Length > 10000) throw new InvalidDataException("输出表格最多 10000 行。");
            var data = new XElement(S + "sheetData");
            for (int r = 0; r < rows.Length; r++)
            {
                var row = new XElement(S + "row", new XAttribute("r", r + 1));
                string[] cells = rows[r].Split('\t');
                if (cells.Length > 256) throw new InvalidDataException("输出表格最多 256 列。");
                for (int c = 0; c < cells.Length; c++)
                {
                    string value = cells[c];
                    if (value.Length > 32767) throw new InvalidDataException("单元格超过 Excel 文本长度限制。");
                    var cell = new XElement(S + "c", new XAttribute("r", ColumnName(c) + (r + 1)));
                    // Preserve identifiers and long numbers exactly; Excel can calculate ordinary numeric cells.
                    if (value.Length <= 15 && Regex.IsMatch(value, @"^-?(0|[1-9][0-9]*)(\.[0-9]+)?$"))
                        cell.Add(new XElement(S + "v", value));
                    else
                        cell.Add(new XAttribute("t", "inlineStr"), new XElement(S + "is",
                            new XElement(S + "t", new XAttribute(XNamespace.Xml + "space", "preserve"), value)));
                    row.Add(cell);
                }
                data.Add(row);
            }
            return new XElement(S + "worksheet", data);
        }

        private static string ColumnName(int index)
        {
            string result = "";
            for (int n = index + 1; n > 0; n = (n - 1) / 26)
                result = (char)('A' + (n - 1) % 26) + result;
            return result;
        }

        private static XElement Override(string part, string type)
        {
            return new XElement(T + "Override", new XAttribute("PartName", "/" + part),
                new XAttribute("ContentType", type));
        }

        private static XElement Relationship(string type, string target)
        {
            return new XElement(P + "Relationships", new XElement(P + "Relationship",
                new XAttribute("Id", "rId1"), new XAttribute("Target", target),
                new XAttribute("Type", R.NamespaceName + "/" + type)));
        }

        private static void Put(ZipArchive zip, string path, XElement xml)
        {
            using (var stream = zip.CreateEntry(path, CompressionLevel.Fastest).Open())
                new XDocument(xml).Save(stream, SaveOptions.DisableFormatting);
        }
    }
}
