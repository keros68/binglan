namespace BingLan.Core.Models;

public enum PeripheralDeviceKind
{
    Other,
    Mouse,
    Headset,
    Keyboard,
    Gamepad,
    Phone
}

public enum PeripheralBatteryStatus
{
    NoData,
    Fresh,
    Stale,
    SourceUnavailable
}

/// <summary>A peripheral battery reading; -1 means no known percentage.</summary>
public sealed record PeripheralDevice(
    string Key,
    string Name,
    PeripheralDeviceKind Kind,
    string Via,
    int Percent,
    bool Charging,
    bool Asleep,
    bool Connected)
{
    /// <summary>Only indirect Bluetooth activity was available. Prefer a live receiver reading.</summary>
    public bool ConnectionInferred { get; init; }
}

public sealed record PeripheralBatterySnapshot(
    PeripheralBatteryStatus Status,
    IReadOnlyList<PeripheralDevice> Devices,
    DateTimeOffset? UpdatedAt,
    string? ErrorMessage = null)
{
    public static readonly PeripheralBatterySnapshot Empty =
        new(PeripheralBatteryStatus.NoData, Array.Empty<PeripheralDevice>(), null);
}
