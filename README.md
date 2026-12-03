# MyDayPlugin / Мой день

Independent AppShelf plugin for today's reminders. C# / WPF / .NET Framework 4.8. AppShelf remains the sole owner of reminder data; communication uses API v1 over redirected process streams.

0.1.5 Stable: unified reminder time picker (hours/minutes, paste HH:mm, arrows, mouse wheel, fixed and relative presets);  AppShelf-style task cards, optional bottom-panel indicator, skipped tasks and dark date/calendar editor. Use AppShelf 2.28.0-beta.4 or a compatible newer host for skip/restore. Older compatible hosts (2.28.0-beta.1 through beta.3) do not expose skip controls. Install the package once; subsequent versions are offered by the AppShelf update center.

Сборка: Windows PowerShell 5.1, `./Build.ps1`. Пакет устанавливается через менеджер плагинов AppShelf.

0.1.0 — окно текущего дня, синхронизация, создание, редактирование, выполнение, восстановление, перенос. 0.1.1 — новый интерфейс и компактный индикатор. Следующий функциональный релиз — статистика, календарь активности и регулярные дела; затем автооткрытие и расширенные виджеты. Номера будущих выпусков уточняются. Массовые действия и дополнительные варианты сортировки отложены; сохраняется текущий порядок по времени.


0.1.2 Preview: skipped tasks and restoration, separate collapsed Skipped section, remaining count excludes skipped tasks, and dark date entry/calendar. Skip commands require a compatible host advertising supportsSkip; on older hosts the controls are hidden. Full-day skip is available in the task context menu for recurring series only when other unfinished occurrences remain today.

0.1.3 Preview: hide redundant skip-day option and label it Skip for rest of today when relevant.

0.1.5 is the first stable release, with the same functionality as accepted 0.1.4 Preview. Stable CI checks compatibility with AppShelf 2.29.0.
