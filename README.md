# MyDayPlugin / Мой день

Independent AppShelf plugin for today's reminders and completion history. C# / WPF / .NET Framework 4.8. AppShelf remains the sole owner of reminder data; communication uses API v1 over redirected process streams.

0.1.5 Stable: unified reminder time picker (hours/minutes, paste HH:mm, arrows, mouse wheel, fixed and relative presets);  AppShelf-style task cards, optional bottom-panel indicator, skipped tasks and dark date/calendar editor. Use AppShelf 2.28.0-beta.4 or a compatible newer host for skip/restore. Older compatible hosts (2.28.0-beta.1 through beta.3) do not expose skip controls. Install the package once; subsequent versions are offered by the AppShelf update center.

Сборка: Windows PowerShell 5.1, `./Build.ps1`. Пакет устанавливается через менеджер плагинов AppShelf.

0.1.0 — окно текущего дня, синхронизация, создание, редактирование, выполнение, восстановление, перенос. 0.1.1 — новый интерфейс и компактный индикатор. 0.2.0 — статистика, календарь активности и регулярные дела; затем автооткрытие и расширенные виджеты. Номер последующего выпуска уточняется. Массовые действия и дополнительные варианты сортировки отложены; сохраняется текущий порядок по времени.


0.1.2 Preview: skipped tasks and restoration, separate collapsed Skipped section, remaining count excludes skipped tasks, and dark date entry/calendar. Skip commands require a compatible host advertising supportsSkip; on older hosts the controls are hidden. Full-day skip is available in the task context menu for recurring series only when other unfinished occurrences remain today.

0.1.3 Preview: hide redundant skip-day option and label it Skip for rest of today when relevant.

0.1.5 is the first stable release, with the same functionality as accepted 0.1.4 Preview. Stable CI checks compatibility with AppShelf 2.29.0.

## 0.2.0 Preview

Requires AppShelf **2.30.0-beta.1 or newer** with the `reminders.history` capability. AppShelf 2.30.0-beta.2 is the recommended current host. Enable preview updates and approve the new history-read permission when prompted. Stable users on older hosts should remain on MyDay 0.1.5.

- Statistics: last seven days, calendar month, three months or year, daily graph and completion totals.
- Yearly activity calendar with day details, recurring-task progress grouped by series ID, explicit incomplete-history indicators.
- Saved period, section expansion and window size; optional backup of `myday-ui.json` only. The reminder database remains in AppShelf.
- Existing Today task operations remain available. Automated Windows/WPF and SQLite integration regression passed; manual desktop acceptance is pending.

### Русский

Для 0.2.0 Preview необходимо ядро **AppShelf 2.30.0-beta.1 или новее** (рекомендуется 2.30.0-beta.2), включённая проверка предварительных версий и разрешение чтения истории напоминаний. Стабильный выпуск MyDay остаётся 0.1.5.

Статистика за неделю, месяц, три месяца и год; годовой календарь активности, детализация дня, регулярные дела, сохранение выбранного периода, раскрытия разделов и размеров окна. История хранится только в ядре. Автоматическая регрессия пройдена; ручная визуальная приёмка ещё требуется.

## 0.2.1 Preview

Redesigned Today/Statistics tabs, compact segmented period selector and icon-based date navigation and refresh. Existing reminder and statistics logic is unchanged. The new toolbar has automated selection and minimum-width regression coverage. Visual acceptance on a real desktop is pending.

Обновлены вкладки «Сегодня / Статистика», переключатель периодов и компактная панель навигации с иконкой обновления. Логика напоминаний и статистики не изменена. Требования к ядру прежние.


## 0.2.2 Preview

Optional daily automatic opening in plugin settings: disabled by default, local time, optional catch-up after missed time, at most once a day, manual opening suppresses the automatic opening. Requires the host and a complete current-day snapshot; does not wake the PC or launch AppShelf. Desktop acceptance pending.

Опциональное автооткрытие «Моего дня» в настройках плагина. По умолчанию отключено; локальное время, опциональное открытие после пропуска, не более одного раза в сутки. Ручное открытие отменяет автоматическое. Требуется запущенное ядро и актуальный снимок дня. Ручная приёмка ещё не выполнена.


## 0.2.4 Preview

Hardening for real-laptop wake scenarios: `ping` is answered on the protocol thread and no longer waits for the WPF dispatcher while the automatic window is opening or the UI is busy. Business commands keep their existing dispatcher ordering; reminder delivery and the automatic-opening policy are unchanged. Intended for AppShelf 2.33.2-beta.1 or newer, which also detects actual wake independently of a timely `PowerModeChanged(Resume)`.

### Требуется

AppShelf **2.33.2-beta.1 или новее**. Обновление рекомендуется через центр обновлений AppShelf; резервная копия профиля — перед установкой.

## 0.2.3 Stable candidate

Includes statistics, redesigned navigation and optional daily automatic opening from 0.2.2 Preview. Intended for AppShelf 2.30.0 stable; widgets are deferred. Stable publication requires separate approval.

Включает статистику, обновлённую навигацию и опциональное ежедневное автооткрытие из 0.2.2 Preview. Целевое ядро — AppShelf 2.30.0 Stable. Виджеты отложены.
