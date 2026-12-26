using Faderunner.Core.Mixing;

namespace Faderunner.App;

/// <summary>Windows audio, or the stand-in for it. Every method runs on the worker thread.</summary>
internal interface IAudioBackend : IAudioControl, IDisposable
{
    /// <summary>Raised on the worker thread.</summary>
    event Action<AudioEvent>? Changed;

    void Start();

    void Prune();

    MeterReading ReadMeters();
}
