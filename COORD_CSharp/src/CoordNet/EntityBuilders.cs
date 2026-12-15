using System;
using System.Collections.Generic;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.Colors;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.Geometry;

namespace CoordNet
{
    /// <summary>
    /// Создание объектов: слои, MTEXT с маской, мультивыноски, координатные
    /// блоки, пометки «недопустимый угол». Порт vl:ensure-layer,
    /// vl:create-mtext-masked, vl:create-mleader, vl:add-mleader-simple,
    /// vl:insert-coord-block, vl:refresh-coord-attrs,
    /// vl:collect-existing-coord-pts, vl:mark-skipped-angle-vertex.
    /// </summary>
    public static class EntityBuilders
    {
        public const string VertexLayerName = "вершины координат"; // зелёные номера
        public const string MLeaderStyleName = "Координаты";
        public const string TextStyleName = "Д-431";
        public const string CoordBlockName = "XY";

        private static BlockTableRecord ModelSpace(Document doc, Transaction tr, out BlockTable bt)
        {
            bt = (BlockTable)tr.GetObject(doc.Database.BlockTableId, OpenMode.ForRead);
            return (BlockTableRecord)tr.GetObject(bt[BlockTableRecord.ModelSpace], OpenMode.ForWrite);
        }

        /// <summary>Создаёт слой, если его нет. Порт vl:ensure-layer.</summary>
        public static void EnsureLayer(Transaction tr, string layerName, short aciColor)
        {
            var lt = (LayerTable)tr.GetObject(
                HostApplicationServices.WorkingDatabase.LayerTableId, OpenMode.ForRead);
            if (lt.Has(layerName))
                return;
            lt.UpgradeOpen();
            var lay = new LayerTableRecord { Name = layerName };
            lay.Color = Color.FromColorIndex(ColorMethod.ByAci, aciColor);
            lt.Add(lay);
            tr.AddNewlyCreatedDBObject(lay, true);
        }

        private static void SetMask(MText mt)
        {
            // Порт маски: BackgroundFill + цвет 254 (масштаб 1.05 из DXF 45
            // недоступен в managed API — используется стандартный 1.5)
            try
            {
                mt.BackgroundFill = true;
                mt.BackgroundFillColor = Color.FromColorIndex(ColorMethod.ByAci, 254);
                mt.BackgroundScaleFactor = 1.05; // порт DXF 45 = 1.05
            }
            catch { /* маска не критична */ }
        }

        /// <summary>
        /// Создаёт MTEXT с маской фона. Номера вершин: зелёный (3),
        /// слой «вершины координат». Порт vl:create-mtext-masked.
        /// </summary>
        public static ObjectId CreateMTextMasked(Document doc, Transaction tr, Point3d insPt,
            string text, double height, double width, AttachmentPoint just, string styleName)
        {
            EnsureLayer(tr, VertexLayerName, 3);
            var ms = ModelSpace(doc, tr, out _);

            var mt = new MText();
            mt.SetDatabaseDefaults();
            mt.Location = insPt;
            mt.Width = width;
            mt.Contents = text;
            mt.TextHeight = height;
            mt.Attachment = just;
            mt.Layer = VertexLayerName;
            mt.ColorIndex = 3;
            SetMask(mt);

            if (!string.IsNullOrEmpty(styleName))
            {
                try
                {
                    var styles = (TextStyleTable)tr.GetObject(doc.Database.TextStyleTableId, OpenMode.ForRead);
                    if (styles.Has(styleName))
                        mt.TextStyleId = styles[styleName];
                }
                catch { /* стиль по умолчанию */ }
            }

            var id = ms.AppendEntity(mt);
            tr.AddNewlyCreatedDBObject(mt, true);
            return id;
        }

