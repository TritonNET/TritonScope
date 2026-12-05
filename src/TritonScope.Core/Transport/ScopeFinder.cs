using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;
using TritonScope.Core.Scpi;

namespace TritonScope.Core.Transport;

/// <summary>A DS1000E found on USB.</summary>
/// <param name="Serial">Its serial number, like "DS1EB143106627", or "" if it gives none.</param>
/// <param name="Route">How TritonScope reaches it: "WinUSB", "VISA" or "usbtmc" (Linux).</param>
/// <param name="Problem">Why it can't be opened, in plain words with what to do; null when it can.</param>
/// <param name="Open">Opens it; null when it can't be.</param>
public sealed record FoundScope(string Serial, string Route, string? Problem, Func<IScopeLink>? Open)
{
    public string Name => Serial.Length > 0 ? $"DS1000E {Serial}" : "DS1000E";
}

/// <summary>Finds the DS1000E scopes plugged in over USB, by whatever route this computer has.</summary>
public static class ScopeFinder
{
    public static IReadOnlyList<FoundScope> FindUsb()
    {
        if (OperatingSystem.IsWindows())
            return FindOnWindows();
        if (OperatingSystem.IsLinux() && !OperatingSystem.IsAndroid())
            return FindOnLinux();
        return Array.Empty<FoundScope>();
    }

    private static readonly string VidPid = $"VID_{Ds1000e.VendorId:X4}&PID_{Ds1000e.ProductId:X4}";

    // ---- Windows ---------------------------------------------------------------------------------------------------

    [SupportedOSPlatform("windows")]
    private static IReadOnlyList<FoundScope> FindOnWindows()
    {
        var found = new List<FoundScope>();
        IReadOnlyList<string>? visa = null;
        foreach (string instance in PresentUsbDevices().Where(id => id.Contains(VidPid, StringComparison.OrdinalIgnoreCase)))
        {
            // USB\VID_1AB1&PID_0588\DS1EB143106627: the serial number is the last part.
            string serial = instance[(instance.LastIndexOf('\\') + 1)..];
            if (serial.Contains('&'))
                serial = ""; // Windows made the ID up: the device gives no serial number
            string service = DeviceService(instance);
            if (service.Equals("WinUSB", StringComparison.OrdinalIgnoreCase))
            {
                string? path = WinUsbPath(instance);
                found.Add(path is null
                    ? new FoundScope(serial, "WinUSB", "WinUSB is installed for the scope but Windows gives no way to open it. Unplug it and plug it in again.", null)
                    : new FoundScope(serial, "WinUSB", null,
                        () => new UsbTmcLink(WinUsbPipes.Open(path), $"USB {Shown(serial)} (WinUSB)")));
                continue;
            }
            visa ??= VisaLink.Find();
            string? resource = visa.FirstOrDefault(r => IsDs1000e(r) && (serial.Length == 0 || VisaLink.SerialOf(r) == serial));
            if (resource is not null)
            {
                found.Add(new FoundScope(serial, "VISA", null, () => VisaLink.Open(resource)));
                continue;
            }
            found.Add(new FoundScope(serial, service.Length == 0 ? "no driver" : service, service.Length == 0
                ? "The scope has no driver. Install WinUSB for it with Zadig (see the README)."
                : $"The scope uses the \"{service}\" driver, which TritonScope can only use through VISA, and no VISA is installed. Install WinUSB for it with Zadig (see the README), or install NI-VISA.",
                null));
        }
        return found;
    }

    private static string Shown(string serial) => serial.Length > 0 ? serial : "DS1000E";

    private static bool IsDs1000e(string resource) =>
        resource.Contains($"::0x{Ds1000e.VendorId:X4}::0x{Ds1000e.ProductId:X4}::", StringComparison.OrdinalIgnoreCase);

    [SupportedOSPlatform("windows")]
    private static IEnumerable<string> PresentUsbDevices()
    {
        const uint flags = CmGetIdListFilterEnumerator | CmGetIdListFilterPresent;
        if (CM_Get_Device_ID_List_SizeW(out int length, "USB", flags) != CrSuccess || length <= 1)
            return Array.Empty<string>();
        var buffer = new char[length];
        if (CM_Get_Device_ID_ListW("USB", buffer, length, flags) != CrSuccess)
            return Array.Empty<string>();
        return SplitMultiString(buffer);
    }

    [SupportedOSPlatform("windows")]
    private static string DeviceService(string instance)
    {
        if (CM_Locate_DevNodeW(out uint node, instance, 0) != CrSuccess)
            return "";
        int length = 0;
        CM_Get_DevNode_Registry_PropertyW(node, CmDrpService, out _, null, ref length, 0);
        if (length <= 0)
            return "";
        var buffer = new byte[length];
        if (CM_Get_DevNode_Registry_PropertyW(node, CmDrpService, out _, buffer, ref length, 0) != CrSuccess)
            return "";
        return System.Text.Encoding.Unicode.GetString(buffer).TrimEnd('\0');
    }

