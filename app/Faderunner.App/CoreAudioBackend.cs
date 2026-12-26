using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Faderunner.Core.Mixing;
using NAudio.CoreAudioApi;
using NAudio.CoreAudioApi.Interfaces;

namespace Faderunner.App;

/// <summary>
/// Windows audio as the engine sees it: the default output device's volume, the default
/// recording device's level, and one entry per program that has audio sessions on the
/// output device. Volumes and mutes are event-driven; nothing polls them. The peak
/// meters have no events, so <see cref="ReadMeters"/> is called on a timer.
/// Every method runs on the worker thread.
/// </summary>
internal sealed class CoreAudioBackend : IAudioBackend
{
    private sealed class Session : IAudioSessionEventsHandler
    {
        private readonly CoreAudioBackend owner;

        public Session(CoreAudioBackend owner, AudioSessionControl control, string instanceId, uint pid, string key, string name)
        {
            this.owner = owner;
            Control = control;
            InstanceId = instanceId;
            Pid = pid;
            Key = key;
            Name = name;
        }

        public AudioSessionControl Control { get; }

        public string InstanceId { get; }

        public uint Pid { get; }

        public string Key { get; }

        public string Name { get; }

        public float Volume { get; set; }

        public bool Muted { get; set; }

        public AudioSessionState State { get; set; }

        /// <summary>Null when Windows offers no meter for the session.</summary>
        public AudioMeterInformation? Meter { get; init; }

        /// <summary>How many channels the meter has; -1 until it has been asked.</summary>
        public int MeterChannels = -1;

        // Windows calls these on its own threads. They must not block, so they only queue.
        public void OnVolumeChanged(float volume, bool isMuted) =>
            owner.worker.Post(() => owner.SessionVolumeChanged(this, volume, isMuted));

        public void OnStateChanged(AudioSessionState state) =>
            owner.worker.Post(() => owner.SessionStateChanged(this, state));

        public void OnSessionDisconnected(AudioSessionDisconnectReason disconnectReason) =>
            owner.worker.Post(() => owner.RemoveSession(this));

        public void OnDisplayNameChanged(string displayName)
        {
        }

        public void OnIconPathChanged(string iconPath)
        {
        }

        public void OnChannelVolumeChanged(uint channelCount, IntPtr newVolumes, uint channelIndex)
        {
        }

        public void OnGroupingParamChanged(ref Guid groupingId)
        {
        }
    }

    private sealed class DeviceNotifications(CoreAudioBackend owner) : IMMNotificationClient
    {
        public void OnDefaultDeviceChanged(DataFlow flow, Role role, string defaultDeviceId)
        {
            if (flow == DataFlow.Render && role == Role.Multimedia)
            {
                owner.worker.Post(owner.AttachDefaultDevice);
            }
            else if (flow == DataFlow.Capture && role == Role.Communications)
            {
                owner.worker.Post(owner.AttachMic);
            }
        }

        public void OnDeviceStateChanged(string deviceId, DeviceState newState)
        {
        }

        public void OnDeviceAdded(string pwstrDeviceId)
        {
        }

        public void OnDeviceRemoved(string deviceId)
        {
        }

        public void OnPropertyValueChanged(string pwstrDeviceId, PropertyKey key)
        {
        }
    }

    private readonly Worker worker;
    private readonly Action<string> log;
    private readonly List<Session> sessions = [];
    private MMDeviceEnumerator? enumerator;
    private DeviceNotifications? notifications;
    private MMDevice? device;
    private AudioEndpointVolume? endpoint;
    private AudioSessionManager? manager;
    private string deviceName = string.Empty;
    private AudioMeterInformation? masterMeter;
    private int masterMeterChannels = -1;
    private double masterGain = 1.0;
    private MMDevice? micDevice;
    private AudioEndpointVolume? micEndpoint;
    private AudioMeterInformation? micMeter;
    private int micMeterChannels = -1;
    private string micName = string.Empty;

