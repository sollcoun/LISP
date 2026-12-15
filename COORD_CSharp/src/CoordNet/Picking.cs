using System;
using System.Collections.Generic;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.EditorInput;

namespace CoordNet
{
    /// <summary>
    /// Единый выбор полилиний для COORD / PRV / CCV. Порт vl:pick-polylines,
    /// vl:priv-pick-similar, vl:similar-polys-on-layer, vl:ss-escape.
    /// </summary>
    public static class Picking
    {
        private const string PolyFilter = "LWPOLYLINE,POLYLINE,3DPOLYLINE";

        /// <summary>Экранирование имени слоя для фильтра ssget. Порт vl:ss-escape.</summary>
        public static string EscapeLayer(string s)
        {
            var special = "` , # . @ * ? ~ [ ]".Split(' ');
            var result = "";
            foreach (var c in s)
            {
                var cs = c.ToString();
                var escape = false;
                foreach (var sp in special)
                    if (cs == sp) { escape = true; break; }
                result += escape ? "`" + cs : cs;
            }
            return result;
        }

        private static bool IsPoly(Entity ent)
        {
            return ent is Polyline || ent is Polyline2d || ent is Polyline3d;
        }

        private static SelectionFilter PolySelectionFilter()
        {
            return new SelectionFilter(new[]
            {
                new TypedValue((int)DxfCode.Start, PolyFilter)
            });
        }

        /// <summary>
        /// Выбор полилиний:
        /// «Вручную» — обычный выбор, «Подобные» — все подобные на слое.
        /// Если уже выделено 2+ полилиний — берутся они, без вопроса.
        /// Порт vl:pick-polylines. defMode: "Вручную" или "Подобные".
        /// </summary>
        public static ObjectIdCollection PickPolylines(Document doc, string defMode)
        {
            var ed = doc.Editor;

            // уже выделенные объекты
            var implied = ed.SelectImplied();
            if (implied.Status == PromptStatus.OK && implied.Value != null &&
                implied.Value.Count > 1)
            {
                var filtered = FilterPolys(doc, implied.Value.GetObjectIds());
                if (filtered.Count > 1)
                {
                    ed.WriteMessage("\n  Используется текущий выбор: " + filtered.Count + " объект(ов).");
                    return filtered;
                }
            }
            ed.SetImpliedSelection(new ObjectId[0]);

            var pko = new PromptKeywordOptions("\nВыбор полилиний [Вручную/Подобные на слое] <" + defMode + ">: ")
            {
                AllowNone = true
            };
            pko.Keywords.Add("Вручную", "Вручную", "Вручную");
            pko.Keywords.Add("Подобные", "Подобные", "Подобные");
            var res = ed.GetKeywords(pko);
            if (res.Status == PromptStatus.Cancel || res.Status == PromptStatus.Error)
                return null;
            var mode = res.Status == PromptStatus.Keyword ? res.StringResult : defMode;

            if (mode == "Подобные")
                return PrivPickSimilar(doc);

            var opts = new PromptSelectionOptions
            {
                MessageForAdding = "\n  Выберите нужные полилинии (можно несколько). " +
                                   "Когда все нужные объекты выбраны — нажмите ENTER."
            };
            var psr = ed.GetSelection(opts, PolySelectionFilter());
            return psr.Status == PromptStatus.OK && psr.Value != null
                ? psr.Value.GetObjectIds().ToCollection()
                : null;
        }

        private static ObjectIdCollection FilterPolys(Document doc, ObjectId[] ids)
        {
            var result = new ObjectIdCollection();
            using (var tr = doc.Database.TransactionManager.StartTransaction())
            {
                foreach (var id in ids)
                {
                    var ent = tr.GetObject(id, OpenMode.ForRead) as Entity;
                    if (ent != null && IsPoly(ent))
                        result.Add(id);
                }
                tr.Commit();
            }
            return result;
        }

