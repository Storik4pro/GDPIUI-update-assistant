using System;
using System.Collections.Generic;
using System.Globalization;

namespace RollbackHelperFromCDPIUI.Services
{
    internal enum AppLanguage
    {
        Russian,
        English
    }

    internal sealed class LocalizationService
    {
        private readonly Dictionary<string, string> russian = CreateRussian();
        private readonly Dictionary<string, string> english = CreateEnglish();

        public LocalizationService()
        {
            Language = string.Equals(
                CultureInfo.CurrentUICulture.TwoLetterISOLanguageName,
                "ru",
                StringComparison.OrdinalIgnoreCase)
                ? AppLanguage.Russian
                : AppLanguage.English;
        }

        public AppLanguage Language { get; set; }

        public string Get(string key)
        {
            Dictionary<string, string> values = Language == AppLanguage.Russian
                ? russian
                : english;
            string value;
            return values.TryGetValue(key, out value) ? value : key;
        }

        public string Format(string key, params object[] arguments)
        {
            return string.Format(CultureInfo.CurrentCulture, Get(key), arguments);
        }

        private static Dictionary<string, string> CreateRussian()
        {
            return new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                { "WindowTitle", "Откат на GoodbyeDPI-UI" },
                { "Back", "Назад" },
                { "Next", "Далее" },
                { "Cancel", "Отмена" },
                { "Install", "Восстановить" },
                { "Finish", "Готово" },
                { "Browse", "Обзор…" },
                { "WelcomeTitle", "Восстановление GoodbyeDPI-UI" },
                { "WelcomeSubtitle", "Этот мастер поможет восстановить старую версию GoodbyeDPI-UI. Данные CDPIUI удалены не будут." },
                { "WelcomeText", "" },
                { "RestoreMode", "Способ восстановления" },
                { "RestoreModeMsi", "MSI-установщик" },
                { "RestoreModePortable", "Portable" },
                { "BackupLabel", "Резервная копия GoodbyeDPI-UI" },
                { "DestinationLabel", "Куда следует восстановить GoodbyeDPI-UI" },
                { "BackupDialog", "Выберите папку, содержащую резервную копию GoodbyeDPI-UI" },
                { "DestinationDialog", "Выберите папку установки GoodbyeDPI-UI" },
                { "BackupInvalid", "Выбранная папка не является полной резервной копией GoodbyeDPI-UI." },
                { "DestinationInvalid", "Укажите безопасную папку установки, не пересекающуюся с каталогом CDPIUI и директорией резервной копии." },
                { "MetadataLoading", "Получение данных последнего релиза GoodbyeDPI-UI…" },
                { "PlanPreparing", "Проверка параметров восстановления…" },
                { "ContractLoaded", "Параметры восстановления найдены в резервной копии. Подготавливаем подтверждение…" },
                { "ContractInvalid", "Файл параметров восстановления повреждён или небезопасен: {0}" },
                { "ContractSummary", "Параметры восстановления загружены." },
                { "ReadyTitle", "Готово к восстановлению" },
                { "ReadySubtitle", "Проверьте параметры и нажмите «Восстановить»." },
                { "ReleaseVersion", "Версия GoodbyeDPI-UI" },
                { "BackupDirectory", "Резервная копия" },
                { "InstallDirectory", "Папка установки" },
                { "PublishedHash", "Опубликованный SHA-256" },
                { "ReadyWarningMsi", "Эту операцию нельзя отменить." },
                { "ReadyWarningPortable", "Эту операцию нельзя отменить." },
                { "InstallingTitle", "Восстановление" },
                { "InstallingSubtitleMsi", "Подождите, пока мастер установит GoodbyeDPI-UI и восстановит настройки." },
                { "InstallingSubtitlePortable", "Подождите, пока мастер восстановит GoodbyeDPI-UI." },
                { "StageDownload", "Загрузка установщика…" },
                { "StageVerify", "Проверка подлинности…" },
                { "StageInstall", "Установка GoodbyeDPI-UI…" },
                { "StageStop", "Остановка WinDivert и процессов компонентов…" },
                { "StageRestore", "Восстановление настроек…" },
                { "StageCleanup", "Очистка временных файлов…" },
                { "StageCompleted", "Восстановление завершено." },
                { "CompletedTitle", "GoodbyeDPI-UI восстановлен" },
                { "CompletedSubtitle", "Установка и восстановление настроек завершены." },
                { "CompletedText", "GoodbyeDPI-UI восстановлен в:\r\n{0}\r\n\r\nВаши настройки были успешно перенесены." },
                { "FailedTitle", "Не удалось выполнить откат" },
                { "FailedSubtitle", "Нам не удалось восстановить ваши настройки. Повторите попытку. Если ошибка повторяется, обратитесь в поддержку." },
                { "OperationCancelled", "Операция отменена." },
                { "LogPath", "Журнал: {0}" },
                { "ConfirmClose", "Операция ещё выполняется. Отменить загрузку и закрыть мастер?" }
            };
        }