    public CoreAudioBackend(Worker worker, Action<string> log)
    {
        this.worker = worker;
        this.log = log;
    }

    /// <summary>Raised on the worker thread.</summary>
    public event Action<AudioEvent>? Changed;

    public void Start()
    {
        enumerator = new MMDeviceEnumerator();
        notifications = new DeviceNotifications(this);
        enumerator.RegisterEndpointNotificationCallback(notifications);
        AttachDefaultDevice();
        AttachMic();
    }

    /// <summary>Drops sessions whose process has gone without Windows saying so. Call every few seconds.</summary>
    public void Prune()
    {
        foreach (Session session in sessions.ToList())
        {
            if (!ProcessExists(session.Pid))
            {
                RemoveSession(session);
            }
        }
    }

    // ---- IAudioControl --------------------------------------------------------------

    public void SetMasterVolume(double volume) =>
        Guard("set master volume", () => endpoint!.MasterVolumeLevelScalar = (float)Math.Clamp(volume, 0.0, 1.0), endpoint is not null);

    public void SetMasterMute(bool muted) =>
        Guard("set master mute", () => endpoint!.Mute = muted, endpoint is not null);

    public void SetMicVolume(double volume) =>
        Guard("set microphone level", () => micEndpoint!.MasterVolumeLevelScalar = (float)Math.Clamp(volume, 0.0, 1.0), micEndpoint is not null);

    public void SetMicMute(bool muted) =>
        Guard("set microphone mute", () => micEndpoint!.Mute = muted, micEndpoint is not null);

    public void SetAppVolume(string key, double volume)
    {
        float value = (float)Math.Clamp(volume, 0.0, 1.0);
        foreach (Session session in Group(key))
        {
            Guard("set volume of " + key, () =>
            {
                session.Control.SimpleAudioVolume.Volume = value;
                session.Volume = value;
            });
        }
    }

    public void SetAppMute(string key, bool muted)
    {
        foreach (Session session in Group(key))
        {
            Guard("set mute of " + key, () =>
            {
                session.Control.SimpleAudioVolume.Mute = muted;
                session.Muted = muted;
            });
        }
    }

    // ---- Device -----------------------------------------------------------------------

    private void AttachDefaultDevice()
    {
        DetachDevice();
        Changed?.Invoke(new AudioReset());
        if (enumerator is null)
        {
            return;
        }

        try
        {
            device = enumerator.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
        }
        catch (COMException ex)
        {
            log("No default output device: " + ex.Message);
            return;
        }

        try
        {
            deviceName = device.FriendlyName;
            endpoint = device.AudioEndpointVolume;
            endpoint.OnVolumeNotification += OnEndpointVolume;
            masterMeter = device.AudioMeterInformation;
            masterMeterChannels = -1;
            ReadMasterGain();
            Changed?.Invoke(new MasterChanged(endpoint.MasterVolumeLevelScalar, endpoint.Mute, deviceName));

            manager = device.AudioSessionManager;
            manager.OnSessionCreated += OnSessionCreated;
            // Windows discards new-session notifications until the existing sessions have been listed once.
            manager.RefreshSessions();
            SessionCollection existing = manager.Sessions;
            for (int i = 0; i < existing.Count; i++)
            {
                AddSession(existing[i]);
            }
            log($"Output device: {deviceName}, {sessions.Count} session(s).");
        }
        catch (COMException ex)
        {
            log("Could not attach to the output device: " + ex.Message);
        }
    }

    private void DetachDevice()
    {
        foreach (Session session in sessions)
        {
            Quietly(() => session.Control.UnRegisterEventClient(session));
            Quietly(session.Control.Dispose);
        }
        sessions.Clear();
        if (manager is not null)
        {
            manager.OnSessionCreated -= OnSessionCreated;
            manager = null;
        }
        if (endpoint is not null)
        {
            endpoint.OnVolumeNotification -= OnEndpointVolume;
            endpoint = null;
        }
        masterMeter = null;
        if (device is not null)
        {
            Quietly(device.Dispose);
            device = null;
        }
    }