        /// <summary>
        /// Привязка: одна полилиния → все подобные на её слое; пользователь
        /// снимает лишние (Shift) и жмёт Enter. Порт vl:priv-pick-similar.
        /// </summary>
        public static ObjectIdCollection PrivPickSimilar(Document doc)
        {
            var ed = doc.Editor;
            ObjectId? seed;

            // уже выделена одна полилиния — она образец; 2+ — берём их
            var implied = ed.SelectImplied();
            if (implied.Status == PromptStatus.OK && implied.Value != null &&
                implied.Value.Count > 1)
            {
                var filtered = FilterPolys(doc, implied.Value.GetObjectIds());
                if (filtered.Count > 1)
                {
                    ed.WriteMessage("\n  Используется текущий выбор: " + filtered.Count + " полилиний.");
                    return filtered;
                }
            }

            if (implied.Status == PromptStatus.OK && implied.Value != null &&
                implied.Value.Count == 1)
            {
                seed = implied.Value.GetObjectIds()[0];
            }
            else
            {
                ed.WriteMessage("\n  Укажите одну полилинию — будут найдены подобные на том же слое.");
                var peo = new PromptEntityOptions("\nПолилиния: ");
                peo.SetRejectMessage("\nОбъект не является полилинией.");
                peo.AddAllowedClass(typeof(Polyline), false);
                peo.AddAllowedClass(typeof(Polyline2d), false);
                peo.AddAllowedClass(typeof(Polyline3d), false);
                var per = ed.GetEntity(peo);
                if (per.Status != PromptStatus.OK)
                    return null;
                seed = per.ObjectId;
            }

            ObjectIdCollection ss;
            using (var tr = doc.Database.TransactionManager.StartTransaction())
            {
                var ent = (Entity)tr.GetObject(seed.Value, OpenMode.ForRead);
                if (!IsPoly(ent))
                {
                    ed.WriteMessage("\n  Указанный объект не является полилинией.");
                    return null;
                }

                ss = SimilarPolysOnLayer(doc, tr, ent, seed.Value);
                ed.WriteMessage("\n  Слой «" + ent.Layer + "»: подобных полилиний — " + ss.Count + ".");
                tr.Commit();
            }

            if (ss.Count <= 1)
                return ss;

            // Найденные выделены; пользователь снимает лишние (Shift+клик)
            // и жмёт Enter. GetSelection с предвыделением — эквивалент
            // SELECT с паузой из LISP, но без Editor.Command (вызов
            // Editor.Command при открытой транзакции роняет AutoCAD).
            var impliedIds = new ObjectId[ss.Count];
            var k = 0;
            foreach (ObjectId id in ss)
                impliedIds[k++] = id;
            ed.SetImpliedSelection(impliedIds);
            ed.WriteMessage("\n  Они выделены. Снимите лишние (Shift+клик) и нажмите Enter.");

            var opts = new PromptSelectionOptions
            {
                MessageForAdding = "\n  Добавьте полилинии или нажмите ENTER:",
                MessageForRemoval = "\n  Снимите лишние и нажмите ENTER:",
                AllowDuplicates = false
            };
            var psr = ed.GetSelection(opts, PolySelectionFilter());
            ed.SetImpliedSelection(new ObjectId[0]);

            ObjectIdCollection result = null;
            if (psr.Status == PromptStatus.OK && psr.Value != null && psr.Value.Count > 0)
            {
                result = new ObjectIdCollection();
                foreach (SelectedObject so in psr.Value)
                    if (so != null)
                        result.Add(so.ObjectId);
            }
            if (result != null)
                ed.WriteMessage("\n  К обработке: " + result.Count + " полилиний.");
            return result;
        }

        /// <summary>
        /// Все полилинии модели на том же слое, что и образец
        /// (сам образец включается). Порт vl:similar-polys-on-layer.
        /// </summary>
        public static ObjectIdCollection SimilarPolysOnLayer(Document doc, Transaction tr,
            Entity seed, ObjectId seedId)
        {
            var result = new ObjectIdCollection();
            var layer = seed.Layer;
            var filter = new SelectionFilter(new[]
            {
                new TypedValue((int)DxfCode.Start, PolyFilter),
                new TypedValue((int)DxfCode.LayerName, EscapeLayer(layer))
            });
            var ss = doc.Editor.SelectAll(filter);
            if (ss.Status == PromptStatus.OK && ss.Value != null)
            {
                foreach (SelectedObject so in ss.Value)
                    if (so != null)
                        result.Add(so.ObjectId);
            }
            if (!Contains(result, seedId))
                result.Add(seedId);
            return result;
        }

        private static bool Contains(ObjectIdCollection col, ObjectId id)
        {
            foreach (ObjectId item in col)
                if (item == id)
                    return true;
            return false;
        }
    }

    internal static class ObjectIdArrayExtensions
    {
        public static ObjectIdCollection ToCollection(this ObjectId[] ids)
        {
            var result = new ObjectIdCollection();
            foreach (var id in ids)
                result.Add(id);
            return result;
        }
    }
}
