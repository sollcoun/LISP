using System;
using System.Collections.Generic;

namespace CoordNet
{
    /// <summary>BBox подписи (minx, miny, maxx, maxy).</summary>
    public class BBox
    {
        public double MinX, MinY, MaxX, MaxY;

        public BBox(double minX, double minY, double maxX, double maxY)
        {
            MinX = minX;
            MinY = minY;
            MaxX = maxX;
            MaxY = maxY;
        }
    }

    /// <summary>
    /// Авторасстановка подписей без пересечений: сетка ячеек, bbox-тесты,
    /// направление «наружу». Порт vl:estimate-text-width, vl:bbox-overlap-p,
    /// vl:pt-in-bbox-p, vl:cross2d, vl:seg-seg-intersect-p,
    /// vl:bbox-seg-intersect-p, vl:bbox-seg-intersect-line-only-p,
    /// vl:candidate-point, vl:polygon-orientation-sign, vl:outward-angle,
    /// vl:sort-angles-by-target, vl:grid-*, vl:find-label-placement.
    /// </summary>
    public static class PlacementIndex
    {
        public const double GridCell = 30.0;
        public const double OutwardDirFlip = 1.0; // сменить на -1.0, если подписи уйдут внутрь

        private static readonly List<BBox> PlacedBboxes = new List<BBox>();
        private static readonly Dictionary<IntPair, List<BBox>> LabelGrid =
            new Dictionary<IntPair, List<BBox>>();
        private static readonly Dictionary<IntPair, List<SegRec>> SegGrid =
            new Dictionary<IntPair, List<SegRec>>();

        private static List<Vert> _segGridSrc;
        private static bool _segGridClosed;
        private static int _segGridCount;
        private static double _orientSign = 1.0;

        public static void Reset()
        {
            PlacedBboxes.Clear();
            LabelGrid.Clear();
            SegGrid.Clear();
            _segGridSrc = null;
            _segGridClosed = false;
            _segGridCount = 0;
        }

        // ---------- базовые примитивы ----------

        /// <summary>Порт vl:estimate-text-width.</summary>
        public static double EstimateTextWidth(string text, double height)
        {
            return text.Length * height * 0.75; // чуть шире — запас под реальный шрифт
        }

        /// <summary>Порт vl:bbox-overlap-p.</summary>
        public static bool BboxOverlap(BBox b1, BBox b2)
        {
            return !(b1.MaxX < b2.MinX || b2.MaxX < b1.MinX ||
                     b1.MaxY < b2.MinY || b2.MaxY < b1.MinY);
        }

        private static bool PtInBbox(double x, double y, BBox b)
        {
            return x >= b.MinX && x <= b.MaxX && y >= b.MinY && y <= b.MaxY;
        }

        private static double Cross2d(double ox, double oy, double ax, double ay, double bx, double by)
        {
            return (ax - ox) * (by - oy) - (ay - oy) * (bx - ox);
        }

        /// <summary>Порт vl:seg-seg-intersect-p (строгое пересечение).</summary>
        public static bool SegSegIntersect(Vert p1, Vert p2, Vert p3, Vert p4)
        {
            var d1 = Cross2d(p3.X, p3.Y, p4.X, p4.Y, p1.X, p1.Y);
            var d2 = Cross2d(p3.X, p3.Y, p4.X, p4.Y, p2.X, p2.Y);
            var d3 = Cross2d(p1.X, p1.Y, p2.X, p2.Y, p3.X, p3.Y);
            var d4 = Cross2d(p1.X, p1.Y, p2.X, p2.Y, p4.X, p4.Y);
            return ((d1 > 0 && d2 < 0) || (d1 < 0 && d2 > 0)) &&
                   ((d3 > 0 && d4 < 0) || (d3 < 0 && d4 > 0));
        }

        /// <summary>Порт vl:bbox-seg-intersect-p.</summary>
        public static bool BboxSegIntersect(BBox b, Vert p1, Vert p2)
        {
            return PtInBbox(p1.X, p1.Y, b) || PtInBbox(p2.X, p2.Y, b) ||
                   BboxSegIntersectLineOnly(b, p1, p2);
        }