    private void OnEndpointVolume(AudioVolumeNotificationData data)
    {
        float volume = data.MasterVolume;
        bool muted = data.Muted;
        worker.Post(() =>
        {
            ReadMasterGain();
            Changed?.Invoke(new MasterChanged(volume, muted, deviceName));
        });
    }

    /// <summary>The master volume as a multiplier, for the meter: Windows gives it in decibels.</summary>
    private void ReadMasterGain()
    {
        AudioEndpointVolume? current = endpoint;
        if (current is not null)
        {
            Quietly(() => masterGain = Math.Pow(10.0, current.MasterVolumeLevel / 20.0));
        }
    }

    // ---- Microphone -------------------------------------------------------------------

    /// <summary>
    /// The default communications recording device: the one a call uses. Unlike the output
    /// device, a change here leaves the programs alone.
    /// </summary>
    private void AttachMic()
    {
        DetachMic();
        if (enumerator is null)
        {
            return;
        }
        try
        {
            micDevice = enumerator.GetDefaultAudioEndpoint(DataFlow.Capture, Role.Communications);
            micName = micDevice.FriendlyName;
            micEndpoint = micDevice.AudioEndpointVolume;
            micEndpoint.OnVolumeNotification += OnMicVolume;
            micMeter = micDevice.AudioMeterInformation;
            micMeterChannels = -1;
            Changed?.Invoke(new MicChanged(micEndpoint.MasterVolumeLevelScalar, micEndpoint.Mute, micName));
            log($"Recording device: {micName}.");
        }
        catch (COMException ex)
        {
            DetachMic();
            log("No recording device: " + ex.Message);
            Changed?.Invoke(new MicGone());
        }
    }

    private void DetachMic()
    {
        if (micEndpoint is not null)
        {
            micEndpoint.OnVolumeNotification -= OnMicVolume;
            micEndpoint = null;
        }
        micMeter = null;
        if (micDevice is not null)
        {
            Quietly(micDevice.Dispose);
            micDevice = null;
        }
    }

    private void OnMicVolume(AudioVolumeNotificationData data)
    {
        float volume = data.MasterVolume;
        bool muted = data.Muted;
        worker.Post(() => Changed?.Invoke(new MicChanged(volume, muted, micName)));
    }

    // ---- Meters -----------------------------------------------------------------------

    /// <summary>
    /// Whether a program's meter reads its sound before that program's own volume is
    /// applied. Not verified: `--probe` prints what is needed to check it (docs/design.md,
    /// "Open items"). The output device's meter does read before the master volume;
    /// Microsoft documents that.
    /// </summary>
    private static readonly bool ProgramMeterIsBeforeItsVolume = true;

    /// <summary>
    /// Every peak meter, read once. Call about 30 times a second while a device is
    /// connected. The values are after the volume each fader sets; mutes are left to the
    /// engine.
    /// </summary>
    public MeterReading ReadMeters()
    {
        StereoPeak master = Scale(ReadPeak(masterMeter, ref masterMeterChannels), masterGain);
        StereoPeak mic = ReadPeak(micMeter, ref micMeterChannels);
        var programs = new Dictionary<string, StereoPeak>(StringComparer.OrdinalIgnoreCase);
        foreach (Session session in sessions)
        {
            if (session.State != AudioSessionState.AudioSessionStateActive)
            {
                continue; // a session that is not playing reads zero; do not ask
            }
            StereoPeak peak = ReadPeak(session.Meter, ref session.MeterChannels);
            if (ProgramMeterIsBeforeItsVolume)
            {
                peak = Scale(peak, session.Volume);
            }
            if (programs.TryGetValue(session.Key, out StereoPeak have))
            {
                peak = new StereoPeak(Math.Max(have.Left, peak.Left), Math.Max(have.Right, peak.Right));
            }
            programs[session.Key] = peak;
        }
        return new MeterReading(master, mic, programs);
    }

