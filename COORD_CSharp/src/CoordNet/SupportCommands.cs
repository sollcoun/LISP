using System;
using System.Collections.Generic;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.Geometry;
using Autodesk.AutoCAD.Runtime;

namespace CoordNet
{
    /// <summary>
    /// Сопровождение координатных блоков: пересчёт атрибутов X/Y при
    /// перемещении блока и автопривязка новых копий. Порт
    /// vl:coord-block-modified, vl:auto-attach-new-coord-blocks,
    /// vl:coord-cmd-ended, vl:ensure-coord-cmd-reactor,
    /// vl:attach-coord-reactor, c:REFRESHCOORDBLOCKS.
    ///
    /// В LISP объектный реактор :vlr-modified не даёт менять объект внутри
    /// уведомления — работа откладывалась в «грязный» список до конца
    /// команды. В .NET подписка DBObject.Modified не переживает закрытие
    /// объекта-обёртки, поэтому используется эквивалентная схема:
    /// кэш точек вставки + сверка после каждой команды (CommandEnded).
    /// Поведение то же: блок переехал — атрибуты X/Y пересчитаны.
    /// </summary>
    public static class BlockReactors
    {
        // handle -> точка вставки, известная на момент прошлой сверки
        private static readonly Dictionary<string, Point3d> KnownPositions =
            new Dictionary<string, Point3d>();
        private static bool CommandReactorAttached;

        /// <summary>Разовая подписка на завершение команд активного документа.</summary>
        public static void EnsureCommandReactor()
        {
            if (CommandReactorAttached)
                return;
            var doc = Application.DocumentManager.MdiActiveDocument;
            if (doc == null)
                return;
            doc.CommandEnded += OnCommandEnded;
            doc.CommandCancelled += OnCommandEnded;
            doc.CommandFailed += OnCommandEnded;
            CommandReactorAttached = true;
        }

        /// <summary>
        /// Сверяет текущие вставки координатного блока с кэшем: новые копии
        /// заносятся в кэш и сразу пересчитываются; переехавшие — обновляются.
        /// Порт vl:auto-attach-new-coord-blocks + vl:coord-cmd-ended.
        /// </summary>
        public static void SyncCoordBlocks()
        {
            var doc = Application.DocumentManager.MdiActiveDocument;
            if (doc == null || string.IsNullOrEmpty(Globals.CoordBlockName))
                return;

            try
            {
                var moved = new List<ObjectId>();
                using (doc.LockDocument())
                using (var tr = doc.TransactionManager.StartTransaction())
                {
                    var filter = new SelectionFilter(new[]
                    {
                        new TypedValue((int)DxfCode.Start, "INSERT"),
                        new TypedValue((int)DxfCode.BlockName, Globals.CoordBlockName)
                    });
                    var ss = doc.Editor.SelectAll(filter);
                    if (ss.Status == PromptStatus.OK && ss.Value != null)
                    {
                        foreach (SelectedObject so in ss.Value)
                        {
                            if (so == null)
                                continue;
                            var br = tr.GetObject(so.ObjectId, OpenMode.ForRead) as BlockReference;
                            if (br == null)
                                continue;
                            var hnd = br.Handle.ToString();
                            Point3d known;
                            if (!KnownPositions.TryGetValue(hnd, out known))
                            {
                                // новая копия — пересчитать и запомнить
                                moved.Add(br.Id);
                                KnownPositions[hnd] = br.Position;
                            }
                            else if (known != br.Position)
                            {
                                // блок переехал — пересчитать атрибуты
                                moved.Add(br.Id);
                                KnownPositions[hnd] = br.Position;
                            }
                        }
                    }

                    if (moved.Count > 0)
                    {
                        foreach (var id in moved)
                        {
                            var br = (BlockReference)tr.GetObject(id, OpenMode.ForWrite);
                            EntityBuilders.RefreshCoordAttrs(tr, br);
                        }
                    }
                    tr.Commit();
                }
            }
            catch { /* вне команды переключение объектов может быть недоступно */ }
        }

        private static void OnCommandEnded(object sender, CommandEventArgs e)
        {
            SyncCoordBlocks();
        }

        /// <summary>Сброс кэша позиций (после открытия файла или REFRESHCOORDBLOCKS).</summary>
        public static void Reset()
        {
            KnownPositions.Clear();
        }
    }