        private static Dictionary<string, string> CreateEnglish()
        {
            return new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                { "WindowTitle", "Roll back to GoodbyeDPI-UI" },
                { "Back", "Back" },
                { "Next", "Next" },
                { "Cancel", "Cancel" },
                { "Install", "Restore" },
                { "Finish", "Finish" },
                { "Browse", "Browse…" },
                { "WelcomeTitle", "Restore GoodbyeDPI-UI" },
                { "WelcomeSubtitle", "This wizard will restore the previous GoodbyeDPI-UI version. CDPIUI data will not be deleted." },
                { "WelcomeText", "" },
                { "RestoreMode", "Restore method" },
                { "RestoreModeMsi", "MSI installer" },
                { "RestoreModePortable", "Portable" },
                { "BackupLabel", "GoodbyeDPI-UI backup" },
                { "DestinationLabel", "Where should GoodbyeDPI-UI be restored?" },
                { "BackupDialog", "Select the folder containing the GoodbyeDPI-UI backup" },
                { "DestinationDialog", "Select the GoodbyeDPI-UI installation folder" },
                { "BackupInvalid", "The selected folder is not a complete GoodbyeDPI-UI backup." },
                { "DestinationInvalid", "Select a safe installation folder that does not overlap CDPIUI or backup directory." },
                { "MetadataLoading", "Getting the latest GoodbyeDPI-UI release…" },
                { "PlanPreparing", "Checking the restore settings…" },
                { "ContractLoaded", "Restore settings were found in the backup. Preparing confirmation…" },
                { "ContractInvalid", "The restore settings file is damaged or unsafe: {0}" },
                { "ContractSummary", "Restore settings have been loaded." },
                { "ReadyTitle", "Ready to restore" },
                { "ReadySubtitle", "Review the settings and click Restore." },
                { "ReleaseVersion", "GoodbyeDPI-UI version" },
                { "BackupDirectory", "Backup" },
                { "InstallDirectory", "Installation folder" },
                { "PublishedHash", "Published SHA-256" },
                { "ReadyWarningMsi", "This operation cannot be canceled." },
                { "ReadyWarningPortable", "This operation cannot be canceled." },
                { "InstallingTitle", "Restoring" },
                { "InstallingSubtitleMsi", "Please wait while the wizard installs GoodbyeDPI-UI and restores your settings." },
                { "InstallingSubtitlePortable", "Please wait while the wizard restores GoodbyeDPI-UI." },
                { "StageDownload", "Downloading installer…" },
                { "StageVerify", "Authenticity verification…" },
                { "StageInstall", "Installing GoodbyeDPI-UI…" },
                { "StageStop", "Stopping WinDivert and component processes…" },
                { "StageRestore", "Restoring settings…" },
                { "StageCleanup", "Removing temporary files…" },
                { "StageCompleted", "Restore completed." },
                { "CompletedTitle", "GoodbyeDPI-UI restored" },
                { "CompletedSubtitle", "Installation and settings restoration completed." },
                { "CompletedText", "GoodbyeDPI-UI was restored to:\r\n{0}\r\n\r\nYour settings were restored successfully." },
                { "FailedTitle", "Rollback failed" },
                { "FailedSubtitle", "We could not restore your settings. Try again. If the error persists, contact support." },
                { "OperationCancelled", "The operation was cancelled." },
                { "LogPath", "Log: {0}" },
                { "ConfirmClose", "An operation is still running. Cancel the download and close the wizard?" }
            };
        }
    }
}
