using System;
using System.Collections.Generic;
using Autodesk.AutoCAD.DatabaseServices;

namespace CoordNet
{
    /// <summary>
    /// Геометрия полилиний: вершины, bulge, замкнутость, углы при вершинах.
    /// Порт vl:get-polyline-vertices, vl:get-polyline-bulges,
    /// vl:polyline-closed-p, vl:angle-at-vertex-deg, vl:poly-vertex-angles,
    /// vl:bad-bind-angle-p.
    /// </summary>
    public static class PolyGeometry
    {
        /// <summary>Список вершин (x, y, z=0) полилинии любого типа.</summary>
        public static List<Vert> GetVertices(Entity ent)
        {
            var result = new List<Vert>();
            var pl = ent as Polyline;
            if (pl != null)
            {
                for (var i = 0; i < pl.NumberOfVertices; i++)
                {
                    var p = pl.GetPoint3dAt(i);
                    result.Add(new Vert(p.X, p.Y));
                }
                return result;
            }

            var p2 = ent as Polyline2d;
            if (p2 != null)
            {
                foreach (Vertex2d v in p2)
                    result.Add(new Vert(v.Position.X, v.Position.Y));
                return result;
            }

            var p3 = ent as Polyline3d;
            if (p3 != null)
            {
                foreach (PolylineVertex3d v in p3)
                    result.Add(new Vert(v.Position.X, v.Position.Y));
                return result;
            }

            return result;
        }

        /// <summary>
        /// Bulge-коэффициенты — по одному на сегмент (0.0 для прямого).
        /// Порт vl:get-polyline-bulges.
        /// </summary>
        public static List<double> GetBulges(Entity ent)
        {
            var result = new List<double>();
            var pl = ent as Polyline;
            if (pl != null)
            {
                for (var i = 0; i < pl.NumberOfVertices; i++)
                    result.Add(pl.GetBulgeAt(i));
                return result;
            }

            var p2 = ent as Polyline2d;
            if (p2 != null)
            {
                foreach (Vertex2d v in p2)
                    result.Add(v.Bulge);
                return result;
            }

            return null; // 3D-полилиния — дуг нет
        }

        /// <summary>Порт vl:polyline-closed-p.</summary>
        public static bool IsClosed(Entity ent)
        {
            var pl = ent as Polyline;
            if (pl != null) return pl.Closed;
            var p2 = ent as Polyline2d;
            if (p2 != null) return p2.Closed;
            var p3 = ent as Polyline3d;
            if (p3 != null) return p3.Closed;
            return false;
        }

        /// <summary>Угол p0-p1-p2 в градусах (0..180). Порт vl:angle-at-vertex-deg.</summary>
        public static double AngleAtVertex(Vert p0, Vert p1, Vert p2)
        {
            var v1x = p0.X - p1.X;
            var v1y = p0.Y - p1.Y;
            var v2x = p2.X - p1.X;
            var v2y = p2.Y - p1.Y;
            var n1 = Math.Sqrt(v1x * v1x + v1y * v1y);
            var n2 = Math.Sqrt(v2x * v2x + v2y * v2y);
            if (n1 < 1e-12 || n2 < 1e-12)
                return 180.0;
            var dot = (v1x * v2x + v1y * v2y) / (n1 * n2);
            if (dot > 1.0) dot = 1.0;
            if (dot < -1.0) dot = -1.0;
            // Acos даёт угол 0..180; Atan давал отрицательные значения для
            // тупых углов (109.5° превращался в −70.5° и ложно помечался)
            return Math.Acos(dot) * (180.0 / Math.PI);
        }

        /// <summary>
        /// Углы при каждой вершине; nil у первой/последней открытой полилинии.
        /// Порт vl:poly-vertex-angles.
        /// </summary>
        public static List<double?> VertexAngles(List<Vert> verts, bool closed)
        {
            var n = verts.Count;
            var result = new List<double?>();
            for (var i = 0; i < n; i++)
            {
                if (!closed && (i == 0 || i == n - 1))
                {
                    result.Add(null);
                    continue;
                }
                var p0 = verts[i == 0 ? n - 1 : i - 1];
                var p1 = verts[i];
                var p2 = verts[i == n - 1 ? 0 : i + 1];
                result.Add(AngleAtVertex(p0, p1, p2));
            }
            return result;
        }

        /// <summary>Угол «плохой» для привязки: &lt;30° или &gt;150°. Порт vl:bad-bind-angle-p.</summary>
        public static bool BadBindAngle(double? ang)
        {
            return ang.HasValue && (ang.Value < 30.0 || ang.Value > 150.0);
        }
    }

    /// <summary>Точка 2D (порт списков (x y) в LISP).</summary>
    public struct Vert
    {
        public double X;
        public double Y;

        public Vert(double x, double y)
        {
            X = x;
            Y = y;
        }
    }
}