    /// <summary>Сервисные команды. Порт c:REFRESHCOORDBLOCKS, c:RESETVERTEXNUM, c:CHECKSTYLE, c:LABELINFO.</summary>
    public class SupportCommands
    {
        /// <summary>
        /// Пере-навешивает сопровождение на ВСЕ координатные блоки
        /// (сбрасывает кэш позиций). Реакторы не сохраняются в DWG —
        /// запускайте после каждого открытия файла.
        /// </summary>
        [CommandMethod("REFRESHCOORDBLOCKS", CommandFlags.Modal)]
        public void RefreshCoordBlocks()
        {
            var doc = Application.DocumentManager.MdiActiveDocument;
            if (doc == null)
                return;
            var ed = doc.Editor;
            var blockName = string.IsNullOrEmpty(Globals.CoordBlockName)
                ? "XY" : Globals.CoordBlockName;

            BlockReactors.EnsureCommandReactor();
            BlockReactors.Reset();

            using (doc.LockDocument())
            using (var tr = doc.TransactionManager.StartTransaction())
            {
                var filter = new SelectionFilter(new[]
                {
                    new TypedValue((int)DxfCode.Start, "INSERT"),
                    new TypedValue((int)DxfCode.BlockName, blockName)
                });
                var ss = ed.SelectAll(filter);
                var count = 0;
                if (ss.Status == PromptStatus.OK && ss.Value != null)
                    count = ss.Value.Count;
                tr.Commit();
                ed.WriteMessage("\n  Сопровождение навешено на " + count + " блок(ов) «" + blockName + "».");
            }

            BlockReactors.SyncCoordBlocks();
        }

        /// <summary>Сброс нумерации вершин и связанных счётчиков.</summary>
        [CommandMethod("RESETVERTEXNUM", CommandFlags.Modal)]
        public void ResetVertexNum()
        {
            Globals.ResetVertexNum();
            var ed = Application.DocumentManager.MdiActiveDocument.Editor;
            ed.WriteMessage("\nСброс, следующий вызов начнёт нумерацию точек как для первого запуска.");
        }

        /// <summary>Проверка/импорт стиля мультивыноски и текстового стиля.</summary>
        [CommandMethod("CHECKSTYLE", CommandFlags.Modal)]
        public void CheckStyle()
        {
            var doc = Application.DocumentManager.MdiActiveDocument;
            if (doc == null)
                return;
            Template.EnsureExtracted();
            using (doc.LockDocument())
            {
                Styles.EnsureTextStyle(doc, EntityBuilders.TextStyleName);
                Styles.EnsureMLeaderStyle(doc, Template.TemplatePath, EntityBuilders.MLeaderStyleName);
            }
        }

        /// <summary>
        /// Диагностика выбранного размера: высота текста, стиль, положение.
        /// Порт c:LABELINFO.
        /// </summary>
        [CommandMethod("LABELINFO", CommandFlags.Modal)]
        public void LabelInfo()
        {
            var doc = Application.DocumentManager.MdiActiveDocument;
            if (doc == null)
                return;
            var ed = doc.Editor;

            var peo = new PromptEntityOptions("\nВыберите размер: ");
            peo.SetRejectMessage("\nОбъект не является размером.");
            peo.AddAllowedClass(typeof(Dimension), false);
            var per = ed.GetEntity(peo);
            if (per.Status != PromptStatus.OK)
                return;

            using (var tr = doc.TransactionManager.StartTransaction())
            {
                var dim = (Dimension)tr.GetObject(per.ObjectId, OpenMode.ForRead);
                var aligned = dim as AlignedDimension;
                if (aligned == null)
                {
                    ed.WriteMessage("\n  Команда поддерживает только линейные (aligned) размеры.");
                    tr.Commit();
                    return;
                }
                var p1 = aligned.XLine1Point;
                var p2 = aligned.XLine2Point;
                var tp = aligned.TextPosition;

                double textHeight;
                string styleName;
                try
                {
                    var style = (DimStyleTableRecord)tr.GetObject(dim.DimensionStyle, OpenMode.ForRead);
                    textHeight = style.Dimtxt;
                    styleName = style.Name;
                }
                catch
                {
                    textHeight = doc.Database.Dimtxt;
                    styleName = "?";
                }

                if (p1.DistanceTo(p2) > 1e-9)
                {
                    // расстояние центра текста до линии сегмента
                    var cross = (tp.X - p1.X) * (p2.Y - p1.Y) - (tp.Y - p1.Y) * (p2.X - p1.X);
                    var dist = Math.Abs(cross / p1.DistanceTo(p2));
                    ed.WriteMessage("\n  Высота текста: " + textHeight.ToString("0.000") +
                                    "\n  Стиль: " + styleName +
                                    "\n  Расстояние центра текста до линии сегмента: " +
                                    dist.ToString("0.000"));
                }
                else
                {
                    ed.WriteMessage("\n  Вырожденный размер (точки совпадают).");
                }
                tr.Commit();
            }
        }
    }
}