        /// <summary>
        /// Только реальное пересечение линии сегмента с гранями бокса,
        /// без проверки «конец внутри». Порт vl:bbox-seg-intersect-line-only-p.
        /// </summary>
        public static bool BboxSegIntersectLineOnly(BBox b, Vert p1, Vert p2)
        {
            return SegSegIntersect(p1, p2, new Vert(b.MinX, b.MinY), new Vert(b.MaxX, b.MinY)) ||
                   SegSegIntersect(p1, p2, new Vert(b.MaxX, b.MinY), new Vert(b.MaxX, b.MaxY)) ||
                   SegSegIntersect(p1, p2, new Vert(b.MaxX, b.MaxY), new Vert(b.MinX, b.MaxY)) ||
                   SegSegIntersect(p1, p2, new Vert(b.MinX, b.MaxY), new Vert(b.MinX, b.MinY));
        }

        /// <summary>Порт vl:candidate-point.</summary>
        public static Vert CandidatePoint(Vert basePt, double angleDeg, double radius)
        {
            var rad = angleDeg * Math.PI / 180.0;
            return new Vert(basePt.X + radius * Math.Cos(rad), basePt.Y + radius * Math.Sin(rad));
        }

        // ---------- направление «наружу» ----------

        /// <summary>Порт vl:polygon-orientation-sign (шнуровка).</summary>
        public static double OrientationSign(List<Vert> verts, int segCount, bool closed)
        {
            var area = 0.0;
            if (closed)
            {
                var n = segCount + 1;
                for (var i = 0; i < n; i++)
                {
                    var p1 = verts[i];
                    var p2 = verts[(i + 1) % n];
                    area += p1.X * p2.Y - p2.X * p1.Y;
                }
            }
            return (area >= 0.0 ? 1.0 : -1.0) * OutwardDirFlip;
        }

        /// <summary>Направление «наружу» в вершине, в градусах. Порт vl:outward-angle.</summary>
        public static double OutwardAngle(List<Vert> verts, int segCount, int vertexIdx,
            bool closed, double sign)
        {
            Vert? prevPt = null, nextPt = null;
            if (closed || vertexIdx > 0)
                prevPt = verts[vertexIdx == 0 ? segCount : vertexIdx - 1];
            if (closed || vertexIdx < segCount)
                nextPt = verts[vertexIdx == segCount ? 0 : vertexIdx + 1];
            var v1 = verts[vertexIdx];

            double nx, ny;
            if (prevPt.HasValue && nextPt.HasValue)
            {
                var p = prevPt.Value;
                var q = nextPt.Value;
                nx = sign * ((v1.Y - p.Y) + (q.Y - v1.Y));
                ny = sign * ((p.X - v1.X) + (v1.X - q.X));
            }
            else if (nextPt.HasValue)
            {
                nx = sign * (nextPt.Value.Y - v1.Y);
                ny = sign * (v1.X - nextPt.Value.X);
            }
            else if (prevPt.HasValue)
            {
                nx = sign * (v1.Y - prevPt.Value.Y);
                ny = sign * (prevPt.Value.X - v1.X);
            }
            else
            {
                nx = 1.0;
                ny = 0.0;
            }

            var len = Math.Sqrt(nx * nx + ny * ny);
            return len < 1e-9 ? 0.0 : Math.Atan2(ny, nx) * 180.0 / Math.PI;
        }

        /// <summary>Сортировка углов по удалению от target. Порт vl:sort-angles-by-target.</summary>
        public static List<double> SortAnglesByTarget(IEnumerable<double> angles, double target)
        {
            var list = new List<double[]>();
            foreach (var a in angles)
            {
                var diff = a - target;
                diff -= 360.0 * Math.Floor(diff / 360.0);
                if (diff > 180.0) diff -= 360.0;
                if (diff < -180.0) diff += 360.0;
                list.Add(new[] { Math.Abs(diff), a });
            }
            list.Sort((x, y) => x[0].CompareTo(y[0]));
            var result = new List<double>();
            foreach (var pair in list)
                result.Add(pair[1]);
            return result;
        }

