using System;
using System.Collections.Generic;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.GraphicsInterface;

namespace CoordNet
{
    /// <summary>
    /// Проверка/импорт стилей и блока координат из чертежа-шаблона
    /// (порт vl:mleader-style-exists-p, vl:dimstyle-exists-p,
    /// vl:ensure-text-style, vl:import-style-from-template,
    /// vl:ensure-mleader-style-from-template, vl:ensure-dimstyle-from-template,
    /// vl:force-dimstyle-text-above, vl:ensure-coord-block-from-template).
    /// </summary>
    public static class Styles
    {
        public static bool MLeaderStyleExists(Transaction tr, string styleName)
        {
            var db = HostApplicationServices.WorkingDatabase;
            var dict = (DBDictionary)tr.GetObject(db.MLeaderStyleDictionaryId, OpenMode.ForRead);
            return dict.Contains(styleName);
        }

        public static bool DimStyleExists(Transaction tr, string styleName)
        {
            var table = (DimStyleTable)tr.GetObject(
                HostApplicationServices.WorkingDatabase.DimStyleTableId, OpenMode.ForRead);
            return table.Has(styleName);
        }

        /// <summary>Проверяет/создаёт текстовый стиль. Порт vl:ensure-text-style.</summary>
        public static string EnsureTextStyle(Document doc, string styleName)
        {
            using (var tr = doc.Database.TransactionManager.StartTransaction())
            {
                var styles = (TextStyleTable)tr.GetObject(doc.Database.TextStyleTableId, OpenMode.ForRead);
                if (!styles.Has(styleName))
                {
                    styles.UpgradeOpen();
                    var ts = new TextStyleTableRecord();
                    ts.Name = styleName;
                    try
                    {
                        // Порт (vla-put-fontfile ts "arial.ttf")
                        ts.Font = new FontDescriptor("Arial", false, false, 0, 0);
                    }
                    catch { /* не критично */ }
                    styles.Add(ts);
                    tr.AddNewlyCreatedDBObject(ts, true);
                }
                tr.Commit();
            }
            return styleName;
        }

        /// <summary>
        /// Общий импорт стиля из шаблона: вставка шаблона командой -INSERT
        /// как временного блока с последующим удалением.
        /// Порт vl:import-style-from-template.
        /// </summary>
        private static bool ImportFromTemplate(Document doc, string templatePath,
            Func<bool> existsFn, string label, string styleName, string[] hints)
        {
            if (existsFn())
                return true;

            if (!System.IO.File.Exists(templatePath))
            {
                var ed = doc.Editor;
                ed.WriteMessage("\n  ПРЕДУПРЕЖДЕНИЕ: файл шаблона не найден: " + templatePath);
                if (hints != null)
                    foreach (var h in hints)
                        ed.WriteMessage(h);
                return false;
            }

            var oldFiledia = Application.GetSystemVariable("FILEDIA");
            var oldOsmode = Application.GetSystemVariable("OSMODE");
            Application.SetSystemVariable("FILEDIA", 0);
            Application.SetSystemVariable("OSMODE", 0);

            try
            {
                // Если блок-шаблон уже «болтается» в таблице — убираем,
                // чтобы -INSERT не переспрашивал «переопределить?»
                var tmplBlockName = System.IO.Path.GetFileNameWithoutExtension(templatePath);
                using (var tr = doc.Database.TransactionManager.StartTransaction())
                {
                    var bt = (BlockTable)tr.GetObject(doc.Database.BlockTableId, OpenMode.ForRead);
                    var blockExists = bt.Has(tmplBlockName);
                    tr.Commit();

                    if (blockExists)
                        doc.Editor.Command("_.-PURGE", "_B", tmplBlockName, "_N");
                }

                doc.Editor.Command("_.-INSERT", templatePath, "_S", 1.0,
                    new Autodesk.AutoCAD.Geometry.Point3d(0, 0, 0), 0.0);
                doc.Editor.Command("_.ERASE", "_L", "");
            }
            catch (Exception ex)
            {
                doc.Editor.WriteMessage("\n  ОШИБКА импорта стиля: " + ex.Message);
            }
            finally
            {
                Application.SetSystemVariable("FILEDIA", oldFiledia);
                Application.SetSystemVariable("OSMODE", oldOsmode);
            }

            if (existsFn())
                return true;

            doc.Editor.WriteMessage("\n  ПРЕДУПРЕЖДЕНИЕ: импорт не удался, " + label +
                                    " «" + styleName + "» не появился в чертеже.");
            return false;
        }

