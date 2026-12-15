using System;
using System.Collections.Generic;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.Geometry;

namespace CoordNet
{
    /// <summary>
    /// Размеры по сторонам полилинии и М-линиям. Порт vl:dimtedit-to,
    /// vl:create-parallel-dim-with-label, vl:pt-seg-closest,
    /// vl:dist-pt-poly-2d, vl:nearest-pt-on-verts(-list),
    /// vl:mline-verts, vl:mline-near-segment-p, vl:dim-mlines-near-polyline.
    /// </summary>
    public static class Dims
    {
        /// <summary>
        /// Перемещает текст размера в точку (порт vl:dimtedit-to через
        /// TextPosition + Update; команда DIMTEDIT в managed не нужна —
        /// TextPosition назначает текст напрямую).
        /// </summary>
        public static void DimTextTo(Dimension dim, Point3d pt)
        {
            try
            {
                dim.TextPosition = pt;
                dim.GenerateLayout();
            }
            catch { /* не критично */ }
        }

        /// <summary>Ближайшая к pt точка отрезка va-vb. Порт vl:pt-seg-closest.</summary>
        public static Vert PtSegClosest(Vert pt, Vert va, Vert vb)
        {
            var ax = va.X;
            var ay = va.Y;
            var abx = vb.X - ax;
            var aby = vb.Y - ay;
            var ab2 = abx * abx + aby * aby;
            if (ab2 < 1e-18)
                return new Vert(ax, ay);
            var param = ((pt.X - ax) * abx + (pt.Y - ay) * aby) / ab2;
            if (param < 0.0) param = 0.0;
            if (param > 1.0) param = 1.0;
            return new Vert(ax + param * abx, ay + param * aby);
        }

        /// <summary>Расстояние от pt до ломаной. Порт vl:dist-pt-poly-2d.</summary>
        public static double DistPtPoly2d(Vert pt, List<Vert> verts)
        {
            var mind = 1e99;
            for (var i = 0; i + 1 < verts.Count; i++)
            {
                var d = Math.Sqrt(Dist2(pt, PtSegClosest(pt, verts[i], verts[i + 1])));
                if (d < mind) mind = d;
            }
            return mind;
        }

        private static double Dist2(Vert a, Vert b)
        {
            var dx = a.X - b.X;
            var dy = a.Y - b.Y;
            return dx * dx + dy * dy;
        }

        /// <summary>Ближайшая точка на ломаной. Порт vl:nearest-pt-on-verts.</summary>
        public static Vert? NearestPtOnVerts(Vert pt, List<Vert> verts)
        {
            Vert? best = null;
            var mind = 1e99;
            for (var i = 0; i + 1 < verts.Count; i++)
            {
                var q = PtSegClosest(pt, verts[i], verts[i + 1]);
                var d2 = Dist2(pt, q);
                if (d2 < mind)
                {
                    mind = d2;
                    best = q;
                }
            }
            return best;
        }

        /// <summary>
        /// Ближайшая точка среди списка ломаных в пределах max-dist.
        /// Порт vl:nearest-pt-on-verts-list.
        /// </summary>
        public static Vert? NearestPtOnVertsList(Vert pt, List<List<Vert>> vertsList, double maxDist)
        {
            Vert? result = null;
            var bestD = maxDist;
            foreach (var verts in vertsList)
            {
                if (verts.Count < 2)
                    continue;
                var cand = NearestPtOnVerts(pt, verts);
                if (!cand.HasValue)
                    continue;
                var cd = Math.Sqrt(Dist2(pt, cand.Value));
                if (cd < bestD)
                {
                    bestD = cd;
                    result = cand;
                }
            }
            return result;
        }

