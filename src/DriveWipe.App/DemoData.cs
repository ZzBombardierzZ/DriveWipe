using DriveWipe.Core.Disks;
using DriveWipe.Core.Smart;

namespace DriveWipe.App;

/// <summary>
/// Sample drives for --demo mode and README screenshots. Nothing here touches real hardware,
/// and the wipe/recover actions are disabled while demo mode is on.
/// </summary>
static class DemoData
{
    public static List<DiskInfo> Disks() => new()
    {
        new DiskInfo
        {
            Number = 0, Product = "Samsung SSD 980 PRO 2TB", WindowsSerial = "DEMO_0000_0001", Bus = BusType.Nvme,
            SizeBytes = 2_000_398_934_016, Rotational = false, TrimEnabled = true,
            MountPoints = { @"C:\" },
            ProtectionReasons = { "Windows is installed on it", "it holds the boot (EFI) partition", "it holds a Windows page file" },
        },
        new DiskInfo
        {
            Number = 1, Vendor = "Realtek", Product = "RTL9210B NVME", WindowsSerial = "012345678912", Bus = BusType.Usb,
            SizeBytes = 2_000_398_934_016, Rotational = false, TrimEnabled = true, MountPoints = { @"E:\" },
        },
        new DiskInfo
        {
            Number = 2, Vendor = "JMicron", Product = "Tech", WindowsSerial = "DD564198838A0", Bus = BusType.Usb,
            SizeBytes = 1_000_204_886_016, Rotational = false, MountPoints = { @"F:\" },
        },
        new DiskInfo
        {
            Number = 3, Vendor = "ASMT", Product = "2115", WindowsSerial = "00000000000000000000", Bus = BusType.Usb,
            SizeBytes = 1_000_204_886_016, Rotational = false, MountPoints = { @"G:\" },
        },
        new DiskInfo
        {
            Number = 4, Vendor = "Seagate", Product = "Expansion HDD", WindowsSerial = "NAAB1234", Bus = BusType.Usb,
            SizeBytes = 2_000_398_934_016, Rotational = true, MountPoints = { @"H:\" },
        },
    };

    public static SmartData SmartFor(DiskInfo d) => SmartReader.Parse(d.Number switch
    {
        0 => Nvme("nvme", "Samsung SSD 980 PRO 2TB", "S6DEMO0A000001", "5B2QGXA7", d.SizeBytes, temp: 41, hours: 7610, cycles: 3258, used: 3, written: 103_900_000, read: 133_000_000, media: 0),
        1 => Nvme("sntrealtek", "Samsung SSD 990 PRO 2TB", "S7DEMO0W000002", "4B2QJXD7", d.SizeBytes, temp: 38, hours: 812, cycles: 143, used: 1, written: 9_820_000, read: 12_400_000, media: 0),
        2 => Nvme("sntjmicron", "WD_BLACK SN770 1TB", "22DEMO800003", "731100WD", d.SizeBytes, temp: 47, hours: 14_221, cycles: 2_904, used: 93, written: 1_160_000_000, read: 690_000_000, media: 0),
        3 => Ata("sat", "CT1000MX500SSD1", "2149DEMO0004", "M3CR045", d.SizeBytes, rpm: 0, temp: 33, hours: 9_870,
            ("Reallocated_Sector_Ct", 5, 100, 100, 10, 0), ("Power_On_Hours", 9, 100, 100, 0, 9_870), ("Power_Cycle_Count", 12, 100, 100, 0, 1_204),
            ("Percent_Lifetime_Remain", 202, 88, 88, 1, 12), ("Temperature_Celsius", 194, 67, 52, 0, 33), ("Current_Pending_ECC_Cnt", 197, 100, 100, 0, 0),
            ("Offline_Uncorrectable", 198, 100, 100, 0, 0), ("Total_LBAs_Written", 246, 100, 100, 0, 41_225_119_872)),
        _ => Ata("sat", "ST2000DM008-2FR102", "ZFLDEMO5", "0001", d.SizeBytes, rpm: 7200, temp: 44, hours: 31_502,
            ("Raw_Read_Error_Rate", 1, 72, 63, 6, 0), ("Reallocated_Sector_Ct", 5, 82, 82, 10, 1_288), ("Power_On_Hours", 9, 65, 65, 0, 31_502),
            ("Power_Cycle_Count", 12, 96, 96, 20, 4_210), ("Temperature_Celsius", 194, 44, 52, 0, 44), ("Current_Pending_Sector", 197, 98, 98, 0, 312),
            ("Offline_Uncorrectable", 198, 98, 98, 0, 312)),
    }, "demo");

    static string Nvme(string type, string model, string serial, string fw, long bytes, int temp, long hours, long cycles, int used, long written, long read, long media) => $$"""
        {"smartctl":{"exit_status":0},"device":{"type":"{{type}}","protocol":"NVMe"},
         "model_name":"{{model}}","serial_number":"{{serial}}","firmware_version":"{{fw}}","user_capacity":{"bytes":{{bytes}}},
         "smart_status":{"passed":true},"temperature":{"current":{{temp}}},"power_on_time":{"hours":{{hours}}},"power_cycle_count":{{cycles}},
         "nvme_optional_admin_commands":{"format_nvm":true,"security_send_receive":true},
         "nvme_smart_health_information_log":{"critical_warning":0,"temperature":{{temp}},"available_spare":100,"available_spare_threshold":10,
           "percentage_used":{{used}},"data_units_read":{{read}},"data_units_written":{{written}},"power_cycles":{{cycles}},"power_on_hours":{{hours}},
           "unsafe_shutdowns":{{cycles / 20}},"media_errors":{{media}},"num_err_log_entries":0
         }
        }
        """;

    static string Ata(string type, string model, string serial, string fw, long bytes, int rpm, int temp, long hours,
        params (string Name, int Id, int Value, int Worst, int Thresh, long Raw)[] attrs)
    {
        var table = string.Join(",", attrs.Select(a =>
            $$"""{"id":{{a.Id}},"name":"{{a.Name}}","value":{{a.Value}},"worst":{{a.Worst}},"thresh":{{a.Thresh}},"when_failed":"","raw":{"value":{{a.Raw}},"string":"{{a.Raw}}" } }"""));
        return $$"""
            {"smartctl":{"exit_status":0},"device":{"type":"{{type}}","protocol":"ATA"},
             "model_name":"{{model}}","serial_number":"{{serial}}","firmware_version":"{{fw}}","user_capacity":{"bytes":{{bytes}}},
             "rotation_rate":{{rpm}},"smart_status":{"passed":true},"temperature":{"current":{{temp}}},
             "power_on_time":{"hours":{{hours}}},
             "ata_security":{"enabled":false,"frozen":false,"string":"Disabled, NOT FROZEN [SEC1]"},
             "ata_smart_attributes":{"table":[{{table}}]} }
            """;
    }
}