        /// <summary>
        /// Создаёт MLEADER из точки-острия в точку приземления полки.
        /// Порт vl:create-mleader (ActiveX). Стиль применяется, если есть.
        /// </summary>
        public static ObjectId? CreateMLeader(Document doc, Transaction tr,
            Point3d ptArrow, Point3d ptLand, string text, string styleName,
            double doglegLen, double txtHeight, bool arrowNone = false)
        {
            BlockTable bt;
            var ms = ModelSpace(doc, tr, out bt);

            var ml = new MLeader();
            ml.SetDatabaseDefaults();

            // Стиль: в managed API нельзя безопасно менять стиль существующей
            // выноски — применяется текущий стиль чертежа; ключевые параметры
            // назначаются напрямую объекту (как в LSP).
            if (!string.IsNullOrEmpty(styleName))
            {
                try
                {
                    var dict = (DBDictionary)tr.GetObject(doc.Database.MLeaderStyleDictionaryId, OpenMode.ForRead);
                    if (dict.Contains(styleName))
                    {
                        var mls = (MLeaderStyle)tr.GetObject(dict.GetAt(styleName), OpenMode.ForRead);
                        ml.SetDatabaseDefaults();
                        ml.ContentType = mls.ContentType;
                    }
                }
                catch { /* стиль по умолчанию */ }
            }

            ml.ContentType = ContentType.MTextContent;
            ml.EnableDogleg = true;
            ml.DoglegLength = doglegLen;

            // Линия выноски: от точки приземления (у текста) к острию
            ml.AddLeader();
            var lineIdx = ml.AddLeaderLine(0);
            ml.AddFirstVertex(lineIdx, ptLand);
            ml.AddLastVertex(lineIdx, ptArrow);

            if (txtHeight > 0)
                ml.TextHeight = txtHeight;

            var mt = new MText();
            mt.SetDatabaseDefaults();
            mt.Contents = text;
            mt.TextHeight = txtHeight > 0 ? txtHeight : 0.9;
            mt.Width = 0.0;
            SetMask(mt);
            ml.MText = mt;

            var id = ms.AppendEntity(ml);
            tr.AddNewlyCreatedDBObject(ml, true);

            if (arrowNone)
            {
                try { ml.ArrowSize = 0.0; } catch { /* не критично */ }
            }
            return id;
        }

        /// <summary>
        /// Простая мультивыноска с подписью (первая строка — точка).
        /// Порт vl:add-mleader-simple.
        /// </summary>
        public static ObjectId? AddMLeaderSimple(Document doc, Transaction tr,
            Point3d ptArrow, Point3d ptText, string str, double txtH, string styleName)
        {
            return CreateMLeader(doc, tr, ptArrow, ptText,
                "." + "\\P" + str, styleName, 0.5, txtH, arrowNone: true);
        }

        // ---------- координатный блок ----------

        /// <summary>
        /// Вставляет атрибутивный блок координат в вершину и заполняет
        /// атрибуты X/Y (плюс динамическое свойство Distance1).
        /// Порт vl:insert-coord-block (INSERT/COPY заменены прямым API).
        /// </summary>
        public static ObjectId? InsertCoordBlock(Document doc, Transaction tr,
            Point3d ptVertex, string blockName, string xStr, string yStr,
            double scale, double txtHeight, double rotAng)
        {
            BlockTable bt;
            var ms = ModelSpace(doc, tr, out bt);

            if (!bt.Has(blockName))
            {
                doc.Editor.WriteMessage("\n  ОШИБКА: не удалось создать/скопировать блок «" +
                                        blockName + "».");
                return null;
            }

            var blockId = bt[blockName];
            var br = new BlockReference(ptVertex, blockId);
            br.ScaleFactors = new Scale3d(scale);
            br.Rotation = rotAng;
            var brId = ms.AppendEntity(br);
            tr.AddNewlyCreatedDBObject(br, true);

            // Атрибуты из определения блока
            var btr = (BlockTableRecord)tr.GetObject(blockId, OpenMode.ForRead);
            foreach (ObjectId defId in btr)
            {
                var def = tr.GetObject(defId, OpenMode.ForRead) as AttributeDefinition;
                if (def == null || def.Constant)
                    continue;

                var aref = new AttributeReference();
                aref.SetAttributeFromBlock(def, br.BlockTransform);
                aref.Rotation = 0.0;
                if (scale > 1e-9)
                    aref.Height = txtHeight / scale;

                var tag = def.Tag != null ? def.Tag.ToUpperInvariant() : "";
                if (tag == "X" || tag == "Х") // латинская и кириллическая X
                    aref.TextString = "X= " + xStr;
                else if (tag == "Y" || tag == "У") // латинская Y и кириллическая У
                    aref.TextString = "Y= " + yStr;
                else
                    doc.Editor.WriteMessage("\n    [диагностика] тег «" + tag + "» не распознан.");

                br.AttributeCollection.AppendAttribute(aref);
                tr.AddNewlyCreatedDBObject(aref, true);
            }

            // Динамическое свойство «Расстояние1»/«Distance1»
            try
            {
                foreach (DynamicBlockReferenceProperty prop in br.DynamicBlockReferencePropertyCollection)
                {
                    var pn = prop.PropertyName;
                    if (pn == "Расстояние1" || pn == "Distance1" ||
                        pn.Contains("асстояние") || pn.Contains("istance"))
                    {
                        prop.Value = Globals.DynDistValue;
                    }
                }
            }
            catch { /* не динамический блок */ }

            Globals.CoordBlockName = blockName;
            DrawOrderFront(doc, tr, brId);
            return brId;
        }