    /// <summary>
    /// The meters as Windows gives them, with the volumes beside them and nothing scaled:
    /// for `--probe`. With one program playing below full volume, its line and the
    /// output device's show whether the program's meter comes before its volume.
    /// </summary>
    public IReadOnlyList<string> DescribeMeters()
    {
        var lines = new List<string>();
        StereoPeak master = ReadPeak(masterMeter, ref masterMeterChannels);
        lines.Add(FormattableString.Invariant(
            $"meter    output      peak {master.Left:0.000} {master.Right:0.000}  before the master volume (gain {masterGain:0.000})"));
        if (micMeter is not null)
        {
            StereoPeak mic = ReadPeak(micMeter, ref micMeterChannels);
            lines.Add(FormattableString.Invariant($"meter    microphone  peak {mic.Left:0.000} {mic.Right:0.000}"));
        }
        foreach (Session session in sessions)
        {
            if (session.State != AudioSessionState.AudioSessionStateActive)
            {
                continue;
            }
            StereoPeak peak = ReadPeak(session.Meter, ref session.MeterChannels);
            string note = session.Meter is null || session.MeterChannels == 0
                ? "  (playing, but Windows gives this session no meter)"
                : string.Empty;
            lines.Add(FormattableString.Invariant(
                $"meter    program     peak {peak.Left:0.000} {peak.Right:0.000}  volume {session.Volume:0.000}  {session.Key}{note}"));
        }
        return lines;
    }

    private static StereoPeak Scale(StereoPeak peak, double gain) =>
        new(peak.Left * gain, peak.Right * gain);

    /// <summary>Left and right from a meter with any number of channels. Silent if it cannot be read.</summary>
    private static StereoPeak ReadPeak(AudioMeterInformation? meter, ref int channels)
    {
        if (meter is null)
        {
            return default;
        }
        try
        {
            if (channels < 0)
            {
                channels = meter.PeakValues.Count;
            }
            if (channels <= 1)
            {
                float both = meter.MasterPeakValue;
                return new StereoPeak(both, both);
            }
            AudioMeterInformationChannels values = meter.PeakValues;
            double left = values[0];
            double right = values[1];
            if (channels > 2)
            {
                // Surround: whatever is in the other speakers counts on both sides.
                double rest = 0.0;
                for (int i = 2; i < channels; i++)
                {
                    rest = Math.Max(rest, values[i]);
                }
                left = Math.Max(left, rest);
                right = Math.Max(right, rest);
            }
            return new StereoPeak(left, right);
        }
        catch (Exception ex) when (ex is COMException or InvalidComObjectException or InvalidCastException
                                       or ArgumentException or IndexOutOfRangeException)
        {
            channels = -1;
            return default;
        }
    }

    // ---- Sessions ---------------------------------------------------------------------

    private void OnSessionCreated(object sender, IAudioSessionControl newSession)
    {
        // Wrap it here: the reference is only guaranteed for the length of the callback.
        var control = new AudioSessionControl(newSession);
        worker.Post(() => AddSession(control));
    }

    private void AddSession(AudioSessionControl control)
    {
        try
        {
            if (control.IsSystemSoundsSession || control.State == AudioSessionState.AudioSessionStateExpired)
            {
                return;
            }
            string instanceId = control.GetSessionInstanceIdentifier;
            if (sessions.Any(s => s.InstanceId == instanceId))
            {
                return;
            }
            uint pid = control.GetProcessID;
            (string key, string name) = Identify(pid, control.DisplayName);
            var session = new Session(this, control, instanceId, pid, key, name)
            {
                Volume = control.SimpleAudioVolume.Volume,
                Muted = control.SimpleAudioVolume.Mute,
                State = control.State,
                Meter = control.AudioMeterInformation,
            };
            control.RegisterEventClient(session);
            sessions.Add(session);
            EmitApp(key);
        }
        catch (Exception ex) when (ex is COMException or InvalidCastException or ArgumentException)
        {
            log("Could not track an audio session: " + ex.Message);
        }
    }

