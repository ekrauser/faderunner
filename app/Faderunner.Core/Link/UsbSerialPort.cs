namespace Faderunner.Core.Link;

/// <summary>
/// Which COM port is the device's. The board is one USB device with two serial ports;
/// Windows gives each a COM number of its own and files them by USB ID and by the number
/// of the USB interface the port starts at. No serial port is opened to find out.
/// </summary>
public static class UsbSerialPort
{
    /// <summary>
    /// The registry key, under HKEY_LOCAL_MACHINE, that holds one key per board Windows has
    /// ever seen on this PC for that serial port. Each has "Device Parameters\PortName".
    /// </summary>
    public static string RegistryPath(int vendorId, int productId, int usbInterface) =>
        FormattableString.Invariant(
            $@"SYSTEM\CurrentControlSet\Enum\USB\VID_{vendorId:X4}&PID_{productId:X4}&MI_{usbInterface:X2}");

    /// <summary>
    /// The same for a USB device that Windows does not split into interfaces: one serial
    /// port and nothing else can be filed under the device itself.
    /// </summary>
    public static string RegistryPath(int vendorId, int productId) =>
        FormattableString.Invariant(
            $@"SYSTEM\CurrentControlSet\Enum\USB\VID_{vendorId:X4}&PID_{productId:X4}");

    /// <summary>
    /// The first remembered port that is there now. Windows keeps the port name of a board
    /// that has been unplugged, so a remembered name alone says nothing.
    /// </summary>
    /// <param name="remembered">The port names under <see cref="RegistryPath"/>.</param>
    /// <param name="present">The serial ports that exist at this moment.</param>
    public static string? Choose(IEnumerable<string> remembered, IEnumerable<string> present)
    {
        var there = new HashSet<string>(present, StringComparer.OrdinalIgnoreCase);
        return remembered.FirstOrDefault(there.Contains);
    }
}
