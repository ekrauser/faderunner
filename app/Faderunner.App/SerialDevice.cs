using System.IO.Ports;
using Faderunner.Core.Link;
using Microsoft.Win32;

namespace Faderunner.App;

/// <summary>
/// The board as Windows sees it: one USB device with two serial ports. The app's port is
/// found by USB ID, so no other serial device on the PC is ever opened to look for it.
/// </summary>
internal static class SerialDevice
{
    // firmware/stm32/src/usb.h holds the same numbers. 1209:0001 is the pid.codes test ID,
    // which any hobby device may be using: the handshake is what says it is this board.
    public const int VendorId = 0x1209;
    public const int ProductId = 0x0001;

    /// <summary>The USB interface the app's serial port starts at.</summary>
    public const int AppInterface = 0;

    /// <summary>The USB interface the bench console's serial port starts at.</summary>
    public const int ConsoleInterface = 2;

    // The board while its loader runs (docs/loader.md): another USB device, with one
    // serial port. firmware/stm32/loader/usb.h holds the same number. 1209:0002 is a
    // pid.codes test ID too; INFO is what says it is this board's loader.
    public const int LoaderProductId = 0x0002;

    /// <summary>The COM port of one of the board's two serial ports, or null if no board is plugged in.</summary>
    public static string? FindPort(int usbInterface) =>
        FindPort(UsbSerialPort.RegistryPath(VendorId, ProductId, usbInterface));

    /// <summary>The COM port of the loader, or null if no board is in its loader.</summary>
    public static string? FindLoaderPort() =>
        // Windows files the port under interface 0 when it treats the device as one made
        // of interfaces, which the loader's descriptor asks for; under the device itself
        // if it does not.
        FindPort(UsbSerialPort.RegistryPath(VendorId, LoaderProductId, 0))
        ?? FindPort(UsbSerialPort.RegistryPath(VendorId, LoaderProductId));

    private static string? FindPort(string registryPath)
    {
        using RegistryKey? boards = Registry.LocalMachine.OpenSubKey(registryPath);
        if (boards is null)
        {
            return null;
        }
        var remembered = new List<string>();
        foreach (string board in boards.GetSubKeyNames())
        {
            using RegistryKey? parameters = boards.OpenSubKey(board + @"\Device Parameters");
            if (parameters?.GetValue("PortName") is string name)
            {
                remembered.Add(name);
            }
        }
        return UsbSerialPort.Choose(remembered, SerialPort.GetPortNames());
    }

    /// <summary>
    /// Opens the board's app port. Null when no board is plugged in; throws when one is and
    /// its port cannot be opened, which is what another program holding it looks like.
    /// </summary>
    public static IDevicePort? Open() => Open(AppInterface);

    /// <summary>The same for either of the board's two serial ports.</summary>
    public static IDevicePort? Open(int usbInterface)
    {
        string? name = FindPort(usbInterface);
        return name is null ? null : new Port(name);
    }

    /// <summary>The same for the loader's port.</summary>
    public static IDevicePort? OpenLoader()
    {
        string? name = FindLoaderPort();
        return name is null ? null : new Port(name);
    }

    private sealed class Port : IDevicePort
    {
        private readonly SerialPort port;

        public Port(string name)
        {
            port = new SerialPort(name)
            {
                // A USB serial port has no baud rate; this only gives the PC's side a defined one.
                BaudRate = 115200,
                // How the board knows a program has the port open. It sends nothing without it.
                DtrEnable = true,
                ReadTimeout = 250,
                WriteTimeout = 1000,
            };
            try
            {
                port.Open();
            }
            catch
            {
                port.Dispose();
                throw;
            }
        }

        public string Name => port.PortName;

        public int Read(byte[] buffer)
        {
            try
            {
                return port.BaseStream.Read(buffer, 0, buffer.Length);
            }
            catch (TimeoutException)
            {
                return 0;
            }
            catch (OperationCanceledException ex)
            {
                // What a read gets when the board resets or is unplugged under it
                // (seen 2026-12-21). To the caller that is the port having gone.
                throw new IOException("The serial port went away.", ex);
            }
        }

        public void Write(byte[] data)
        {
            try
            {
                port.BaseStream.Write(data, 0, data.Length);
            }
            catch (OperationCanceledException ex)
            {
                throw new IOException("The serial port went away.", ex);
            }
        }

        public void Dispose() => port.Dispose();
    }
}