        /// <summary>Блок на передний план (порт DRAWORDER Front).</summary>
        public static void DrawOrderFront(Document doc, Transaction tr, ObjectId entityId)
        {
            try
            {
                var bt2 = (BlockTable)tr.GetObject(doc.Database.BlockTableId, OpenMode.ForRead);
                var ms2 = (BlockTableRecord)tr.GetObject(bt2[BlockTableRecord.ModelSpace], OpenMode.ForRead);
                var dot = (DrawOrderTable)tr.GetObject(ms2.DrawOrderTableId, OpenMode.ForWrite);
                dot.MoveToTop(new ObjectIdCollection { entityId });
            }
            catch { /* не критично */ }
        }

        /// <summary>
        /// Пересчитывает атрибуты X/Y блока по его текущей точке вставки.
        /// Геодезическая X = вертикаль чертежа (Y), Y = горизонталь (X).
        /// Порт vl:refresh-coord-attrs.
        /// </summary>
        public static void RefreshCoordAttrs(Transaction tr, BlockReference blk)
        {
            var pt = blk.Position;
            var x = pt.Y; // «геодезическая» X
            var y = pt.X; // «геодезическая» Y

            foreach (ObjectId attId in blk.AttributeCollection)
            {
                var att = tr.GetObject(attId, OpenMode.ForWrite) as AttributeReference;
                if (att == null)
                    continue;
                var tag = att.Tag != null ? att.Tag.ToUpperInvariant() : "";
                if (tag == "X" || tag == "Х")
                    att.TextString = "X= " + Formatting.FormatCoord(x);
                else if (tag == "Y" || tag == "У")
                    att.TextString = "Y= " + Formatting.FormatCoord(y);
            }
        }

        /// <summary>
        /// Точки вершин, где УЖЕ стоит координатная метка: точки линий
        /// мультивыносок и вставки блока block-name. Порт
        /// vl:collect-existing-coord-pts.
        /// </summary>
        public static List<Vert> CollectExistingCoordPts(Document doc, Transaction tr, string blockName)
        {
            var result = new List<Vert>();

            // Мультивыноски: начало и конец линий выноски
            var ms = ModelSpace(doc, tr, out _);
            foreach (ObjectId id in ms)
            {
                var ml = tr.GetObject(id, OpenMode.ForRead) as MLeader;
                if (ml == null)
                    continue;
                try
                {
                    for (var i = 0; i < ml.LeaderCount; i++)
                    {
                        var first = ml.GetFirstVertex(i);
                        result.Add(new Vert(first.X, first.Y));
                        var last = ml.GetLastVertex(i);
                        result.Add(new Vert(last.X, last.Y));
                    }
                }
                catch { /* структура выноски не читается */ }
            }

            // Блоки координат (в т.ч. анонимные *U* у динамических блоков) —
            // обходим модель напрямую, чтобы не зависеть от фильтра 410
            foreach (ObjectId id in ms)
            {
                var br = tr.GetObject(id, OpenMode.ForRead) as BlockReference;
                if (br == null)
                    continue;
                var effective = br.Name;
                try
                {
                    if (br.IsDynamicBlock)
                        effective = ((BlockTableRecord)tr.GetObject(br.DynamicBlockTableRecord, OpenMode.ForRead)).Name;
                }
                catch { /* обычный блок */ }
                if (string.Equals(effective, blockName, StringComparison.OrdinalIgnoreCase))
                    result.Add(new Vert(br.Position.X, br.Position.Y));
            }

            return result;
        }

