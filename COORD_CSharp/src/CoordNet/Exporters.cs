using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Windows.Forms;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.EditorInput;
using AcadApp = Autodesk.AutoCAD.ApplicationServices.Application;

namespace CoordNet
{
    /// <summary>
    /// Экспорт таблицы координат в CSV (Excel) и RTF (Word).
    /// Порт vl:export-csv, vl:export-rtf, vl:export-by-choice.
    /// </summary>
    public static class Exporters
    {
        /// <summary>CSV с разделителем «;» — корректно открывается в Excel (русская локаль).</summary>
        public static bool ExportCsv(List<ExportRow> rows, string csvPath)
        {
            try
            {
                using (var writer = new StreamWriter(csvPath, false, Encoding.Default))
                {
                    writer.WriteLine("№;X;Y");
                    foreach (var row in rows)
                        writer.WriteLine(row.Index + ";" + row.X + ";" + row.Y);
                }
                AcEd()?.WriteMessage("\n  Файл CSV сохранён: " + csvPath);
                return true;
            }
            catch
            {
                AcEd()?.WriteMessage("\n  ОШИБКА: не удалось создать файл " + csvPath);
                return false;
            }
        }

        /// <summary>RTF с настоящей таблицей — открывается в Word без COM.</summary>
        public static bool ExportRtf(List<ExportRow> rows, string rtfPath)
        {
            try
            {
                const int col1 = 1200, col2 = 3600, col3 = 6000;
                var rowDef =
                    "\\trowd\\trgaph108\\trleft0" +
                    "\\clbrdrt\\brdrs\\brdrw10\\clbrdrl\\brdrs\\brdrw10" +
                    "\\clbrdrb\\brdrs\\brdrw10\\clbrdrr\\brdrs\\brdrw10\\cellx" + col1 +
                    "\\clbrdrt\\brdrs\\brdrw10\\clbrdrl\\brdrs\\brdrw10" +
                    "\\clbrdrb\\brdrs\\brdrw10\\clbrdrr\\brdrs\\brdrw10\\cellx" + col2 +
                    "\\clbrdrt\\brdrs\\brdrw10\\clbrdrl\\brdrs\\brdrw10" +
                    "\\clbrdrb\\brdrs\\brdrw10\\clbrdrr\\brdrs\\brdrw10\\cellx" + col3;

                using (var writer = new StreamWriter(rtfPath, false, Encoding.Default))
                {
                    writer.WriteLine("{\\rtf1\\ansi\\ansicpg1251\\deff0");
                    writer.WriteLine("{\\fonttbl{\\f0 Arial;}}");
                    writer.WriteLine("\\f0\\fs24");
                    writer.WriteLine("{\\b Таблица координат вершин полилинии}\\par\\par");

                    writer.WriteLine(rowDef);
                    writer.WriteLine("\\intbl\\qc\\b №\\cell\\qc X\\cell\\qc Y\\cell\\row\\b0");

                    foreach (var row in rows)
                    {
                        writer.WriteLine(rowDef);
                        writer.WriteLine("\\intbl\\qc " + row.Index + "\\cell" +
                                         "\\qc " + row.X + "\\cell" +
                                         "\\qc " + row.Y + "\\cell\\row");
                    }
                    writer.WriteLine("}");
                }
                AcEd()?.WriteMessage("\n  Файл RTF (Word) сохранён: " + rtfPath);
                return true;
            }
            catch
            {
                AcEd()?.WriteMessage("\n  ОШИБКА: не удалось создать файл " + rtfPath);
                return false;
            }
        }

        /// <summary>
        /// Запрашивает имя файла и пишет таблицу в CSV и/или RTF по choice
        /// («Excel» / «Word» / «Оба»). Порт vl:export-by-choice.
        /// </summary>
        public static void ExportByChoice(List<ExportRow> rows, string choice,
            string defaultName, string defaultExt)
        {
            using (var dlg = new SaveFileDialog())
            {
                dlg.Title = "Укажите имя файла для экспорта";
                dlg.FileName = defaultName;
                dlg.Filter = choice == "Word"
                    ? "RTF (Word)|*.rtf"
                    : "CSV (Excel)|*.csv";
                dlg.DefaultExt = defaultExt;
                dlg.AddExtension = true;

                if (dlg.ShowDialog() != DialogResult.OK)
                {
                    AcEd()?.WriteMessage("\n  Экспорт отменён пользователем.");
                    return;
                }

                var basePath = dlg.FileName;
                var ext = Path.GetExtension(basePath).ToLowerInvariant();
                if (ext == ".csv" || ext == ".rtf")
                    basePath = Path.ChangeExtension(basePath, null);

                if (choice == "Excel" || choice == "Оба")
                    ExportCsv(rows, basePath + ".csv");
                if (choice == "Word" || choice == "Оба")
                    ExportRtf(rows, basePath + ".rtf");
            }
        }

        private static Editor AcEd()
        {
            var doc = AcadApp.DocumentManager.MdiActiveDocument;
            return doc != null ? doc.Editor : null;
        }
    }
}