    /// <summary>The path to open a WinUSB device by. Zadig registers the device under an interface GUID of its own,
    /// kept in the device's registry key.</summary>
    [SupportedOSPlatform("windows")]
    private static string? WinUsbPath(string instance)
    {
        if (CM_Locate_DevNodeW(out uint node, instance, 0) != CrSuccess)
            return null;
        if (CM_Open_DevNode_Key(node, KeyRead, 0, RegDispositionOpenExisting, out SafeRegistryHandle handle, CmRegistryHardware) != CrSuccess)
            return null;
        using var key = RegistryKey.FromHandle(handle);
        var guids = new List<string>();
        if (key.GetValue("DeviceInterfaceGUIDs") is string[] many)
            guids.AddRange(many);
        if (key.GetValue("DeviceInterfaceGUID") is string one)
            guids.Add(one);
        foreach (string text in guids)
        {
            if (!Guid.TryParse(text, out Guid guid))
                continue;
            if (CM_Get_Device_Interface_List_SizeW(out int length, ref guid, instance, 0) != CrSuccess || length <= 1)
                continue;
            var buffer = new char[length];
            if (CM_Get_Device_Interface_ListW(ref guid, instance, buffer, length, 0) != CrSuccess)
                continue;
            string? path = SplitMultiString(buffer).FirstOrDefault();
            if (path is not null)
                return path;
        }
        return null;
    }

    private static List<string> SplitMultiString(char[] buffer) =>
        new string(buffer).Split('\0', StringSplitOptions.RemoveEmptyEntries).ToList();

    private const int CrSuccess = 0;
    private const uint CmGetIdListFilterEnumerator = 0x1, CmGetIdListFilterPresent = 0x100;
    private const uint CmDrpService = 0x5;
    private const uint KeyRead = 0x20019, RegDispositionOpenExisting = 1, CmRegistryHardware = 0;

    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
    private static extern int CM_Get_Device_ID_List_SizeW(out int length, string? filter, uint flags);

    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
    private static extern int CM_Get_Device_ID_ListW(string? filter, char[] buffer, int length, uint flags);

    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
    private static extern int CM_Locate_DevNodeW(out uint node, string instance, uint flags);

    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
    private static extern int CM_Get_DevNode_Registry_PropertyW(uint node, uint property, out uint type, byte[]? buffer, ref int length, uint flags);

    [DllImport("cfgmgr32.dll")]
    private static extern int CM_Open_DevNode_Key(uint node, uint access, uint profile, uint disposition, out SafeRegistryHandle key, uint flags);

    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
    private static extern int CM_Get_Device_Interface_List_SizeW(out int length, ref Guid guid, string? instance, uint flags);

    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
    private static extern int CM_Get_Device_Interface_ListW(ref Guid guid, string? instance, char[] buffer, int length, uint flags);

    // ---- Linux -----------------------------------------------------------------------------------------------------

    /// <summary>Each /dev/usbtmcN, matched to its USB device through sysfs.</summary>
    [SupportedOSPlatform("linux")]
    private static IReadOnlyList<FoundScope> FindOnLinux()
    {
        var found = new List<FoundScope>();
        const string classDir = "/sys/class/usbmisc";
        if (!Directory.Exists(classDir))
            return found;
        foreach (string dir in Directory.GetDirectories(classDir, "usbtmc*").Order())
        {
            string name = Path.GetFileName(dir);
            // device -> the USB interface; its parent directory is the USB device with the IDs.
            string? usbDevice = Path.GetDirectoryName(
                Directory.ResolveLinkTarget(Path.Combine(dir, "device"), returnFinalTarget: true)?.FullName ?? "");
            if (usbDevice is null)
                continue;
            if (!ReadHex(usbDevice, "idVendor", Ds1000e.VendorId) || !ReadHex(usbDevice, "idProduct", Ds1000e.ProductId))
                continue;
            string serial = ReadText(Path.Combine(usbDevice, "serial"));
            string devicePath = "/dev/" + name;
            found.Add(new FoundScope(serial, "usbtmc", null, () => LinuxUsbTmcLink.Open(devicePath, Shown(serial))));
        }
        // A scope on the bus with no /dev/usbtmcN: the kernel's driver isn't there.
        const string usbDevices = "/sys/bus/usb/devices";
        if (found.Count == 0 && Directory.Exists(usbDevices))
        {
            foreach (string dir in Directory.GetDirectories(usbDevices))
            {
                if (ReadHex(dir, "idVendor", Ds1000e.VendorId) && ReadHex(dir, "idProduct", Ds1000e.ProductId))
                    found.Add(new FoundScope(ReadText(Path.Combine(dir, "serial")), "no driver",
                        "Linux's usbtmc driver isn't loaded. Run \"sudo modprobe usbtmc\", then plug the scope in again.", null));
            }
        }
        return found;
    }

    private static bool ReadHex(string dir, string file, ushort expected) =>
        ushort.TryParse(ReadText(Path.Combine(dir, file)), System.Globalization.NumberStyles.HexNumber, null, out ushort v)
        && v == expected;

    private static string ReadText(string path)
    {
        try
        {
            return File.ReadAllText(path).Trim();
        }
        catch (IOException)
        {
            return "";
        }
        catch (UnauthorizedAccessException)
        {
            return "";
        }
    }
}
