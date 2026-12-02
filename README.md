# MyDayPlugin / Мой день

Independent AppShelf plugin for today's reminders. C# / WPF / .NET Framework 4.8. AppShelf remains the sole owner of reminder data; communication uses API v1 over redirected process streams.

Preview 0.1.1: redesigned AppShelf-style task cards, editors and optional bottom-panel indicator. Requires AppShelf 2.28.0-beta.1 or a compatible host. Install the package once; subsequent versions are offered by the AppShelf update center.

Сборка: Windows PowerShell 5.1, `./Build.ps1`. Пакет устанавливается через менеджер плагинов AppShelf.

0.1.0 — окно текущего дня, синхронизация, создание, редактирование, выполнение, восстановление, перенос. 0.1.1 — новый интерфейс и компактный индикатор. 0.2.0 — сортировка, массовые действия, расширенные виджеты. 0.3.0 — автооткрытие.


0.1.2 Preview: skipped tasks and restoration, separate collapsed Skipped section, remaining count excludes skipped tasks, and dark date entry/calendar. Skip commands require a compatible host advertising supportsSkip; on older hosts the controls are hidden. Full-day skip is available in the task context menu for recurring series.
