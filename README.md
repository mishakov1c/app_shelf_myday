# MyDayPlugin / Мой день

Independent AppShelf plugin for today's reminders. C# / WPF / .NET Framework 4.8. AppShelf remains the sole owner of reminder data; communication uses API v1 over redirected process streams.

Development target: 0.1.0. Not released. Requires a host supporting reminders.read and reminders.write (currently feature/myday-reminder-core). Stable AppShelf 2.27.1 does not yet support this contract.

Сборка: Windows PowerShell 5.1, `./Build.ps1`. Пакет устанавливается через менеджер плагинов AppShelf.

0.1.0 — окно текущего дня, синхронизация, создание, редактирование, выполнение, восстановление, перенос. 0.2.0 — сортировка, массовые действия, виджеты. 0.3.0 — автооткрытие.