        /// <summary>Id последнего объекта модели (порт (entlast)).</summary>
        public static ObjectId? GetLastModelSpaceId(Document doc, Transaction tr)
        {
            BlockTable bt;
            var ms = ModelSpace(doc, tr, out bt);
            ObjectId last = ObjectId.Null;
            foreach (ObjectId id in ms)
                last = id;
            return last == ObjectId.Null ? (ObjectId?)null : last;
        }

        /// <summary>
        /// Всем объектам модели, созданным после lastId, назначает слой и цвет
        /// полилинии polyEntity. Порт vl:apply-poly-props (режим ПРИВЯЗКА).
        /// </summary>
        public static void ApplyPolyProps(Document doc, Transaction tr,
            ObjectId? lastId, Entity polyEntity)
        {
            BlockTable bt;
            var ms = ModelSpace(doc, tr, out bt);
            var passed = !lastId.HasValue;
            foreach (ObjectId id in ms)
            {
                if (!passed)
                {
                    if (id == lastId.Value)
                        passed = true;
                    continue;
                }
                var obj = tr.GetObject(id, OpenMode.ForWrite) as Entity;
                if (obj == null)
                    continue;
                obj.Layer = polyEntity.Layer;
                try { obj.Color = polyEntity.Color; }
                catch { /* TrueColor не читается */ }
            }
        }

        /// <summary>
        /// Совпадение точки с одной из списка с допуском (порт vl:pt-in-list-p).
        /// </summary>
        public static bool PtInList(Vert pt, IEnumerable<Vert> lst, double tol)
        {
            foreach (var p in lst)
            {
                if (Math.Abs(pt.X - p.X) < tol && Math.Abs(pt.Y - p.Y) < tol)
                    return true;
            }
            return false;
        }

        /// <summary>
        /// Пометка вершины с недопустимым углом: два красных круга, крест
        /// и MTEXT с величиной угла. Порт vl:mark-skipped-angle-vertex.
        /// </summary>
        public static void MarkSkippedAngleVertex(Document doc, Transaction tr,
            Vert pt, double ang, double txtH)
        {
            var h = Math.Max(txtH > 0 ? txtH : 1.0, 0.9);
            var r = Math.Max(h * 1.2, 0.5);
            var cen = new Point3d(pt.X, pt.Y, 0.0);
            var ptxt = new Point3d(pt.X + r * 1.8, pt.Y + r * 1.8, 0.0);
            var str = "недопустимый угол " + ang.ToString("0.0") + "%%d";

            Action<Entity> append = e =>
            {
                e.Layer = "0";
                e.ColorIndex = 1;
                var ms = ModelSpace(doc, tr, out _);
                ms.AppendEntity(e);
                tr.AddNewlyCreatedDBObject(e, true);
            };

            append(new Circle(cen, Vector3d.ZAxis, r));
            append(new Circle(cen, Vector3d.ZAxis, r * 1.6));
            append(new Line(new Point3d(pt.X - r, pt.Y, 0), new Point3d(pt.X + r, pt.Y, 0)));
            append(new Line(new Point3d(pt.X, pt.Y - r, 0), new Point3d(pt.X, pt.Y + r, 0)));

            var mt = new MText
            {
                Location = ptxt,
                Contents = str,
                TextHeight = h * 1.2,
                Width = h * 25.0,
                Attachment = AttachmentPoint.TopLeft
            };
            append(mt);

            doc.Editor.WriteMessage("\n  [угол] " + str + " @ " +
                                    pt.X.ToString("0.00") + "," + pt.Y.ToString("0.00"));
        }
    }
}
