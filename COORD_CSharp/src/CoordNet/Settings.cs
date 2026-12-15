using System;
using System.Collections.Generic;
using System.Windows.Forms;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.EditorInput;

namespace CoordNet
{
    /// <summary>Настройки команды COORD (порт assoc-списка из vl:settings-dialog).</summary>
    public class CoordSettings
    {
        public string NumberMode = "Да";
        public string DimMode = "Да";
        public string MlinePrefix = "L=";
        public string OutputMode = "Мультивыноска";
        public string NumChoice = "Авто";
        public string StartNum = "1";
        public string ContinueMode = "Продолжить";
        public string DimStyle = "Standard";
        public string MlineDimStyle = "Standard";
        public string DoExport = "0";
        public string ExportFmt = "Excel";
        public string OnlyExport = "0";

        public bool OnlyExportOn { get { return OnlyExport == "1"; } }
        public bool ExportOn { get { return DoExport == "1"; } }
    }

    /// <summary>
    /// Диалог настроек COORD (порт DCL-диалога vl:settings-dialog и
    /// быстрого запуска vl:settings-quick). Одно окно вместо серии getkword;
    /// последние значения запоминаются в Globals.Settings.
    /// </summary>
    public static class SettingsManager
    {
        private static CoordSettings LoadDefaults(bool priv, string defDim, string defMline)
        {
            var s = new CoordSettings
            {
                NumberMode = Globals.SettingsGet("number-mode", priv ? "Нет" : "Да"),
                DimMode = Globals.SettingsGet("dim-mode", "Да"),
                MlinePrefix = Globals.SettingsGet("mline-prefix", "L="),
                OutputMode = Globals.SettingsGet("output-mode", "Мультивыноска"),
                NumChoice = Globals.SettingsGet("num-choice", "Авто"),
                StartNum = Globals.SettingsGet("start-num", "1"),
                ContinueMode = Globals.SettingsGet("continue-mode", "Продолжить"),
                DoExport = Globals.SettingsGet("do-export", "0"),
                ExportFmt = Globals.SettingsGet("export-fmt", "Excel"),
                OnlyExport = Globals.SettingsGet("only-export", "0")
            };
            if (priv)
            {
                s.NumberMode = "Нет";
                s.DimMode = "Да";
            }
            if (priv && !string.IsNullOrEmpty(Globals.PrivDimChoice))
                s.DimStyle = Globals.PrivDimChoice;
            else if (!priv && !string.IsNullOrEmpty(Globals.DimChoice))
            {
                s.DimStyle = Globals.DimChoice;
                if (!string.IsNullOrEmpty(Globals.MlineDimChoice))
                    s.MlineDimStyle = Globals.MlineDimChoice;
            }
            else
            {
                s.DimStyle = Globals.SettingsGet("dim-style", defDim);
                s.MlineDimStyle = Globals.SettingsGet("mline-dim-style", defMline);
            }
            return s;
        }

        private static void Save(CoordSettings s, bool priv)
        {
            Globals.SettingsPut("number-mode", s.NumberMode);
            Globals.SettingsPut("dim-mode", s.DimMode);
            Globals.SettingsPut("mline-prefix", s.MlinePrefix);
            Globals.SettingsPut("output-mode", s.OutputMode);
            Globals.SettingsPut("num-choice", s.NumChoice);
            Globals.SettingsPut("start-num", s.StartNum);
            Globals.SettingsPut("continue-mode", s.ContinueMode);
            Globals.SettingsPut("dim-style", s.DimStyle);
            Globals.SettingsPut("mline-dim-style", s.MlineDimStyle);
            Globals.SettingsPut("do-export", s.DoExport);
            Globals.SettingsPut("export-fmt", s.ExportFmt);
            Globals.SettingsPut("only-export", s.OnlyExport);
            Globals.SettingsPut("priv-mode", priv ? "1" : "0");

            if (priv)
                Globals.PrivDimChoice = s.DimStyle;
            else
            {
                Globals.DimChoice = s.DimStyle;
                Globals.MlineDimChoice = s.MlineDimStyle;
            }
        }