        // ---------- пространственная сетка ----------

        private struct IntPair : IEquatable<IntPair>
        {
            public readonly int X;
            public readonly int Y;

            public IntPair(int x, int y)
            {
                X = x;
                Y = y;
            }

            public bool Equals(IntPair other)
            {
                return X == other.X && Y == other.Y;
            }

            public override bool Equals(object obj)
            {
                return obj is IntPair && Equals((IntPair)obj);
            }

            public override int GetHashCode()
            {
                unchecked
                {
                    return (X * 397) ^ Y;
                }
            }
        }

        private class SegRec
        {
            public int Index;   // номер сегмента
            public Vert P1;
            public Vert P2;
            public bool IsClosing; // замыкающий сегмент замкнутой полилинии
        }

        private static IEnumerable<IntPair> Cells(double minX, double minY, double maxX, double maxY)
        {
            for (var ix = (int)Math.Floor(minX / GridCell); ix <= (int)Math.Floor(maxX / GridCell); ix++)
                for (var iy = (int)Math.Floor(minY / GridCell); iy <= (int)Math.Floor(maxY / GridCell); iy++)
                    yield return new IntPair(ix, iy);
        }

        private static void AddSeg(SegRec rec)
        {
            var minX = Math.Min(rec.P1.X, rec.P2.X);
            var maxX = Math.Max(rec.P1.X, rec.P2.X);
            var minY = Math.Min(rec.P1.Y, rec.P2.Y);
            var maxY = Math.Max(rec.P1.Y, rec.P2.Y);
            foreach (var cell in Cells(minX, minY, maxX, maxY))
            {
                List<SegRec> bucket;
                if (!SegGrid.TryGetValue(cell, out bucket))
                {
                    bucket = new List<SegRec>();
                    SegGrid[cell] = bucket;
                }
                bucket.Add(rec);
            }
        }

        private static void EnsureSegGrid(List<Vert> verts, int segCount, bool closed)
        {
            if (ReferenceEquals(_segGridSrc, verts) && _segGridClosed == closed &&
                _segGridCount == segCount)
                return;

            SegGrid.Clear();
            for (var i = 0; i < segCount; i++)
            {
                if (i + 1 < verts.Count)
                    AddSeg(new SegRec { Index = i, P1 = verts[i], P2 = verts[i + 1] });
            }
            if (closed && verts.Count > 0 && segCount < verts.Count)
            {
                // замыкающий сегмент: последняя вершина -> первая
                var lastIdx = Math.Min(segCount, verts.Count - 1);
                AddSeg(new SegRec
                {
                    Index = segCount,
                    P1 = verts[lastIdx],
                    P2 = verts[0],
                    IsClosing = true
                });
            }
            _segGridSrc = verts;
            _segGridClosed = closed;
            _segGridCount = segCount;
            _orientSign = OrientationSign(verts, segCount, closed);
        }

        // ---------- главный поиск места подписи ----------

        private static readonly double[] Angles =
        {
            0, 15, 30, 45, 60, 75, 90, 105, 120, 135, 150, 165, 180,
            195, 210, 225, 240, 255, 270, 285, 300, 315, 330, 345
        };