        /// <summary>
        /// Параллельный размер между pt1-pt2 с подписью-длиной; короткий
        /// сегмент — выноской. Порт vl:create-parallel-dim-with-label.
        /// Возвращает id размера либо выноски (или null).
        /// </summary>
        public static ObjectId? CreateParallelDimWithLabel(Document doc, Transaction tr,
            Vert pt1v, Vert pt2v, double offsetDist, double txtHeight,
            string dimStyleName, string mleaderStyleName, double dimTextGap,
            List<List<Vert>> otherVertsList, double parallelSearchDist, double segBulge)
        {
            var pt1 = new Point3d(pt1v.X, pt1v.Y, 0.0);
            var pt2 = new Point3d(pt2v.X, pt2v.Y, 0.0);
            var ed = doc.Editor;

            var dx = pt2v.X - pt1v.X;
            var dy = pt2v.Y - pt1v.Y;
            var segLen = Math.Sqrt(dx * dx + dy * dy);
            if (segLen < 1e-9)
                return null;

            // --- Перпендикуляр к сегменту ---
            var perpX = -dy / segLen;
            var perpY = dx / segLen;

            var midPt = new Vert((pt1v.X + pt2v.X) / 2.0, (pt1v.Y + pt2v.Y) / 2.0);

            // --- Дуговой сегмент: базовая точка = середина дуги ---
            // bulge b = tan(угол/4); положительный bulge — дуга справа от
            // направления pt1->pt2: arc_mid = mid + (dy, -dx) * b / 2
            var basePt = midPt;
            if (Math.Abs(segBulge) > 0.0)
                basePt = new Vert(midPt.X + dy * segBulge * 0.5, midPt.Y - dx * segBulge * 0.5);

            // --- Выбор стороны размера: уход от соседних вершин,
            //     иначе предпочитаем вниз (под ПЛ) ---
            var nearPt = NearestPtOnVertsList(midPt, otherVertsList, parallelSearchDist);
            if (nearPt.HasValue)
            {
                var toNearX = nearPt.Value.X - midPt.X;
                var toNearY = nearPt.Value.Y - midPt.Y;
                var sideDot = toNearX * perpX + toNearY * perpY;
                if (sideDot > 0.0)
                {
                    perpX = -perpX;
                    perpY = -perpY;
                }
            }
            else if (perpY > 0.0)
            {
                perpX = -perpX;
                perpY = -perpY;
            }

            var dimPt = new Point3d(basePt.X + perpX * offsetDist, basePt.Y + perpY * offsetDist, 0.0);

            // ПРИВЯЗКА: текст НА линии с маской — задаётся системными
            // переменными ДО создания размера (размер наследует их);
            // per-object переопределения Dimtad/Dimtvp/Dimtfill в managed
            // API вызывают фатальную ошибку AutoCAD — не используем.
            // COORD: текст под линией (DIMTAD=4), как в COORD(21)
            if (Globals.DimOnLine)
            {
                doc.Database.Dimtad = 0;
                doc.Database.Dimtfill = 1;
                doc.Database.Dimtfillclr = Autodesk.AutoCAD.Colors.Color.FromColorIndex(
                    Autodesk.AutoCAD.Colors.ColorMethod.ByAci, 254);
            }
            else
                doc.Database.Dimtad = 4;

            ObjectId? labelId;
            try
            {
                var dim = new AlignedDimension(pt1, pt2, dimPt, "", ObjectId.Null);
                labelId = AppendToModelSpace(doc, tr, dim);

                if (!string.IsNullOrEmpty(dimStyleName))
                {
                    var table = (DimStyleTable)tr.GetObject(doc.Database.DimStyleTableId, OpenMode.ForRead);
                    if (table.Has(dimStyleName))
                        dim.DimensionStyle = table[dimStyleName];
                }

                if (!Globals.DimOnLine)
                {
                    // COORD: точка текста чуть снаружи dim-pt
                    var textPt = new Point3d(dimPt.X + perpX * txtHeight * 0.35,
                                             dimPt.Y + perpY * txtHeight * 0.35, 0.0);
                    DimTextTo(dim, textPt);
                }

                // --- Оценка ширины текста: короткие → выноска ---
                var lengthStr = Formatting.FormatLength(segLen);
                var requiredWidth = lengthStr.Length * txtHeight * 1.2;

                if (segLen >= requiredWidth)
                {
                    // Длинный сегмент: <> = живое значение AutoCAD
                    dim.DimensionText = "<>";
                    dim.GenerateLayout();
                    return dim.Id;
                }

                // Короткий сегмент: размер с пустым текстом + выноска со значением
                dim.DimensionText = " ";
                dim.GenerateLayout();
                var arrowPt = new Point3d(basePt.X, basePt.Y, 0.0);
                var landPt = new Point3d(basePt.X, basePt.Y + txtHeight * 2.0, 0.0);
                labelId = EntityBuilders.CreateMLeader(doc, tr, arrowPt, landPt,
                    lengthStr, mleaderStyleName, 0.5, txtHeight, arrowNone: true);
            }
            catch (Exception ex)
            {
                ed.WriteMessage("\n  ОШИБКА: не удалось создать параллельный размер: " + ex.Message);
                return null;
            }
            return labelId;
        }