        /// <summary>
        /// Полный диалог настроек (WinForms). Порт vl:settings-dialog.
        /// Возвращает null при отмене.
        /// </summary>
        public static CoordSettings ShowDialog(bool priv, List<string> dimStyleNames,
            string defDim, string defMline)
        {
            if (dimStyleNames == null || dimStyleNames.Count == 0)
                dimStyleNames = new List<string> { "Standard" };

            var s = LoadDefaults(priv, defDim, defMline);
            var hasContinue = Globals.LastVertexNum.HasValue && Globals.LastVertexNum.Value > 0;
            var contLabel = hasContinue
                ? "Продолжить с №" + (Globals.LastVertexNum.Value + 1) + " / Заново"
                : "";

            CoordSettings result = null;
            using (var form = new Form())
            {
                form.Text = priv ? "ПРИВЯЗКА — настройки" : "COORD — настройки";
                form.FormBorderStyle = FormBorderStyle.FixedDialog;
                form.StartPosition = FormStartPosition.CenterScreen;
                form.MinimizeBox = false;
                form.MaximizeBox = false;
                form.Width = 460;

                var layout = new TableLayoutPanel
                {
                    Dock = DockStyle.Fill,
                    ColumnCount = 2,
                    AutoSize = true,
                    Padding = new Padding(10)
                };
                layout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 260));
                layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));

                var chkOnlyExport = AddToggle(layout, "Только экспорт (без простановки номеров и размеров)",
                    s.OnlyExport == "1", span: true);
                CheckBox chkNum = null, chkDim = null;
                if (!priv)
                {
                    chkNum = AddToggle(layout, "Проставлять номера вершин", s.NumberMode == "Да");
                    chkDim = AddToggle(layout, "Проставлять размеры сторон", s.DimMode == "Да");
                }
                else
                {
                    AddLabel(layout, "Режим привязки: координаты + размеры (без номеров)");
                }

                var cmbOut = AddCombo(layout, "Способ вывода координат:",
                    new[] { "Мультивыноска", "Блок" }, s.OutputMode);
                ComboBox cmbPref = null, cmbNumCh = null, cmbCont = null;
                TextBox txtStart = null;
                if (!priv)
                {
                    cmbPref = AddCombo(layout, "Префикс длины М-линий:", new[] { "L=", "L-" }, s.MlinePrefix);
                    cmbNumCh = AddCombo(layout, "Нумерация вершин:",
                        new[] { "Авто", "Начальный номер точки" }, s.NumChoice);
                    txtStart = AddText(layout, "Начальный номер:", s.StartNum);
                    if (hasContinue)
                        cmbCont = AddCombo(layout, contLabel + ":", new[] { "Продолжить", "Заново" },
                            s.ContinueMode);
                }

                var cmbDs1 = AddCombo(layout, "Стиль размеров сторон:", dimStyleNames.ToArray(), s.DimStyle);
                ComboBox cmbDs2 = null;
                if (!priv)
                    cmbDs2 = AddCombo(layout, "Стиль размеров М-линий:", dimStyleNames.ToArray(), s.MlineDimStyle);

                var chkExport = AddToggle(layout, "Экспортировать таблицу координат", s.ExportOn);
                var cmbFmt = AddCombo(layout, "Формат экспорта:",
                    new[] { "Excel", "Word", "Оба" }, s.ExportFmt);

                var buttons = new FlowLayoutPanel
                {
                    FlowDirection = FlowDirection.RightToLeft,
                    Dock = DockStyle.Bottom,
                    AutoSize = true
                };
                var btnOk = new Button { Text = "OK", DialogResult = DialogResult.OK, Width = 90 };
                var btnCancel = new Button { Text = "Отмена", DialogResult = DialogResult.Cancel, Width = 90 };
                buttons.Controls.Add(btnOk);
                buttons.Controls.Add(btnCancel);
                form.Controls.Add(layout);
                form.Controls.Add(buttons);
                form.AcceptButton = btnOk;
                form.CancelButton = btnCancel;
                form.AutoSize = true;

                if (form.ShowDialog() == DialogResult.OK)
                {
                    if (!priv)
                    {
                        s.NumberMode = chkNum.Checked ? "Да" : "Нет";
                        s.DimMode = chkDim.Checked ? "Да" : "Нет";
                        s.MlinePrefix = (string)cmbPref.SelectedItem;
                        s.NumChoice = (string)cmbNumCh.SelectedItem;
                        s.StartNum = txtStart.Text;
                        s.ContinueMode = cmbCont != null ? (string)cmbCont.SelectedItem : "Продолжить";
                    }
                    else
                    {
                        s.NumberMode = "Нет";
                        s.DimMode = "Да";
                        s.MlinePrefix = "L=";
                        s.NumChoice = "Авто";
                        s.StartNum = "1";
                        s.ContinueMode = "Продолжить";
                    }
                    s.OutputMode = (string)cmbOut.SelectedItem;
                    s.DimStyle = (string)cmbDs1.SelectedItem;
                    s.MlineDimStyle = !priv ? (string)cmbDs2.SelectedItem : s.DimStyle;
                    s.OnlyExport = chkOnlyExport.Checked ? "1" : "0";
                    s.DoExport = chkExport.Checked ? "1" : "0";
                    s.ExportFmt = (string)cmbFmt.SelectedItem;
                    Save(s, priv);
                    result = s;
                }
            }
            return result;
        }

        /// <summary>
        /// Быстрый запуск: сводка настроек одной строкой, Enter — запустить,
        /// «Настройки» — диалог. Диалог сам открывается при первом запуске
        /// в сессии и при смене режима (COORD ↔ ПРИВЯЗКА).
        /// Порт vl:settings-quick. Возвращает null при отмене.
        /// </summary>
        public static CoordSettings QuickSettings(Document doc, bool priv,
            List<string> dimStyleNames, string textStyle, string defDim, string defMline)
        {
            var noSettings = Globals.Settings.Count == 0 ||
                             Globals.SettingsGet("priv-mode", "0") != (priv ? "1" : "0");
            if (noSettings)
                return ShowDialog(priv, dimStyleNames, defDim, defMline);

            var s = LoadDefaults(priv, defDim, defMline);

            var modeStr = priv ? "Привязка"
                : (s.OnlyExportOn ? "Только экспорт" : "Координаты");

            string numStr;
            if (s.NumberMode == "Нет" || s.OnlyExportOn)
                numStr = "нет";
            else if (s.NumChoice == "Начальный номер точки")
                numStr = "с №" + Math.Max(1, ParseInt(s.StartNum, 1));
            else if (Globals.LastVertexNum.HasValue && Globals.LastVertexNum.Value > 0 &&
                     s.ContinueMode == "Продолжить")
                numStr = "с №" + (Globals.LastVertexNum.Value + 1);
            else
                numStr = "с №1";

            var line = "Режим: " + modeStr +
                       " | Стиль: " + textStyle +
                       " | Вывод: " + (s.OutputMode == "Блок" ? "блок" : "мультивыноска") +
                       " | Нумерация: " + numStr;
            if (s.DimMode == "Нет")
                line += " | Размеры: нет";
            if (s.ExportOn && !s.OnlyExportOn)
                line += " | Экспорт: " + s.ExportFmt;

            var ed = doc.Editor;
            ed.WriteMessage("\n  " + line);

            var pko = new PromptKeywordOptions("\n  Enter — запустить, [Настройки]: ")
            {
                AllowNone = true,
                AllowArbitraryInput = false
            };
            pko.Keywords.Add("Настройки", "Настройки", "Настройки");
            var res = ed.GetKeywords(pko);

            if (res.Status == PromptStatus.Keyword && res.StringResult == "Настройки")
                return ShowDialog(priv, dimStyleNames, defDim, defMline);
            if (res.Status != PromptStatus.OK && res.Status != PromptStatus.None)
                return null; // отмена (Esc)
            return s;
        }

        // --- элементы диалога ---

        private static int ParseInt(string s, int def)
        {
            int v;
            return int.TryParse(s, out v) ? v : def;
        }

        private static CheckBox AddToggle(TableLayoutPanel layout, string label,
            bool isChecked, bool span = false)
        {
            var chk = new CheckBox { Text = label, Checked = isChecked, AutoSize = true };
            if (span)
                layout.SetColumnSpan(chk, 2);
            layout.Controls.Add(chk);
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            return chk;
        }

        private static void AddLabel(TableLayoutPanel layout, string text)
        {
            var lbl = new Label { Text = text, AutoSize = true };
            layout.SetColumnSpan(lbl, 2);
            layout.Controls.Add(lbl);
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        }

        private static ComboBox AddCombo(TableLayoutPanel layout, string label,
            string[] items, string selected)
        {
            var lbl = new Label { Text = label, AutoSize = true, Anchor = AnchorStyles.Left };
            var cmb = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 200 };
            cmb.Items.AddRange(items);
            var idx = Array.IndexOf(items, selected);
            cmb.SelectedIndex = idx >= 0 ? idx : 0;
            layout.Controls.Add(lbl);
            layout.Controls.Add(cmb);
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            return cmb;
        }

        private static TextBox AddText(TableLayoutPanel layout, string label, string value)
        {
            var lbl = new Label { Text = label, AutoSize = true, Anchor = AnchorStyles.Left };
            var txt = new TextBox { Text = value, Width = 80 };
            layout.Controls.Add(lbl);
            layout.Controls.Add(txt);
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            return txt;
        }
    }
}
