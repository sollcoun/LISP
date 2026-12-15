# CoordNet — порт COORD.lsp на C#

Плагин AutoCAD (.NET) — перенос функционала `COORD.lsp` на C# для
**AutoCAD 2021–2023** (.NET Framework 4.8, x64).

## Структура

```
COORD_CSharp/
├── COORD_CSharp.sln
├── README.md
└── src/CoordNet/
    ├── CoordNet.csproj        — SDK-проект, net48, ссылки на acmgd/acdbmgd/accoremgd
    ├── Plugin.cs              — IExtensionApplication (сообщение при загрузке)
    ├── Commands (CoordCommand.cs) — атрибуты CommandMethod всех команд
    ├── CoordCommand.cs        — главная логика COORD/ПРИВЯЗКА + ВЕРШИНЫ
    ├── Globals.cs             — глобальное состояние сеанса (порт *VL:*)
    ├── Formatting.cs          — vl:fmt-length / vl:fmt-coord
    ├── Template.cs            — распаковка шаблона DWG, стили шаблона
    ├── TemplateData.cs        — сгенерирован из *VL:TEMPLATE-B64* COORD.lsp
    ├── Styles.cs              — импорт стилей/блока из шаблона (-INSERT)
    ├── PolyGeometry.cs        — вершины, bulge, замкнутость, углы
    ├── Placement.cs           — сетка размещения подписей (порт vl:grid-*)
    ├── EntityBuilders.cs      — MLeader/MText/блоки/слои/пометки углов
    ├── Dims.cs                — размеры сторон + размеры М-линий
    ├── Exporters.cs           — CSV (Excel) и RTF (Word)
    ├── Settings.cs            — хранилище настроек + WinForms-диалог
    ├── Picking.cs             — выбор полилиний, «подобные на слое»
    └── SupportCommands.cs     — сопровождение блоков, сервисные команды
```

## Сборка

Нужен установленный AutoCAD 2021/2022/2023.

```bat
dotnet build COORD_CSharp.sln -c Release ^
  -p:AcadDir="C:\Program Files\Autodesk\AutoCAD 2023"
```

Свойство `AcadDir` — путь к папке AutoCAD, откуда берутся `acmgd.dll`,
`acdbmgd.dll`, `accoremgd.dll` (CopyLocal выключен). По умолчанию —
`C:\Program Files\Autodesk\AutoCAD 2023`.

Полученный `src\CoordNet\bin\Release\net48\CoordNet.dll` загрузить командой
`NETLOAD`.

## Команды (полный паритет с COORD.lsp)

| Команда | Алиасы | Назначение |
|---|---|---|
| `COORD` | `CCL`, `КООРД`, `КОО` | координатные выноски/блоки + номера + размеры + экспорт |
| `PRIVYAZKA` | `PRV`, `ПРИВЯЗКА`, `ПРИВ` | привязка: размер на линии, слой/цвет по полилинии, без номеров |
| `CCV` | `ВЕРШИНЫ`, `ВЕР` | номера вершин + экспорт CSV/RTF |
| `REFRESHCOORDBLOCKS` | — | пересоздать сопровождение координатных блоков (после открытия DWG) |
| `RESETVERTEXNUM` | — | сброс счётчика нумерации |
| `CHECKSTYLE` | — | проверить/импортировать стили из шаблона |
| `LABELINFO` | — | диагностика выбранного размера |

Русские имена команд зарегистрированы как локализованные (`КООРД`, `ПРИВЯЗКА`,
`ВЕРШИНЫ`); глобальные имена — латиницей.

## Отличия от LISP-версии (сознательные)

- **Импорт стилей из шаблона** — той же командой `-INSERT` (как в LSP), блок
  координат вставляется напрямую через API (`BlockReference` + `AttributeReference`)
  вместо COPY «мастера».
- **Реакторы**: LISP-объектные реакторы не портируемы напрямую; вместо них —
  кэш точек вставки, сверяемый после каждой команды (`CommandEnded`).
  Поведение то же: блок переехал — атрибуты X/Y пересчитаны.
- **DIMTEDIT**: вместо вызова команды текст размера позиционируется через
  `Dimension.TextPosition` + `Update()`.
- **Маска текста**: для MTEXT — `BackgroundFill`/`BackgroundColor` (цвет 254);
  масштаб маски 1.05 (DXF 45) и маска размеров (`TextFill`) в managed API
  недоступны — используется масштаб по умолчанию.
- Файл сохраняется в системной ANSI-кодировке (как `(open ... "w")` в LISP).

## Примечание о кодировке

Исходники в UTF-8; при сборке .NET компилятор читает их корректно независимо
от кодовой платы — проблема UTF-8-vs-ANSI из COORD.lsp здесь отсутствует.
