namespace TURZX.WinUsbDisplay;

/// <summary>Capacity reported for one storage volume.</summary>
/// <param name="TotalKiB">Total capacity in KiB.</param>
/// <param name="UsedKiB">Used capacity in KiB.</param>
/// <param name="FreeKiB">Free capacity in KiB.</param>
public readonly record struct StorageVolume(uint TotalKiB, uint UsedKiB, uint FreeKiB);

/// <summary>SD card and internal flash capacity reported by Win207 firmware.</summary>
/// <param name="SdCard">SD card capacity.</param>
/// <param name="Flash">Internal flash capacity.</param>
public readonly record struct StorageCapacity(StorageVolume SdCard, StorageVolume Flash);