    private void SessionVolumeChanged(Session session, float volume, bool muted)
    {
        if (!sessions.Contains(session))
        {
            return;
        }
        session.Volume = volume;
        session.Muted = muted;
        EmitApp(session.Key);
    }

    private void SessionStateChanged(Session session, AudioSessionState state)
    {
        if (!sessions.Contains(session))
        {
            return;
        }
        session.State = state;
        // A session's meter has no channels until it has a stream, so ask again.
        session.MeterChannels = -1;
        if (state == AudioSessionState.AudioSessionStateExpired)
        {
            RemoveSession(session);
        }
        else
        {
            EmitApp(session.Key);
        }
    }

    private void RemoveSession(Session session)
    {
        if (!sessions.Remove(session))
        {
            return;
        }
        Quietly(() => session.Control.UnRegisterEventClient(session));
        Quietly(session.Control.Dispose);
        EmitApp(session.Key);
    }

    private List<Session> Group(string key) =>
        sessions.Where(s => string.Equals(s.Key, key, StringComparison.OrdinalIgnoreCase)).ToList();

    /// <summary>Reports a program as the sum of its sessions, the way the Windows mixer shows it.</summary>
    private void EmitApp(string key)
    {
        List<Session> group = Group(key);
        if (group.Count == 0)
        {
            Changed?.Invoke(new AppRemoved(key));
            return;
        }
        Changed?.Invoke(new AppChanged(
            key,
            group[0].Name,
            group.Max(s => s.Volume),
            group.All(s => s.Muted),
            group.Any(s => s.State == AudioSessionState.AudioSessionStateActive)));
    }

    private static (string Key, string Name) Identify(uint pid, string? sessionDisplayName)
    {
        string processName = "pid" + pid;
        string? path = null;
        try
        {
            using Process process = Process.GetProcessById((int)pid);
            processName = process.ProcessName;
            try
            {
                path = process.MainModule?.FileName;
            }
            catch (Exception ex) when (ex is Win32Exception or InvalidOperationException)
            {
                // Protected or elevated process: the name is still known.
            }
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
        {
            // The process ended between the session appearing and this lookup.
        }

        string key = processName.ToLowerInvariant() + ".exe";
        string? name = null;
        if (path is not null)
        {
            try
            {
                FileVersionInfo info = FileVersionInfo.GetVersionInfo(path);
                name = FirstUseful(info.FileDescription, info.ProductName);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
            }
        }
        name ??= FirstUseful(sessionDisplayName is { Length: > 0 } s && !s.StartsWith('@') ? s : null, processName);
        return (key, name ?? processName);
    }

    private static string? FirstUseful(params string?[] candidates) =>
        candidates.FirstOrDefault(c => !string.IsNullOrWhiteSpace(c))?.Trim();

    private static bool ProcessExists(uint pid)
    {
        try
        {
            using Process process = Process.GetProcessById((int)pid);
            return !process.HasExited;
        }
        catch (ArgumentException)
        {
            return false;
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException)
        {
            // Cannot ask about it (protected process): assume it is alive.
            return true;
        }
    }

    private void Guard(string what, Action action, bool ready = true)
    {
        if (!ready)
        {
            return;
        }
        try
        {
            action();
        }
        catch (COMException ex)
        {
            log($"Could not {what}: {ex.Message}");
        }
    }

    private static void Quietly(Action action)
    {
        try
        {
            action();
        }
        catch (Exception ex) when (ex is COMException or InvalidComObjectException or InvalidCastException)
        {
        }
    }

    public void Dispose()
    {
        DetachDevice();
        DetachMic();
        if (enumerator is not null && notifications is not null)
        {
            Quietly(() => enumerator.UnregisterEndpointNotificationCallback(notifications));
        }
        Quietly(() => enumerator?.Dispose());
        enumerator = null;
    }
}