        /// <summary>Порт vl:ensure-mleader-style-from-template.</summary>
        public static bool EnsureMLeaderStyle(Document doc, string templatePath, string styleName)
        {
            return ImportFromTemplate(doc, templatePath,
                () => WithTransaction(doc, tr => MLeaderStyleExists(tr, styleName)),
                "стиль", styleName,
                new[]
                {
                    "\n  Создайте style_template.dwg с настроенным стилем «Координаты»",
                    "\n  и укажите верный путь в переменной template-path."
                });
        }

        /// <summary>Порт vl:ensure-dimstyle-from-template.</summary>
        public static bool EnsureDimStyle(Document doc, string templatePath, string dimStyle)
        {
            return ImportFromTemplate(doc, templatePath,
                () => WithTransaction(doc, tr => DimStyleExists(tr, dimStyle)),
                "размерный стиль", dimStyle, null);
        }

        /// <summary>
        /// Принудительно ставит текст «Над линией» (DIMTAD=1) для стиля.
        /// Порт vl:force-dimstyle-text-above (через -DIMSTYLE R/S).
        /// </summary>
        public static string ForceDimStyleTextAbove(Document doc, string styleName)
        {
            using (var tr = doc.Database.TransactionManager.StartTransaction())
            {
                var exists = DimStyleExists(tr, styleName);
                tr.Commit();
                if (!exists)
                    return styleName;
            }

            var oldCmdecho = Application.GetSystemVariable("CMDECHO");
            Application.SetSystemVariable("CMDECHO", 0);
            try
            {
                doc.Editor.Command("_.-DIMSTYLE", "_R", styleName);
                doc.Database.Dimtad = 1;
                doc.Database.Dimpost = "";
                doc.Editor.Command("_.-DIMSTYLE", "_S", styleName, "_Y");
            }
            catch { /* стили без прав на изменение — пропускаем */ }
            finally
            {
                Application.SetSystemVariable("CMDECHO", oldCmdecho);
            }
            return styleName;
        }

        /// <summary>
        /// Проверяет/импортирует атрибутивный блок из шаблона
        /// (синтаксис «имя=путь» у -INSERT берёт вложенный блок).
        /// Порт vl:ensure-coord-block-from-template.
        /// </summary>
        public static bool EnsureCoordBlock(Document doc, string templatePath, string blockName)
        {
            bool inDrawing;
            using (var tr = doc.Database.TransactionManager.StartTransaction())
            {
                var bt = (BlockTable)tr.GetObject(doc.Database.BlockTableId, OpenMode.ForRead);
                inDrawing = bt.Has(blockName);
                tr.Commit();
            }
            if (inDrawing)
                return true;

            if (!System.IO.File.Exists(templatePath))
            {
                doc.Editor.WriteMessage("\n  ПРЕДУПРЕЖДЕНИЕ: файл шаблона не найден: " + templatePath);
                return false;
            }

            var oldFiledia = Application.GetSystemVariable("FILEDIA");
            Application.SetSystemVariable("FILEDIA", 0);
            try
            {
                doc.Editor.Command("_.-INSERT", blockName + "=" + templatePath, "_S", 1.0,
                    new Autodesk.AutoCAD.Geometry.Point3d(0, 0, 0), 0.0);
                doc.Editor.Command("_.ERASE", "_L", "");
            }
            catch (Exception ex)
            {
                doc.Editor.WriteMessage("\n  ОШИБКА импорта блока: " + ex.Message);
            }
            finally
            {
                Application.SetSystemVariable("FILEDIA", oldFiledia);
            }

            using (var tr = doc.Database.TransactionManager.StartTransaction())
            {
                var bt = (BlockTable)tr.GetObject(doc.Database.BlockTableId, OpenMode.ForRead);
                if (bt.Has(blockName))
                {
                    tr.Commit();
                    return true;
                }
                tr.Commit();
            }
            doc.Editor.WriteMessage("\n  ОШИБКА: блок «" + blockName +
                                    "» не найден ни в чертеже, ни в шаблоне.");
            return false;
        }

        private static T WithTransaction<T>(Document doc, Func<Transaction, T> fn)
        {
            using (var tr = doc.Database.TransactionManager.StartTransaction())
            {
                var result = fn(tr);
                tr.Commit();
                return result;
            }
        }
    }
}
