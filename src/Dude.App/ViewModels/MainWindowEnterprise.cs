namespace Dude.App.ViewModels;

/// <summary>The main window's side of the MySQL Enterprise tabs: backup, recovery, backup history, audit and firewall.</summary>
public sealed partial class MainWindowViewModel
{
    private EnterpriseBackupViewModel EnterpriseBackup(Core.Connections.DataSource source, string? id = null) => Wire(new EnterpriseBackupViewModel(_services, source, id));

    private EnterpriseRestoreViewModel EnterpriseRestore(Core.Connections.DataSource source, string? id = null) => Wire(new EnterpriseRestoreViewModel(_services, source, id));

    private EnterpriseBackupHistoryViewModel BackupHistory(Core.Connections.DataSource source, string? id = null)
    {
        var document = Admin(new EnterpriseBackupHistoryViewModel(_services, source, id));
        document.RestoreRequested += (_, backup) =>
        {
            var restore = EnterpriseRestore(document.Source);
            restore.Use(backup);
            Factory.OpenDocument(restore);
        };
        return document;
    }

    private MySqlAuditViewModel Audit(Core.Connections.DataSource source, string? id = null) => Admin(new MySqlAuditViewModel(_services, source, id)
    {
        SaveFile = (title, name) => FileDialogs?.SaveFileAsync(title, name) ?? Task.FromResult<string?>(null),
    });

    private MySqlFirewallViewModel Firewall(Core.Connections.DataSource source, string? id = null) => Admin(new MySqlFirewallViewModel(_services, source, id));
}
