# DSPIIR

<img src="https://github.com/zaharPonimash/DSPIIR/blob/master/img/logo/IIR.png?raw=true" width=250 />

Программа для разработки цифровых фильтров и трактов преобразования частоты дискретизации (ПЧД). Версия 2.0.

Версия 1.0 (WinForms, AI Framework 2.2) синтезировала БИХ-фильтры ФНЧ и ФВЧ; она осталась в истории репозитория.
Версия 2.0 перенесена на AIFramework3 и разделена на MCP-сервер, где идут все расчеты, и тонкий клиент на Avalonia.
Добавлены синтез тракта ПЧД по методологии диссертации «Повышение эффективности преобразования частоты дискретизации
в цифровых системах связи с целочисленной арифметикой», арифметика Q16 и генерация кода для микроконтроллеров.

MCP-сервер синтеза, анализа и генерации кода фильтров и систем преобразования частоты дискретизации с
целочисленной арифметикой. Программное обеспечение диссертации «Повышение эффективности преобразования
частоты дискретизации в цифровых системах связи с целочисленной арифметикой», перенесенное на AIFramework3.

Все, что умеет система, оформлено инструментами MCP. Математика ЦОС (фильтры, передискретизация, Q16,
метрики) берется из AIFramework3 (AI.DSP.Multirate, AI.DSP.IIR), протокол MCP из AI.LLM. DSPIIR содержит
только оркестровку, описания инструментов и клиентов. Python-версия (`tools/srcsynth` в папке диссертации)
остается эталоном.

## Слои

| Проект | Что делает | Знает о |
|---|---|---|
| `src/DSPIIR.Core` | реализация инструментов поверх AIF: сборка схем, моделирование, БИХ | AI.DSP |
| `src/DSPIIR.Firmware` | генерация кода по профилям плат, адаптеры тулчейнов, сверка C с моделью | Core |
| `src/DSPIIR.Mcp` | сервер MCP (`dspiir-mcp`), stdio и HTTP | Core, Firmware, AI.LLM (мост MCP) |
| `src/DSPIIR.Desktop` | клиент на Avalonia: ввод ТЗ, вызовы MCP, показ ответа; расчетов нет | только протокол MCP |
| `tests/DSPIIR.Tests` | золотые тесты через вызовы MCP (сервер как отдельный процесс) | протокол MCP |
| `tests/DSPIIR.Desktop.Snapshots` | живой прогон клиента без экрана, кадры в `docs/live` | Desktop |

## Инструменты (этапы 1 и 2)

| Инструмент | Назначение |
|---|---|
| `dspiir_capabilities` | что готово, что запланировано, что не реализовано и почему |
| `resampler_design` | стандартная полифазная схема, ИГФ + корректор + Фэрроу, своя цепочка: звенья, задержка, операции |
| `resampler_simulate` | моделирование в double и Q16: ОСШ относительно стандартной схемы и идеального сигнала, D_N, операции |
| `moving_source_simulate` | компенсация движения источника (п. 3.3) |
| `iir_order` | минимальный порядок по ТЗ для пяти типов |
| `iir_design` | БИХ по ТЗ или по порядку: SOS, b/a, нули и полюсы, устойчивость, проверка ТЗ |
| `biquad_design` | биквад по формулам RBJ |
| `filter_analyze` | АЧХ, ФЧХ, ГВЗ, нули и полюсы, устойчивость, импульсная и переходная характеристики, проверка ТЗ |
| `filter_quantize` | квантование коэффициентов и арифметика Q16: коэффициенты в целых, полюсы, отклонение АЧХ, ТЗ после квантования, ОСШ выхода |
| `signal_simulate` | тоны, сигналы Ш и У, шум, WAV через фильтр или систему передискретизации; спектры по Уэлчу, запись WAV |

| `board_list` | профили плат (`boards/*.json`) и найденные утилиты сборки и прошивки |
| `firmware_estimate` | операции, такты по откалиброванным весам, загрузка ядра, предельная частота отсчетов, ОЗУ и флеш |
| `firmware_generate` | код C (Pico SDK, Arduino, ESP-IDF, переносимый) и MicroPython; для схем передискретизации побайтно как Python-версия; C для БИХ |
| `firmware_build` | сборка: arduino-cli (RP2040, ATmega), MSVC, проверка MicroPython; без тулчейна подсказка, что поставить |
| `firmware_verify_host` | побитная сверка кода C с моделью DSPIIR на компьютере, первая расходящаяся выборка |
| `coefficients_export` | коэффициенты в JSON, CSV, заголовке C, Python |
| `board_detect` | подключенные порты с VID:PID, диск загрузчика RP2040, разрешенные порты |
| `board_run` | запуск на плате: сборка, запись (порт или UF2), такты на отсчет на плате против модели, побитная проверка выхода по контрольной сумме |

