namespace MdmServer.Services;

public static class CommandTypes
{
    public const string Sync = "SYNC";
    public const string Lock = "LOCK";
    public const string Reboot = "REBOOT";
    public const string Wipe = "WIPE";
    public const string ResetPassword = "RESET_PASSWORD";
    public const string Ring = "RING";
    public const string Locate = "LOCATE";
    public const string Message = "MESSAGE";
    public const string InstallApp = "INSTALL_APP";
    public const string UninstallApp = "UNINSTALL_APP";
    public const string HideApp = "HIDE_APP";
    public const string UnhideApp = "UNHIDE_APP";
    public const string ClearAppData = "CLEAR_APP_DATA";
    public const string PushFile = "PUSH_FILE";
    public const string KioskOn = "KIOSK_ON";
    public const string KioskOff = "KIOSK_OFF";
    public const string Retire = "RETIRE";
    public const string LostModeOn = "LOST_MODE_ON";
    public const string LostModeOff = "LOST_MODE_OFF";
    public const string RemoteViewOn = "REMOTE_VIEW_ON";
    public const string RemoteViewOff = "REMOTE_VIEW_OFF";

    public static readonly HashSet<string> All = new()
    {
        Sync, Lock, Reboot, Wipe, ResetPassword, Ring, Locate, Message, InstallApp, UninstallApp,
        HideApp, UnhideApp, ClearAppData, PushFile, KioskOn, KioskOff, Retire, LostModeOn, LostModeOff,
        RemoteViewOn, RemoteViewOff
    };

    /// <summary>Commands that destroy data or remove management; need a confirmation on the dashboard.</summary>
    public static readonly HashSet<string> Destructive = new() { Wipe, Retire };
}

public static class AppEventTypes
{
    public const string Installed = "INSTALLED";
    public const string Uninstalled = "UNINSTALLED";
    public const string Updated = "UPDATED";
}
