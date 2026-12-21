namespace MdmServer.Services;

/// <summary>
/// Everything a policy can enforce. Serialised to JSON and sent to the agent as-is,
/// so property names here are the contract with the Android agent (camelCase on the wire).
/// </summary>
public class PolicySettings
{
    // Passcode
    /// <summary>none | low | medium | high (Android password complexity).</summary>
    public string PasswordComplexity { get; set; } = "none";
    public int MinPasswordLength { get; set; }
    public int MaxFailedPasswordsForWipe { get; set; }
    public int ScreenLockTimeoutSeconds { get; set; }
    /// <summary>Optional PIN the holder must enter to open the agent app's management screen. Blank = no lock.</summary>
    public string? AgentPasscode { get; set; }

    // Restrictions
    public bool CameraDisabled { get; set; }
    public bool ScreenCaptureDisabled { get; set; }
    public bool UsbFileTransferDisabled { get; set; }
    public bool FactoryResetDisabled { get; set; } = true;
    public bool InstallUnknownSourcesDisabled { get; set; } = true;
    public bool SafeBootDisabled { get; set; } = true;
    public bool DebuggingDisabled { get; set; } = true;
    public bool AddUserDisabled { get; set; } = true;
    public bool ConfigWifiDisabled { get; set; }
    public bool BluetoothDisabled { get; set; }
    public bool MountPhysicalMediaDisabled { get; set; }
    public bool OutgoingCallsDisabled { get; set; }
    public bool SmsDisabled { get; set; }
    public bool StatusBarDisabled { get; set; }
    public bool AppsControlDisabled { get; set; }
    public bool UninstallAppsDisabled { get; set; }
    public bool ModifyAccountsDisabled { get; set; }

    /// <summary>automatic | windowed | postpone | default.</summary>
    public string SystemUpdatePolicy { get; set; } = "default";
    public int SystemUpdateWindowStartMinutes { get; set; } = 120;
    public int SystemUpdateWindowEndMinutes { get; set; } = 240;

    // Apps
    /// <summary>Ids of catalog apps that must be installed (installed silently by the agent).</summary>
    public List<int> RequiredAppIds { get; set; } = new();
    /// <summary>Package names hidden from the user.</summary>
    public List<string> BlockedPackages { get; set; } = new();
    /// <summary>When set, device is locked to this app (kiosk / lock task mode).
    /// Kept for backward compatibility; the first entry of <see cref="KioskPackages"/> mirrors it.</summary>
    public string? KioskPackage { get; set; }
    /// <summary>Apps the device is locked to in kiosk mode. The first is the primary (home) app;
    /// the user can switch between the listed apps but cannot leave. Empty = normal use.</summary>
    public List<string> KioskPackages { get; set; } = new();

    // Location & reporting
    public bool LocationTracking { get; set; } = true;
    public int LocationIntervalMinutes { get; set; } = 15;
    public int CheckInIntervalSeconds { get; set; } = 60;

    // Wi-Fi networks pushed to the device
    public List<WifiConfig> WifiNetworks { get; set; } = new();

    // Trusted CA certificates installed on the device (e.g. a corporate root CA).
    public List<CaCertConfig> CaCertificates { get; set; } = new();

    // Always-on VPN: route all traffic through this installed VPN app. Empty = off.
    public string? AlwaysOnVpnPackage { get; set; }
    /// <summary>Lockdown: block all network traffic while the VPN is not connected.</summary>
    public bool AlwaysOnVpnLockdown { get; set; }

    /// <summary>Text shown on the lock screen (device owner info).</summary>
    public string? LockScreenMessage { get; set; }

    // Web content filtering (applied to Chrome via managed configuration).
    /// <summary>off = no filtering; allowlist = only the listed URLs load; blocklist = the listed URLs are blocked.</summary>
    public string WebFilterMode { get; set; } = "off";
    /// <summary>URL patterns for the filter (Chrome URLAllowlist/URLBlocklist syntax, e.g. "example.com", "https://*").</summary>
    public List<string> WebFilterUrls { get; set; } = new();
}

public class CaCertConfig
{
    public string Name { get; set; } = "";
    /// <summary>PEM-encoded X.509 certificate (-----BEGIN CERTIFICATE----- …).</summary>
    public string Pem { get; set; } = "";
}

public class WifiConfig
{
    public string Ssid { get; set; } = "";
    /// <summary>NONE | WPA | WEP</summary>
    public string Security { get; set; } = "WPA";
    public string? Password { get; set; }
    public bool Hidden { get; set; }
}