        private static ObjectId AppendToModelSpace(Document doc, Transaction tr, Entity ent)
        {
            var bt = (BlockTable)tr.GetObject(doc.Database.BlockTableId, OpenMode.ForRead);
            var ms = (BlockTableRecord)tr.GetObject(bt[BlockTableRecord.ModelSpace], OpenMode.ForWrite);
            var id = ms.AppendEntity(ent);
            tr.AddNewlyCreatedDBObject(ent, true);
            return id;
        }

        // ---------- М-линии ----------

        /// <summary>Вершины MLINE. Порт vl:mline-verts.</summary>
        public static List<Vert> MlineVerts(Entity ent)
        {
            var result = new List<Vert>();
            var ml = ent as Mline;
            if (ml == null)
                return result;
            try
            {
                for (var i = 0; i < ml.NumberOfVertices; i++)
                {
                    var p = ml.VertexAt(i);
                    result.Add(new Vert(p.X, p.Y));
                }
            }
            catch { /* нет доступа к вершинам */ }
            return result;
        }

        /// <summary>
        /// Есть ли М-линия рядом с сегментом: близко + почти параллельно +
        /// почти та же длина. Порт vl:mline-near-segment-p.
        /// </summary>
        public static bool MlineNearSegment(Document doc, Transaction tr,
            Vert pt1, Vert pt2, double searchDist)
        {
            var midSeg = new Vert((pt1.X + pt2.X) / 2.0, (pt1.Y + pt2.Y) / 2.0);
            var segDx = pt2.X - pt1.X;
            var segDy = pt2.Y - pt1.Y;
            var segLen = Math.Sqrt(segDx * segDx + segDy * segDy);
            if (segLen <= 1e-9)
                return false;

            var bt = (BlockTable)tr.GetObject(doc.Database.BlockTableId, OpenMode.ForRead);
            var ms = (BlockTableRecord)tr.GetObject(bt[BlockTableRecord.ModelSpace], OpenMode.ForRead);
            foreach (ObjectId id in ms)
            {
                var mlEnt = tr.GetObject(id, OpenMode.ForRead) as Mline;
                if (mlEnt == null)
                    continue;
                var mlVerts = MlineVerts(mlEnt);
                for (var i = 0; i + 1 < mlVerts.Count; i++)
                {
                    var va = mlVerts[i];
                    var vb = mlVerts[i + 1];
                    var mlDx = vb.X - va.X;
                    var mlDy = vb.Y - va.Y;
                    var mlSegLen = Math.Sqrt(mlDx * mlDx + mlDy * mlDy);
                    if (mlSegLen <= 1e-9)
                        continue;

                    var d = Math.Sqrt(Dist2(midSeg, PtSegClosest(midSeg, va, vb)));
                    var dotp = Math.Abs(segDx * mlDx + segDy * mlDy) / (segLen * mlSegLen);
                    if (d <= searchDist && dotp >= 0.9 &&
                        Math.Abs(segLen - mlSegLen) <= Globals.MlineLenTol)
                        return true;
                }
            }
            return false;
        }

