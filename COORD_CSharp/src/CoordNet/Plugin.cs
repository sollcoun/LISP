using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.Runtime;

namespace CoordNet
{
    /// <summary>
    /// Точка входа плагина: при загрузке распаковывает шаблон и печатает
    /// список команд. Команды зарегистрированы в CoordNet.Commands
    /// (атрибуты CommandMethod).
    /// </summary>
    public class Plugin : IExtensionApplication
    {
        public void Initialize()
        {
            Template.EnsureExtracted();
            var ed = Application.DocumentManager.MdiActiveDocument?.Editor;
            ed?.WriteMessage("\nCoordNet загружен (порт COORD.lsp). " +
                             "Команды: COORD / CCL / КООРД, PRV / PRIVYAZKA / ПРИВЯЗКА, " +
                             "CCV / ВЕРШИНЫ, REFRESHCOORDBLOCKS, RESETVERTEXNUM, CHECKSTYLE, LABELINFO.");
        }

        public void Terminate()
        {
            // реакторы не требуют явного освобождения: объекты умирают вместе с документом
        }
    }
}
