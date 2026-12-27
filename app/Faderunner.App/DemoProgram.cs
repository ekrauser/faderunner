using Faderunner.Core.Midi;
using Faderunner.Core.Protocol;

namespace Faderunner.App;

/// <summary>
/// For --demo: the made-up music program with the made-up board's MIDI port open. Everything
/// between it and the app goes through the real MIDI lines.
/// </summary>
internal sealed class DemoProgram : IDisposable
{
    private readonly PretendProgram program;
    private readonly MockDevice board;
    private readonly System.Threading.Timer timer;
    private readonly bool silent;
    private bool linked;

    public DemoProgram(Worker worker, MockDevice board, bool silent)
    {
        this.board = board;
        this.silent = silent;
        program = new PretendProgram(board.FromProgram);
        board.ToProgram += bytes => program.Receive(bytes); // the app sends from the worker
        timer = new System.Threading.Timer(_ => worker.Post(Tick), null, 200, 33);
    }

    public void Dispose() => timer.Dispose();

    private void Tick()
    {
        bool now = board.Linked && board.HasMidi;
        if (now && !linked)
        {
            program.WriteAll();
        }
        linked = now;
        if (now && !silent)
        {
            program.Tick(DateTimeOffset.UtcNow);
        }
    }
}