        /// <summary>
        /// Ищет свободную точку приземления полки выноски для вершины.
        /// Порт vl:find-label-placement. Возвращает точку кандидата;
        /// bbox подписи регистрируется в индексе.
        /// </summary>
        public static Vert FindLabelPlacement(Vert vertexPt, double labelW, double labelH,
            List<Vert> vertices, int segCount, double baseRadius, int vertexIdx, bool closed)
        {
            var dogleg = baseRadius;
            var pad = labelH * 0.35;

            EnsureSegGrid(vertices, segCount, closed);
            var outwardAng = OutwardAngle(vertices, segCount, vertexIdx, closed, _orientSign);
            var sortedAngles = SortAnglesByTarget(Angles, outwardAng);

            var radii = new[]
            {
                baseRadius * 3.0, baseRadius * 5.0, baseRadius * 7.5, baseRadius * 11.0,
                baseRadius * 16.0, baseRadius * 22.0, baseRadius * 30.0
            };

            Vert bestPt = default(Vert);
            var found = false;

            foreach (var rad in radii)
            {
                foreach (var ang in sortedAngles)
                {
                    var cand = CandidatePoint(vertexPt, ang, rad);

                    var textLeft = cand.X + dogleg;
                    var textRight = textLeft + labelW;
                    var textBot = cand.Y - labelH / 2.0;
                    var textTop = cand.Y + labelH / 2.0;
                    var cbbox = new BBox(textLeft - pad, textBot - pad, textRight + pad, textTop + pad);

                    // уже поставленные подписи — только ячейки этого бокса
                    var ok = true;
                    var nearbyLabels = QueryLabelGrid(cbbox);
                    foreach (var b in nearbyLabels)
                    {
                        if (BboxOverlap(cbbox, b))
                        {
                            ok = false;
                            break;
                        }
                    }

                    // сегменты полилинии — только ячейки этого бокса
                    if (ok)
                    {
                        var nearbySegs = QuerySegGrid(cbbox);
                        foreach (var rec in nearbySegs)
                        {
                            var adjacent = rec.Index == vertexIdx - 1 || rec.Index == vertexIdx ||
                                           (rec.IsClosing && (vertexIdx == 0 || vertexIdx == segCount));
                            if (adjacent)
                            {
                                if (BboxSegIntersectLineOnly(cbbox, rec.P1, rec.P2))
                                {
                                    ok = false;
                                    break;
                                }
                            }
                            else if (BboxSegIntersect(cbbox, rec.P1, rec.P2))
                            {
                                ok = false;
                                break;
                            }
                        }
                    }

                    if (ok)
                    {
                        bestPt = cand;
                        found = true;
                        break;
                    }
                }
                if (found) break;
            }

            if (!found)
                bestPt = CandidatePoint(vertexPt, outwardAng, baseRadius * 25.0);

            RegisterLabel(bestPt, labelW, labelH, dogleg, pad);
            return bestPt;
        }

        private static List<BBox> QueryLabelGrid(BBox b)
        {
            var acc = new List<BBox>();
            foreach (var cell in Cells(b.MinX, b.MinY, b.MaxX, b.MaxY))
            {
                List<BBox> bucket;
                if (LabelGrid.TryGetValue(cell, out bucket))
                    foreach (var item in bucket)
                        if (!acc.Contains(item))
                            acc.Add(item);
            }
            return acc;
        }

        private static List<SegRec> QuerySegGrid(BBox b)
        {
            var acc = new List<SegRec>();
            foreach (var cell in Cells(b.MinX, b.MinY, b.MaxX, b.MaxY))
            {
                List<SegRec> bucket;
                if (SegGrid.TryGetValue(cell, out bucket))
                    foreach (var item in bucket)
                        if (!acc.Contains(item))
                            acc.Add(item);
            }
            return acc;
        }

        /// <summary>Регистрирует bbox поставленной подписи. Порт добавления в *VL:PLACED-BBOXES*.</summary>
        public static void RegisterLabel(Vert landPt, double labelW, double labelH,
            double dogleg, double pad)
        {
            var textLeft = landPt.X + dogleg;
            var textRight = textLeft + labelW;
            var textBot = landPt.Y - labelH / 2.0;
            var textTop = landPt.Y + labelH / 2.0;
            var cbbox = new BBox(textLeft - pad, textBot - pad, textRight + pad, textTop + pad);

            PlacedBboxes.Add(cbbox);
            foreach (var cell in Cells(cbbox.MinX, cbbox.MinY, cbbox.MaxX, cbbox.MaxY))
            {
                List<BBox> bucket;
                if (!LabelGrid.TryGetValue(cell, out bucket))
                {
                    bucket = new List<BBox>();
                    LabelGrid[cell] = bucket;
                }
                bucket.Add(cbbox);
            }
        }
    }
}
