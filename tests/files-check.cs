using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.IO.Compression;
using System.IO.Packaging;
using System.Linq;
using System.Text;
using System.Xml.Linq;

namespace DDtop
{
    internal static class LocalStorage
    {
        internal static string Root { get { return AppDomain.CurrentDomain.BaseDirectory; } }
    }

    internal static class FileChecks
    {
        private static void Check(bool success, string reason)
        {
            if (!success) throw new Exception(reason);
        }

        private static void Reject(Action action)
        {
            try { action(); }
            catch (InvalidDataException) { return; }
            throw new Exception("Expected file validation failure");
        }

        private static void CheckPackage(string path)
        {
            using (var package = Package.Open(path, FileMode.Open, FileAccess.Read))
            {
                var link = package.GetRelationships().Single();
                var part = PackUriHelper.ResolvePartUri(new Uri("/", UriKind.Relative), link.TargetUri);
                Check(package.PartExists(part), "Missing package main part");
            }
        }

        // Shared strings and sparse cell positions are common in Excel-created input.
        private static void CreateSharedWorkbook(string path)
        {
            XNamespace sheet = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
            XNamespace rel = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
            XNamespace pkg = "http://schemas.openxmlformats.org/package/2006/relationships";
            using (var stream = File.Create(path))
            using (var zip = new ZipArchive(stream, ZipArchiveMode.Create))
            {
                Action<string, XElement> put = delegate(string name, XElement xml) {
                    using (var output = zip.CreateEntry(name).Open()) xml.Save(output);
                };
                put("xl/workbook.xml", new XElement(sheet + "workbook", new XElement(sheet + "sheets",
                    new XElement(sheet + "sheet", new XAttribute("name", "销售"), new XAttribute(rel + "id", "r10")))));
                put("xl/_rels/workbook.xml.rels", new XElement(pkg + "Relationships",
                    new XElement(pkg + "Relationship", new XAttribute("Id","r10"),
                        new XAttribute("Type", rel.NamespaceName + "/worksheet"),
                        new XAttribute("Target","/xl/worksheets/data.xml")),
                    new XElement(pkg + "Relationship", new XAttribute("Id","r2"),
                        new XAttribute("Type", rel.NamespaceName + "/sharedStrings"),
                        new XAttribute("Target","sharedStrings.xml"))));
                put("xl/sharedStrings.xml", new XElement(sheet + "sst", new XElement(sheet + "si",
                    new XElement(sheet + "r",new XElement(sheet + "t", "上")),
                    new XElement(sheet + "r",new XElement(sheet + "t", "海")))));
                put("xl/worksheets/data.xml", new XElement(sheet + "worksheet", new XElement(sheet + "sheetData",
                    new XElement(sheet + "row", new XAttribute("r", 15), new XElement(sheet + "c",
                        new XAttribute("r","E15"), new XAttribute("t","s"), new XElement(sheet + "v", 0))))));
            }
        }

        public static void Main()
        {
            using (var files = new FileWorkspace())
            {
                int changes = 0;
                files.Changed += delegate { changes++; };
                string path = Path.Combine(LocalStorage.Root, "source.txt");
                File.WriteAllText(path, "一二三四五");
                files.Stage(new[] {path, path});
                File.WriteAllText(path, "I was changed after import.");
                Check(files.Read("source.txt", 2, 2).EndsWith("三四"), "Snapshot or pagination incorrect");
                Check(files.StagedNames.Contains("source (2).txt"), "Duplicate name lost");
                Reject(delegate { files.Stage(new[] {path, "forbidden.exe"}); });
                Check(files.StagedNames.Length == 2, "Partial import");
                Reject(delegate { files.Read(path, 0, 10); });
                Reject(delegate { files.Write(@"..\outside.md", "unsafe"); });
                Reject(delegate { files.Write("bad.xlsx:stream", "unsafe"); });
                Reject(delegate { files.Write("Con.txt", "unsafe"); });
                Reject(delegate { files.Write("start.cmd", "unsafe"); });

                string doc = files.Write("report.docx", "项目报告\n 小于 < 十 & 二十");
                CheckPackage(doc);
                Check(files.Read("report.docx", 0, 1000).Contains(" 小于 < 十 & 二十"), "DOCX extraction");
                Check(files.Write("report.docx", "v2") != doc, "Output collision");
                string sheet = files.Write("report.xlsx", "姓名\t业绩\t编号\n张三\t-2.50\t0008");
                CheckPackage(sheet);
                string cells = files.Read("report.xlsx", 0, 1000);
                Check(cells.Contains("B2=-2.50") && cells.Contains("C2=0008"), "XLSX extraction");
                string csv = files.Write("result.csv", "name,value\n\"A,B\",\"=danger\"\nA,-12");
                string table = File.ReadAllText(csv);
                Check(table.Contains("\"A,B\",\"'=danger\"") && table.Contains("\"-12\""), "CSV values/formulas");
                Reject(delegate { files.Write("partial.csv", "a,\"oops"); });
                Check(!File.Exists(Path.Combine(Path.GetDirectoryName(csv), "partial.csv")), "Partial output");

                string pic = Path.Combine(LocalStorage.Root, "sample.png");
                using (var bmp = new Bitmap(2000, 800)) bmp.Save(pic, ImageFormat.Png);
                files.Stage(new[] {pic});
                var url = files.ImageDataUrl("sample.png");
                using (var stream = new MemoryStream(Convert.FromBase64String(url.Split(',')[1])))
                using (var image = Image.FromStream(stream))
                    Check(image.Width == 1800 && image.Height == 720, "Vision bounds");
                files.Remove("source.txt");
                Reject(delegate { files.Read("source.txt", 0, 10); });
                Check(File.ReadAllText(path) == "I was changed after import.", "Original modified");
                Check(changes == 7, "Incorrect Changed events: " + changes);
                string shared = Path.Combine(LocalStorage.Root, "销售明细.xlsx");
                CreateSharedWorkbook(shared);
                files.Stage(new[] {shared});
                string values = files.Read("销售明细.xlsx", 0, 1000);
                Check(values.Contains("[销售]") && values.Contains("E15=上海"), "Shared strings and sparse coordinates");
            }
            Console.WriteLine("PASS: attachment snapshots, paging, atomic staging, Office packages, CSV, images, output isolation");
        }
    }
}