Схему для кода можно задать структурой методологии (ПФ, Ф, ПФM+Ф, ИГФ+К+Ф, ИГФ+К+ПФ, ПФ+ПФ), схемой этапа 1,
своей цепочкой, БИХ-фильтром или файлом design.json Python-версии.

Платы задаются файлами `boards/<id>.json` (частота, ядро, FPU, DSP-инструкции, MAC, разрядность, ОЗУ и флеш, языки,
FQBN arduino-cli, веса модели тактов). Пути к утилитам и разрешенные порты — в `settings.json`.

Пока не реализовано (нет в AIF): анализ фильтра, заданного b/a, и КИХ; АЧХ многоскоростной цепочки;
арифметика Q15, Q31, float32; предельные циклы и переполнение. Инструменты отвечают «не реализовано: …».

Частоты везде в герцах. Ошибка ТЗ возвращается текстом, например «ФНЧ: граница пропускания 55 Гц должна
быть ниже границы задерживания 45 Гц.»

## Сборка

Нужны .NET SDK 9 или новее и AIFramework3 в соседней папке `..\AIF3-srcsynth` (worktree репозитория
AIFramework3Open на зафиксированном коммите `17002f4`):

```powershell
git -C ..\AIFramework3Open worktree add --detach ..\AIF3-srcsynth 17002f4
```

```powershell
dotnet build DSPIIR.slnx -c Release
```

```powershell
dotnet test tests\DSPIIR.Tests -c Release
```

Другое расположение AIF задается свойством `AifRoot`: `dotnet build -p:AifRoot=D:\path\to\AIF\`.

Эталоны тестов выгружают `tools/export_golden.py` (compare.json и motion.json диссертации, scipy.signal) и
`tools/export_codegen_golden.py` (схемы и файлы генератора Python-версии srcsynth):

```powershell
py tools\export_golden.py C:\Users\ZZZ\Desktop\Дисертация
```

```powershell
py tools\export_codegen_golden.py C:\Users\ZZZ\Desktop\Дисертация
```

Тесты сборки и сверки C используют arduino-cli и MSVC из `settings.json`; если их нет, тест сборки принимает
подсказку инструмента вместо сборки. Тесты `Board_*` запускают код на Raspberry Pi Pico (порт COM8 или диск загрузчика);
без платы они проверяют сборку программы замера и понятный ответ. Инструменты работают только с портами из
`allowedPorts` в `settings.json`.

## Подключение к клиентам MCP

Claude Desktop (`claude_desktop_config.json`):

```json
{
  "mcpServers": {
    "dspiir": {
      "command": "dotnet",
      "args": ["C:\\Users\\ZZZ\\Documents\\GitHub\\GA\\DSPIIR\\src\\DSPIIR.Mcp\\bin\\Release\\net9.0\\dspiir-mcp.dll"]
    }
  }
}
```

Claude Code (файл `.mcp.json` в корне проекта или `claude mcp add`):

```json
{
  "mcpServers": {
    "dspiir": {
      "type": "stdio",
      "command": "dotnet",
      "args": ["C:\\Users\\ZZZ\\Documents\\GitHub\\GA\\DSPIIR\\src\\DSPIIR.Mcp\\bin\\Release\\net9.0\\dspiir-mcp.dll"]
    }
  }
}
```

HTTP для любого клиента MCP (конечная точка `/mcp`):

```powershell
dotnet src\DSPIIR.Mcp\bin\Release\net9.0\dspiir-mcp.dll --http http://127.0.0.1:5310
```

## Клиент на Avalonia

```powershell
dotnet run --project src\DSPIIR.Desktop -c Release
```

Клиент сам запускает сервер (`dspiir-mcp.dll` той же конфигурации или путь из переменной
`DSPIIR_MCP_DLL`) и показывает журнал вызовов MCP. Прогон без экрана с сохранением кадров:

```powershell
dotnet run --project tests\DSPIIR.Desktop.Snapshots -c Release
```
