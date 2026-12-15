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
    /// Главные команды: COORD/CCL/КООРД (координаты + размеры + нумерация)
    /// и ПРИВЯЗКА/PRV (размер на линии, слой/цвет по полилинии, без номеров).
    /// Порт vl:coord-main.
    /// </summary>
    public static class CoordCommand
    {
        public static void Run(bool priv)
        {
            var doc = Application.DocumentManager.MdiActiveDocument;
            if (doc == null)
                return;
            var ed = doc.Editor;

            try
            {
                RunCore(doc, ed, priv);
            }
            catch (System.Exception ex)
            {
                // порт *error*: «quit / exit abort» — штатная отмена
                var msg = ex.Message ?? "";
                if (msg.ToUpperInvariant().Contains("QUIT") ||
                    msg.ToUpperInvariant().Contains("EXIT"))
                    ed.WriteMessage("\n  Команда отменена.");
                else
                    ed.WriteMessage("\n  ОШИБКА: " + msg + "\n  Команда отменена.");
            }
        }

        private static void RunCore(Document doc, Editor ed, bool priv)
        {
            PlacementIndex.Reset();
            Globals.DimOnLine = priv;

            const string dimStyleDefault = "длина сети iso";
            const string mlineDimStyleDefault = "Длина трубы iso";

            var templatePath = Template.TemplatePath;
            Template.EnsureExtracted();

            using (doc.LockDocument())
            {
                // --- стили ---
                Styles.EnsureTextStyle(doc, EntityBuilders.TextStyleName);

                string actualMleaderStyle;
                if (Styles.EnsureMLeaderStyle(doc, templatePath, EntityBuilders.MLeaderStyleName))
                    actualMleaderStyle = EntityBuilders.MLeaderStyleName;
                else
                {
                    ed.WriteMessage("\n  Использую «Standard» как базу — параметры оформления");
                    ed.WriteMessage("\n  назначаются вручную каждому объекту.");
                    actualMleaderStyle = "Standard";
                }

                // --- выбор полилиний ---
                // «Вручную» — по умолчанию для всех команд; «Подобные на
                // слое» — только по явному выбору ключевого слова
                var polyIds = Picking.PickPolylines(doc, "Вручную");
                if (polyIds == null || polyIds.Count == 0)
                {
                    ed.WriteMessage("\n  Выбор отменён, либо не выбрано ни одной полилинии.");
                    return;
                }
                ed.WriteMessage("\n  Выбрано полилиний: " + polyIds.Count);

                // предыдущая полилиния удалена — сброс счётчика
                if (Globals.LastPoly.HasValue && !Globals.LastPoly.Value.IsValid)
                {
                    Globals.LastVertexNum = null;
                    Globals.CoordMasterPt = null;
                    Globals.AllExportData.Clear();
                    ed.WriteMessage("\n Предыдущая полилиния была удалена. Счетчик сброшен.");
                }

                // --- настройки ---
                var settings = SettingsManager.QuickSettings(doc, priv,
                    Template.GetDimStyleNames(), EntityBuilders.TextStyleName,
                    priv ? "Привязки" : dimStyleDefault, mlineDimStyleDefault);
                if (settings == null)
                {
                    ed.WriteMessage("\n  Настройки отменены.");
                    return;
                }

                var onlyExport = settings.OnlyExportOn;
                if (onlyExport)
                {
                    settings.NumberMode = "Нет";
                    settings.DimMode = "Нет";
                    settings.DoExport = "1";
                    ed.WriteMessage("\n  Режим: ТОЛЬКО ЭКСПОРТ (номера и размеры не ставятся).");
                    Globals.AllExportData.Clear();
                }

                // --- размерные стили ---
                string actualDimStyle, actualMlineDimStyle;
                if (settings.DimMode == "Да")
                {
                    actualDimStyle =
                        Styles.EnsureDimStyle(doc, templatePath, settings.DimStyle)
                            ? settings.DimStyle : "Standard";
                    if (!priv)
                        actualDimStyle = Styles.ForceDimStyleTextAbove(doc, actualDimStyle);

                    actualMlineDimStyle =
                        Styles.EnsureDimStyle(doc, templatePath, settings.MlineDimStyle)
                            ? settings.MlineDimStyle : "Standard";
                    if (!priv)
                        actualMlineDimStyle = Styles.ForceDimStyleTextAbove(doc, actualMlineDimStyle);
                }
                else
                {
                    actualDimStyle = "Standard";
                    actualMlineDimStyle = "Standard";
                }

                if (settings.OutputMode == "Блок")
                    Styles.EnsureCoordBlock(doc, templatePath, EntityBuilders.CoordBlockName);

                // --- нумерация ---
                int idx;
                if (settings.NumberMode == "Нет")
                {
                    idx = 1;
                }
                else if (settings.NumChoice == "Начальный номер точки")
                {
                    idx = Math.Max(1, ParseInt(settings.StartNum, 1));
                }
                else if (Globals.LastVertexNum.HasValue && Globals.LastVertexNum.Value > 0)
                {
                    if (settings.ContinueMode == "Продолжить")
                        idx = Globals.LastVertexNum.Value + 1;
                    else
                    {
                        idx = 1;
                        Globals.AllExportData.Clear();
                    }
                }
                else
                {
                    idx = 1;
                }
                ed.WriteMessage("\n  Нумерация вершин начнётся с №" + idx + ".");

                ed.Command("_.UNDO", "_BE");

                // --- параметры оформления ---
                const double txtHeight = 0.9;
                var landLength = txtHeight * 1.5;
                var dimOffset = priv ? 0.0 : 0.5;
                const double dimTextGap = 0.5;
                const double parallelSearchDist = 10.0;
                const double blockScale = 1.0;

                var processedPts = new List<Vert>();
                var dimmedMlines = new List<ObjectId>();

                try
                {
                    using (var tr = doc.TransactionManager.StartTransaction())
                    {
                        var existingPts = EntityBuilders.CollectExistingCoordPts(
                            doc, tr, EntityBuilders.CoordBlockName);

                        // вершины всех выбранных полилиний (для ухода от соседей)
                        var allSelVerts = new List<List<Vert>>();
                        foreach (ObjectId pid in polyIds)
                        {
                            var ent = (Entity)tr.GetObject(pid, OpenMode.ForRead);
                            allSelVerts.Add(PolyGeometry.GetVertices(ent));
                        }

                        foreach (ObjectId pid in polyIds)
                        {
                            var ent = (Entity)tr.GetObject(pid, OpenMode.ForRead);
                            var vertices = PolyGeometry.GetVertices(ent);
                            if (vertices.Count == 0)
                            {
                                ed.WriteMessage("\n  ОШИБКА: не удалось извлечь вершины полилинии, пропускаю объект.");
                                continue;
                            }
                            var bulges = PolyGeometry.GetBulges(ent);
                            if (bulges == null || bulges.Count != vertices.Count)
                                bulges = new List<double>(new double[vertices.Count]);

                            var otherVertsList = new List<List<Vert>>();
                            for (var k = 0; k < polyIds.Count; k++)
                                if (((ObjectId)polyIds[k]) != pid && allSelVerts[k].Count > 0)
                                    otherVertsList.Add(allSelVerts[k]);

                            var ptCount = vertices.Count;
                            ed.WriteMessage("\n\n  --- Обработка полилинии (" + ptCount + " верш.) ---");

                            // порт (setq last0 (entlast)) — для применения
                            // слоя/цвета полилинии в режиме ПРИВЯЗКА
                            var last0 = EntityBuilders.GetLastModelSpaceId(doc, tr);

                            var segCount = ptCount - 1;
                            var polyClosed = PolyGeometry.IsClosed(ent);

                            // --- углы при вершинах ---
                            var skipped = 0;
                            var angleSkipped = 0;
                            var vertAngles = PolyGeometry.VertexAngles(vertices, polyClosed);
                            var vertPos = 0;

                            if (priv)
                            {
                                for (var i = 0; i < vertices.Count; i++)
                                {
                                    if (!vertAngles[i].HasValue)
                                        continue;
                                    ed.WriteMessage("\n  вершина " + (i + 1) + ": угол " +
                                        vertAngles[i].Value.ToString("0.0") + "°" +
                                        (PolyGeometry.BadBindAngle(vertAngles[i]) ? " — недопустимый" : ""));
                                }
                            }

                            foreach (var pt in vertices)
                            {
                                var already = processedPts.Exists(
                                    p => Distance(p, pt) < 0.001);

                                // вершина уже размечена при прошлом запуске — пропускаем
                                if (!already && EntityBuilders.PtInList(pt, existingPts, 0.01))
                                {
                                    already = true;
                                    skipped++;
                                }

                                // --- ВСЕГДА собираем координаты для экспорта ---
                                // геодезическая X = вертикаль чертежа, Y = горизонталь
                                Globals.AllExportData.Add(new ExportRow(
                                    idx,
                                    Formatting.FormatCoord(pt.Y),
                                    Formatting.FormatCoord(pt.X)));

                                var angHere = vertPos < vertAngles.Count ? vertAngles[vertPos] : null;
                                var skipByAngle = PolyGeometry.BadBindAngle(angHere);
                                if (skipByAngle && priv)
                                {
                                    angleSkipped++;
                                    if (!onlyExport)
                                        EntityBuilders.MarkSkippedAngleVertex(
                                            doc, tr, pt, angHere.Value, txtHeight);
                                }

                                // --- простановка координат (углы не блокируют) ---
                                if (!already && !onlyExport)
                                {
                                    var xCoord = pt.Y;
                                    var yCoord = pt.X;
                                    var coordText = "X= " + Formatting.FormatCoord(xCoord) +
                                                    "\\P" + "Y= " + Formatting.FormatCoord(yCoord);

                                    var labelW = Math.Max(
                                        PlacementIndex.EstimateTextWidth(
                                            "X= " + Formatting.FormatCoord(xCoord), txtHeight),
                                        PlacementIndex.EstimateTextWidth(
                                            "Y= " + Formatting.FormatCoord(yCoord), txtHeight));
                                    var labelH = txtHeight * 2.8;

                                    var ptLand = PlacementIndex.FindLabelPlacement(
                                        pt, labelW, labelH, vertices, segCount,
                                        landLength, vertPos, polyClosed);
                                    var landPt = new Point3d(ptLand.X, ptLand.Y, 0.0);

                                    if (settings.OutputMode == "Мультивыноска")
                                    {
                                        EntityBuilders.CreateMLeader(doc, tr,
                                            new Point3d(pt.X, pt.Y, 0.0), landPt,
                                            coordText, actualMleaderStyle, landLength, txtHeight);
                                    }
                                    else
                                    {
                                        EntityBuilders.InsertCoordBlock(doc, tr,
                                            new Point3d(pt.X, pt.Y, 0.0),
                                            EntityBuilders.CoordBlockName,
                                            Formatting.FormatCoord(xCoord),
                                            Formatting.FormatCoord(yCoord),
                                            blockScale, txtHeight, 0.0);
                                    }

                                    if (settings.NumberMode == "Да")
                                    {
                                        EntityBuilders.CreateMTextMasked(doc, tr,
                                            new Point3d(pt.X, pt.Y, 0.0), idx.ToString(),
                                            txtHeight, 0.0, AttachmentPoint.TopLeft,
                                            EntityBuilders.TextStyleName);
                                    }

                                    processedPts.Add(pt);
                                }

                                idx++;
                                vertPos++;
                            }

                            Globals.LastPoly = pid;
                            if (skipped > 0)
                                ed.WriteMessage("\n  Пропущено вершин с уже существующей меткой: " + skipped);
                            if (priv && angleSkipped > 0)
                                ed.WriteMessage("\n  Вершин с недопустимым углом (<30° или >150°): " +
                                                angleSkipped + " — помечены красным.");
                            Globals.LastVertexNum = idx - 1;

                            // ====================================================
                            // размеры по сторонам полигона
                            // ====================================================
                            if (settings.DimMode == "Да")
                            {
                                for (var segIdx = 0; segIdx < segCount; segIdx++)
                                {
                                    if (priv || !Dims.MlineNearSegment(doc, tr,
                                            vertices[segIdx], vertices[segIdx + 1], 2.0))
                                    {
                                        Dims.CreateParallelDimWithLabel(doc, tr,
                                            vertices[segIdx], vertices[segIdx + 1],
                                            dimOffset, txtHeight, actualDimStyle,
                                            actualMleaderStyle, dimTextGap,
                                            otherVertsList, parallelSearchDist,
                                            segIdx < bulges.Count ? bulges[segIdx] : 0.0);
                                    }
                                }

                                if (polyClosed &&
                                    (priv || !Dims.MlineNearSegment(doc, tr,
                                        vertices[ptCount - 1], vertices[0], 5.0)))
                                {
                                    var closingBulge = bulges.Count > 0 ? bulges[bulges.Count - 1] : 0.0;
                                    Dims.CreateParallelDimWithLabel(doc, tr,
                                        vertices[ptCount - 1], vertices[0],
                                        dimOffset, txtHeight, actualDimStyle,
                                        actualMleaderStyle, dimTextGap,
                                        otherVertsList, parallelSearchDist, closingBulge);
                                }

                                if (!priv)
                                {
                                    dimmedMlines = Dims.DimMlinesNearPolyline(doc, tr,
                                        pid, vertices, 15.0, txtHeight,
                                        actualMlineDimStyle, actualMleaderStyle,
                                        settings.MlinePrefix, dimmedMlines);
                                }
                            }

                            // --- Привязка: слой и цвет новых объектов — по полилинии ---
                            if (priv)
                                EntityBuilders.ApplyPolyProps(doc, tr, last0, ent);
                        }

                        tr.Commit();
                    }
                }
                finally
                {
                    ed.Command("_.UNDO", "_E");
                }

                // --- экспорт ---
                if (settings.ExportOn)
                {
                    if (Globals.AllExportData.Count > 0)
                        Exporters.ExportByChoice(Globals.AllExportData, settings.ExportFmt,
                            "координаты", "csv");
                    else
                        ed.WriteMessage("\n  Нет данных для экспорта.");
                }

                ed.Regen();
                ed.WriteMessage(priv ? "\n=== Привязка завершена ===" : "\n=== COORD завершена ===");
            }
        }

        private static double Distance(Vert a, Vert b)
        {
            var dx = a.X - b.X;
            var dy = a.Y - b.Y;
            return Math.Sqrt(dx * dx + dy * dy);
        }

        private static int ParseInt(string s, int def)
        {
            int v;
            return int.TryParse(s, out v) ? v : def;
        }
    }

    /// <summary>Команда CCV/ВЕРШИНЫ: номера вершин + экспорт. Порт vl:vertices-main.</summary>
    public static class VerticesCommand
    {
        public static void Run()
        {
            var doc = Application.DocumentManager.MdiActiveDocument;
            if (doc == null)
                return;
            var ed = doc.Editor;

            try
            {
                RunCore(doc, ed);
            }
            catch (System.Exception ex)
            {
                var msg = (ex.Message ?? "").ToUpperInvariant();
                if (msg.Contains("QUIT") || msg.Contains("EXIT"))
                    ed.WriteMessage("\n  Команда отменена.");
                else
                    ed.WriteMessage("\n  ОШИБКА: " + ex.Message + "\n  Команда отменена.");
            }
        }

        private static void RunCore(Document doc, Editor ed)
        {
            const string textStyle = "Д-431";
            const double txtHeight = 0.9;

            ed.WriteMessage("\n=== Вершины: номера + экспорт в Excel и Word ===");

            using (doc.LockDocument())
            {
                Styles.EnsureTextStyle(doc, textStyle);

                var polyIds = Picking.PickPolylines(doc, "Вручную");
                if (polyIds == null || polyIds.Count == 0)
                {
                    ed.WriteMessage("\n  Выбор отменён, либо не выбрано ни одной полилинии.");
                    return;
                }
                ed.WriteMessage("\n  Выбрано полилиний: " + polyIds.Count);

                var pio = new PromptIntegerOptions("\nНачальный номер вершины <1>: ")
                {
                    LowerLimit = 1,
                    DefaultValue = 1,
                    UseDefaultValue = true // Enter — принять 1
                };
                var pir = ed.GetInteger(pio);
                if (pir.Status == PromptStatus.Cancel || pir.Status == PromptStatus.Error)
                {
                    ed.WriteMessage("\n  Отменено.");
                    return;
                }
                var startNum = pir.Value >= 1 ? pir.Value : 1;
                var idx = startNum;

                var processed = new List<Vert>();
                var exportData = new List<ExportRow>();

                using (var tr = doc.TransactionManager.StartTransaction())
                {
                    foreach (ObjectId pid in polyIds)
                    {
                        var ent = (Entity)tr.GetObject(pid, OpenMode.ForRead);
                        var vertices = PolyGeometry.GetVertices(ent);
                        foreach (var pt in vertices)
                        {
                            if (EntityBuilders.PtInList(pt, processed, 0.001))
                                continue;
                            processed.Add(pt);
                            EntityBuilders.CreateMTextMasked(doc, tr,
                                new Point3d(pt.X, pt.Y, 0.0), idx.ToString(),
                                txtHeight, 0.0, AttachmentPoint.TopLeft, textStyle);
                            // как в CCL: X = northing (Y чертежа), Y = easting (X чертежа)
                            exportData.Add(new ExportRow(
                                idx,
                                Formatting.FormatCoord(pt.Y),
                                Formatting.FormatCoord(pt.X)));
                            idx++;
                        }
                    }
                    tr.Commit();
                }

                ed.WriteMessage("\n  Проставлено вершин: " + exportData.Count +
                                " (с №" + startNum + " по №" + (idx - 1) + ").");

                if (exportData.Count > 0)
                {
                    // Строковый ввод вместо ключевых слов: в русской версии
                    // AutoCAD «Нет» перехватывается как системный ответ None
                    // и keywords ведут себя непредсказуемо.
                    var pso = new PromptStringOptions(
                        "\nЭкспорт таблицы вершин [Excel/Word/Оба/Нет] <Excel>: ")
                    {
                        DefaultValue = "Excel",
                        UseDefaultValue = true // Enter — «Excel»
                    };
                    var res = ed.GetString(pso);
                    string choice;
                    if (res.Status == PromptStatus.Cancel || res.Status == PromptStatus.Error)
                        choice = "Нет"; // Esc — без экспорта
                    else
                    {
                        var input = (res.StringResult ?? "").Trim().ToLowerInvariant();
                        switch (input)
                        {
                            case "word":
                            case "ворд":
                            case "w":
                                choice = "Word";
                                break;
                            case "оба":
                            case "both":
                            case "о":
                            case "b":
                                choice = "Оба";
                                break;
                            case "нет":
                            case "н":
                            case "n":
                            case "none":
                                choice = "Нет";
                                break;
                            default: // Enter, «excel», «эксель»
                                choice = "Excel";
                                break;
                        }
                    }
                    if (choice != "Нет")
                        Exporters.ExportByChoice(exportData, choice, "вершины",
                            choice == "Word" ? "rtf" : "csv");
                    else
                        ed.WriteMessage("\n  Экспорт пропущен.");
                }

                ed.Regen();
                ed.WriteMessage("\n=== Вершины: готово ===");
            }
        }
    }

    /// <summary>Атрибуты-регистраторы команд (порт defun c:COORD и алиасов).</summary>
    public class Commands
    {
        // COORD / CCL / КООРД / КОО
        [CommandMethod("COORD", CommandFlags.Modal)]
        public void Coords() { CoordCommand.Run(false); }

        [CommandMethod("CCL", CommandFlags.Modal)]
        public void Ccl() { CoordCommand.Run(false); }

        [CommandMethod("COORD_RU", "КООРД", CommandFlags.Modal)]
        public void Koord() { CoordCommand.Run(false); }

        [CommandMethod("KOO_RU", "КОО", CommandFlags.Modal)]
        public void Koo() { CoordCommand.Run(false); }

        // ПРИВЯЗКА / PRV / PRIVYAZKA / ПРИВ
        [CommandMethod("PRIVYAZKA", CommandFlags.Modal)]
        public void Privyazka() { CoordCommand.Run(true); }

        [CommandMethod("PRV", CommandFlags.Modal)]
        public void Prv() { CoordCommand.Run(true); }

        [CommandMethod("PRIV_RU", "ПРИВЯЗКА", CommandFlags.Modal)]
        public void PrivyazkaRu() { CoordCommand.Run(true); }

        [CommandMethod("PRIV2_RU", "ПРИВ", CommandFlags.Modal)]
        public void PrivRu() { CoordCommand.Run(true); }

        // ВЕРШИНЫ / CCV / ВЕР
        [CommandMethod("CCV", CommandFlags.Modal)]
        public void Ccv() { VerticesCommand.Run(); }

        [CommandMethod("VERT_RU", "ВЕРШИНЫ", CommandFlags.Modal)]
        public void Vershiny() { VerticesCommand.Run(); }

        [CommandMethod("VER_RU", "ВЕР", CommandFlags.Modal)]
        public void Ver() { VerticesCommand.Run(); }
    }
}