        /// <summary>
        /// Размеры всех М-линий рядом с полилинией. Порт
        /// vl:dim-mlines-near-polyline. Возвращает обновлённый список
        /// уже проставленных М-линий.
        /// </summary>
        public static List<ObjectId> DimMlinesNearPolyline(Document doc, Transaction tr,
            ObjectId plId, List<Vert> plVerts, double searchDist, double txtH,
            string dimStyleName, string mleaderStyleName, string mlinePrefix,
            List<ObjectId> alreadyDimmed)
        {
            var ed = doc.Editor;
            var foundList = new List<KeyValuePair<ObjectId, List<Vert>>>();
            if (searchDist <= 0) searchDist = 15.0;
            if (txtH <= 0) txtH = 1.0;
            const double off = 0.5;
            if (string.IsNullOrEmpty(mlinePrefix)) mlinePrefix = "L=";

            var bt = (BlockTable)tr.GetObject(doc.Database.BlockTableId, OpenMode.ForRead);
            var ms = (BlockTableRecord)tr.GetObject(bt[BlockTableRecord.ModelSpace], OpenMode.ForRead);

            foreach (ObjectId id in ms)
            {
                var mlEnt = tr.GetObject(id, OpenMode.ForRead) as Mline;
                if (mlEnt == null || alreadyDimmed.Contains(id))
                    continue;
                var mlVerts = MlineVerts(mlEnt);
                if (mlVerts.Count < 2)
                    continue;

                // хотя бы одна вершина MLINE рядом с полилинией?
                var d = 1e99;
                foreach (var p in mlVerts)
                {
                    var dd = DistPtPoly2d(p, plVerts);
                    if (dd < d) d = dd;
                }
                if (d <= searchDist)
                    foundList.Add(new KeyValuePair<ObjectId, List<Vert>>(id, mlVerts));
            }

            if (foundList.Count == 0)
            {
                ed.WriteMessage("\n  Нет MLINE в пределах " + searchDist.ToString("0.0") + ".");
                return alreadyDimmed;
            }

            ed.WriteMessage("\n  Обрабатываю MLINE: " + foundList.Count);

            foreach (var item in foundList)
            {
                var mlId = item.Key;
                var mlVerts = item.Value;
                alreadyDimmed.Add(mlId);

                // цикл по КАЖДОМУ сегменту MLINE
                for (var i = 0; i + 1 < mlVerts.Count; i++)
                {
                    var p1 = mlVerts[i];
                    var p2 = mlVerts[i + 1];
                    var len = Math.Sqrt(Dist2(p1, p2));
                    var midMl = new Vert((p1.X + p2.X) / 2.0, (p1.Y + p2.Y) / 2.0);
                    var txt = mlinePrefix + Formatting.FormatLength(len);
                    var needW = txt.Length * txtH * 1.2;

                    // ставим размер только если сегмент действительно рядом
                    if (DistPtPoly2d(midMl, plVerts) > searchDist)
                        continue;

                    var dx = p2.X - p1.X;
                    var dy = p2.Y - p1.Y;
                    var segLen2 = len;
                    double perpX, perpY;
                    if (segLen2 > 1e-9)
                    {
                        perpX = -dy / segLen2;
                        perpY = dx / segLen2;
                    }
                    else
                    {
                        perpX = 0.0;
                        perpY = -1.0;
                    }

                    // сторона: всегда под линией (предпочитаем вниз)
                    var nearPt = NearestPtOnVerts(midMl, plVerts);
                    if (nearPt.HasValue)
                    {
                        var sideDot = (nearPt.Value.X - midMl.X) * perpX +
                                      (nearPt.Value.Y - midMl.Y) * perpY;
                        if (sideDot > 0.0)
                        {
                            perpX = -perpX;
                            perpY = -perpY;
                        }
                    }
                    if (perpY > 0.0)
                    {
                        perpX = -perpX;
                        perpY = -perpY;
                    }

                    var dimPt = new Point3d(midMl.X + perpX * off, midMl.Y + perpY * off, 0.0);
                    doc.Database.Dimtad = 4;

                    try
                    {
                        var dim = new AlignedDimension(
                            new Point3d(p1.X, p1.Y, 0.0),
                            new Point3d(p2.X, p2.Y, 0.0),
                            dimPt, "", ObjectId.Null);
                        AppendToModelSpace(doc, tr, dim);

                        if (!string.IsNullOrEmpty(dimStyleName))
                        {
                            var table = (DimStyleTable)tr.GetObject(doc.Database.DimStyleTableId, OpenMode.ForRead);
                            if (table.Has(dimStyleName))
                                dim.DimensionStyle = table[dimStyleName];
                        }

                        var textPt = new Point3d(dimPt.X + perpX * txtH * 0.35,
                                                 dimPt.Y + perpY * txtH * 0.35, 0.0);
                        DimTextTo(dim, textPt);

                        // префикс через TextOverride: L=<> (обновляется при переносе)
                        if (len >= needW)
                        {
                            dim.DimensionText = mlinePrefix + "<>";
                            dim.GenerateLayout();
                        }
                        else
                        {
                            dim.DimensionText = " ";
                            dim.GenerateLayout();
                            var textPt2 = new Point3d(
                                midMl.X + perpX * txtH * 1.5,
                                midMl.Y + perpY * txtH * 1.5, 0.0);
                            EntityBuilders.AddMLeaderSimple(doc, tr, midMl.ToPoint3d(), textPt2,
                                txt, txtH, mleaderStyleName);
                        }
                    }
                    catch (Exception ex)
                    {
                        ed.WriteMessage("\n  ОШИБКА размера MLINE: " + ex.Message);
                    }
                }
            }
            return alreadyDimmed;
        }
    }

    internal static class VertExtensions
    {
        public static Point3d ToPoint3d(this Vert v)
        {
            return new Point3d(v.X, v.Y, 0.0);
        }
    }
}
