using System.Collections.Generic;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;

namespace CoordNet
{
    /// <summary>Глобальное состояние сеанса (порт *VL:* переменных COORD.lsp).</summary>
    public static class Globals
    {
        // Нумерация вершин и экспорт
        public static int? LastVertexNum;                       // *VL:LAST-VERTEX-NUM*
        public static readonly List<ExportRow> AllExportData =  // *VL:ALL-EXPORT-DATA*
            new List<ExportRow>();
        public static ObjectId? LastPoly;                       // *VL:LAST-POLY-ENAME*

        // Выбор стилей из диалога
        public static string DimChoice;                         // *VL:DIM-CHOICE* (стиль COORD)
        public static string MlineDimChoice;                    // второй элемент *VL:DIM-CHOICE*
        public static string PrivDimChoice;                     // *VL:PRIV-DIM-CHOICE*

        // Последние настройки диалога (порт *VL:SETTINGS*)
        public static readonly Dictionary<string, string> Settings =
            new Dictionary<string, string>();

        // «Мастер»-блок для быстрого копирования (в C# каждый блок создаётся
        // напрямую через API — переменные сохранены для совместимости сброса)
        public static ObjectId? CoordMasterBlock;               // *VL:COORD-MASTER-ENAME*
        public static Point3d? CoordMasterPt;                   // *VL:COORD-MASTER-PT*

        // Реакторы координатных блоков
        public static string CoordBlockName;                    // *VL:COORD-BLOCK-NAME*
        public static readonly HashSet<ObjectId> DirtyBlocks =  // *VL:COORD-DIRTY*
            new HashSet<ObjectId>();
        public static readonly HashSet<string> AttachedHandles =            // *VL:COORD-ATTACHED-HANDLES*
            new HashSet<string>();
        public static bool CommandReactorAttached;              // *VL:COORD-CMD-REACTOR*

        // Режим «размер на линии» (ПРИВЯЗКА) — порт *VL:DIM-ON-LINE*
        public static bool DimOnLine;

        // Константы
        public const double DynDistValue = 6.7;                 // *VL:DYN-DIST-VALUE*
        public const double MlineLenTol = 0.15;                 // *VL:MLINE-LEN-TOL*

        public static void ResetVertexNum()
        {
            LastVertexNum = null;
            AllExportData.Clear();
            LastPoly = null;
            PlacementIndex.Reset();
            CoordMasterBlock = null;
            CoordMasterPt = null;
        }

        public static string SettingsGet(string key, string def)
        {
            string v;
            return Settings.TryGetValue(key, out v) ? v : def;
        }

        public static void SettingsPut(string key, string val)
        {
            Settings[key] = val;
        }
    }

    /// <summary>Строка экспортной таблицы (№, X, Y).</summary>
    public class ExportRow
    {
        public int Index;
        public string X;
        public string Y;

        public ExportRow(int index, string x, string y)
        {
            Index = index;
            X = x;
            Y = y;
        }
    }
}
