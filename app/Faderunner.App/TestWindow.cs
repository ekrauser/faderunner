using Faderunner.Core.Protocol;
// The protocol also has a Button; here it means the Windows Forms control.
using Button = System.Windows.Forms.Button;

namespace Faderunner.App;

/// <summary>
/// Five on-screen faders driven by the mock device. A test tool for use before the
/// hardware exists: dragging a slider is a finger on a fader, the Mute button is the
/// mute button (hold it for a long press), the button's colour is its LED, and the
/// two bars beside each slider are its level meter.
/// </summary>
internal sealed class TestWindow : Form
{
    /// <summary>A channel's level meter: left and right bars, each with a peak mark.</summary>
    private sealed class MeterBars : Control
    {
        private MockDevice.Bar left;
        private MockDevice.Bar right;

        public MeterBars()
        {
            DoubleBuffered = true;
            Width = 18;
        }

        public void Show(MockDevice.Bar newLeft, MockDevice.Bar newRight)
        {
            if (newLeft == left && newRight == right)
            {
                return;
            }
            left = newLeft;
            right = newRight;
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            e.Graphics.Clear(SystemColors.ControlDark);
            int barWidth = (Width - 3) / 2;
            Draw(e.Graphics, left, 1, barWidth);
            Draw(e.Graphics, right, 2 + barWidth, barWidth);
        }

        private void Draw(Graphics graphics, MockDevice.Bar bar, int x, int width)
        {
            int usable = Height - 2;
            int height = usable * bar.Shown / ProtocolConstants.MaxMeter;
            graphics.FillRectangle(Brushes.LimeGreen, x, 1 + usable - height, width, height);
            if (bar.Peak > 0)
            {
                int y = 1 + usable - usable * bar.Peak / ProtocolConstants.MaxMeter;
                graphics.FillRectangle(Brushes.White, x, Math.Min(y, Height - 3), width, 2);
            }
        }
    }

    // Left to right: the four program faders, then the master, as on the real unit.
    private static readonly int[] Order = [1, 2, 3, 4, ProtocolConstants.MasterChannel];

    private readonly MockDevice device;
    private readonly Label[] names = new Label[ProtocolConstants.Channels];
    private readonly TrackBar[] faders = new TrackBar[ProtocolConstants.Channels];
    private readonly MeterBars[] meters = new MeterBars[ProtocolConstants.Channels];
    private readonly Label[] levels = new Label[ProtocolConstants.Channels];
    private readonly Button[] mutes = new Button[ProtocolConstants.Channels];
    private readonly bool[] dragging = new bool[ProtocolConstants.Channels];
    private readonly bool[] buttonByMouse = new bool[ProtocolConstants.Channels];
    private readonly int[] ledShown = new int[ProtocolConstants.Channels];
    private readonly Label status = new() { Dock = DockStyle.Bottom, Height = 24, TextAlign = ContentAlignment.MiddleLeft };
    private readonly System.Windows.Forms.Timer frames = new() { Interval = 33 };
    private bool refreshing;

