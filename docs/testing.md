# Фоновая проверка игры

Главное меню без создания мира:

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File tools/background-playtest.ps1 -MenuScenario -CaptureAfterSeconds 2
```

Скрипт сохраняет `frame.bmp` и проверяет, что `world.db` не появился. Прямой игровой сценарий продолжает открываться через `--world`.

На Windows запусти из корня репозитория:

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File tools/background-playtest.ps1 -RunCombatTests
```

Скрипт собирает клиент, запускает его с невидимым окном OpenGL, ждёт полной загрузки чанков, сохраняет `frame.bmp` из видеобуфера и завершает игру. Он не переводит фокус, не двигает системную мышь и не посылает клавиши. Мир `world.db`, пустая папка модов и логи находятся в новом каталоге `%TEMP%\sandbox-background-*`; пользовательские миры и моды не затрагиваются. Путь к каталогу выводится в результате. Для собственного каталога укажи `-OutputDirectory ПУТЬ`; он должен быть пустым. `-NoBuild` пропускает сборку, `-Configuration Release` выбирает Release, `-CaptureAfterSeconds` задаёт минимальную задержку до кадра.

`-SpawnX` и `-SpawnZ` задают столбец появления нового временного мира. `-FlightScenario` в творческом режиме поднимает игрока 10 секунд и 25 секунд летит вперёд через обычную физику, затем сохраняет кадр. Это позволяет сравнить тик и кадр при одинаковых сиде, точке появления и длительности полёта без системного ввода:

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File tools/background-playtest.ps1 -FlightScenario -Seed 43 -SpawnX 128 -SpawnZ 0 -CaptureAfterSeconds 10
```

`-RunCombatTests` до запуска клиента выполняет серверные тесты `CombatTests` и `MobModEventsTests` и сохраняет их вывод в `combat-tests.log`. Среди них — убийство зомби с полным здоровьем четырьмя ударами медного меча. Эти тесты проверяют серверную игровую логику без графического окна; обычный `frame.bmp` проверяет загрузку мира и отрисовку без захвата рабочего стола.

`-CombatScenario` запускает боевой сценарий в настоящем скрытом клиенте. Он ставит зомби яйцом, получает медный меч через творческую палитру, переключается в выживание, наводится на моба и бьёт через `AttackEntity`. После сообщения `EntityDied` сохраняет кадр анимации смерти и добычи. Мир сценария всегда новый; режим должен быть `creative` при старте. Запуск:

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File tools/background-playtest.ps1 -CombatScenario
```

Для цельного прогона этапа 9 используй `-Stage9Scenario`. В одном новом мире сценарий днём ставит и убивает овцу, подтверждает выпавшую шерсть, переводит время в ночь, ставит факел и затем убивает зомби медным мечом. Результат — `day.bmp`, `night.bmp`, `frame.bmp` и `stdout.log` в каталоге прогона. Сценарий использует яйца призыва для ближнего боя; естественное появление по свету проверяется отдельно.

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File tools/background-playtest.ps1 -Stage9Scenario
```
