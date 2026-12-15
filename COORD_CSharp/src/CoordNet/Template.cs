using System;
using System.Collections.Generic;
using System.IO;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.EditorInput;

namespace CoordNet
{
    /// <summary>
    /// Встроенный чертёж-шаблон DWG: распаковка в %TEMP% и чтение имён
    /// размерных стилей через side-Database (порт vl:base64-decode-to-file,
    /// *VL:TEMPLATE-PATH* и vl:template-dimstyle-names).
    /// </summary>
    public static partial class Template
    {
        public static readonly string[] FallbackDimStyleNames =
        {
            "Standard", "Аннотативный", "Пикетаж", "Привязки", "Привязки+выноска",
            "По трассе", "По трассе+выноска", "длина трубы iso", "длина сети iso",
            "ISO-500 пустой COORD", "ISO-500 пустой", "По зданию", "ISO-500",
            "деталировки", "детал_ККС"
        };

        public static string TemplatePath
        {
            get { return Path.Combine(Path.GetTempPath(), "coord_template_d057f5b8.dwg"); }
        }

        /// <summary>Распаковывает шаблон в %TEMP%, если его там ещё нет.</summary>
        public static void EnsureExtracted()
        {
            var path = TemplatePath;
            if (File.Exists(path))
                return;
            try
            {
                File.WriteAllBytes(path, Convert.FromBase64String(TemplateDataBase64));
            }
            catch (Exception ex)
            {
                var ed = AcEd();
                if (ed != null)
                    ed.WriteMessage("\n  ОШИБКА распаковки шаблона: " + ex.Message);
            }
        }

        /// <summary>
        /// Список имён размерных стилей из файла-шаблона (side-Database,
        /// без импорта в чертёж). Если недоступно — встроенный список.
        /// </summary>
        public static List<string> GetDimStyleNames()
        {
            var names = new List<string>();
            try
            {
                if (File.Exists(TemplatePath))
                {
                    using (var side = new Database(false, true))
                    {
                        side.ReadDwgFile(TemplatePath, System.IO.FileShare.Read, true, "");
                        using (var tr = side.TransactionManager.StartTransaction())
                        {
                            var table = (DimStyleTable)tr.GetObject(
                                side.DimStyleTableId, OpenMode.ForRead);
                            foreach (ObjectId id in table)
                            {
                                var rec = (DimStyleTableRecord)tr.GetObject(id, OpenMode.ForRead);
                                if (!rec.Name.StartsWith("*"))
                                    names.Add(rec.Name);
                            }
                            tr.Commit();
                        }
                    }
                }
            }
            catch
            {
                names.Clear();
            }
            return names.Count > 0 ? names : new List<string>(FallbackDimStyleNames);
        }

        internal static Editor AcEd()
        {
            try
            {
                var doc = Application.DocumentManager.MdiActiveDocument;
                return doc != null ? doc.Editor : null;
            }
            catch
            {
                return null;
            }
        }
    }
}