    public TestWindow(MockDevice device)
    {
        this.device = device;
        Text = "Faderunner test faders";
        Icon = AppIcons.Window;
        FormBorderStyle = FormBorderStyle.FixedSingle;
        MaximizeBox = false;
        StartPosition = FormStartPosition.CenterScreen;
        ClientSize = new Size(660, 450);

        var grid = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = Order.Length,
            RowCount = 5,
            Padding = new Padding(8),
        };
        for (int column = 0; column < Order.Length; column++)
        {
            grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f / Order.Length));
        }
        grid.RowStyles.Add(new RowStyle(SizeType.Absolute, 22));
        grid.RowStyles.Add(new RowStyle(SizeType.Absolute, 56));
        grid.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        grid.RowStyles.Add(new RowStyle(SizeType.Absolute, 24));
        grid.RowStyles.Add(new RowStyle(SizeType.Absolute, 36));

        for (int column = 0; column < Order.Length; column++)
        {
            int channel = Order[column];
            var title = new Label
            {
                Text = channel == ProtocolConstants.MasterChannel ? "Master" : "Fader " + channel,
                Dock = DockStyle.Fill,
                TextAlign = ContentAlignment.MiddleCenter,
                ForeColor = SystemColors.GrayText,
            };
            names[channel] = new Label
            {
                Dock = DockStyle.Fill,
                TextAlign = ContentAlignment.MiddleCenter,
                Font = new Font(Font, FontStyle.Bold),
                AutoEllipsis = true,
            };
            faders[channel] = new TrackBar
            {
                Orientation = Orientation.Vertical,
                Minimum = 0,
                Maximum = ProtocolConstants.MaxLevel,
                TickFrequency = 100,
                SmallChange = 10,
                LargeChange = 50,
                Dock = DockStyle.Fill,
            };
            meters[channel] = new MeterBars { Dock = DockStyle.Right };
            // The slider is added first so that it fills what the meter leaves.
            var strip = new Panel { Dock = DockStyle.Fill, Margin = Padding.Empty };
            strip.Controls.Add(faders[channel]);
            strip.Controls.Add(meters[channel]);

            levels[channel] = new Label { Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleCenter };
            mutes[channel] = new Button
            {
                Text = "Mute",
                Dock = DockStyle.Fill,
                FlatStyle = FlatStyle.Flat,
                UseVisualStyleBackColor = false,
            };
            ledShown[channel] = -1;

            faders[channel].MouseDown += (_, _) =>
            {
                dragging[channel] = true;
                device.TouchDown(channel);
            };
            faders[channel].MouseUp += (_, _) =>
            {
                device.TouchUp(channel);
                dragging[channel] = false;
            };
            faders[channel].ValueChanged += (_, _) => OnFaderMoved(channel);

            // The mouse button is the finger: down and up are sent as they happen, so holding
            // it is a long press. From the keyboard there is only a click: a short press.
            mutes[channel].MouseDown += (_, e) =>
            {
                if (e.Button == MouseButtons.Left)
                {
                    buttonByMouse[channel] = true;
                    device.ButtonDown(channel);
                }
            };
            mutes[channel].MouseUp += (_, e) =>
            {
                if (e.Button == MouseButtons.Left)
                {
                    device.ButtonUp(channel);
                    buttonByMouse[channel] = false;
                }
            };
            mutes[channel].Click += (_, _) =>
            {
                if (!buttonByMouse[channel])
                {
                    device.ButtonDown(channel);
                    device.ButtonUp(channel);
                }
            };

            grid.Controls.Add(title, column, 0);
            grid.Controls.Add(names[channel], column, 1);
            grid.Controls.Add(strip, column, 2);
            grid.Controls.Add(levels[channel], column, 3);
            grid.Controls.Add(mutes[channel], column, 4);
        }

        Controls.Add(grid);
        Controls.Add(status);
        device.Changed += OnDeviceChanged;
        frames.Tick += (_, _) => DrawFrame();
        VisibleChanged += (_, _) => frames.Enabled = Visible;
        RefreshStrips();
    }

    private void OnFaderMoved(int channel)
    {
        if (refreshing)
        {
            return;
        }
        if (dragging[channel])
        {
            device.Move(channel, faders[channel].Value);
        }
        else
        {
            // Keyboard or wheel: a whole touch, move and release in one go.
            device.TouchDown(channel);
            device.Move(channel, faders[channel].Value);
            device.TouchUp(channel);
        }
        levels[channel].Text = Percent(faders[channel].Value);
    }

    private void OnDeviceChanged()
    {
        if (IsDisposed || !IsHandleCreated)
        {
            return;
        }
        try
        {
            BeginInvoke(RefreshStrips);
        }
        catch (InvalidOperationException)
        {
            // The window is closing.
        }
    }

    private void RefreshStrips()
    {
        MockDevice.Strip[] strips = device.Snapshot();
        refreshing = true;
        try
        {
            for (int channel = 0; channel < strips.Length; channel++)
            {
                MockDevice.Strip strip = strips[channel];
                names[channel].Text = !strip.Assigned ? "—"
                    : strip.Text.Length > 0 ? strip.Name + "\n" + strip.Text
                    : strip.Name;
                faders[channel].Enabled = strip.Assigned;
                mutes[channel].Enabled = strip.Assigned;
                mutes[channel].Text = strip.Kind == SlotKind.Light ? "On / off" : "Mute";
                if (!dragging[channel])
                {
                    faders[channel].Value = Math.Clamp(strip.Level, 0, ProtocolConstants.MaxLevel);
                }
                levels[channel].Text = strip.Assigned ? Percent(faders[channel].Value) : string.Empty;
            }
        }
        finally
        {
            refreshing = false;
        }
        status.Text = device.Linked
            ? "  Test device connected. Drag a fader; hold the master's Mute for half a second for the microphone."
            : "  Waiting for the app to connect...";
        DrawFrame();
    }

    /// <summary>The parts that move by themselves: the meters, and LEDs that blink or pulse.</summary>
    private void DrawFrame()
    {
        MockDevice.Bar[] bars = device.StepMeters();
        for (int channel = 0; channel < ProtocolConstants.Channels; channel++)
        {
            meters[channel].Show(bars[channel * 2], bars[channel * 2 + 1]);

            int led = device.LedNow(channel);
            if (led != ledShown[channel])
            {
                ledShown[channel] = led;
                mutes[channel].BackColor = Blend(SystemColors.Control, Color.Firebrick, led);
                mutes[channel].ForeColor = led >= 50 ? Color.White : SystemColors.ControlText;
            }
        }
    }

    /// <summary>The LED's colour at a brightness of 0 to 100.</summary>
    private static Color Blend(Color off, Color on, int percent) => Color.FromArgb(
        off.R + (on.R - off.R) * percent / 100,
        off.G + (on.G - off.G) * percent / 100,
        off.B + (on.B - off.B) * percent / 100);

    private static string Percent(int level) => Math.Round(level / 10.0) + " %";

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        // Closing only hides it; the tray icon keeps the app alive.
        if (e.CloseReason == CloseReason.UserClosing)
        {
            e.Cancel = true;
            Hide();
            return;
        }
        device.Changed -= OnDeviceChanged;
        base.OnFormClosing(e);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            frames.Dispose();
        }
        base.Dispose(disposing);
    }
}
